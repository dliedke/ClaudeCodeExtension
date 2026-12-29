/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: "Show running subagents" (native mode, Claude Code): a subagent's Agent card waits in the strip above the
 *          chat's status line while it works and moves into the transcript with its report when it ends.
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClaudeCodeVS.Agents;
using ClaudeCodeVS.UI;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        /// <summary>Running subagents of the default session's chat; a parallel tab has its own.</summary>
        private readonly RunningAgentRows _runningAgents = new RunningAgentRows();

        private void ApplySubagentEvent(AgentEvent agentEvent, RunningAgentRows agents, ChatTranscriptView chat,
            IDictionary<string, ChatMessageViewModel> pendingToolCalls)
        {
            agents.Apply(agentEvent, chat.Messages, chat.RunningAgents, pendingToolCalls,
                _settings?.ShowRunningSubagents != false, _settings?.ExpandFailedToolCalls != false);
            chat.SetSubagentsRunning(agents.HasRunning);
        }

        /// <summary>The stop button of one row in the strip.</summary>
#pragma warning disable VSTHRD100 // UI event handler; everything that can throw is caught inside.
        private async void OnChatStopSubagentRequested(object sender, ChatMessageViewModel row)
#pragma warning restore VSTHRD100
        {
            try
            {
                NativeChatSessionState owner = FindSessionByTranscript(sender as ChatTranscriptView);
                var claude = (owner != null ? owner.AgentSession : _agentSession) as ClaudeStreamJsonSession;
                CancellationTokenSource cts = owner != null ? owner.SessionCts : _nativeSessionCts;

                if (claude != null && row?.Subagent != null)
                {
                    await claude.StopSubagentAsync(row.Subagent.TaskId, cts?.Token ?? CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: stopping a subagent failed: {ex.Message}");
            }
        }

        /// <summary>Stop pressed between turns: only background subagents are left to stop.</summary>
        private static async Task StopIdleSubagentsAsync(IAgentSession session, RunningAgentRows agents,
            CancellationTokenSource cts)
        {
            var claude = session as ClaudeStreamJsonSession;
            if (claude == null || !agents.HasRunning)
            {
                return;
            }

            try
            {
                await claude.StopAllSubagentsAsync(cts?.Token ?? CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: stopping subagents failed: {ex.Message}");
            }
        }

        /// <summary>
        /// One chat's running subagents and the cards that wait outside the transcript for them. A CLI
        /// that does not report its subagents never starts one here, and its Agent cards behave like any
        /// other tool card.
        /// </summary>
        internal sealed class RunningAgentRows
        {
            private readonly SubagentRunTracker _tracker = new SubagentRunTracker();

            /// <summary>Waiting cards by the subagent's task id.</summary>
            private readonly Dictionary<string, ChatMessageViewModel> _rows =
                new Dictionary<string, ChatMessageViewModel>(StringComparer.Ordinal);

            /// <summary>True while any subagent works, also with the strip turned off.</summary>
            public bool HasRunning => _tracker.Running.Count > 0;

            public void Apply(AgentEvent agentEvent, IList<ChatMessageViewModel> messages,
                ObservableCollection<ChatMessageViewModel> strip,
                IDictionary<string, ChatMessageViewModel> pendingToolCalls, bool show, bool expandFailed)
            {
                SubagentRun run = _tracker.Apply(agentEvent, DateTime.UtcNow);
                if (run == null)
                {
                    return;
                }

                ChatMessageViewModel row;
                _rows.TryGetValue(run.TaskId, out row);

                switch (agentEvent.Kind)
                {
                    case AgentEventKind.SubagentStarted:
                        if (show && row == null)
                        {
                            Start(run, messages, strip, pendingToolCalls);
                        }
                        row?.RefreshSubagent(DateTime.UtcNow);
                        break;

                    case AgentEventKind.SubagentProgress:
                        row?.RefreshSubagent(DateTime.UtcNow);
                        break;

                    case AgentEventKind.SubagentCompleted:
                        if (row != null)
                        {
                            Finish(run, row, agentEvent.Subagent, messages, strip, pendingToolCalls, expandFailed);
                        }
                        break;
                }
            }

            private void Start(SubagentRun run, IList<ChatMessageViewModel> messages,
                ObservableCollection<ChatMessageViewModel> strip, IDictionary<string, ChatMessageViewModel> pendingToolCalls)
            {
                ChatMessageViewModel row;
                if (pendingToolCalls.TryGetValue(run.ToolUseId, out row) && IsAgentCall(row.ToolName))
                {
                    messages.Remove(row);
                }
                else
                {
                    // Continued through SendMessage: that call keeps its own card and answers at once, so
                    // the subagent's next report needs one too.
                    row = BuildToolCallMessage(AgentEvent.ToolCallStarted(run.ToolUseId, "Agent",
                        Newtonsoft.Json.JsonConvert.SerializeObject(
                            new { subagent_type = run.AgentType, description = run.Description })), deferDiff: false);
                }

                Hold(run, row, strip);
            }

            private void Hold(SubagentRun run, ChatMessageViewModel row, ObservableCollection<ChatMessageViewModel> strip)
            {
                row.SetSubagent(run);
                _rows[run.TaskId] = row;
                strip.Add(row);
            }

            /// <summary>
            /// Called with a new tool card before it goes into the transcript. True when its subagent
            /// already started, so the card belongs in the strip instead.
            /// </summary>
            public bool TryHold(ChatMessageViewModel row, ObservableCollection<ChatMessageViewModel> strip)
            {
                if (!IsAgentCall(row.ToolName))
                {
                    return false;
                }

                KeyValuePair<string, ChatMessageViewModel> placeholder = _rows.FirstOrDefault(
                    pair => string.Equals(pair.Value.ToolCallId, row.ToolCallId, StringComparison.Ordinal));
                if (placeholder.Value == null)
                {
                    return false;
                }

                strip.Remove(placeholder.Value);
                Hold(placeholder.Value.Subagent, row, strip);
                return true;
            }

            /// <summary>
            /// Called with a tool result before it is written into its card. True when the result only
            /// says the subagent went to the background: the card keeps waiting for the report.
            /// </summary>
            public bool KeepsWaiting(ChatMessageViewModel row, AgentEvent result, IList<ChatMessageViewModel> messages,
                ObservableCollection<ChatMessageViewModel> strip)
            {
                if (row.Subagent == null || !_rows.ContainsValue(row))
                {
                    return false;
                }

                if (result.IsBackgroundLaunch || ((row.Subagent.IsBackground || row.Subagent.IsWaiting) && !result.IsError))
                {
                    return true;
                }

                // The answer came before the end was reported (a stopped turn does that).
                Place(row, messages, strip);
                return false;
            }

            private void Finish(SubagentRun run, ChatMessageViewModel row, SubagentUpdate end,
                IList<ChatMessageViewModel> messages, ObservableCollection<ChatMessageViewModel> strip,
                IDictionary<string, ChatMessageViewModel> pendingToolCalls, bool expandFailed)
            {
                row.ToolResult = end.Outcome == SubagentOutcome.Stopped
                    ? StoppedResult(run)
                    : TruncateToolResult(end.Report.Length > 0 ? end.Report : run.InterimReport);
                row.IsError = end.Outcome != SubagentOutcome.Completed;
                row.IsRunning = false;

                // The tool result that follows repeats the report inside a note meant for the main agent;
                // it is only of use when there was no report.
                ChatMessageViewModel pending;
                if (!string.IsNullOrEmpty(row.ToolResult) &&
                    pendingToolCalls.TryGetValue(run.ToolUseId, out pending) && ReferenceEquals(pending, row))
                {
                    pendingToolCalls.Remove(run.ToolUseId);
                }

                Place(row, messages, strip);

                if (end.Outcome == SubagentOutcome.Failed && expandFailed)
                {
                    row.IsExpanded = true;
                }
            }

            /// <summary>One stopped while it waited may have said something worth keeping before.</summary>
            private static string StoppedResult(SubagentRun run)
            {
                string stopped = L("Stopped before it finished.");
                return run.InterimReport.Length == 0
                    ? stopped
                    : stopped + "\n\n" + TruncateToolResult(run.InterimReport);
            }

            /// <summary>Moves a card from the strip into the transcript.</summary>
            private void Place(ChatMessageViewModel row, IList<ChatMessageViewModel> messages,
                ObservableCollection<ChatMessageViewModel> strip)
            {
                row.RefreshSubagent(DateTime.UtcNow);
                row.ToolBadge = string.IsNullOrEmpty(row.Subagent.AgentType)
                    ? row.SubagentStats
                    : row.Subagent.AgentType + " · " + row.SubagentStats;

                _rows.Remove(row.Subagent.TaskId);
                strip.Remove(row);

                // Above a reply still being written and above a card waiting for the user: a report must
                // neither split the one nor push the other out of view.
                int index = messages.Count;
                while (index > 0 && (messages[index - 1].IsStreaming ||
                                     (messages[index - 1] as ChatInteractionViewModel)?.IsPending == true))
                {
                    index--;
                }

                messages.Insert(index, row);
            }

            /// <summary>The agent process was replaced while the conversation goes on: its subagents are gone.</summary>
            public void StopAll(IList<ChatMessageViewModel> messages, ObservableCollection<ChatMessageViewModel> strip)
            {
                foreach (ChatMessageViewModel row in _rows.Values.ToList())
                {
                    row.ToolResult = StoppedResult(row.Subagent);
                    row.IsError = true;
                    row.IsRunning = false;
                    Place(row, messages, strip);
                }

                _tracker.Clear();
            }

            /// <summary>The conversation is gone too.</summary>
            public void Reset(ObservableCollection<ChatMessageViewModel> strip)
            {
                _tracker.Clear();
                _rows.Clear();
                strip?.Clear();
            }
        }

        /// <summary>Claude Code's subagent tool, under its current or its former name.</summary>
        private static bool IsAgentCall(string toolName)
        {
            return toolName == "Agent" || toolName == "Task";
        }
    }
}
