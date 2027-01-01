/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Native-mode adapter for Claude Code over bidirectional stream-json
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeCodeVS.Agents
{
    /// <summary>
    /// Talks to the Claude Code CLI in headless bidirectional stream-json mode: one long-lived process
    /// whose stdin stays open, so every turn of the conversation reuses the same context and prompt
    /// cache.
    /// <para>
    /// Two behaviours here are not obvious from the protocol and were established by measurement
    /// (docs/ARCHITECTURE.md → Modo Nativo):
    /// </para>
    /// <list type="bullet">
    /// <item>Closing stdin ends the session. It is left open between turns and only closed on dispose.</item>
    /// <item>After an interrupt the CLI exits with code 1. That is normal, not a failure — the session
    /// transparently relaunches itself with <c>--resume</c> so the user can keep talking. The flag that
    /// says so is scoped to the process being torn down, so nothing written while it shuts down can
    /// make that exit look like a crash.</item>
    /// </list>
    /// </summary>
    public class ClaudeStreamJsonSession : IAgentSession
    {
        private readonly ClaudeSessionOptions _options;
        private readonly string _sessionIdSeed;

        // Serializes launch/relaunch so an interrupt-driven relaunch and a user prompt arriving at the
        // same moment cannot start two CLI processes against one session.
        private readonly SemaphoreSlim _launchLock = new SemaphoreSlim(1, 1);

        // Control requests the CLI is blocked on. Denied on teardown so the process can exit.
        private readonly List<AgentInteractionRequest> _pendingInteractions = new List<AgentInteractionRequest>();

        // Tools the user chose "Allow for the rest of this session" on. Later approval requests for the
        // same tool are answered here without surfacing another card. Scoped to this session object, so
        // a "New chat" / model switch (which builds a fresh session) starts asking again.
        private readonly HashSet<string> _sessionAllowedTools = new HashSet<string>(StringComparer.Ordinal);

        // Control requests this session sent to the CLI (set_model, apply_flag_settings, …) awaiting
        // their control_response, keyed by request_id. Survives a relaunch by design — an in-flight
        // request against a process that just died simply times out and is removed, same as a lost
        // pipe write would; nothing here is tied to the parser instance that will be replaced.
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JObject>> _pendingControlResponses =
            new ConcurrentDictionary<string, TaskCompletionSource<JObject>>(StringComparer.Ordinal);

        private static readonly TimeSpan ControlRequestTimeout = TimeSpan.FromSeconds(10);

        private JsonLineProcessHost _host;
        private ClaudeStreamParser _parser;
        private string _workingDirectory = string.Empty;
        private string _resumeId = string.Empty;
        private Task _relaunchTask;
        private volatile bool _interruptRequested;
        private volatile bool _subagentStopRequested;
        private volatile bool _sessionIdConfirmed;
        private volatile bool _disposed;
        private int _busy;

        // Last stderr line of the current process, quoted in the "exited unexpectedly" error so the
        // user sees why (bad flag, missing CLI under WSL) instead of only an exit code.
        private volatile string _lastErrorLine;

        // The permission mode the CLI last reported (see PermissionMode), and the one a plan approval
        // should switch to (see PendingPlanExitMode).
        private volatile string _permissionMode = string.Empty;
        private string _pendingPlanExitMode;

        /// <summary>Shown when the CLI cannot be launched because it is not installed (or the custom path is wrong).</summary>
        internal const string CliNotFoundMessage =
            "Claude Code was not found on this machine. Install it (https://code.claude.com/docs/en/setup) " +
            "or point Settings → CLI Paths at claude.exe, then send your message again.";

        internal const string WslCliNotFoundMessage =
            "Claude Code was not found in WSL. Install it inside your distro (https://code.claude.com/docs/en/setup), " +
            "then send your message again.";

        public ClaudeStreamJsonSession(ClaudeSessionOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));

            _sessionIdSeed = string.IsNullOrWhiteSpace(_options.SessionId)
                ? Guid.NewGuid().ToString()
                : _options.SessionId;

            SessionId = _sessionIdSeed;
            _resumeId = string.IsNullOrWhiteSpace(_options.ResumeSessionId) ? string.Empty : _options.ResumeSessionId;
        }

        public string SessionId { get; private set; }

        /// <summary>
        /// The id a relaunch may hand to <c>--resume</c>, or empty when nothing is resumable yet.
        /// <para>
        /// Measured: the CLI emits <b>nothing at all</b> until a turn runs — <c>system/init</c>, which
        /// is what confirms the id, arrives with the first turn and not at launch. So between a
        /// relaunch and the user's next prompt, <see cref="SessionId"/> is still the throwaway seed
        /// this instance was constructed with, and the CLI has never created a transcript under it.
        /// Handing that to <c>--resume</c> fails the launch outright ("No conversation found with
        /// session ID"), which surfaced as an aborted turn followed by a dead process — the exact
        /// failure seen when two composer dropdowns were changed in a row, since each change
        /// relaunches and the second one resumed the first one's unused seed.
        /// </para>
        /// <para>
        /// So: the confirmed id when there is one, otherwise the id this instance was itself launched
        /// to resume (already confirmed by whoever handed it over), otherwise empty.
        /// </para>
        /// </summary>
        public string ResumableSessionId
        {
            get { return _sessionIdConfirmed ? SessionId : (_resumeId ?? string.Empty); }
        }

        public string Model { get; private set; } = string.Empty;

        /// <summary>
        /// The permission mode the running CLI is in: the launch mode until the CLI reports otherwise
        /// on <c>system/init</c> or <c>system/status</c> — which it does for a live switch and for a
        /// plan approval alike, so this follows the session out of plan mode on its own.
        /// </summary>
        public string PermissionMode { get { return _permissionMode; } }

        /// <summary>
        /// The mode a plan approval moves the session to, or null to leave that to the CLI (issue #193).
        /// Set for a permission pick made while the agent was still planning; the next plain
        /// "Approve" on the plan card carries it and clears it.
        /// </summary>
        public string PendingPlanExitMode
        {
            get { return Volatile.Read(ref _pendingPlanExitMode); }
            set { Volatile.Write(ref _pendingPlanExitMode, string.IsNullOrWhiteSpace(value) ? null : value); }
        }

        public bool SupportsInterrupt { get { return true; } }

        public bool SupportsStreaming { get { return _options.IncludePartialMessages; } }

        public bool IsBusy { get { return Volatile.Read(ref _busy) != 0; } }

        public event EventHandler<AgentEvent> Received;

        public async Task StartAsync(string workingDirectory, CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ClaudeStreamJsonSession));

            _workingDirectory = workingDirectory ?? string.Empty;

            // A reopened chat tab: the first SendAsync launches the CLI (EnsureRunningAsync, with
            // --resume), so nothing runs until the user actually talks to this conversation.
            if (_options.DeferLaunch)
            {
                return;
            }

            await _launchLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_host != null)
                {
                    throw new InvalidOperationException("Session already started.");
                }

                await LaunchAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (AgentCliNotFoundException ex)
            {
                // Not thrown: failing the start makes the panel fall back to the embedded terminal,
                // where the user only sees "'claude' is not recognized". The chat opens instead and says
                // what is missing; the next prompt retries the launch, so installing the CLI is enough.
                Raise(AgentEvent.SessionError(ex.Message));
            }
            finally
            {
                _launchLock.Release();
            }
        }

        public async Task SendAsync(string text, CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ClaudeStreamJsonSession));
            if (string.IsNullOrEmpty(text)) return;

            await EnsureRunningAsync(cancellationToken).ConfigureAwait(false);

            // _interruptRequested is deliberately NOT cleared here: it belongs to the process that is
            // shutting down, not to this write. Clearing it made any send that landed between "stop
            // pressed" and "the CLI actually exits" turn the expected code-1 exit into a red
            // "exited unexpectedly" banner and skip the --resume relaunch. LaunchAsync clears it.
            _subagentStopRequested = false;
            Volatile.Write(ref _busy, 1);

            var payload = new
            {
                type = "user",
                message = new
                {
                    role = "user",
                    content = new[] { new { type = "text", text = text } }
                }
            };

            try
            {
                await _host.WriteLineAsync(JsonConvert.SerializeObject(payload), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Volatile.Write(ref _busy, 0);
                throw;
            }
        }

        public async Task InterruptAsync(CancellationToken cancellationToken)
        {
            if (_disposed || !IsBusy)
            {
                return;
            }

            JsonLineProcessHost host = _host;
            if (host == null || !host.IsRunning)
            {
                return;
            }

            _interruptRequested = true;

            // A card still on screen would keep the CLI blocked and swallow the interrupt.
            ClearPendingInteractions(deny: true);

            var payload = new
            {
                type = "control_request",
                request_id = Guid.NewGuid().ToString("N"),
                request = new { subtype = "interrupt" }
            };

            try
            {
                await host.WriteLineAsync(JsonConvert.SerializeObject(payload), cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                // The process already went away — the turn is over either way.
                Debug.WriteLine($"ClaudeStreamJsonSession: interrupt not delivered: {ex.Message}");
            }
        }

        /// <summary>
        /// Stops every running subagent. Between turns the same <c>interrupt</c> request ends only the
        /// background subagents (measured on CLI 2.1.358): the process stays, other background commands
        /// go on, and the main agent does not start a turn to comment on it, as it does after
        /// <see cref="StopSubagentAsync"/>. During a turn this is a plain <see cref="InterruptAsync"/>.
        /// </summary>
        public async Task<bool> StopAllSubagentsAsync(CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return false;
            }

            if (IsBusy)
            {
                await InterruptAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }

            // Not _interruptRequested, which means the process is on its way out and holds back live
            // switches. This one only matters if the CLI was just starting a turn of its own, which the
            // interrupt then ends together with the process.
            _subagentStopRequested = true;

            return IsSuccess(await SendControlRequestAsync(
                new { subtype = "interrupt" }, "interrupt(subagents)", cancellationToken).ConfigureAwait(false));
        }

        /// <summary>
        /// Stops one subagent, foreground or background; the turn and the other subagents go on. Its end
        /// is reported by the usual <see cref="AgentEventKind.SubagentCompleted"/>. True only says that
        /// the CLI took the request: it answers the same for a task it does not know.
        /// </summary>
        public async Task<bool> StopSubagentAsync(string taskId, CancellationToken cancellationToken)
        {
            if (_disposed || string.IsNullOrEmpty(taskId))
            {
                return false;
            }

            return IsSuccess(await SendControlRequestAsync(
                new { subtype = "stop_task", task_id = taskId }, "stop_task", cancellationToken).ConfigureAwait(false));
        }

        /// <summary>
        /// Switches the running session to a different model via the <c>set_model</c> control request —
        /// no relaunch, no <c>--resume</c> replay. Measured against CLI 2.1.269: about half the prompt
        /// prefix still hits the cache afterwards (the model name is baked into the system prompt, so
        /// that portion cannot avoid a rewrite either way), against a complete cache miss when the
        /// caller instead relaunches with a different <c>--model</c> flag. Returns false — never throws
        /// — on anything short of a clean CLI-confirmed switch, so the caller's existing relaunch stays
        /// the fallback for an older CLI, a rejected model, or no live process at all.
        /// </summary>
        /// <param name="model">The CLI's own alias, e.g. <c>opus</c>/<c>sonnet</c> — the same string
        /// <see cref="ClaudeCommandBuilder"/> would have put on <c>--model</c>.</param>
        public async Task<bool> SetModelAsync(string model, CancellationToken cancellationToken)
        {
            if (_disposed || string.IsNullOrWhiteSpace(model))
            {
                return false;
            }

            JObject response = await SendControlRequestAsync(
                new { subtype = "set_model", model }, "set_model", cancellationToken).ConfigureAwait(false);

            if (!IsSuccess(response))
            {
                return false;
            }

            // Optimistic — the CLI does not echo the resolved canonical name back on this response, only
            // "success". A stale value here only ever affected diagnostics; no Claude native-mode caption
            // reads IAgentSession.Model (see ARCHITECTURE.md).
            Model = model;
            return true;
        }

        /// <summary>
        /// Switches the running session's effort via <c>apply_flag_settings</c> — the live counterpart
        /// of the CLI's own <c>/effort</c> command, not the client-side <c>set_max_thinking_tokens</c>
        /// request (a different, unrelated knob measured during the same investigation). Measured
        /// against CLI 2.1.269: near-total cache hit afterwards, against a complete miss when the caller
        /// instead relaunches with a different <c>--effort</c> flag. "Auto" — the extension's own concept
        /// of omitting <c>--effort</c> at launch — has no live equivalent, so the caller must keep
        /// relaunching for that one value.
        /// </summary>
        /// <param name="effort">The CLI's own level name, e.g. <c>low</c>/<c>high</c>/<c>xhigh</c> — the
        /// same string <see cref="ClaudeCommandBuilder"/> would have put on <c>--effort</c>.</param>
        public async Task<bool> SetEffortAsync(string effort, CancellationToken cancellationToken)
        {
            if (_disposed || string.IsNullOrWhiteSpace(effort))
            {
                return false;
            }

            JObject response = await SendControlRequestAsync(
                new { subtype = "apply_flag_settings", settings = new { effort } },
                "apply_flag_settings(effort)",
                cancellationToken).ConfigureAwait(false);

            return IsSuccess(response);
        }

        /// <summary>
        /// Switches the language Claude answers in via <c>apply_flag_settings</c> — the live counterpart
        /// of the <c>--settings {"language":…}</c> launch flag. Measured against CLI 2.1.339: accepted
        /// between turns and the next answer comes back in the new language. The launch options follow
        /// first, so a relaunch of this process (interrupt recovery) keeps the choice. An empty value
        /// sends <c>null</c>, which the CLI accepts but which leaves an ongoing conversation in whatever
        /// language it was already speaking; the next new chat starts without the flag. Returns false —
        /// never throws — when the CLI does not confirm.
        /// </summary>
        public async Task<bool> SetLanguageAsync(string language, CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return false;
            }

            string value = string.IsNullOrWhiteSpace(language) ? null : language.Trim();
            _options.Language = value ?? string.Empty;

            if (_interruptRequested)
            {
                return true;
            }

            JObject response = await SendControlRequestAsync(
                new { subtype = "apply_flag_settings", settings = new { language = value } },
                "apply_flag_settings(language)",
                cancellationToken).ConfigureAwait(false);

            return IsSuccess(response);
        }

        /// <summary>
        /// Switches the running session's permission mode via <c>set_permission_mode</c> — the live
        /// counterpart of <c>--permission-mode</c>/<c>--dangerously-skip-permissions</c> (issue #193).
        /// Measured against CLI 2.1.296: the request is honoured in the middle of a turn and the turn
        /// carries on to its normal result, whereas the relaunch it replaces killed the running turn.
        /// <c>bypassPermissions</c> is accepted because every launch either already skips permissions
        /// or carries <c>--allow-dangerously-skip-permissions</c>. Returns false — never throws — on
        /// anything short of a CLI-confirmed switch, so the caller's relaunch stays the fallback.
        /// </summary>
        /// <param name="mode">The CLI's own mode name — see <see cref="ClaudeCommandBuilder.ToLivePermissionMode"/>.</param>
        public async Task<bool> SetPermissionModeAsync(string mode, CancellationToken cancellationToken)
        {
            if (_disposed || string.IsNullOrWhiteSpace(mode))
            {
                return false;
            }

            // The launch options follow first, so a relaunch of this process starts in the new mode.
            // While an interrupt is being honoured the CLI is about to exit and come back on exactly
            // those options (OnHostExited), so there is no live process worth asking — and asking one
            // that is exiting would only time out.
            RememberPermissionMode(mode);
            if (_interruptRequested)
            {
                return true;
            }

            JObject response = await SendControlRequestAsync(
                new { subtype = "set_permission_mode", mode }, "set_permission_mode", cancellationToken).ConfigureAwait(false);

            if (!IsSuccess(response))
            {
                return false;
            }

            _permissionMode = mode;
            return true;
        }

        /// <summary>
        /// Hands the plan-exit mode to the plan approval that is about to carry it — the pending pick,
        /// once, or <c>acceptEdits</c> for a session the extension put in plan mode (see
        /// <see cref="ClaudeCommandBuilder.ResolvePlanApprovalMode"/>) — and keeps the launch options in
        /// step the same way <see cref="SetPermissionModeAsync"/> does.
        /// </summary>
        private string TakePendingPlanExitMode()
        {
            string mode = ClaudeCommandBuilder.ResolvePlanApprovalMode(
                Interlocked.Exchange(ref _pendingPlanExitMode, null),
                _options.PermissionMode,
                _options.DangerouslySkipPermissions);
            if (mode != null)
            {
                RememberPermissionMode(mode);
            }
            return mode;
        }

        /// <summary>
        /// Writes a mode the running session moved to into its own launch options, which is what an
        /// interrupt-recovery relaunch launches with — otherwise Stop would quietly put the session
        /// back in the mode it was started in.
        /// </summary>
        private void RememberPermissionMode(string mode)
        {
            if (string.Equals(mode, "bypassPermissions", StringComparison.Ordinal))
            {
                _options.DangerouslySkipPermissions = true;
                return;
            }

            _options.DangerouslySkipPermissions = false;
            _options.PermissionMode = mode;
        }

        /// <summary>
        /// Sends a control request the session itself originates (as opposed to <see cref="WriteControlResponse"/>,
        /// which answers one the CLI sent) and awaits the matching <c>control_response</c>, correlated by
        /// a fresh <c>request_id</c>. Null on no live process, a write failure, or a timeout — every
        /// caller treats null as "could not switch live" and falls back to a relaunch, so nothing here
        /// needs to throw.
        /// </summary>
        private async Task<JObject> SendControlRequestAsync(object request, string label, CancellationToken cancellationToken)
        {
            JsonLineProcessHost host = _host;
            if (host == null || !host.IsRunning)
            {
                return null;
            }

            string requestId = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingControlResponses[requestId] = tcs;

            try
            {
                var payload = new { type = "control_request", request_id = requestId, request };
                await host.WriteLineAsync(JsonConvert.SerializeObject(payload), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _pendingControlResponses.TryRemove(requestId, out _);
                Debug.WriteLine($"ClaudeStreamJsonSession: '{label}' not delivered: {ex.Message}");
                return null;
            }

            using (cancellationToken.Register(() => tcs.TrySetCanceled()))
            {
                Task finished = await Task.WhenAny(tcs.Task, Task.Delay(ControlRequestTimeout, cancellationToken))
                    .ConfigureAwait(false);
                _pendingControlResponses.TryRemove(requestId, out _);

                if (finished != tcs.Task)
                {
                    Debug.WriteLine($"ClaudeStreamJsonSession: '{label}' timed out waiting for a response.");
                    return null;
                }

                try
                {
                    return await tcs.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
        }

        private void OnControlResponseReceived(JObject response)
        {
            string requestId = (string)response["request_id"];
            if (string.IsNullOrEmpty(requestId))
            {
                return;
            }

            if (_pendingControlResponses.TryRemove(requestId, out TaskCompletionSource<JObject> tcs))
            {
                tcs.TrySetResult(response);
            }
        }

        private static bool IsSuccess(JObject response)
        {
            return response != null && string.Equals((string)response["subtype"], "success", StringComparison.OrdinalIgnoreCase);
        }

        private async Task LaunchAsync(CancellationToken cancellationToken)
        {
            // The flag describes the process being replaced, so a fresh one always starts without it.
            _interruptRequested = false;
            _subagentStopRequested = false;

            var launchOptions = new ClaudeSessionOptions
            {
                ExecutablePath = _options.ExecutablePath,
                UseWsl = _options.UseWsl,
                WslWorkingDirectory = _options.WslWorkingDirectory,
                SessionId = _sessionIdSeed,
                ResumeSessionId = _resumeId,
                Model = _options.Model,
                Effort = _options.Effort,
                Language = _options.Language,
                DangerouslySkipPermissions = _options.DangerouslySkipPermissions,
                PermissionMode = _options.PermissionMode,
                InteractivePermissions = _options.InteractivePermissions,
                IncludePartialMessages = _options.IncludePartialMessages,
                ExtraArguments = _options.ExtraArguments
            };

            var hostOptions = new JsonLineProcessOptions
            {
                FileName = ClaudeCommandBuilder.GetFileName(launchOptions),
                Arguments = ClaudeCommandBuilder.GetArguments(launchOptions),
                WorkingDirectory = _workingDirectory
            };

            foreach (var pair in _options.EnvironmentOverrides)
            {
                hostOptions.EnvironmentOverrides[pair.Key] = pair.Value;
            }

            _parser = new ClaudeStreamParser(_options.IncludePartialMessages, _options.ContextWindowOverride)
            {
                ControlResponder = WriteControlResponse,
                ControlResponseReceived = OnControlResponseReceived,
                HookCallbackReceived = _options.BeforeFileEdit != null ? (Action<string, JObject>)OnHookCallback : null,
                PermissionModeReported = mode => _permissionMode = mode,
                PlanExitModeProvider = TakePendingPlanExitMode
            };

            _permissionMode = _options.DangerouslySkipPermissions ? "bypassPermissions" : (_options.PermissionMode ?? string.Empty);

            var host = new JsonLineProcessHost(hostOptions);
            host.LineReceived += OnLineReceived;
            host.ErrorLineReceived += OnErrorLineReceived;
            host.Exited += OnHostExited;

            _host = host;
            _lastErrorLine = null;

            Debug.WriteLine($"ClaudeStreamJsonSession: launching {hostOptions.FileName} {hostOptions.Arguments}");
            try
            {
                await host.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 2 || ex.NativeErrorCode == 3)
            {
                // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND: the executable does not exist.
                DisposeHost();
                throw new AgentCliNotFoundException(_options.UseWsl ? WslCliNotFoundMessage : CliNotFoundMessage, ex);
            }

            if (_options.BeforeFileEdit != null || _options.PromptSuggestions)
            {
                // Written before anything else so the hook is registered ahead of the first prompt; the
                // CLI accepts it while idle (measured) and answers with its own control_response, which
                // nobody is waiting for and OnControlResponseReceived drops.
                try
                {
                    await host.WriteLineAsync(
                        JsonConvert.SerializeObject(ClaudeEditHook.BuildInitializeRequest(
                            _options.BeforeFileEdit != null, _options.PromptSuggestions)), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    // The session still works, just without the pre-edit step and the suggestions.
                    Debug.WriteLine($"ClaudeStreamJsonSession: initialize not delivered: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Answers the CLI's pre-edit <c>hook_callback</c>: runs the host's <c>BeforeFileEdit</c> for the
        /// files about to be written and replies allow, or deny with the host's reason. Off the reader
        /// thread — the host may need the UI thread, and the reader must keep draining stdout meanwhile.
        /// A throwing callback is answered with allow: a bug in the host must not block the agent's edits,
        /// and a call left unanswered would hang the CLI.
        /// </summary>
        private void OnHookCallback(string requestId, JObject input)
        {
            Func<IReadOnlyList<string>, Task<string>> beforeEdit = _options.BeforeFileEdit;
            IReadOnlyList<string> paths = ClaudeEditHook.ExtractPaths(input);

            if (beforeEdit == null || paths.Count == 0)
            {
                WriteControlResponse(requestId, ClaudeEditHook.Allow());
                return;
            }

#pragma warning disable VSTHRD110 // Fire-and-forget by design; failures are logged and answered with allow.
            Task.Run(async () =>
            {
                object reply;
                try
                {
                    string denyReason = await beforeEdit(paths).ConfigureAwait(false);
                    reply = string.IsNullOrWhiteSpace(denyReason) ? ClaudeEditHook.Allow() : ClaudeEditHook.Deny(denyReason);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ClaudeStreamJsonSession: pre-edit callback failed: {ex}");
                    reply = ClaudeEditHook.Allow();
                }

                WriteControlResponse(requestId, reply);
            });
#pragma warning restore VSTHRD110
        }

        /// <summary>
        /// Makes sure a process is available before writing to it: after an interrupt the previous one
        /// is gone and a relaunch may still be in flight.
        /// </summary>
        private async Task EnsureRunningAsync(CancellationToken cancellationToken)
        {
            Task relaunch = _relaunchTask;
            if (relaunch != null)
            {
                try
                {
                    await relaunch.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ClaudeStreamJsonSession: relaunch failed: {ex.Message}");
                }
            }

            if (_host != null && _host.IsRunning)
            {
                return;
            }

            await _launchLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_host != null && _host.IsRunning)
                {
                    return;
                }

                DisposeHost();

                // ResumableSessionId, not SessionId: an unconfirmed seed has no transcript behind it,
                // and --resume on one fails the launch. Empty falls back to --session-id, which is
                // right — nothing ran under it yet.
                _resumeId = ResumableSessionId;
                await LaunchAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _launchLock.Release();
            }
        }

        private void OnLineReceived(object sender, string line)
        {
            if (_disposed || _parser == null)
            {
                return;
            }

            foreach (AgentEvent agentEvent in _parser.Parse(line))
            {
                // Output with no turn running: the CLI started one on its own (background tasks
                // finished, or a prompt queued during the last turn). Busy again, so Stop works, and
                // the UI is told so it shows the turn as running instead of leaving it at "Done".
                if (IsTurnOutput(agentEvent.Kind) &&
                    Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
                {
                    Raise(AgentEvent.TurnStarted());
                }

                if (agentEvent.Kind == AgentEventKind.InteractionRequested)
                {
                    AgentInteractionRequest interaction = agentEvent.Interaction;

                    if (_options.ShouldAutoApprove(interaction, Volatile.Read(ref _pendingPlanExitMode)))
                    {
                        interaction.Allow(null);
                        continue;
                    }

                    bool eligibleForSession =
                        interaction != null &&
                        interaction.Kind == AgentInteractionKind.ToolApproval &&
                        !string.IsNullOrEmpty(interaction.ToolName);

                    // Already pre-approved this session: answer it and never raise a card.
                    if (eligibleForSession)
                    {
                        string tool = interaction.ToolName;
                        lock (_sessionAllowedTools)
                        {
                            if (_sessionAllowedTools.Contains(tool))
                            {
                                interaction.Allow(null);
                                continue;
                            }
                        }

                        // Let the card offer "Allow for the rest of this session"; the callback is what
                        // adds the tool to the set the check above reads.
                        interaction.OnAllowForSession = delegate
                        {
                            lock (_sessionAllowedTools)
                            {
                                _sessionAllowedTools.Add(tool);
                            }
                        };
                    }

                    // A plan can be approved straight into skip-permissions. The callback keeps the
                    // session's own launch options in step, so a relaunch of this process (interrupt
                    // recovery) stays in that mode instead of dropping back to prompting.
                    if (interaction != null &&
                        interaction.Kind == AgentInteractionKind.PlanReview &&
                        !_options.DangerouslySkipPermissions)
                    {
                        interaction.OnApproveAndSkipPermissions = delegate
                        {
                            _options.DangerouslySkipPermissions = true;
                        };
                    }

                    // ...or into a mode the card picks itself ("Approve in Manual mode", issue #268),
                    // which replaces any pick made while planning.
                    if (interaction != null && interaction.Kind == AgentInteractionKind.PlanReview)
                    {
                        interaction.OnApproveWithMode = delegate (string mode)
                        {
                            Interlocked.Exchange(ref _pendingPlanExitMode, null);
                            RememberPermissionMode(mode);
                        };
                    }

                    // Tracked so an interrupt or a dispose can deny it: a control request left
                    // unanswered blocks the CLI forever, and the process would never exit.
                    lock (_pendingInteractions)
                    {
                        _pendingInteractions.Add(interaction);
                    }
                }
                else if (agentEvent.Kind == AgentEventKind.SessionStarted)
                {
                    // The CLI is the authority on the id: a --resume relaunch can come back with a new
                    // one, and it is what names the JSONL transcript the Session History window lists.
                    if (!string.IsNullOrEmpty(agentEvent.SessionId))
                    {
                        SessionId = agentEvent.SessionId;

                        // The transcript exists from here on, so this id is safe to --resume.
                        _sessionIdConfirmed = true;
                    }
                    if (!string.IsNullOrEmpty(agentEvent.Model))
                    {
                        Model = agentEvent.Model;
                    }
                }
                else if (agentEvent.Kind == AgentEventKind.TurnCompleted)
                {
                    Volatile.Write(ref _busy, 0);
                    ClearPendingInteractions(deny: false);
                }

                Raise(agentEvent);
            }
        }

        /// <summary>Events only a running turn produces — the ones that mean the agent is working.</summary>
        internal static bool IsTurnOutput(AgentEventKind kind)
        {
            return kind == AgentEventKind.AssistantText ||
                   kind == AgentEventKind.Thinking ||
                   kind == AgentEventKind.ToolCallStarted ||
                   kind == AgentEventKind.InteractionRequested;
        }

        private void OnErrorLineReceived(object sender, string line)
        {
            // These CLIs use stderr for progress and deprecation notices, so this is diagnostics only —
            // promoting it to a user-visible error would cry wolf on every launch.
            Debug.WriteLine($"ClaudeStreamJsonSession [stderr]: {line}");

            if (!string.IsNullOrWhiteSpace(line))
            {
                _lastErrorLine = line.Trim();
            }
        }

        private void OnHostExited(object sender, int exitCode)
        {
            if (_disposed)
            {
                return;
            }

            Volatile.Write(ref _busy, 0);

            ClaudeStreamParser parser = _parser;
            if (parser != null)
            {
                foreach (AgentEvent stopped in parser.StopRunningSubagents())
                {
                    Raise(stopped);
                }
            }

            if (_interruptRequested || _subagentStopRequested)
            {
                // Expected: the CLI always exits after honouring an interrupt. Bring the session back on
                // its own transcript so the next prompt continues the same conversation; the user never
                // sees the process bounce.
                _interruptRequested = false;
                _subagentStopRequested = false;
                _relaunchTask = Task.Run(async () =>
                {
                    try
                    {
                        await _launchLock.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            if (_disposed) return;

                            DisposeHost();
                            _resumeId = ResumableSessionId;
                            await LaunchAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                        finally
                        {
                            _launchLock.Release();
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"ClaudeStreamJsonSession: relaunch after interrupt failed: {ex}");
                        Raise(AgentEvent.SessionError(
                            "The agent could not be resumed after the interruption. Restart the agent to continue."));
                    }
                });
                return;
            }

            if (exitCode != 0)
            {
                Raise(AgentEvent.SessionError(DescribeUnexpectedExit(exitCode, _lastErrorLine, _options.UseWsl)));
            }
        }

        /// <summary>
        /// Error text for a process that died on its own. Under WSL a missing CLI is not a launch failure
        /// — <c>wsl.exe</c> starts fine and bash exits 127 with "claude: command not found" — so that case
        /// gets the install message; anything else quotes the CLI's last stderr line when there is one.
        /// </summary>
        internal static string DescribeUnexpectedExit(int exitCode, string lastErrorLine, bool isWsl)
        {
            bool notFound = exitCode == 127 ||
                (!string.IsNullOrEmpty(lastErrorLine) &&
                 (lastErrorLine.IndexOf("command not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                  lastErrorLine.IndexOf("is not recognized", StringComparison.OrdinalIgnoreCase) >= 0));

            if (notFound)
            {
                return isWsl ? WslCliNotFoundMessage : CliNotFoundMessage;
            }

            string detail = string.IsNullOrWhiteSpace(lastErrorLine) ? string.Empty : $": {lastErrorLine}";
            return $"The agent process exited unexpectedly (code {exitCode}){detail}. Restart the agent to continue.";
        }

        /// <summary>
        /// Answers a <c>can_use_tool</c> control request. Fire-and-forget: the UI thread must not block
        /// on a pipe write, and a failed write means the process is gone, which ends the turn anyway.
        /// </summary>
        private void WriteControlResponse(string requestId, object response)
        {
            JsonLineProcessHost host = _host;
            if (host == null || !host.IsRunning)
            {
                return;
            }

            var payload = new
            {
                type = "control_response",
                response = new
                {
                    subtype = "success",
                    request_id = requestId,
                    response
                }
            };

            string line = JsonConvert.SerializeObject(payload);

#pragma warning disable VSTHRD110 // Fire-and-forget by design; failures are logged, not surfaced.
            Task.Run(async () =>
            {
                try
                {
                    await host.WriteLineAsync(line, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ClaudeStreamJsonSession: control response not delivered: {ex.Message}");
                }
            });
#pragma warning restore VSTHRD110
        }

        /// <summary>
        /// Drops the pending-request list, optionally denying anything still unanswered so the CLI is
        /// never left waiting on a card the user can no longer see.
        /// </summary>
        private void ClearPendingInteractions(bool deny)
        {
            AgentInteractionRequest[] pending;
            lock (_pendingInteractions)
            {
                if (_pendingInteractions.Count == 0) return;

                pending = _pendingInteractions.ToArray();
                _pendingInteractions.Clear();
            }

            if (!deny)
            {
                return;
            }

            foreach (AgentInteractionRequest request in pending)
            {
                try
                {
                    request.Deny("The session ended before this could be answered.");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ClaudeStreamJsonSession: denying pending interaction failed: {ex.Message}");
                }
            }
        }

        private void Raise(AgentEvent agentEvent)
        {
            EventHandler<AgentEvent> handler = Received;
            if (handler == null)
            {
                return;
            }

            try
            {
                handler(this, agentEvent);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ClaudeStreamJsonSession: subscriber threw: {ex}");
            }
        }

        private void DisposeHost()
        {
            JsonLineProcessHost host = _host;
            if (host == null)
            {
                return;
            }

            host.LineReceived -= OnLineReceived;
            host.ErrorLineReceived -= OnErrorLineReceived;
            host.Exited -= OnHostExited;

            _host = null;

            try
            {
                host.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ClaudeStreamJsonSession: host dispose failed: {ex.Message}");
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            ClearPendingInteractions(deny: true);
            _disposed = true;

            DisposeHost();
            _launchLock.Dispose();
        }
    }
}
