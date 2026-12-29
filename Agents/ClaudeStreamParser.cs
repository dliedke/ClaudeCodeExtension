/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Translates Claude Code stream-json lines into provider-agnostic AgentEvents
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeCodeVS.Agents
{
    /// <summary>
    /// Parses one line of Claude Code's <c>--output-format stream-json</c> output into zero or more
    /// <see cref="AgentEvent"/>.
    /// <para>
    /// Split out from the session so it can be unit-tested against recorded transcripts with no process
    /// involved. Holds a little state (whether deltas have been seen) and so is not thread-safe — the
    /// session feeds it from a single reader loop.
    /// </para>
    /// <para>
    /// The stream says everything twice on purpose: <c>stream_event</c> carries token-level deltas, and
    /// a complete <c>assistant</c> message follows with the same content assembled. Text and thinking
    /// are taken from the deltas (that is what makes the UI stream) and skipped on the assistant
    /// message; tool calls are taken from the assistant message, because the deltas only carry
    /// fragments of the input JSON. Emitting both would duplicate every answer.
    /// </para>
    /// </summary>
    public class ClaudeStreamParser
    {
        private static readonly AgentEvent[] Empty = new AgentEvent[0];

        private readonly bool _expectDeltas;

        // When the host knows the real window of a custom model (DeepSeek's 1M, for example), show
        // that instead of the CLI's 200k fallback for a model it does not recognize.
        private readonly int _contextWindowOverride;

        private bool _sawDeltas;

        // Ids of the API messages whose content arrived as deltas (from message_start). The complete
        // assistant message is only skipped for those: the CLI also emits synthetic assistant messages
        // with no stream at all — "API Error: …", usage-limit and auth notices — and dropping their
        // text just because an earlier message streamed left the turn ending on "Done in 2s" with no
        // answer in the transcript.
        private readonly HashSet<string> _streamedMessageIds = new HashSet<string>(StringComparer.Ordinal);

        // Whether any assistant text reached the UI this turn, so the result can fill in the answer
        // (or surface an is_error message) when nothing else did.
        private bool _shownTextThisTurn;

        // Set by a manual /compact: the CLI then re-sends the conversation's last assistant message as if it
        // were the command's answer (measured: "/color green" followed by "/compact" printed "Session color
        // set to: green" again). That copy is dropped; the real outcome is the compact_boundary notice.
        private bool _skipReplayedAssistant;

        // Model of the latest top-level assistant message (subagents carry a parent_tool_use_id), used
        // to pick the main conversation's entry out of the result's modelUsage.
        private string _lastMainModel = string.Empty;

        // Usage of the latest top-level assistant message. Anthropic-compatible gateways can leave
        // result.usage.iterations empty, so this is the only per-request figure the stream carries;
        // the turn's top-level usage is a sum over its requests and would overstate the context.
        private AgentUsage _lastMainUsage;

        // Task ids of the subagents the main conversation launched that have not finished yet. Guarded by
        // itself: the session drains it from the process-exit callback.
        private readonly HashSet<string> _runningSubagents = new HashSet<string>(StringComparer.Ordinal);

        // Subagents the CLI reported as completed that only wait for background work of their own, and the
        // ones among them the CLI stopped listing without saying why yet. Same lock.
        private readonly HashSet<string> _waitingSubagents = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _unlistedSubagents = new HashSet<string>(StringComparer.Ordinal);

        // Task ids that have background work of their own running, from the latest background_tasks_changed. Same lock.
        private readonly HashSet<string> _subagentsWithOwnWork = new HashSet<string>(StringComparer.Ordinal);

        // Reports running subagents delivered through their SubagentHandback tool, by task id. Same lock.
        private readonly Dictionary<string, string> _handedBackReports = new Dictionary<string, string>(StringComparer.Ordinal);

        // What a status line command would receive, kept up to date from init, rate-limit and result
        // events; a copy rides on every TurnCompleted (issue #188).
        private readonly ClaudeStatusLineInput _statusLine = new ClaudeStatusLineInput();

        /// <param name="expectDeltas">
        /// True when the CLI was launched with <c>--include-partial-messages</c>. When false, text and
        /// thinking come from the complete assistant messages instead.
        /// </param>
        /// <param name="contextWindowOverride">
        /// A known context window for the session's model, or 0 to use the CLI's
        /// <c>modelUsage.contextWindow</c>. See <see cref="ClaudeContextLimits"/>.
        /// </param>
        /// <summary>Appended to a sign-in failure: native mode has no console to type /login into.</summary>
        internal const string AuthenticationHint =
            " — sign in with ⚙ → Change Account, or run \"claude auth login\" in a terminal, then send your message again.";

        public ClaudeStreamParser(bool expectDeltas, int contextWindowOverride = 0)
        {
            _expectDeltas = expectDeltas;
            _contextWindowOverride = contextWindowOverride > 0 ? contextWindowOverride : 0;
        }

        /// <summary>Session id seen on the last <c>system/init</c>, if any.</summary>
        public string SessionId { get; private set; } = string.Empty;

        /// <summary>Model reported by the CLI, if any.</summary>
        public string Model { get; private set; } = string.Empty;

        /// <summary>
        /// Writes a <c>control_response</c> back to the CLI. Set by the session; the parser only reads
        /// the stream, so answering a permission prompt has to go back out through the owner.
        /// <para>
        /// Arguments: the request id, and the inner <c>response</c> payload the parser has already
        /// shaped (<c>behavior: allow</c> with the echoed-and-patched tool input, or
        /// <c>behavior: deny</c> with a reason).
        /// </para>
        /// </summary>
        public Action<string, object> ControlResponder { get; set; }

        /// <summary>
        /// Fired for every inbound <c>control_response</c> line — the CLI's answer to a request the
        /// session itself sent (<c>set_model</c>, <c>apply_flag_settings</c>, …), as opposed to
        /// <see cref="ControlResponder"/> which writes the extension's own answers to the CLI's
        /// permission requests. The session correlates these by <c>request_id</c>; the parser does not
        /// track pending requests itself.
        /// </summary>
        public Action<JObject> ControlResponseReceived { get; set; }

        /// <summary>
        /// Fired for a <c>hook_callback</c> control request — the CLI asking the host to run a hook it
        /// registered through <c>initialize</c> (see <see cref="ClaudeEditHook"/>). Arguments: the
        /// request id to answer, and the hook <c>input</c> object. Like
        /// <see cref="ControlResponseReceived"/> this is not an <see cref="AgentEvent"/>: the UI has
        /// nothing to render for it, and the session owns the reply.
        /// </summary>
        public Action<string, JObject> HookCallbackReceived { get; set; }

        /// <summary>
        /// Fired with the session's permission mode whenever the CLI reports it — on every
        /// <c>system/init</c> and on the <c>system/status</c> frame that follows any mode change
        /// (measured against CLI 2.1.296: a live <c>set_permission_mode</c> and a plan approval both
        /// produce one). Note the CLI reports <c>manual</c> as <c>default</c>.
        /// </summary>
        public Action<string> PermissionModeReported { get; set; }

        /// <summary>
        /// Asked when a plan is approved (the <c>ExitPlanMode</c> card): the mode the session should
        /// move to with the approval, or null to leave it to the CLI. Set by the session for a
        /// permission pick made while the agent was still planning (issue #193), and for the
        /// <c>acceptEdits</c> a plain approval of an extension-chosen Plan mode stands for (#210) —
        /// riding on the allow, the CLI applies it in the same step, so the work after the plan never
        /// starts in the wrong mode.
        /// </summary>
        public Func<string> PlanExitModeProvider { get; set; }

        public IReadOnlyList<AgentEvent> Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return Empty;
            }

            JObject root;
            try
            {
                root = JObject.Parse(line);
            }
            catch (JsonException ex)
            {
                // Not fatal: CLIs occasionally interleave a plain-text warning on stdout, and one bad
                // line must not tear down a working session.
                Debug.WriteLine($"ClaudeStreamParser: ignoring non-JSON line ({ex.Message}): {Truncate(line, 200)}");
                return Empty;
            }

            IReadOnlyList<AgentEvent> ended = EndUnlistedSubagents(root);
            IReadOnlyList<AgentEvent> events = ParseRoot(root);
            return ended.Count == 0 ? events : ended.Concat(events).ToList();
        }

        private IReadOnlyList<AgentEvent> ParseRoot(JObject root)
        {
            string type = (string)root["type"] ?? string.Empty;

            switch (type)
            {
                case "system":
                    return ParseSystem(root);
                case "stream_event":
                    return ParseStreamEvent(root);
                case "assistant":
                    return ParseAssistant(root);
                case "user":
                    return ParseUser(root);
                case "rate_limit_event":
                    return ParseRateLimit(root);
                case "result":
                    return ParseResult(root);
                case "prompt_suggestion":
                    string suggestion = ((string)root["suggestion"])?.Trim();
                    return string.IsNullOrEmpty(suggestion) ? Empty : One(AgentEvent.PromptSuggested(suggestion));
                case "control_request":
                    return ParseControlRequest(root);
                case "control_response":
                    return ParseControlResponse(root);
                default:
                    // control_cancel_request and anything a future CLI version adds.
                    return Empty;
            }
        }

        private IReadOnlyList<AgentEvent> ParseSystem(JObject root)
        {
            // "status" and "thinking_tokens" are progress chatter with no UI counterpart yet, apart from
            // the permission mode both "status" and "init" carry.
            // "init" arrives once per turn rather than once per session — see AgentEventKind.SessionStarted.
            string permissionMode = (string)root["permissionMode"];
            if (!string.IsNullOrEmpty(permissionMode))
            {
                PermissionModeReported?.Invoke(permissionMode);
            }

            if ((string)root["subtype"] == "compact_boundary")
            {
                return ParseCompactBoundary(root);
            }

            switch ((string)root["subtype"])
            {
                case "init":
                    break;
                case "task_started":
                    return ParseSubagentStarted(root);
                case "task_progress":
                    return ParseSubagentProgress(root);
                case "task_notification":
                    return ParseSubagentFinished(root);
                case "task_updated":
                    return ParseTaskUpdated(root);
                case "background_tasks_changed":
                    ReadBackgroundTasks(root);
                    return Empty;
                default:
                    return Empty;
            }

            // A new turn starts: the previous turn's last-assistant usage is no longer current.
            _lastMainUsage = null;

            SessionId = (string)root["session_id"] ?? string.Empty;
            Model = (string)root["model"] ?? string.Empty;

            _statusLine.Cwd = (string)root["cwd"] ?? _statusLine.Cwd;
            _statusLine.SessionId = SessionId;
            _statusLine.ModelId = Model;
            _statusLine.Version = (string)root["claude_code_version"] ?? _statusLine.Version;
            _statusLine.OutputStyle = (string)root["output_style"] ?? _statusLine.OutputStyle;
            _statusLine.FastMode = string.Equals((string)root["fast_mode_state"], "on", StringComparison.OrdinalIgnoreCase);

            return One(AgentEvent.SessionStarted(
                SessionId,
                Model,
                ToStringList(root["tools"]),
                ToStringList(root["slash_commands"])));
        }

        /// <summary>
        /// A task started. Measured on CLI 2.1.358: the same three frames describe every task, so shell
        /// commands (<c>local_bash</c>) and subagents launched by another subagent
        /// (<c>parent_task_id</c>) are left out — a nested one reports to its parent, whose own progress
        /// already names it. A finished subagent continued through SendMessage starts again under the
        /// same task id, with the SendMessage call as its <c>tool_use_id</c>.
        /// </summary>
        private IReadOnlyList<AgentEvent> ParseSubagentStarted(JObject root)
        {
            string taskId = (string)root["task_id"];
            string toolUseId = (string)root["tool_use_id"];
            if ((string)root["task_type"] != "local_agent" || !string.IsNullOrEmpty((string)root["parent_task_id"]) ||
                string.IsNullOrEmpty(taskId) || string.IsNullOrEmpty(toolUseId))
            {
                return Empty;
            }

            lock (_runningSubagents)
            {
                _runningSubagents.Add(taskId);
                _waitingSubagents.Remove(taskId);
                _unlistedSubagents.Remove(taskId);
            }

            return One(AgentEvent.SubagentChanged(AgentEventKind.SubagentStarted, new SubagentUpdate
            {
                TaskId = taskId,
                ToolUseId = toolUseId,
                AgentType = (string)root["subagent_type"] ?? string.Empty,
                Description = (string)root["description"] ?? string.Empty,
                IsBackground = (bool?)root["is_backgrounded"] ?? false
            }));
        }

        /// <summary>One step of a running subagent; <c>description</c> is ready to show ("Reading a.txt").</summary>
        private IReadOnlyList<AgentEvent> ParseSubagentProgress(JObject root)
        {
            string taskId = (string)root["task_id"] ?? string.Empty;
            lock (_runningSubagents)
            {
                if (!_runningSubagents.Contains(taskId)) return Empty;
            }

            return One(AgentEvent.SubagentChanged(AgentEventKind.SubagentProgress, new SubagentUpdate
            {
                TaskId = taskId,
                Activity = (string)root["description"] ?? string.Empty,
                ToolUses = (int?)root["usage"]?["tool_uses"] ?? 0
            }));
        }

        /// <summary>
        /// A subagent ended. For a completed one <c>summary</c> is its whole report (measured with 8,000
        /// characters); for a stopped one it only repeats the task's description, so it is left out.
        /// </summary>
        private IReadOnlyList<AgentEvent> ParseSubagentFinished(JObject root)
        {
            string taskId = (string)root["task_id"] ?? string.Empty;
            string handedBack;
            bool waits;
            lock (_runningSubagents)
            {
                if (!_runningSubagents.Contains(taskId)) return Empty;

                _handedBackReports.TryGetValue(taskId, out handedBack);
                _handedBackReports.Remove(taskId);

                waits = (string)root["status"] == "completed" && _subagentsWithOwnWork.Contains(taskId);
                if (waits)
                {
                    _waitingSubagents.Add(taskId);
                }
                else
                {
                    ForgetSubagent(taskId);
                }
            }

            if (waits)
            {
                string soFar = handedBack ?? (string)root["summary"] ?? string.Empty;
                return One(AgentEvent.SubagentChanged(AgentEventKind.SubagentProgress, new SubagentUpdate
                {
                    TaskId = taskId,
                    IsWaiting = true,
                    ToolUses = (int?)root["usage"]?["tool_uses"] ?? 0,
                    Report = TaskNotificationText.IsNotReportedYet(soFar) ? string.Empty : soFar
                }));
            }

            SubagentOutcome outcome;
            switch ((string)root["status"])
            {
                case "completed": outcome = SubagentOutcome.Completed; break;
                case "failed": outcome = SubagentOutcome.Failed; break;
                default: outcome = SubagentOutcome.Stopped; break;
            }

            return One(AgentEvent.SubagentChanged(AgentEventKind.SubagentCompleted, new SubagentUpdate
            {
                TaskId = taskId,
                ToolUses = (int?)root["usage"]?["tool_uses"] ?? 0,
                Outcome = outcome,
                Report = outcome == SubagentOutcome.Stopped ? string.Empty : handedBack ?? (string)root["summary"] ?? string.Empty
            }));
        }

        /// <summary>Call with the lock held.</summary>
        private void ForgetSubagent(string taskId)
        {
            _runningSubagents.Remove(taskId);
            _waitingSubagents.Remove(taskId);
            _unlistedSubagents.Remove(taskId);
        }

        /// <summary>
        /// The CLI's list of background work. A subagent that ends its turn while a task of its own still
        /// runs is reported as completed, then listed in <c>waiting_task_ids</c> and woken up later.
        /// </summary>
        private void ReadBackgroundTasks(JObject root)
        {
            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken id in root["waiting_task_ids"] as JArray ?? new JArray())
            {
                listed.Add((string)id ?? string.Empty);
            }

            lock (_runningSubagents)
            {
                _subagentsWithOwnWork.Clear();
                foreach (JToken task in root["tasks"] as JArray ?? new JArray())
                {
                    listed.Add((string)task["task_id"] ?? string.Empty);
                    string parent = (string)task["parent_task_id"];
                    if (!string.IsNullOrEmpty(parent)) _subagentsWithOwnWork.Add(parent);
                }

                foreach (string taskId in _waitingSubagents)
                {
                    if (!listed.Contains(taskId)) _unlistedSubagents.Add(taskId);
                }
            }
        }

        /// <summary>Stopping a waiting subagent is only reported here; no task_notification follows.</summary>
        private IReadOnlyList<AgentEvent> ParseTaskUpdated(JObject root)
        {
            string taskId = (string)root["task_id"] ?? string.Empty;
            if ((string)(root["patch"] as JObject)?["status"] != "killed") return Empty;

            lock (_runningSubagents)
            {
                if (!_waitingSubagents.Contains(taskId)) return Empty;
                ForgetSubagent(taskId);
            }

            return One(AgentEvent.SubagentChanged(AgentEventKind.SubagentCompleted,
                new SubagentUpdate { TaskId = taskId, Outcome = SubagentOutcome.Stopped }));
        }

        /// <summary>
        /// A waiting subagent that dropped off the CLI's list was stopped or woken up if one of the task
        /// frames right after says so. When the next other line comes first, it simply ended.
        /// </summary>
        private IReadOnlyList<AgentEvent> EndUnlistedSubagents(JObject root)
        {
            string subtype = (string)root["type"] == "system" ? (string)root["subtype"] ?? string.Empty : string.Empty;
            if (subtype == "background_tasks_changed" || subtype.StartsWith("task_", StringComparison.Ordinal)) return Empty;

            var events = new List<AgentEvent>();
            lock (_runningSubagents)
            {
                foreach (string taskId in _unlistedSubagents.ToList())
                {
                    ForgetSubagent(taskId);
                    events.Add(AgentEvent.SubagentChanged(AgentEventKind.SubagentCompleted,
                        new SubagentUpdate { TaskId = taskId, Outcome = SubagentOutcome.Completed }));
                }
            }

            return events;
        }

        /// <summary>
        /// Measured in the auto permission mode (CLI 2.1.358): a subagent can deliver its report by calling
        /// <c>SubagentHandback</c>. The end of the task then only repeats the description, and the Agent
        /// call's result only says where the main agent finds the report.
        /// </summary>
        private void RememberHandedBackReport(string taskId, JArray content)
        {
            foreach (JToken block in content)
            {
                if ((string)block["type"] != "tool_use" || (string)block["name"] != "SubagentHandback") continue;

                string report = (string)(block["input"] as JObject)?["message"];
                if (string.IsNullOrWhiteSpace(taskId) || string.IsNullOrWhiteSpace(report)) continue;

                lock (_runningSubagents)
                {
                    if (_runningSubagents.Contains(taskId)) _handedBackReports[taskId] = report;
                }
            }
        }

        /// <summary>
        /// The process is gone, and its subagents with it: reports the ones that never got to say so as
        /// stopped, so nothing keeps showing them as running.
        /// </summary>
        public IReadOnlyList<AgentEvent> StopRunningSubagents()
        {
            string[] taskIds;
            lock (_runningSubagents)
            {
                taskIds = new string[_runningSubagents.Count];
                _runningSubagents.CopyTo(taskIds);
                _runningSubagents.Clear();
                _waitingSubagents.Clear();
                _unlistedSubagents.Clear();
                _subagentsWithOwnWork.Clear();
                _handedBackReports.Clear();
            }

            var events = new List<AgentEvent>();
            foreach (string taskId in taskIds)
            {
                events.Add(AgentEvent.SubagentChanged(AgentEventKind.SubagentCompleted,
                    new SubagentUpdate { TaskId = taskId, Outcome = SubagentOutcome.Stopped }));
            }

            return events;
        }

        private IReadOnlyList<AgentEvent> ParseStreamEvent(JObject root)
        {
            // Subagents are not streamed today (measured on CLI 2.1.328), but if they ever are, their
            // deltas must stay out of the main reply for the same reason as in ParseAssistant.
            if (root["parent_tool_use_id"]?.Type == JTokenType.String)
            {
                return Empty;
            }

            var inner = root["event"] as JObject;
            if (inner == null)
            {
                return Empty;
            }

            string innerType = (string)inner["type"];

            if (innerType == "message_start")
            {
                string messageId = (string)inner["message"]?["id"];
                if (!string.IsNullOrEmpty(messageId))
                {
                    _streamedMessageIds.Add(messageId);
                }
                return Empty;
            }

            if (innerType != "content_block_delta")
            {
                return Empty;
            }

            var delta = inner["delta"] as JObject;
            if (delta == null)
            {
                return Empty;
            }

            switch ((string)delta["type"])
            {
                case "text_delta":
                    _sawDeltas = true;
                    string text = (string)delta["text"] ?? string.Empty;
                    if (text.Length > 0)
                    {
                        _shownTextThisTurn = true;
                    }
                    return One(AgentEvent.AssistantText(text));

                case "thinking_delta":
                    _sawDeltas = true;
                    return One(AgentEvent.Thinking((string)delta["thinking"] ?? string.Empty));

                default:
                    // input_json_delta (tool input arrives complete on the assistant message) and
                    // signature_delta (the thinking-block cryptographic signature, never displayed).
                    return Empty;
            }
        }

        /// <summary>
        /// The CLI compacted the conversation. <c>/compact</c> itself has no answer text — its only
        /// "Compacted" line arrives as a replayed local-command message — so the transcript gets a one-line
        /// summary built from the token counts instead of a silent turn.
        /// </summary>
        private IReadOnlyList<AgentEvent> ParseCompactBoundary(JObject root)
        {
            JToken meta = root["compact_metadata"];
            bool manual = string.Equals((string)meta?["trigger"], "manual", StringComparison.OrdinalIgnoreCase);
            int? before = (int?)meta?["pre_tokens"];
            int? after = (int?)meta?["post_tokens"];

            _skipReplayedAssistant = manual;
            _shownTextThisTurn = true;

            // As in the CLI: no current usage after a compaction until the next request reports one.
            _statusLine.HasCurrentUsage = false;
            _lastMainUsage = null;

            string text = before.HasValue && after.HasValue
                ? string.Format(CultureInfo.InvariantCulture,
                    "Conversation compacted: {0:N0} → {1:N0} tokens of context.", before.Value, after.Value)
                : "Conversation compacted.";
            return One(AgentEvent.AssistantText(text));
        }

        private IReadOnlyList<AgentEvent> ParseAssistant(JObject root)
        {
            var content = root["message"]?["content"] as JArray;
            if (content == null)
            {
                return Empty;
            }

            if (_skipReplayedAssistant)
            {
                _skipReplayedAssistant = false;
                return Empty;
            }

            string messageModel = (string)root["message"]?["model"];
            bool isMain = root["parent_tool_use_id"]?.Type != JTokenType.String;
            if (!string.IsNullOrEmpty(messageModel) && isMain)
            {
                _lastMainModel = messageModel;
            }

            // A subagent's own messages (its tool calls, thinking and final report) stay out of the
            // transcript, as in the CLI, which shows only the Agent row: the report reaches the
            // conversation as that row's result. Measured on CLI 2.1.325/2.1.328 they arrive complete,
            // never streamed, so nothing filtered them. A background agent's dozens of Read/Grep rows
            // and its long report then landed below a question or plan card raised meanwhile, pushed
            // the card out of view and looked like the agent was still working (or like the plan with
            // no buttons). Only its usage is kept, as before.
            if (!isMain)
            {
                RememberHandedBackReport((string)root["agent_id"], content);
                AgentUsage subagentUsage = ReadUsage(root["message"]?["usage"] as JObject);
                return subagentUsage != null ? One(AgentEvent.UsageUpdated(subagentUsage)) : Empty;
            }

            // Measured: "Not logged in", a failed API call or an exhausted plan arrives as a synthetic
            // assistant message flagged with "error" (e.g. authentication_failed) — never streamed. It
            // is a failure, not an answer, so it goes to the transcript as an error with the way out.
            string apiError = root["error"]?.Type == JTokenType.String ? (string)root["error"] : null;
            if (!string.IsNullOrEmpty(apiError) || (bool?)root["is_api_error_message"] == true)
            {
                var errorText = new List<string>();
                foreach (JToken block in content)
                {
                    if ((string)block["type"] == "text" && !string.IsNullOrWhiteSpace((string)block["text"]))
                    {
                        errorText.Add(((string)block["text"]).Trim());
                    }
                }

                string message = errorText.Count > 0 ? string.Join("\n", errorText) : "The agent reported an error: " + apiError;
                if (apiError == "authentication_failed")
                {
                    message += AuthenticationHint;
                }

                _shownTextThisTurn = true;
                return One(AgentEvent.SessionError(message));
            }

            // Text and thinking are skipped once deltas have actually arrived, not merely because they
            // were requested: if --include-partial-messages is silently ignored by an older CLI, this
            // falls back to the complete messages instead of showing nothing at all. When the message
            // carries an id, only a message that was itself streamed is skipped (see _streamedMessageIds).
            string id = (string)root["message"]?["id"];
            bool skipStreamedContent = _expectDeltas && _sawDeltas &&
                (string.IsNullOrEmpty(id) || _streamedMessageIds.Count == 0 || _streamedMessageIds.Contains(id));

            var events = new List<AgentEvent>();

            foreach (JToken block in content)
            {
                switch ((string)block["type"])
                {
                    case "text":
                        if (!skipStreamedContent)
                        {
                            string text = (string)block["text"] ?? string.Empty;
                            if (text.Length > 0)
                            {
                                _shownTextThisTurn = true;
                            }
                            events.Add(AgentEvent.AssistantText(text));
                        }
                        break;

                    case "thinking":
                        if (!skipStreamedContent)
                        {
                            events.Add(AgentEvent.Thinking((string)block["thinking"] ?? string.Empty));
                        }
                        break;

                    case "tool_use":
                        events.Add(AgentEvent.ToolCallStarted(
                            (string)block["id"] ?? string.Empty,
                            (string)block["name"] ?? string.Empty,
                            block["input"] != null ? JsonConvert.SerializeObject(block["input"]) : string.Empty));
                        break;
                }
            }

            // Each assistant message carries the usage of the request that produced it. A turn with
            // tool calls is many such requests, which is what lets the status line count up live rather
            // than sitting at zero until the final result arrives.
            AgentUsage usage = ReadUsage(root["message"]?["usage"] as JObject);
            if (usage != null)
            {
                if (isMain)
                {
                    _lastMainUsage = usage;
                }

                events.Add(AgentEvent.UsageUpdated(usage));
            }

            return events;
        }

        /// <summary>
        /// Reads a <c>usage</c> node. Returns null when the node is missing — not a zeroed instance,
        /// which the UI would render as "0 tokens" and look like a bug.
        /// </summary>
        private static AgentUsage ReadUsage(JObject usageNode)
        {
            if (usageNode == null)
            {
                return null;
            }

            return new AgentUsage
            {
                InputTokens = (int?)usageNode["input_tokens"] ?? 0,
                OutputTokens = (int?)usageNode["output_tokens"] ?? 0,
                CacheReadTokens = (int?)usageNode["cache_read_input_tokens"] ?? 0,
                CacheCreationTokens = (int?)usageNode["cache_creation_input_tokens"] ?? 0
            };
        }

        private IReadOnlyList<AgentEvent> ParseUser(JObject root)
        {
            // "user" on the way out is the CLI echoing tool results back into the conversation — the
            // prompts we send never come back to us.
            var content = root["message"]?["content"] as JArray;
            if (content == null)
            {
                return Empty;
            }

            // A subagent's tool results belong to calls ParseAssistant never showed.
            if (root["parent_tool_use_id"]?.Type == JTokenType.String)
            {
                return Empty;
            }

            // A plain string for some results ("User rejected tool use").
            var structured = root["tool_use_result"] as JObject;
            bool isBackgroundLaunch = (string)structured?["status"] == "async_launched";

            var events = new List<AgentEvent>();

            foreach (JToken block in content)
            {
                if ((string)block["type"] != "tool_result")
                {
                    continue;
                }

                AgentEvent completed = AgentEvent.ToolCallCompleted(
                    (string)block["tool_use_id"] ?? string.Empty,
                    FlattenResultContent(block["content"]),
                    (bool?)block["is_error"] ?? false);
                completed.IsBackgroundLaunch = isBackgroundLaunch;
                events.Add(completed);
            }

            return events;
        }

        private IReadOnlyList<AgentEvent> ParseRateLimit(JObject root)
        {
            var info = root["rate_limit_info"] as JObject;
            if (info == null)
            {
                return Empty;
            }

            // Measured: "unifiedWindows":{"five_hour":{"utilization":0.13,"resetsAt":…},"seven_day":{…}}.
            JToken windows = info["unifiedWindows"];
            double? fiveHour = (double?)windows?["five_hour"]?["utilization"];
            if (fiveHour.HasValue)
            {
                _statusLine.FiveHourUsedPercentage = fiveHour.Value * 100.0;
                _statusLine.FiveHourResetsAt = (long?)windows["five_hour"]["resetsAt"] ?? 0;
            }
            double? sevenDay = (double?)windows?["seven_day"]?["utilization"];
            if (sevenDay.HasValue)
            {
                _statusLine.SevenDayUsedPercentage = sevenDay.Value * 100.0;
                _statusLine.SevenDayResetsAt = (long?)windows["seven_day"]["resetsAt"] ?? 0;
            }

            return One(AgentEvent.RateLimitUpdated(new AgentRateLimit
            {
                Status = (string)info["status"] ?? string.Empty,
                LimitType = (string)info["rateLimitType"] ?? string.Empty,
                ResetsAtUnix = (long?)info["resetsAt"] ?? 0,
                IsUsingOverage = (bool?)info["isUsingOverage"] ?? false
            }));
        }

        private IReadOnlyList<AgentEvent> ParseResult(JObject root)
        {
            string subtype = (string)root["subtype"] ?? string.Empty;
            string terminalReason = (string)root["terminal_reason"] ?? string.Empty;

            // An interrupted turn reports itself as an error; treating it as one would put a red banner
            // in the transcript every time the user clicks stop.
            bool wasInterrupted = terminalReason == "aborted_streaming" ||
                                  terminalReason == "aborted" ||
                                  subtype == "error_during_execution";

            var usageNode = root["usage"] as JObject;
            var usage = new AgentUsage
            {
                InputTokens = (int?)usageNode?["input_tokens"] ?? 0,
                OutputTokens = (int?)usageNode?["output_tokens"] ?? 0,
                CacheReadTokens = (int?)usageNode?["cache_read_input_tokens"] ?? 0,
                CacheCreationTokens = (int?)usageNode?["cache_creation_input_tokens"] ?? 0,
                CostUsd = (double?)root["total_cost_usd"] ?? 0d,
                DurationMs = (int?)root["duration_ms"] ?? 0
            };

            var denials = new List<AgentPermissionDenial>();
            var denialArray = root["permission_denials"] as JArray;
            if (denialArray != null)
            {
                foreach (JToken denial in denialArray)
                {
                    JToken input = denial["tool_input"] ?? denial["input"];
                    denials.Add(new AgentPermissionDenial
                    {
                        ToolName = (string)(denial["tool_name"] ?? denial["name"]) ?? string.Empty,
                        ToolUseId = (string)(denial["tool_use_id"] ?? denial["id"]) ?? string.Empty,
                        ToolInputJson = input != null ? JsonConvert.SerializeObject(input) : string.Empty
                    });
                }
            }

            var events = new List<AgentEvent>();
            string resultText = root["result"]?.Type == JTokenType.String ? (string)root["result"] : null;
            bool isError = (bool?)root["is_error"] ?? false;

            // A hard failure (auth, quota, bad flag) has no terminal_reason and carries the message in
            // "result"; surface it before closing the turn so the transcript explains itself.
            if (subtype != "success" && !wasInterrupted)
            {
                string message = resultText ?? (string)root["error"] ?? subtype;
                events.Add(AgentEvent.SessionError(string.IsNullOrWhiteSpace(message)
                    ? "The agent ended the turn with an error."
                    : message));
            }
            else if (!wasInterrupted && !_shownTextThisTurn && !string.IsNullOrWhiteSpace(resultText))
            {
                // Measured: an API error or "Not logged in" ends as subtype "success" with is_error
                // true, and its only other copy is a synthetic assistant message. If no text made it to
                // the transcript this turn, the result is the answer (or the error) — never let a turn
                // end on a bare "Done in" footer.
                events.Add(isError ? AgentEvent.SessionError(resultText) : AgentEvent.AssistantText(resultText));
                _shownTextThisTurn = true;
            }

            _shownTextThisTurn = false;
            _skipReplayedAssistant = false;
            _sawDeltas = false;
            _streamedMessageIds.Clear();

            UpdateStatusLineFromResult(root, usageNode);

            AgentEvent completed = AgentEvent.TurnCompleted(usage, denials, wasInterrupted);
            completed.StatusLine = _statusLine.Clone();
            events.Add(completed);

            return events;
        }

        /// <summary>
        /// Session totals and the live context for the status line. Measured: <c>total_cost_usd</c> and
        /// <c>duration_api_ms</c> already accumulate over the session while <c>duration_ms</c> is per
        /// turn; the top-level usage sums every request of the turn (a two-request turn reported 36.8K
        /// cache reads for a 22.7K conversation), so the context comes from the last entry of
        /// <c>usage.iterations</c> — the conversation as it now stands.
        /// </summary>
        private void UpdateStatusLineFromResult(JObject root, JObject usageNode)
        {
            double? cost = (double?)root["total_cost_usd"];
            if (cost.HasValue) _statusLine.TotalCostUsd = cost.Value;

            long? apiDuration = (long?)root["duration_api_ms"];
            if (apiDuration.HasValue) _statusLine.TotalApiDurationMs = apiDuration.Value;

            _statusLine.TotalDurationMs += (long?)root["duration_ms"] ?? 0;

            var iterations = usageNode?["iterations"] as JArray;
            if (iterations != null && iterations.Count > 0)
            {
                JToken last = iterations[iterations.Count - 1];
                _statusLine.InputTokens = (int?)last["input_tokens"] ?? 0;
                _statusLine.OutputTokens = (int?)last["output_tokens"] ?? 0;
                _statusLine.CacheCreationTokens = (int?)last["cache_creation_input_tokens"] ?? 0;
                _statusLine.CacheReadTokens = (int?)last["cache_read_input_tokens"] ?? 0;
                _statusLine.HasCurrentUsage = true;
            }
            else if (_lastMainUsage != null)
            {
                // Anthropic-compatible gateways can leave usage.iterations empty. The last main
                // assistant message still reports the request that produced the current context;
                // the turn's top-level usage is a sum over its requests and would overstate it.
                _statusLine.InputTokens = _lastMainUsage.InputTokens;
                _statusLine.OutputTokens = _lastMainUsage.OutputTokens;
                _statusLine.CacheCreationTokens = _lastMainUsage.CacheCreationTokens;
                _statusLine.CacheReadTokens = _lastMainUsage.CacheReadTokens;
                _statusLine.HasCurrentUsage = true;
            }

            int window = _contextWindowOverride > 0
                ? _contextWindowOverride
                : ReadContextWindow(root["modelUsage"] as JObject, _lastMainModel);
            if (window > 0) _statusLine.ContextWindowSize = window;
        }

        /// <summary>
        /// The context window from <c>modelUsage</c>, keyed by model id. A turn can list more than one
        /// model (subagents, side calls on a smaller model), so the main conversation's model wins;
        /// without a match the largest window is the safer guess, since a percentage against a too-small
        /// window would claim the conversation is nearly full.
        /// </summary>
        internal static int ReadContextWindow(JObject modelUsage, string mainModel)
        {
            if (modelUsage == null)
            {
                return 0;
            }

            if (!string.IsNullOrEmpty(mainModel) && modelUsage[mainModel] is JObject main)
            {
                int window = (int?)main["contextWindow"] ?? 0;
                if (window > 0)
                {
                    return window;
                }
            }

            int largest = 0;
            foreach (JProperty entry in modelUsage.Properties())
            {
                largest = Math.Max(largest, (int?)entry.Value?["contextWindow"] ?? 0);
            }

            return largest;
        }

        /// <summary>
        /// Hands the CLI's answer to a session-initiated control request (<c>set_model</c>,
        /// <c>apply_flag_settings</c>, …) to whoever is waiting on it. Wire shape:
        /// <c>{"type":"control_response","response":{"subtype":"success"|"error","request_id":R,…}}</c>.
        /// Never surfaced as an <see cref="AgentEvent"/> — this is a reply to something the session
        /// itself asked, not something the UI needs to render.
        /// </summary>
        private IReadOnlyList<AgentEvent> ParseControlResponse(JObject root)
        {
            var response = root["response"] as JObject;
            if (response != null)
            {
                ControlResponseReceived?.Invoke(response);
            }

            return Empty;
        }

        /// <summary>
        /// Turns the CLI's <c>can_use_tool</c> control request into an interaction the chat can render.
        /// <para>
        /// The wire shape was captured from the CLI, not guessed:
        /// <c>{"type":"control_request","request_id":R,"request":{"subtype":"can_use_tool",
        /// "tool_name":T,"input":I,"tool_use_id":U,"requires_user_interaction":B}}</c>.
        /// </para>
        /// </summary>
        private IReadOnlyList<AgentEvent> ParseControlRequest(JObject root)
        {
            var request = root["request"] as JObject;

            if (request != null && (string)request["subtype"] == "hook_callback")
            {
                if ((string)request["callback_id"] == ClaudeEditHook.CallbackId)
                {
                    HookCallbackReceived?.Invoke((string)root["request_id"] ?? string.Empty, request["input"] as JObject);
                }

                return Empty;
            }

            if (request == null || (string)request["subtype"] != "can_use_tool")
            {
                // Other subtypes are simply ignored.
                return Empty;
            }

            string requestId = (string)root["request_id"] ?? string.Empty;
            string toolName = (string)request["tool_name"] ?? string.Empty;
            var input = request["input"] as JObject;

            Action<string, object> responder = ControlResponder;

            AgentInteractionRequest interaction = null;

            interaction = new AgentInteractionRequest((allow, denyMessage, answers) =>
            {
                Action<string, object> target = responder;
                if (target == null)
                {
                    return;
                }

                if (!allow)
                {
                    target(requestId, new
                    {
                        behavior = "deny",
                        message = string.IsNullOrWhiteSpace(denyMessage)
                            ? "The user declined this action."
                            : denyMessage
                    });
                    return;
                }

                // "allow" has to echo the tool input back. For AskUserQuestion the answers ride along
                // in an "answers" member keyed by the question text — measured: allowing without it
                // makes the tool return "The user did not answer the questions."
                JObject updated = input != null ? (JObject)input.DeepClone() : new JObject();

                if (answers != null && answers.Count > 0)
                {
                    var map = new JObject();
                    foreach (KeyValuePair<string, string> pair in answers)
                    {
                        map[pair.Key] = pair.Value ?? string.Empty;
                    }
                    updated["answers"] = map;
                }

                // Approving the plan into skip-permissions: the CLI applies the mode change itself as
                // part of the allow, so there is no window where the resumed turn still asks. Measured
                // against CLI 2.1.273 — needs the session launched with
                // --allow-dangerously-skip-permissions, which the command builder adds. Otherwise a
                // mode picked while the agent was planning rides along the same way (issue #193;
                // measured on CLI 2.1.296 with acceptEdits and auto).
                string exitMode = null;
                if (interaction != null && interaction.SkipPermissionsRequested)
                {
                    exitMode = "bypassPermissions";
                }
                else if (interaction != null && !string.IsNullOrEmpty(interaction.RequestedExitMode))
                {
                    // "Approve in Manual mode" (issue #268) chose its own mode; a pick made while
                    // planning was already dropped by the session.
                    exitMode = interaction.RequestedExitMode;
                }
                else if (interaction != null && interaction.Kind == AgentInteractionKind.PlanReview)
                {
                    exitMode = PlanExitModeProvider?.Invoke();
                }

                if (!string.IsNullOrEmpty(exitMode))
                {
                    target(requestId, new
                    {
                        behavior = "allow",
                        updatedInput = updated,
                        updatedPermissions = new[]
                        {
                            new { type = "setMode", mode = exitMode, destination = "session" }
                        }
                    });
                    return;
                }

                target(requestId, new { behavior = "allow", updatedInput = updated });
            })
            {
                ToolName = toolName,
                ToolUseId = (string)request["tool_use_id"] ?? string.Empty,
                ToolInputJson = input != null ? JsonConvert.SerializeObject(input, Formatting.Indented) : string.Empty
            };

            if (toolName == "AskUserQuestion")
            {
                interaction.Kind = AgentInteractionKind.Question;
                interaction.Questions = ParseQuestions(input);
            }
            else if (toolName == "ExitPlanMode")
            {
                interaction.Kind = AgentInteractionKind.PlanReview;
                interaction.PlanText = (string)input?["plan"] ?? string.Empty;
            }
            else
            {
                interaction.Kind = AgentInteractionKind.ToolApproval;
            }

            // A question with no options is unanswerable; fall back to a plain approval card rather
            // than showing an empty form the user cannot submit.
            if (interaction.Kind == AgentInteractionKind.Question &&
                (interaction.Questions == null || interaction.Questions.Count == 0))
            {
                interaction.Kind = AgentInteractionKind.ToolApproval;
            }

            return One(AgentEvent.InteractionRequested(interaction));
        }

        /// <summary>
        /// Reads an <c>AskUserQuestion</c>-shaped <c>{questions:[{question, header, options, multiSelect}]}</c>
        /// payload. Shared with <see cref="AcpSession"/>, whose Qwen Code <c>ask_user_question</c> uses
        /// the same shape.
        /// </summary>
        internal static IReadOnlyList<AgentQuestion> ParseQuestions(JObject input)
        {
            var array = input?["questions"] as JArray;
            if (array == null)
            {
                return new AgentQuestion[0];
            }

            var questions = new List<AgentQuestion>(array.Count);

            foreach (JToken item in array)
            {
                string text = (string)item["question"];
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var options = new List<AgentQuestionOption>();
                var optionArray = item["options"] as JArray;
                if (optionArray != null)
                {
                    foreach (JToken option in optionArray)
                    {
                        string label = (string)option["label"];
                        if (string.IsNullOrWhiteSpace(label))
                        {
                            continue;
                        }

                        options.Add(new AgentQuestionOption
                        {
                            Label = label,
                            Description = (string)option["description"] ?? string.Empty
                        });
                    }
                }

                questions.Add(new AgentQuestion
                {
                    Header = (string)item["header"] ?? string.Empty,
                    Question = text,
                    MultiSelect = (bool?)item["multiSelect"] ?? false,
                    Options = options
                });
            }

            return questions;
        }

        /// <summary>
        /// Tool results are a string for simple tools and an array of content blocks for the ones that
        /// return images or structured output. Also used to replay a resumed transcript, whose
        /// <c>tool_result</c> blocks have the same shape.
        /// </summary>
        internal static string FlattenResultContent(JToken content)
        {
            if (content == null)
            {
                return string.Empty;
            }

            if (content.Type == JTokenType.String)
            {
                return (string)content;
            }

            var array = content as JArray;
            if (array == null)
            {
                return content.ToString();
            }

            var parts = new List<string>();
            foreach (JToken block in array)
            {
                if ((string)block["type"] == "text")
                {
                    parts.Add((string)block["text"] ?? string.Empty);
                }
                else if (block["type"] != null)
                {
                    parts.Add($"[{(string)block["type"]}]");
                }
            }

            return string.Join("\n", parts);
        }

        private static IReadOnlyList<string> ToStringList(JToken token)
        {
            var array = token as JArray;
            if (array == null)
            {
                return new string[0];
            }

            var list = new List<string>(array.Count);
            foreach (JToken item in array)
            {
                string value = (string)item;
                if (!string.IsNullOrEmpty(value))
                {
                    list.Add(value);
                }
            }

            return list;
        }

        private static IReadOnlyList<AgentEvent> One(AgentEvent agentEvent)
        {
            return new[] { agentEvent };
        }

        private static string Truncate(string value, int max)
        {
            return value.Length <= max ? value : value.Substring(0, max) + "...";
        }
    }
}
