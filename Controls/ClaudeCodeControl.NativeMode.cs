/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Native mode — drives an IAgentSession and renders it in the chat transcript instead of the terminal
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClaudeCodeVS.Agents;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        #region Native Sessions Management (Parallel Sessions Infrastructure)

        // Dictionary to hold multiple concurrent sessions (future: currently single-session mode)
        private Dictionary<string, NativeChatSessionState> _nativeSessions =
            new Dictionary<string, NativeChatSessionState>(StringComparer.Ordinal);
        private string _activeSessionId;
        private readonly object _sessionLock = new object();
        private int _sessionIdCounter = 0;

        // Helper: get currently active session (or null if none)
        private NativeChatSessionState GetActiveSession()
        {
            if (string.IsNullOrEmpty(_activeSessionId))
                return null;
            lock (_sessionLock)
            {
                _nativeSessions.TryGetValue(_activeSessionId, out var session);
                return session;
            }
        }

        // Helper: get session by ID (internal access for NativeChat.cs)
        internal NativeChatSessionState GetSession(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId))
                return null;
            lock (_sessionLock)
            {
                _nativeSessions.TryGetValue(sessionId, out var session);
                return session;
            }
        }

        // Helper: remove session (internal access for NativeChat.cs)
        internal void RemoveSession(string sessionId)
        {
            lock (_sessionLock)
            {
                if (_nativeSessions.TryGetValue(sessionId, out var state))
                {
                    state.Dispose();
                    _nativeSessions.Remove(sessionId);
                }

                if (_activeSessionId == sessionId)
                    _activeSessionId = null;
            }
        }

        /// <summary>
        /// The session id an automated send (build/runtime errors, custom commands, On Agent Finish
        /// follow-ups — every non-prompt-box caller of <see cref="SendTextToAgentAsync(string)"/>)
        /// should target, tracked by <c>_lastFocusedNativeSessionId</c> in NativeChat.cs as the user
        /// switches between chat tabs. Returns null for the default session (the one on
        /// <see cref="_agentSession"/>, shown in the panel or the windowId-0 tab) — either because that
        /// is genuinely the last one focused, or because no secondary tab was ever opened.
        /// </summary>
        private string ResolveFocusedNativeSessionId()
        {
            if (string.IsNullOrEmpty(_lastFocusedNativeSessionId))
                return null;

            // The tracked id can outlive its session by a race between the tab's Closed and Activated
            // notifications; falling back to the default session beats sending into a dead one.
            return GetSession(_lastFocusedNativeSessionId) != null ? _lastFocusedNativeSessionId : null;
        }

        /// <summary>
        /// Picks a parallel session's tab to bring forward when the default session's own tab was
        /// closed (<c>ShowNativeChatAsync</c>'s "Show Chat" — v200.0). Prefers the last-focused tab
        /// (<see cref="ResolveFocusedNativeSessionId"/>), falling back to any other still-open one so
        /// the user always lands somewhere instead of on the tab they just closed. Null when no
        /// parallel tab is open, the only case left where resurrecting the default session's own tab
        /// is still the right call.
        /// </summary>
        private NativeChatSessionState GetPromotableSession()
        {
            string focusedId = ResolveFocusedNativeSessionId();
            if (!string.IsNullOrEmpty(focusedId))
            {
                NativeChatSessionState focused = GetSession(focusedId);
                if (focused?.Window != null)
                    return focused;
            }

            lock (_sessionLock)
            {
                foreach (NativeChatSessionState state in _nativeSessions.Values)
                {
                    if (state.Window != null)
                        return state;
                }
            }

            return null;
        }

        #endregion

        #region Native Mode Fields

        private IAgentSession _agentSession;

        /// <summary>
        /// Events queued for the default session, drained strictly in arrival order by
        /// <see cref="DrainAgentEventQueueAsync"/>. A bare fire-and-forget
        /// <c>SwitchToMainThreadAsync</c> per event has no ordering guarantee once anything on the main
        /// thread pumps a nested message loop (a modal permission dialog, for one) — a later event's
        /// continuation can run before an earlier one finishes, interleaving half-applied text into the
        /// same streaming row. This queue plus <see cref="_agentEventPumpRunning"/> is what actually
        /// guarantees streamed text renders in the order the agent sent it. Each event carries the
        /// session that raised it, so the drain can drop what a relaunched or replaced process left behind.
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<IAgentSession, AgentEvent>> _pendingAgentEvents =
            new System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<IAgentSession, AgentEvent>>();

        /// <summary>1 while a drain loop owns <see cref="_pendingAgentEvents"/>; guards against a second loop starting.</summary>
        private int _agentEventPumpRunning;

        /// <summary>
        /// The row currently receiving streamed assistant text, so chunks append instead of creating a
        /// new bubble per token. Null between turns.
        /// </summary>
        private ChatMessageViewModel _streamingAssistantMessage;

        /// <summary>Same idea for the extended-thinking block of the turn in flight.</summary>
        private ChatMessageViewModel _streamingThinkingMessage;

        /// <summary>Tool rows awaiting their result, keyed by the CLI's tool-use id.</summary>
        private readonly Dictionary<string, ChatMessageViewModel> _pendingToolCalls =
            new Dictionary<string, ChatMessageViewModel>(StringComparer.Ordinal);

        private CancellationTokenSource _nativeSessionCts;

        /// <summary>When the turn in flight was submitted, so the finish notification can report its length.</summary>
        private DateTime _nativeTurnStartedUtc;

        /// <summary>
        /// The "On Agent Finish" configuration captured when the turn was submitted. Resolving it up
        /// front (instead of at completion time) matches the terminal path, where the watcher is armed
        /// at send time, and keeps a mid-turn settings change from retargeting the action.
        /// </summary>
        private AgentFinishConfig _nativeTurnFinishConfig;

        /// <summary>
        /// Set by a caller (e.g. "Generate Commit Message") right before <see cref="SendTextToAgentAsync"/>
        /// to suppress the "On Agent Finish" notify/action for the turn that prompt starts. That prompt is
        /// a behind-the-scenes side question the user never asked for a reply to in chat, so playing the
        /// finish sound or running the configured action for it would be surprising. Consumed (reset to
        /// false) the moment a turn captures its finish config, so it never leaks into the next real turn.
        /// </summary>
        private bool _suppressNextNativeAgentFinish;

        /// <summary>Last throttling notice shown, so the repeated rate-limit events don't stack up.</summary>
        private string _lastNativeRateLimitNotice;

        /// <summary>
        /// The launch options of the running Claude session, kept so a side question (<c>/btw</c>) can
        /// be asked with the same executable, distro, folder and model. Null for every other agent and
        /// between sessions.
        /// </summary>
        private ClaudeSessionOptions _nativeClaudeOptions;

        /// <summary>
        /// Running totals for the turn in flight, fed by the mid-turn usage events so the status line
        /// counts up instead of staying at zero until the final result arrives.
        /// <para>
        /// Output tokens accumulate across the turn's requests; the input count is that of the most
        /// recent request, because each one re-sends the whole context and adding them up would report
        /// a number several times larger than anything that was actually billed.
        /// </para>
        /// </summary>
        private int _nativeTurnOutputTokens;
        private int _nativeTurnInputTokens;

        /// <summary>True between the prompt being sent and the turn's end, so a stray end-of-turn event
        /// (the one-shot adapters emit one on relaunch) cannot post a second summary row.</summary>
        private bool _nativeTurnInFlight;

        /// <summary>
        /// Follow-up prompts accepted while Codex is running in native chat mode. Both its Windows and
        /// WSL headless protocols launch one process per turn, so messages cannot be injected into that
        /// process; they are resumed on the same thread, in order, as soon as it has fully exited.
        /// </summary>
        private readonly Queue<string> _codexNativePromptQueue = new Queue<string>();

        /// <summary>The session whose send loop currently owns <see cref="_codexNativePromptQueue"/>.</summary>
        private IAgentSession _codexNativeQueueOwner;

        /// <summary>
        /// Completed by the UI event bridge after the current Codex turn is fully rendered. Waiting for
        /// this prevents the next turn's activity indicator from being cleared by the previous turn's
        /// asynchronously marshalled completion event.
        /// </summary>
        private TaskCompletionSource<bool> _codexNativeTurnRendered;

        /// <summary>Queued prompts discarded by Stop, reported beside the interrupted-turn notice.</summary>
        private int _cancelledCodexNativePromptCount;

        /// <summary>
        /// Serializes native-mode start/stop transitions, mirroring the embedded terminal's
        /// <c>_terminalLifecycleSemaphore</c>. Without it two agent switches overlap: Devin's handshake
        /// takes seconds, and a switch started while it is still running used to tear down — or be torn
        /// down by — the session the other one had already published on <see cref="_agentSession"/>,
        /// leaving an orphaned agent process still raising events into the new chat.
        /// </summary>
        private readonly SemaphoreSlim _nativeLifecycleSemaphore = new SemaphoreSlim(1, 1);

        /// <summary>
        /// Monotonic ticket for native start requests. A request that finds a newer ticket after
        /// acquiring the lifecycle lock has been superseded by a later switch and skips itself, so
        /// clicking through three agents launches the last one instead of all three in turn.
        /// </summary>
        private int _nativeLaunchTicket;

        /// <summary>
        /// The mode the panel conversation moved to when its plan was approved, or null. Kept out of
        /// the settings on purpose (#181): approving a plan leaves plan mode for *this* conversation —
        /// a resumed relaunch (model/effort switch) must not start planning again — but the saved
        /// choice stays Plan mode, so Restart and new chats start planning again. Cleared by any
        /// fresh launch and by any explicit pick in the permission selector.
        /// </summary>
        private ClaudePermissionChoice? _nativePlanExitChoice;

        /// <summary>
        /// Set when the panel's plan was approved out of Plan mode: the mode the approval moved to
        /// (<see cref="_nativePlanRestoreFrom"/> — Accept edits, or Skip permissions) is for that plan
        /// only (issue #210), so the end of the turn puts <see cref="_nativePlanExitChoice"/> back to
        /// <see cref="_nativePlanRestoreChoice"/> — the mode the conversation was in before the
        /// approval, normally Plan mode again.
        /// </summary>
        private bool _nativePlanRestorePending;
        private ClaudePermissionChoice? _nativePlanRestoreChoice;
        private ClaudePermissionChoice? _nativePlanRestoreFrom;

        /// <summary>
        /// A permission pick that waits for the panel agent's plan to end (issue #193): the notice to
        /// show when it applies, and the agent session it was picked for — a relaunch or agent switch
        /// in between replaces the session, and the new one already launches with the pick.
        /// </summary>
        private string _deferredNativePermissionNotice;
        private IAgentSession _deferredNativePermissionSession;

        #endregion

        #region Native Mode State

        /// <summary>True when the chat transcript — not the embedded terminal — is driving the panel.</summary>
        private bool IsNativeModeActive
        {
            get { return _agentSession != null; }
        }

        /// <summary>
        /// True when there is an agent to hand work to at all: an embedded console window, or a native
        /// session. Anything that sends the agent something unprompted — build errors, runtime errors —
        /// must ask this instead of testing <c>terminalHandle</c> directly, because native mode has no
        /// window and a raw handle test reads as "no agent is running" for the entire mode.
        /// </summary>
        private bool IsAgentAvailable
        {
            get { return IsNativeModeActive || (terminalHandle != IntPtr.Zero && IsWindow(terminalHandle)); }
        }

        /// <summary>
        /// Whether this provider uses the Codex native-chat queue. Kept separate from the Windows
        /// provider name: Codex (WSL) uses the same one-shot native adapter and must behave identically.
        /// Scoped to the turn-footer token breakdown only — <see cref="SupportsQueuedNativeFollowUps"/>
        /// is the gate for whether follow-ups get queued at all, and covers Devin too.
        /// </summary>
        internal static bool SupportsQueuedCodexNativeChat(AiProvider? provider)
        {
            return provider == AiProvider.Codex || provider == AiProvider.CodexNative;
        }

        /// <summary>
        /// Whether this provider must have its follow-ups queued locally instead of handed straight to
        /// the live session. Codex/Cursor Agent relaunch a fresh process per turn, so a follow-up cannot
        /// be injected into a process that has already exited. Claude Code, OpenCode, Reasonix and Devin are
        /// deliberately excluded: their protocols accept a follow-up while busy without any of this
        /// bookkeeping — for Devin see <see cref="SupportsLiveNativeSteering"/>.
        /// </summary>
        internal static bool SupportsQueuedNativeFollowUps(AiProvider? provider)
        {
            return SupportsQueuedCodexNativeChat(provider);
        }

        /// <summary>
        /// Whether a follow-up typed while a turn is running should be delivered *immediately*, as
        /// steering for the work in flight, rather than held until the turn ends.
        /// <para>
        /// Devin's ACP agent accepts a second <c>session/prompt</c> mid-turn and acts on it within a few
        /// seconds — it abandons the tool loop it was running and follows the new instruction. Queueing
        /// those follow-ups locally (which is what v191.0 and earlier did) threw that away: the
        /// correction only reached the agent once the turn it was meant to redirect had already
        /// finished. <see cref="Agents.AcpSession.SendAsync"/> carries the matching adapter side.
        /// </para>
        /// </summary>
        internal static bool SupportsLiveNativeSteering(AiProvider? provider)
        {
            return provider == AiProvider.Devin || provider == AiProvider.DevinNative;
        }

        /// <summary>
        /// Whether the send path may hand the agent a prompt while a turn is already running — queued
        /// behind it, or injected into it. The submission guard is released for both, so Enter/Send stay
        /// responsive for the whole turn.
        /// </summary>
        internal static bool AcceptsNativeFollowUpsWhileBusy(AiProvider? provider)
        {
            return SupportsQueuedNativeFollowUps(provider) || SupportsLiveNativeSteering(provider);
        }

        /// <summary>
        /// Whether a provider has a structured channel this build can drive. Providers that do not are
        /// silently launched in the embedded terminal, so turning the setting on can never leave a user
        /// with a panel that does nothing.
        /// </summary>
        private static bool SupportsNativeMode(AiProvider provider)
        {
            switch (provider)
            {
                case AiProvider.ClaudeCode:
                case AiProvider.ClaudeCodeWSL:
                // These speak ACP, so one adapter drives all of them. Reasonix is deliberately
                // **not** here: its ACP adapter works (it handshakes and answers), but it is kept on
                // the embedded terminal by product decision, so nothing in this table should be read
                // as a statement about which agents *could* run natively.
                case AiProvider.OpenCode:
                case AiProvider.Devin:
                case AiProvider.DevinNative:
                case AiProvider.QwenCode:
                case AiProvider.Grok:
                // These four stream JSON but end the process with each turn, so the adapter relaunches
                // them with a resume flag. The conversation survives; the prompt cache does not.
                case AiProvider.Codex:
                case AiProvider.CodexNative:
                case AiProvider.CursorAgent:
                case AiProvider.CursorAgentNative:
                // PI speaks a protocol of its own over a persistent process.
                case AiProvider.Pi:
                // Antigravity has no event stream at all — the answer arrives in one piece.
                case AiProvider.Antigravity:
                    return true;

                default:
                    return false;
            }
        }

        #endregion

        #region Native Mode Lifecycle

        /// <summary>How a native start request ended.</summary>
        private enum NativeStartOutcome
        {
            /// <summary>The chat session is up and owns the panel.</summary>
            Started,

            /// <summary>Native mode does not apply — the caller must launch the embedded terminal.</summary>
            Declined,

            /// <summary>
            /// A later switch was requested while this one waited for the lifecycle lock. That newer
            /// request owns the outcome, so this one must touch nothing and report nothing.
            /// </summary>
            Superseded
        }

        /// <summary>
        /// Starts native mode if the setting is on and the selected provider supports it.
        /// </summary>
        /// <returns>
        /// True when the chat session took over, or when a newer switch has taken the request over —
        /// either way the caller must not launch the terminal. False means "carry on as usual": the
        /// setting is off, or this provider has no native channel.
        /// </returns>
        private async Task<bool> TryStartNativeModeAsync()
        {
            return await StartNativeModeAsync() != NativeStartOutcome.Declined;
        }

        /// <summary>
        /// The serialized entry point every native start goes through. Any session still running is
        /// ended first — switching agent from the provider menu used to start the new one straight on
        /// top of the old, which left the previous CLI alive and still subscribed to
        /// <see cref="OnAgentEventReceived"/>, so its events kept landing in the new agent's chat.
        /// </summary>
        private async Task<NativeStartOutcome> StartNativeModeAsync()
        {
            int ticket = Interlocked.Increment(ref _nativeLaunchTicket);

            // No ConfigureAwait(false): every caller reaches this from the UI thread and the start path
            // below expects to resume there, exactly as the terminal's lifecycle lock is awaited.
            await _nativeLifecycleSemaphore.WaitAsync();
            try
            {
                if (ticket != Volatile.Read(ref _nativeLaunchTicket))
                {
                    LogTerminalLaunch("Native mode: start request superseded by a newer agent switch.");
                    return NativeStartOutcome.Superseded;
                }

                await EndActiveNativeSessionAsync();

                return await StartNativeModeCoreAsync();
            }
            finally
            {
                _nativeLifecycleSemaphore.Release();
            }
        }

        /// <summary>
        /// Ends the running native session — process, event subscription and chat tab — and hands the
        /// panel slot back to the terminal. A no-op when native mode is not running.
        /// </summary>
        private async Task EndActiveNativeSessionAsync()
        {
            // _chatIsInTab too, not only a live session: a chat whose agent has already died still owns
            // its document tab, and leaving that open would read as a conversation that survived.
            if (_agentSession == null && !_chatIsInTab)
            {
                return;
            }

            await ShutdownNativeModeAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ShowNativeTranscript(false);
        }

        private async Task<NativeStartOutcome> StartNativeModeCoreAsync()
        {
            if (_settings == null || !_settings.UseNativeMode)
            {
                return NativeStartOutcome.Declined;
            }

            AiProvider provider = _settings.SelectedProvider;
            LogTerminalLaunch($"Native mode: attempting start for provider={provider}");
            if (!SupportsNativeMode(provider))
            {
                Debug.WriteLine($"Native mode: {provider} always uses the embedded terminal.");
                LogTerminalLaunch($"Native mode: {provider} always uses the embedded terminal.");

                // Reasonix gets its own wording: it *does* have a working ACP channel, so telling the
                // user it has none would be untrue — it is kept on the terminal on purpose.
                await HandOffToEmbeddedTerminalAsync(provider == AiProvider.Reasonix
                    ? L("{0} always runs in the embedded terminal.", GetProviderDisplayName(provider))
                    : L("{0} has no native chat channel — the embedded terminal was used instead.", GetProviderDisplayName(provider)));
                return NativeStartOutcome.Declined;
            }

            try
            {
                string workspace = await GetWorkspaceDirectoryAsync();
                if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
                {
                    Debug.WriteLine("Native mode: no usable workspace directory; using the embedded terminal.");
                    LogTerminalLaunch($"Native mode: no usable workspace directory (workspace='{workspace}'); using the embedded terminal.");
                    await HandOffToEmbeddedTerminalAsync(
                        L("Native mode needs an open folder or solution — the embedded terminal was used instead."));
                    return NativeStartOutcome.Declined;
                }

                // Unlike the embedded terminal path (ClaudeCodeControl.Terminal.cs), this was never
                // recorded here, so _lastWorkspaceDirectory stayed pointed at whatever directory native
                // mode had last started in — stale the moment the user changed or cleared Set Working
                // Directory. HandleWorkspaceDirectoryChangedAsync compares against that field to decide
                // whether the workspace actually changed; with it stale, the next unrelated
                // solution/project event (build, switch active file, etc.) saw a false mismatch and
                // reinitialized native mode a second time, discarding the conversation the user had just
                // started in the new directory. Diff baselining (ClaudeCodeControl.Diff.cs) and attachment
                // relative-path resolution (ClaudeCodeControl.UserInput.cs) also read this field directly,
                // so they were quietly diffing/resolving against the old directory too.
                _lastWorkspaceDirectory = NormalizeWorkspaceDirectory(workspace);

                // First start for this solution: its chat tabs from last time come back. The main chat
                // resumes its conversation through the same field a Session History resume uses, so it
                // is also replayed below; the parallel tabs follow once the main tab is up.
                List<SavedChatTab> tabsToRestore = TakeChatTabsToRestore(workspace);
                SavedChatTab restoredMainTab = await ArmDefaultChatRestoreAsync(tabsToRestore, provider, workspace);

                // Read before the session consumes it. Only a resume the *user* asked for — from the
                // Session History window — replays a transcript into the chat; the resumes a relaunch
                // does for itself (model, effort, permission, plan) go through the same field and would
                // otherwise re-render the whole conversation on every dropdown change.
                string resumeRequest = Volatile.Read(ref _pendingResumeSessionId);

                IAgentSession session = CreateAgentSession(provider, workspace);
                if (session == null)
                {
                    return NativeStartOutcome.Declined;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // Turning native mode on while a console session is live must not leave that agent
                // running invisibly behind the chat: stop the console and its idle watcher first.
                ResetAgentCompletionWatcher();
                await StopExistingTerminalAsync();
                EnsureNoConsoleAttached();

                // The chat lives in the terminal's grid slot, so a detached terminal hides it completely.
                // Bring the slot back into the panel, keeping the saved preference so the detached tab
                // returns if native mode is turned off again.
                if (_isTerminalDetached)
                {
                    await AttachTerminalAsync(preserveDetachPreference: true);
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // Publish the session before the panel swaps: ShowNativeTranscript refreshes the toolbar,
                // which asks IsNativeModeActive whether the detach control still applies.
                _nativeSessionCts = new CancellationTokenSource();
                _agentSession = session;
                session.Received += OnAgentEventReceived;
                RearmAutoPull("native agent session started");

                // A fresh launch has nothing to migrate a title from, but a rename made before the
                // first turn (still the throwaway seed id) must still survive the id being confirmed —
                // see NativeChatSessionState.MigrationSourceSessionId.
                _nativeSessionMigrationSourceId = session.SessionId;

                ShowNativeTranscript(true);
                ChatTranscript.StopRequested -= OnChatStopRequested;
                ChatTranscript.StopRequested += OnChatStopRequested;
                ChatTranscript.StopSubagentRequested -= OnChatStopSubagentRequested;
                ChatTranscript.StopSubagentRequested += OnChatStopSubagentRequested;
                ChatTranscript.InteractionResolved -= OnChatInteractionResolved;
                ChatTranscript.InteractionResolved += OnChatInteractionResolved;
                ChatTranscript.Clear();
                _runningAgents.Reset(ChatTranscript.RunningAgents);
                _pendingToolCalls.Clear();
                _streamingAssistantMessage = null;
                _streamingThinkingMessage = null;
                _lastNativeRateLimitNotice = null;
                _nativeTurnFinishConfig = null;
                _nativeTurnInFlight = false;
                ResetChatTabTopic(null);
                if (!string.IsNullOrWhiteSpace(restoredMainTab?.Title))
                {
                    _defaultAutoTitle = restoredMainTab.Title;
                }
                ChatTranscript.SetStatus(L("Starting the agent..."));

                await session.StartAsync(workspace, _nativeSessionCts.Token);

                _currentRunningProvider = provider;
                ChatTranscript.SetStatus(L("Ready."));

                // Devin (and any other ACP agent that resumes via session/load) already streamed its
                // prior conversation into the chat live, through the same Received handler a running
                // turn uses, wired up before StartAsync — there is nothing left to replay for it, and
                // reading a transcript by another route here would duplicate what is already showing.
                bool alreadyReplayedLive = (session as AcpSession)?.WasResumedFromLoad == true;

                // Native mode always lives in its own document tab: the conversation gets the full
                // editor width and its own composer, instead of the narrow panel strip. Show the tab
                // before the replay: the transcript list virtualizes, but only when it is laid out
                // in a visible scroll viewer. Replaying into the panel first meant the tab's first
                // layout realized every row of a long resumed session at once (measured: 76 seconds
                // for 72 messages); an empty visible list realizes only the rows in view.
                await ShowNativeChatTabAsync(focusComposer: false);
                HidePanelIfChatInOwnTab();

                // A resumed conversation is replayed from its transcript, because the CLI restores the
                // agent's memory without re-emitting a single message of it. Otherwise: an empty
                // transcript says nothing about what is running — the CLI's own startup banner never
                // reaches native mode, so the chat prints its own.
                if (!alreadyReplayedLive && !await TryReplayResumedTranscriptAsync(provider, workspace, resumeRequest))
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    ShowChatWelcome(workspace);
                }

                if (tabsToRestore != null)
                {
                    await RestoreParallelChatTabsAsync(tabsToRestore, workspace);
                }

                LogTerminalLaunch($"Native mode: started successfully for provider={provider}");
                return NativeStartOutcome.Started;
            }
            catch (AgentModelUnavailableException ex)
            {
                // Issue #151 round 11: the agent started fine, it just cannot run on the model that is
                // selected. Retrying native mode would land here every time, and native mode is the one
                // place the user *cannot* fix it from — the 🤖 model menu is hidden while it is active
                // (its entries drive the CLI's TUI), so the chat's own composer would be the only way
                // out. Roll back to the embedded terminal instead: the model menu is right there, and
                // the CLI prints its own "Unknown model / Available:" list into the console.
                Debug.WriteLine($"Native mode: model unavailable: {ex}");
                LogTerminalLaunch($"Native mode: provider={provider} does not offer model '{ex.ModelName}'; using the embedded terminal.");

                await HandOffToEmbeddedTerminalAsync(
                    L("{0} does not offer the model \"{1}\", so native mode could not start — the embedded terminal was used instead. Pick a different model with 🤖 (\"Configure Models...\" edits the list), then restart the agent.",
                      ex.AgentDisplayName, ex.ModelName));

                return NativeStartOutcome.Declined;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode failed to start: {ex}");
                LogTerminalLaunch($"Native mode: failed to start for provider={provider}: {ex}");

                // Never strand the user on a dead panel: tear the half-started session down and let the
                // caller fall back to the embedded terminal.
                await HandOffToEmbeddedTerminalAsync(
                    L("Native mode could not start ({0}) — the embedded terminal was used instead.", ex.Message));

                return NativeStartOutcome.Declined;
            }
        }

        /// <summary>
        /// Hands the panel back to the embedded terminal after a native start has given up, and makes
        /// sure the controls the user needs to fix whatever went wrong are on screen when it lands.
        /// <para>
        /// Issue #151 round 12: rolling back to the terminal (round 11) is only half an answer if the
        /// panel arrives without its ⚙ Settings/Agent button — that is where the model, the provider
        /// and the native-mode setting itself are changed, so a fallback without it is a dead end.
        /// Both decline paths used to inline this sequence, and both of them depended on
        /// <see cref="ShutdownNativeModeAsync"/> running to completion: a throw anywhere in there
        /// escaped the catch block it was written in, which left the panel wearing native mode's
        /// collapsed toolbar *and* denied the caller the Declined answer it needed in order to launch
        /// the terminal at all — nothing on screen, and no ⚙ to reach the settings from.
        /// </para>
        /// </summary>
        /// <param name="notice">Dismissible explanation to show once the terminal has the panel.</param>
        private async Task HandOffToEmbeddedTerminalAsync(string notice)
        {
            try
            {
                await ShutdownNativeModeAsync();
            }
            catch (Exception ex)
            {
                // A half-torn-down session is still a better outcome than a panel with nothing on it.
                Debug.WriteLine($"Native mode: teardown after a failed start threw: {ex}");
                LogTerminalLaunch($"Native mode: teardown after a failed start threw: {ex.Message}");
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                // Gives the panel slot back to the console and recomputes the toolbar, which now reads
                // IsNativeModeActive as false and so restores the whole controls row on its own.
                ShowNativeTranscript(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: handing the panel back to the terminal threw: {ex}");
            }

            // Deliberately unconditional, not a fallback for the call above having failed: this method
            // is the last thing standing between a failed native start and a panel the user cannot
            // operate, so it states the invariant outright instead of trusting the path meant to
            // produce it.
            EnsureSettingsButtonReachable();

            if (!string.IsNullOrEmpty(notice))
            {
                await ShowNativeFallbackNoticeAsync(notice);
            }
        }

        /// <summary>
        /// Forces the ⚙ Settings/Agent button — and the rows that carry it — back on screen. Only ever
        /// called from the terminal hand-off, where native mode is already down, which is exactly the
        /// state in which <see cref="RefreshToolbarLayout"/> agrees all three belong there.
        /// </summary>
        private void EnsureSettingsButtonReachable()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (ControlsRow != null) ControlsRow.Visibility = Visibility.Visible;
            if (RightButtonsRow != null) RightButtonsRow.Visibility = Visibility.Visible;
            if (MenuDropdownButton != null) MenuDropdownButton.Visibility = Visibility.Visible;

            // A Visible button inside a prompt section a few pixels tall is still unreachable, so the
            // sizing decision is re-run too: with native mode down it either Auto-sizes the section to
            // the controls row or restores a sane split, and never leaves a collapsed height in place
            // (issue #151 round 13).
            try
            {
                ApplyPromptPanelHiddenState();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: restoring the prompt section size threw: {ex}");
            }
        }

        /// <summary>
        /// Tells the user, once and dismissibly, that the panel they are looking at is the terminal and
        /// not the chat they asked for. Silence here is the worst outcome: the setting is on, so the
        /// terminal appearing looks like the setting simply did nothing.
        /// </summary>
        private async Task ShowNativeFallbackNoticeAsync(string text)
        {
            try
            {
                await ShowAgentFinishNotificationAsync(text, null, null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: could not show the fallback notice: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds the adapter for a provider. Returns null when the provider has no native channel.
        /// <paramref name="session"/> is null for the default/panel session (launch options come from
        /// the global <c>_settings</c>, exactly as before v163.0) or a parallel chat tab's own state
        /// (launch options come from that tab's own selectors instead — see
        /// <see cref="NativeChatSessionState"/>). <paramref name="resumeSessionId"/> is only consulted
        /// for a parallel tab: the default session instead consumes the shared
        /// <see cref="_pendingResumeSessionId"/> field, which a parallel tab's relaunch must never
        /// touch — stealing it would silently break whatever the panel's *next* launch was queued to
        /// resume (e.g. a pick made in the Session History window).
        /// </summary>
        private IAgentSession CreateAgentSession(AiProvider provider, string workspace,
            NativeChatSessionState session = null, string resumeSessionId = null)
        {
            // Cleared for every launch, so the Claude-only state cannot outlive a switch to another
            // agent and have a side question re-run the previous CLI.
            _nativeClaudeOptions = null;

            switch (provider)
            {
                case AiProvider.ClaudeCode:
                case AiProvider.ClaudeCodeWSL:
                    return CreateClaudeSession(provider, workspace, session, resumeSessionId);

                case AiProvider.OpenCode:
                case AiProvider.Devin:
                case AiProvider.DevinNative:
                case AiProvider.Reasonix:
                case AiProvider.QwenCode:
                case AiProvider.Grok:
                    return CreateAcpSession(provider, workspace, session, resumeSessionId);

                case AiProvider.Codex:
                case AiProvider.CodexNative:
                case AiProvider.CursorAgent:
                case AiProvider.CursorAgentNative:
                    return CreateOneShotSession(provider, workspace, session, resumeSessionId);

                case AiProvider.Pi:
                    return CreatePiSession(session);

                case AiProvider.Antigravity:
                    return CreatePrintModeSession(session);

                default:
                    return null;
            }
        }

        private IAgentSession CreateClaudeSession(AiProvider provider, string workspace,
            NativeChatSessionState session = null, string resumeSessionId = null)
        {
            bool isWsl = provider == AiProvider.ClaudeCodeWSL;

            // A plan approved earlier only holds for the conversation it was approved in: a resumed
            // relaunch keeps it, anything else starts over in the saved mode (#181). "-c" is ignored
            // by this launch (see below), so it is a fresh start too.
            string pendingResume = session != null ? resumeSessionId : Volatile.Read(ref _pendingResumeSessionId);
            if (string.IsNullOrEmpty(pendingResume) || pendingResume == "-c")
            {
                if (session != null) session.PlanExitChoice = null;
                else _nativePlanExitChoice = null;
            }

            // The one place the four flags are turned into a state, shared with the composer caption
            // and the menu checkmarks so none of them can name a different mode than the one launched.
            ClaudePermissionChoice permissionChoice = session != null
                ? GetNativeClaudePermissionChoice(session)
                : GetNativeClaudePermissionChoice(_settings?.ClaudeDangerouslySkipPermissions == true);

            var options = new ClaudeSessionOptions
            {
                UseWsl = isWsl,
                ExecutablePath = isWsl ? "claude" : ResolveNativeClaudeExecutable(),
                WslWorkingDirectory = isWsl ? ConvertToWslPath(workspace) : string.Empty,
                SessionId = Guid.NewGuid().ToString(),
                Model = session != null
                    ? GetClaudeModelArgument(session)
                    : GetClaudeModelArgument(provider),
                Effort = session != null
                    ? MapEffortArgument(session.SelectedEffortLevel)
                    : GetNativeEffortArgument(),

                // ⚙ → "Response Language..." (empty = the CLI's own settings.json decides).
                Language = _settings?.ClaudeResponseLanguage ?? string.Empty,

                DangerouslySkipPermissions = permissionChoice == ClaudePermissionChoice.SkipPermissions,
                PermissionMode = ClaudeCommandBuilder.ToPermissionMode(permissionChoice),
                AutoApproveToolsWhenSkippingPermissions = () => _settings?.AutoApproveToolsWhenSkippingPermissions == true,

                // User-supplied extra flags (Settings → CLI Paths → "Extra launch arguments").
                ExtraArguments = GetExtraLaunchArgs(provider),

                // Null unless this is a TFVC-bound solution with "Auto-checkout TFVC files" on.
                BeforeFileEdit = CreateTfvcCheckoutCallback(workspace, isWsl),

                PromptSuggestions = _settings?.PromptSuggestionsEnabled != false
            };

            // A CLI installed after Visual Studio started is missing from the PATH we inherited; the
            // terminal path solves this the same way.
            string freshPath = GetFreshPathFromRegistry();
            if (!string.IsNullOrWhiteSpace(freshPath))
            {
                options.EnvironmentOverrides["PATH"] = freshPath;
            }

            // Consume a pending resume request from the Session History window, exactly as the terminal
            // launch does — "--continue" has no stream-json equivalent, so it is ignored there. A
            // parallel tab's own resume id (set by its own relaunch, see RelaunchSessionAsync) is used
            // as-is instead, never through the shared field.
            string resumeArg = session != null ? resumeSessionId : Interlocked.Exchange(ref _pendingResumeSessionId, null);
            if (!string.IsNullOrEmpty(resumeArg) && resumeArg != "-c")
            {
                options.ResumeSessionId = resumeArg;

                // --resume keeps the conversation's own id, and --session-id is not passed alongside
                // it, so the adapter starts out with the real id instead of a throwaway seed: the tab's
                // saved title and color show before the first turn confirms it.
                options.SessionId = resumeArg;
            }

            // A chat tab reopened with the solution launches its CLI on the first prompt only.
            options.DeferLaunch = session?.DeferAgentLaunch == true;

            // A custom Anthropic-compatible endpoint (DeepSeek) is not a model the CLI recognizes, so
            // it assumes 200k unless its settings/env say otherwise. Resolve the real window here;
            // the parser gets it for the usage ring, and the child gets the settings/env values when
            // the CLI settings do not already carry them.
            ApplyClaudeContextLimits(options, workspace, isWsl);

            // Remembered so a side question can re-run the same CLI — same executable, distro, folder
            // and model as the conversation it is a side question to. Only for the default session:
            // a side question is asked from the panel's own composer, never from a parallel tab.
            if (session == null)
            {
                _nativeClaudeOptions = options;
            }

            return new ClaudeStreamJsonSession(options);
        }

        /// <summary>
        /// Applies <see cref="ClaudeContextLimits"/> to a Claude launch. Native Windows only: a WSL
        /// session reads its settings inside the distro, and the CLI's reported window is still the
        /// only value this process can verify there.
        /// </summary>
        private static void ApplyClaudeContextLimits(ClaudeSessionOptions options, string workspace, bool isWsl)
        {
            if (isWsl || options == null)
            {
                return;
            }

            try
            {
                IDictionary<string, string> cliEnvironment = ClaudeCliEnvironment.Read(workspace);

                var models = new List<string>();
                if (!string.IsNullOrWhiteSpace(options.Model))
                {
                    models.Add(options.Model);
                }

                // The selected model is usually an alias (haiku/sonnet/opus); the settings map it to
                // the real model. Include every model-valued variable so the detection does not
                // depend on which alias is selected.
                foreach (KeyValuePair<string, string> pair in cliEnvironment)
                {
                    if (pair.Key.IndexOf("MODEL", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        !string.IsNullOrWhiteSpace(pair.Value))
                    {
                        models.Add(pair.Value);
                    }
                }

                string baseUrl = cliEnvironment.TryGetValue("ANTHROPIC_BASE_URL", out string configuredBaseUrl)
                    ? configuredBaseUrl
                    : string.Empty;

                ClaudeContextLimits.Resolution limits = ClaudeContextLimits.Resolve(baseUrl, models, cliEnvironment);
                if (limits.ContextWindow <= 0)
                {
                    return;
                }

                options.ContextWindowOverride = limits.ContextWindow;

                // The CLI settings win when they set these; only fill the gap for a provider default.
                if (!limits.ContextWindowFromSettings)
                {
                    options.EnvironmentOverrides[ClaudeContextLimits.MaxContextTokensVariable] =
                        limits.ContextWindow.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                if (limits.AutoCompactWindow > 0 && !limits.AutoCompactWindowFromSettings)
                {
                    options.EnvironmentOverrides[ClaudeContextLimits.AutoCompactWindowVariable] =
                        limits.AutoCompactWindow.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Claude context limits: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds the ACP adapter. OpenCode, Devin (both flavours), Reasonix, Qwen Code and Grok speak
        /// the same protocol, so only the executable, the ACP switch (<c>acp</c> subcommand, Qwen's
        /// <c>--acp</c> flag, or Grok's <c>agent [flags] stdio</c>) and the session mode differ between them.
        /// </summary>
        private IAgentSession CreateAcpSession(AiProvider provider, string workspace,
            NativeChatSessionState session = null, string resumeSessionId = null)
        {
            bool isWsl = provider == AiProvider.Devin;
            string freshPath = GetFreshPathFromRegistry();

            string executable = ResolveNativeProviderExecutable(provider, GetAcpDefaultCommand(provider));
            if (!isWsl)
            {
                executable = ResolveExecutableOnPath(executable, freshPath);
            }

            // The Grok Build installer only updates the user PATH; fall back to its install folder
            // when the registry PATH read above did not carry it either.
            if (provider == AiProvider.Grok && executable == "grok" && File.Exists(GetGrokDefaultExecutablePath()))
            {
                executable = GetGrokDefaultExecutablePath();
            }

            var options = new AcpSessionOptions
            {
                UseWsl = isWsl,
                ExecutablePath = executable,
                AcpArgument = GetAcpSubcommand(provider, session),
                // Grok's ACP server is "grok agent [flags] stdio" and rejects any flag after stdio.
                TrailingArgument = provider == AiProvider.Grok ? "stdio" : string.Empty,
                WslWorkingDirectory = isWsl ? ConvertToWslPath(workspace) : string.Empty,
                ModeId = GetAcpModeId(provider, session),
                ModelName = GetAcpModelName(provider, session),
                ModelLaunchArgument = GetAcpModelLaunchArgument(provider, session),
                DisplayName = GetProviderDisplayName(provider),
                ExtraArguments = GetExtraLaunchArgs(provider),
                AnswerFirstRunPromptWithNo = provider == AiProvider.Reasonix,
                // Asked again after every turn, so the setting takes effect without a relaunch.
                RequestPromptSuggestion = provider == AiProvider.Grok
                    ? () => _settings?.PromptSuggestionsEnabled != false
                    : (Func<bool>)null,
                // Routed into the same terminal-launch log the console path writes to: on a Release
                // build Debug.WriteLine is gone, so this is the only way to see why an agent that
                // dies during the handshake died.
                DiagnosticLog = LogTerminalLaunch
            };

            if (!string.IsNullOrWhiteSpace(freshPath))
            {
                options.EnvironmentOverrides["PATH"] = freshPath;
            }

            // Only Devin exposes session history in this window (OpenCode/Reasonix/Qwen Code/Grok don't), so only it
            // may consume the token — the same guard CreateOneShotSession applies for Cursor.
            bool isDevin = provider == AiProvider.Devin || provider == AiProvider.DevinNative;
            if (isDevin)
            {
                string resumeArg = session != null ? resumeSessionId : Interlocked.Exchange(ref _pendingResumeSessionId, null);
                if (!string.IsNullOrWhiteSpace(resumeArg) && resumeArg != "-c")
                {
                    options.ResumeSessionId = resumeArg;
                }
            }

            return new AcpSession(options);
        }

        /// <summary>
        /// Builds the adapter for the CLIs that stream JSON but exit after every turn. Codex and Cursor
        /// Agent differ only in their wire format, which is what the protocol object supplies.
        /// </summary>
        private IAgentSession CreateOneShotSession(AiProvider provider, string workspace,
            NativeChatSessionState session = null, string resumeSessionId = null)
        {
            bool isWsl = provider == AiProvider.Codex || provider == AiProvider.CursorAgent;
            bool isCursor = provider == AiProvider.CursorAgent || provider == AiProvider.CursorAgentNative;
            string freshPath = GetFreshPathFromRegistry();

            string executable = isCursor
                ? ResolveNativeCursorExecutable(provider, isWsl, freshPath)
                : ResolveNativeProviderExecutable(provider, "codex");

            if (!isWsl && !isCursor)
            {
                executable = ResolveExecutableOnPath(executable, freshPath);
            }

            var options = new OneShotSessionOptions
            {
                UseWsl = isWsl,
                ExecutablePath = executable,
                WslWorkingDirectory = isWsl ? ConvertToWslPath(workspace) : string.Empty,
                // With nothing chosen, Cursor is asked for "auto" rather than left to its own default:
                // measured, a free plan refuses every named model, and "auto" is accepted on all plans.
                Model = session != null
                    ? ResolveOneShotModel(session.SelectedModel, isCursor)
                    : ResolveOneShotModel(GetSelectedProviderModelId(provider), isCursor),
                ReasoningEffort = isCursor
                    ? string.Empty
                    : session != null
                        ? MapCodexReasoningArgument(session.SelectedCodexReasoningLevel)
                        : GetCodexReasoningArgument(),
                SkipApprovals = session != null ? session.SkipPermissions
                    : isCursor
                        ? _settings?.CursorAgentAutoRun == true
                        : _settings?.CodexFullAuto == true,
                DisplayName = GetProviderDisplayName(provider),
                ExtraArguments = GetExtraLaunchArgs(provider)
            };

            // Session History can reopen a stored Codex thread before the first turn. Cursor's own
            // history is not exposed by this window, so it must never consume another provider's token.
            if (!isCursor)
            {
                string resumeArg = session != null ? resumeSessionId : Interlocked.Exchange(ref _pendingResumeSessionId, null);
                if (!string.IsNullOrWhiteSpace(resumeArg) && resumeArg != "-c")
                {
                    options.ResumeSessionId = resumeArg;
                }
            }

            if (!string.IsNullOrWhiteSpace(freshPath))
            {
                options.EnvironmentOverrides["PATH"] = freshPath;
            }

            IOneShotTurnProtocol protocol = isCursor
                ? (IOneShotTurnProtocol)new CursorAgentProtocol()
                : new CodexExecProtocol();

            return new OneShotResumeSession(options, protocol);
        }

        private static string ResolveOneShotModel(string selected, bool isCursor)
        {
            if (!string.IsNullOrWhiteSpace(selected)) return selected;

            return isCursor ? "auto" : string.Empty;
        }

        /// <summary>
        /// Builds the PI adapter. PI keeps one process alive like the ACP agents, but over a protocol
        /// of its own.
        /// </summary>
        private IAgentSession CreatePiSession(NativeChatSessionState session = null)
        {
            string freshPath = GetFreshPathFromRegistry();

            var options = new PiSessionOptions
            {
                ExecutablePath = ResolveExecutableOnPath(
                    ResolveNativeProviderExecutable(AiProvider.Pi, "pi"), freshPath),
                Model = session != null ? session.SelectedModel : GetSelectedProviderModelId(AiProvider.Pi),
                DisplayName = GetProviderDisplayName(AiProvider.Pi),
                ExtraArguments = GetExtraLaunchArgs(AiProvider.Pi)
            };

            if (!string.IsNullOrWhiteSpace(freshPath))
            {
                options.EnvironmentOverrides["PATH"] = freshPath;
            }

            return new PiRpcSession(options);
        }

        /// <summary>
        /// Builds the print-mode adapter for Antigravity, whose headless surface has no event stream.
        /// </summary>
        private IAgentSession CreatePrintModeSession(NativeChatSessionState session = null)
        {
            string freshPath = GetFreshPathFromRegistry();

            var options = new PrintModeSessionOptions
            {
                ExecutablePath = ResolveExecutableOnPath(
                    ResolveNativeProviderExecutable(AiProvider.Antigravity, "agy"), freshPath),
                Model = session != null ? session.SelectedModel : GetSelectedProviderModelId(AiProvider.Antigravity),
                SkipApprovals = session != null ? session.SkipPermissions : _settings?.AntigravityDangerouslySkipPermissions == true,
                DisplayName = GetProviderDisplayName(AiProvider.Antigravity),
                ExtraArguments = GetExtraLaunchArgs(AiProvider.Antigravity)
            };

            if (!string.IsNullOrWhiteSpace(freshPath))
            {
                options.EnvironmentOverrides["PATH"] = freshPath;
            }

            return new PrintModeSession(options);
        }

        /// <summary>
        /// Resolves the Cursor Agent executable as an unquoted path, mirroring the terminal's order:
        /// a user-configured path, then the native install, then PATH.
        /// </summary>
        private string ResolveNativeCursorExecutable(AiProvider provider, bool isWsl, string freshPath)
        {
            string custom = GetCustomExecutablePath(provider);
            if (!string.IsNullOrWhiteSpace(custom))
            {
                return TrimMatchingQuotes(custom.Trim());
            }

            if (isWsl)
            {
                return "cursor-agent";
            }

            string nativePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "cursor-agent", "agent.cmd");

            return File.Exists(nativePath) ? nativePath : ResolveExecutableOnPath("agent", freshPath, skipGrokFolder: true);
        }

        private static string GetAcpDefaultCommand(AiProvider provider)
        {
            switch (provider)
            {
                case AiProvider.OpenCode: return "opencode";
                case AiProvider.Reasonix: return "reasonix";
                case AiProvider.QwenCode: return "qwen";
                case AiProvider.Grok: return "grok";
                default: return "devin";
            }
        }

        /// <summary>
        /// The switch that puts the CLI into ACP mode: the <c>acp</c> subcommand for most agents, Qwen's
        /// <c>--acp</c> flag, and Grok's <c>agent</c> subcommand — which also carries Grok's
        /// <c>--always-approve</c>, because Grok publishes no ACP modes to select a yolo mode through.
        /// </summary>
        private string GetAcpSubcommand(AiProvider provider, NativeChatSessionState session = null)
        {
            switch (provider)
            {
                case AiProvider.QwenCode:
                    return "--acp";

                case AiProvider.Grok:
                    bool alwaysApprove = session != null ? session.SkipPermissions : _settings?.GrokAlwaysApprove == true;
                    return alwaysApprove ? "agent --always-approve" : "agent";

                default:
                    return "acp";
            }
        }

        /// <summary>
        /// Session mode to request after the handshake. Devin governs permissions through modes rather
        /// than through the protocol's approval channel, so its "dangerous mode" setting maps here;
        /// Qwen Code's approval modes are ACP modes too, so its "yolo mode" setting maps to "yolo".
        /// The other agents keep whatever default they ship with.
        /// </summary>
        private string GetAcpModeId(AiProvider provider, NativeChatSessionState session = null)
        {
            bool isDevin = provider == AiProvider.Devin || provider == AiProvider.DevinNative;
            bool dangerous = session != null ? session.SkipPermissions : _settings?.DevinDangerousMode == true;

            if (isDevin && dangerous)
            {
                return "bypass";
            }

            bool qwenYolo = session != null ? session.SkipPermissions : _settings?.QwenCodeYoloMode == true;
            if (provider == AiProvider.QwenCode && qwenYolo)
            {
                return "yolo";
            }

            // The mode picked in the composer's "Mode" selector (OpenCode's primary agents), so a
            // relaunch — a model switch the agent could not take live, a provider round trip — keeps
            // the agent the user chose. Devin and Qwen Code have no such selector: their modes are
            // their permission levels, driven by the Permissions selector above.
            if (!IsAcpPermissionModeProvider(provider))
            {
                string picked = session != null ? session.AcpModeId : _nativeAcpModeId;
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    return picked;
                }
            }

            return string.Empty;
        }

        /// <summary>
        /// Mode picked in the panel/default chat's "Mode" selector; the parallel tabs keep theirs in
        /// <see cref="NativeChatSessionState.AcpModeId"/>. In memory only, like the tab's other picks.
        /// </summary>
        private string _nativeAcpModeId;

        /// <summary>
        /// Agents whose ACP modes are their permission levels (Devin, Qwen Code). Those modes are set
        /// through the Permissions selector, so the composer's "Mode" selector is not shown for them.
        /// </summary>
        private static bool IsAcpPermissionModeProvider(AiProvider? provider)
        {
            return provider == AiProvider.Devin || provider == AiProvider.DevinNative || provider == AiProvider.QwenCode;
        }

        /// <summary>
        /// Model to select after the handshake, for the agents that publish a model picker there
        /// (Devin, Open Code, Qwen Code and Grok). Reasonix publishes none and takes its model at launch instead.
        /// </summary>
        private string GetAcpModelName(AiProvider provider, NativeChatSessionState session = null)
        {
            if (provider == AiProvider.Reasonix) return string.Empty;

            return session != null ? session.SelectedModel : GetSelectedProviderModelId(provider);
        }

        /// <summary>
        /// Model passed on the launch command line, for Reasonix alone — it exposes no model picker
        /// over the protocol, so the only way to choose one is <c>reasonix acp -model &lt;id&gt;</c>.
        /// The flag itself is built by <see cref="AcpCommandBuilder.BuildReasonixModelArgument"/>, which
        /// is where the reason it must be spelled <c>-model</c> and not <c>-m</c> is documented — and
        /// where the test that keeps it that way lives.
        /// </summary>
        private string GetAcpModelLaunchArgument(AiProvider provider, NativeChatSessionState session = null)
        {
            if (provider != AiProvider.Reasonix) return string.Empty;

            string model = session != null ? session.SelectedModel : GetSelectedProviderModelId(provider);
            return AcpCommandBuilder.BuildReasonixModelArgument(model);
        }

        /// <summary>
        /// Resolves a provider's executable as an unquoted path for <see cref="ProcessStartInfo"/>.
        /// <see cref="ResolveProviderExecutable"/> cannot be reused directly: it quotes for a command
        /// line, and those quotes would become part of the file name here.
        /// </summary>
        private string ResolveNativeProviderExecutable(AiProvider provider, string defaultCommand)
        {
            string custom = GetCustomExecutablePath(provider);

            return string.IsNullOrWhiteSpace(custom) ? defaultCommand : TrimMatchingQuotes(custom.Trim());
        }

        /// <summary>
        /// Expands a bare command name into a full path with its extension.
        /// <para>
        /// The terminal path can pass a bare name because a shell applies PATHEXT to it; starting a
        /// process directly cannot. "opencode" would resolve to the extensionless npm shim — a shell
        /// script, not an image — and fail to launch, so the extension has to be found here.
        /// </para>
        /// <para>
        /// <paramref name="skipGrokFolder"/> ignores Grok Build's install folder, whose agent.exe
        /// would otherwise be taken for Cursor Agent's "agent" command.
        /// </para>
        /// </summary>
        private static string ResolveExecutableOnPath(string command, string pathValue, bool skipGrokFolder = false)
        {
            if (string.IsNullOrWhiteSpace(command) ||
                command.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
                command.IndexOf(Path.AltDirectorySeparatorChar) >= 0 ||
                !string.IsNullOrEmpty(Path.GetExtension(command)))
            {
                return command;
            }

            string searchPath = string.IsNullOrWhiteSpace(pathValue)
                ? Environment.GetEnvironmentVariable("PATH")
                : pathValue;

            if (string.IsNullOrWhiteSpace(searchPath))
            {
                return command;
            }

            // Same precedence as PATHEXT: a real binary wins over an npm .cmd shim.
            string[] extensions = { ".exe", ".cmd", ".bat" };

            foreach (string directory in searchPath.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                if (skipGrokFolder && !HasNonGrokPathHit(directory.Trim().TrimEnd('\\') + "\\")) continue;

                foreach (string extension in extensions)
                {
                    try
                    {
                        string candidate = Path.Combine(directory.Trim(), command + extension);
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                    catch (ArgumentException)
                    {
                        // A malformed PATH entry (illegal characters) — skip it, do not fail the launch.
                    }
                }
            }

            return command;
        }

        /// <summary>
        /// Resolves the Windows claude executable as an unquoted path suitable for
        /// <see cref="ProcessStartInfo"/>. Mirrors the terminal's resolution order — user-configured
        /// path, native install, then PATH.
        /// </summary>
        private string ResolveNativeClaudeExecutable()
        {
            string custom = GetCustomExecutablePath(AiProvider.ClaudeCode);
            if (!string.IsNullOrWhiteSpace(custom))
            {
                return TrimMatchingQuotes(custom.Trim());
            }

            string nativePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");

            return File.Exists(nativePath)
                ? nativePath
                : ResolveExecutableOnPath("claude", GetFreshPathFromRegistry());
        }

        /// <summary>
        /// Maps a fixed model entry to the CLI alias. "OpusPlan" is an interactive-only selection
        /// with no headless equivalent, so it falls back to the CLI default. Shared by the default
        /// session and a parallel tab's own <see cref="NativeChatSessionState.SelectedClaudeModel"/>;
        /// a model picked from the CLI's own list goes on as its id instead — see
        /// <see cref="GetClaudeModelArgument(AiProvider?)"/>.
        /// </summary>
        private static string MapClaudeModelArgument(ClaudeModel model)
        {
            switch (model)
            {
                case ClaudeModel.Fable: return "fable";
                case ClaudeModel.Opus: return "opus";
                case ClaudeModel.Sonnet: return "sonnet";
                case ClaudeModel.Haiku: return "haiku";
                default: return string.Empty;
            }
        }

        /// <summary>
        /// Maps the selected effort to the CLI's <c>--effort</c> value. Every level the slider offers is
        /// accepted, including the undocumented "ultracode"; "Auto" is the extension's own "say nothing"
        /// and is the one value the CLI rejects, so it maps to the empty string.
        /// </summary>
        private string GetNativeEffortArgument()
        {
            return _settings == null ? string.Empty : MapEffortArgument(_settings.SelectedEffortLevel);
        }

        /// <summary>Pure mapping, shared with a parallel tab's own <see cref="NativeChatSessionState.SelectedEffortLevel"/>.</summary>
        private static string MapEffortArgument(EffortLevel level)
        {
            return level == EffortLevel.Auto ? string.Empty : level.ToString().ToLowerInvariant();
        }

        /// <summary>
        /// Maps the Codex reasoning selection to <c>model_reasoning_effort</c>. Default is the
        /// extension's "do not override the model" choice and therefore maps to an empty string.
        /// </summary>
        private string GetCodexReasoningArgument()
        {
            return _settings == null ? string.Empty : MapCodexReasoningArgument(_settings.SelectedCodexReasoningLevel);
        }

        /// <summary>Pure mapping, shared with a parallel tab's own <see cref="NativeChatSessionState.SelectedCodexReasoningLevel"/>.</summary>
        private static string MapCodexReasoningArgument(CodexReasoningLevel level)
        {
            return level == CodexReasoningLevel.Default ? string.Empty : level.ToString().ToLowerInvariant();
        }

        /// <summary>
        /// Ends the session and releases the child process. Safe to call when native mode is not active.
        /// </summary>
        private async Task ShutdownNativeModeAsync()
        {
            await DisposeNativeSessionAsync();

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _runningAgents.Reset(ChatTranscript?.RunningAgents);
            _pendingToolCalls.Clear();
            _streamingAssistantMessage = null;
            _streamingThinkingMessage = null;

            if (ChatTranscript != null)
            {
                ChatTranscript.StopRequested -= OnChatStopRequested;
                ChatTranscript.StopSubagentRequested -= OnChatStopSubagentRequested;
                ChatTranscript.InteractionResolved -= OnChatInteractionResolved;

                // The session already denied the underlying requests on its way out; this just stops
                // the cards claiming they are still waiting for an answer.
                ChatTranscript.AbandonPendingInteractions();

                ChatTranscript.SetBusy(false);
                ChatTranscript.SetSubagentsRunning(false);
                ChatTranscript.SetQueuedMessageCount(0);
                ChatTranscript.SetStatus(string.Empty);
            }

            // Leaving an empty chat tab behind would read as "the conversation was lost".
            CloseNativeChatTab();
        }

        /// <summary>
        /// Kills the agent process without touching the UI, so control teardown can call it directly.
        /// <para>
        /// Blocks until the process has exited — the CLI shutdown can take up to 1.5 s. Only control
        /// teardown uses this, and it runs while Visual Studio is closing, where blocking is harmless.
        /// Every path that runs while the IDE is in use must call
        /// <see cref="DisposeNativeSessionAsync"/> instead: doing that wait on the UI thread is what
        /// froze the whole IDE while a folder, solution or provider was being switched.
        /// </para>
        /// </summary>
        private void DisposeNativeSession()
        {
            IAgentSession session = DetachNativeSession();
            if (session != null)
            {
                try
                {
                    session.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Native mode: session dispose failed: {ex.Message}");
                }
            }

            DisposeNativeSessionCancellation();
        }

        /// <summary>
        /// Ends the session without blocking the UI thread.
        /// <para>
        /// The process is shut down on the thread pool and the caller awaits that before continuing,
        /// so ordering is unchanged — a replacement process still starts only after the old one is
        /// gone (the CLI self-update path depends on that) — while the IDE stays responsive during
        /// the wait.
        /// </para>
        /// </summary>
        private async Task DisposeNativeSessionAsync()
        {
            IAgentSession session = DetachNativeSession();
            if (session != null)
            {
                await Task.Run(() =>
                {
                    try
                    {
                        session.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Native mode: session dispose failed: {ex.Message}");
                    }
                });
            }

            DisposeNativeSessionCancellation();
        }

        /// <summary>
        /// Detaches the active session and clears the host-side state it owned. Must run on the UI
        /// thread: the Codex prompt queue is a plain, non-thread-safe queue that the composer also
        /// touches.
        /// </summary>
        private IAgentSession DetachNativeSession()
        {
            IAgentSession session = _agentSession;
            _agentSession = null;

            _codexNativePromptQueue.Clear();
            _cancelledCodexNativePromptCount = 0;
            _codexNativeQueueOwner = null;
            _codexNativeTurnRendered?.TrySetResult(true);
            _codexNativeTurnRendered = null;

            if (session != null)
            {
                session.Received -= OnAgentEventReceived;
            }

            return session;
        }

        private void DisposeNativeSessionCancellation()
        {
            try
            {
                if (_nativeSessionCts != null)
                {
                    _nativeSessionCts.Cancel();
                    _nativeSessionCts.Dispose();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: cancellation cleanup failed: {ex.Message}");
            }
            _nativeSessionCts = null;
        }

        /// <summary>
        /// Swaps the panel between the chat transcript and the embedded terminal. Both live in the same
        /// grid cell and only one is ever visible.
        /// </summary>
        private void ShowNativeTranscript(bool show)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (ChatTranscript == null || TerminalHost == null)
            {
                return;
            }

            // While the chat is in its own tab the panel slot is empty and collapsed, so leaving native
            // mode has to close that tab and take the transcript back before the terminal can have the
            // cell again.
            if (!show && _chatIsInTab)
            {
                CloseNativeChatTab();
            }

            ChatTranscript.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            TerminalHost.Visibility = (show || _chatIsInTab) ? Visibility.Collapsed : Visibility.Visible;

            // Font, zoom and composer height are applied here too, not only when the chat moves into
            // its tab: while the transcript is hosted in the panel nothing else would restore them.
            if (show)
            {
                ApplyChatAppearance();
            }

            // The chat shares the terminal's grid cell, so it inherits whatever the detach code did to
            // that cell: a session detached earlier leaves the group box collapsed and the slot at zero
            // minimum size, and the chat renders into nothing at all. Undo it whenever the chat takes
            // over the panel — this is the whole reason turning native mode on could show an empty
            // panel. The tab case is the opposite and stays collapsed on purpose.
            if (show && !_chatIsInTab && TerminalGroupBox != null)
            {
                TerminalGroupBox.Visibility = Visibility.Visible;
                RestoreTerminalSlotMinimumSize();
            }

            // Detach re-parents a Win32 console window into another tool window; with no console there
            // is nothing to detach, so the control is hidden. RefreshToolbarLayout owns the
            // button-versus-menu split, so it decides where the control reappears when the terminal
            // comes back — setting both to Visible here would show it twice.
            RefreshToolbarLayout();

            // "Hide prompt input box" is ignored while native mode is active (issue #151: with the
            // chat docked and the box hidden there'd be no surface left to reach the model/effort
            // selectors). Toggling native mode on/off doesn't go through ApplyLayout, so re-evaluate
            // it here instead of leaving the box in a stale state until the next layout rebuild.
            ApplyPromptPanelHiddenState();
        }

        #endregion

        #region Native Mode Send / Interrupt

        /// <summary>
        /// The single bifurcation point for every "hand this text to the agent" caller that isn't the
        /// prompt box: build errors, runtime errors, custom commands and the "On Agent Finish"
        /// follow-up. Native mode delivers it over the structured channel; otherwise it goes through
        /// the terminal exactly as before.
        /// <para>
        /// With several chat tabs open (parallel sessions), it targets whichever one the user last had
        /// focused — <see cref="ResolveFocusedNativeSessionId"/> — instead of always the first/default
        /// session, so a build error while working in a second tab lands there and not in a tab the
        /// user may not even be looking at.
        /// </para>
        /// <para>
        /// Terminal-only traffic — slash commands, CLI self-updates, the Caveman install — keeps
        /// calling <see cref="SendTextToTerminalAsync"/> directly, since none of it means anything to
        /// a structured session.
        /// </para>
        /// </summary>
        private async Task SendTextToAgentAsync(string text)
        {
            if (IsNativeModeActive)
            {
                string focusedSessionId = ResolveFocusedNativeSessionId();
                if (!string.IsNullOrEmpty(focusedSessionId))
                {
                    await SendPromptToNativeAgentAsync(text, focusedSessionId);
                    return;
                }

                await SendPromptToNativeAgentAsync(text);
                return;
            }

            await BeginPendingReviewTurnAsync(PendingReviewTerminalTurnKey);
            await SendTextToTerminalAsync(text);
        }

        /// <summary>
        /// Native-mode counterpart to <see cref="ClaudeCodeControl.InsertCodeSnippetIntoPrompt"/> for
        /// when the chat has detached to its own tab and the panel's prompt box is collapsed
        /// (issue: "Send Selection to Claude Code" landing on the hidden panel box behind the
        /// "Show Chat" button). Stages the snippet in the composer for the user to review/add to —
        /// it does not send it — mirroring the panel's insert-without-send behavior.
        /// <para>
        /// Targets whichever tab the user last focused (<see cref="ResolveFocusedNativeSessionId"/>),
        /// the same resolver <see cref="SendTextToAgentAsync"/> uses, falling back to the default
        /// session via <see cref="ShowNativeChatAsync"/> (which also recovers a closed/unshowable tab).
        /// </para>
        /// </summary>
        private async Task InsertCodeSnippetIntoNativeChatAsync(string snippetBody)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                string focusedSessionId = ResolveFocusedNativeSessionId();
                if (!string.IsNullOrEmpty(focusedSessionId))
                {
                    NativeChatSessionState session = GetSession(focusedSessionId);
                    if (session?.ChatTranscript != null)
                    {
                        BringSessionTabToFront(session);
                        session.ChatTranscript.InsertTextAtComposerCaret(
                            PrependSeparatorIfNeeded(snippetBody, session.ChatTranscript.ComposerText));
                        return;
                    }
                }

                await ShowNativeChatAsync();
                if (ChatTranscript != null)
                {
                    ChatTranscript.InsertTextAtComposerCaret(
                        PrependSeparatorIfNeeded(snippetBody, ChatTranscript.ComposerText));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error inserting code snippet into native chat: {ex.Message}");
            }
        }

        /// <summary>
        /// Delivers a prompt over the agent's structured channel and echoes it in the transcript.
        /// </summary>
        /// <summary>Sends prompt to a specific session's agent (multi-session support).</summary>
        private async Task SendPromptToNativeAgentAsync(string text, string sessionId)
        {
            var sessionState = GetSession(sessionId);
            if (sessionState?.AgentSession == null || string.IsNullOrWhiteSpace(text))
                return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Update active session
            _activeSessionId = sessionId;

            if (SupportsQueuedNativeFollowUps(sessionState.SelectedProvider))
            {
                await SendPromptToCodexNativeAsync(sessionState, text);
                return;
            }

            if (SupportsLiveNativeSteering(sessionState.SelectedProvider) && sessionState.TurnInFlight)
            {
                await SendSteeringPromptToNativeAgentAsync(sessionState, text);
                return;
            }

            await SendSinglePromptToNativeAgentAsync(sessionState, text);
        }

        private async Task SendPromptToNativeAgentAsync(string text)
        {
            IAgentSession session = _agentSession;
            if (session == null || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (SupportsQueuedNativeFollowUps(_currentRunningProvider))
            {
                await SendPromptToCodexNativeAsync(session, text);
                return;
            }

            if (SupportsLiveNativeSteering(_currentRunningProvider) && _nativeTurnInFlight)
            {
                await SendSteeringPromptToNativeAgentAsync(session, text);
                return;
            }

            await SendSinglePromptToNativeAgentAsync(session, text);
        }

        /// <summary>
        /// Fast path used by the UI send handler while a native turn is already running. It accepts the
        /// follow-up synchronously, before generic prompt preparation or its re-entrancy guard can reject
        /// the click. Attachments keep using the full preparation path so they are copied to their stable
        /// temporary locations first.
        /// <para>
        /// Codex's follow-up joins the local queue and runs as the next turn; Devin's goes out on the
        /// wire immediately, because its agent applies it to the turn already in flight.
        /// </para>
        /// </summary>
        private bool TryAcceptActiveNativeFollowUp(string text, bool hasAttachments)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (hasAttachments ||
                string.IsNullOrWhiteSpace(text) ||
                !_nativeTurnInFlight)
            {
                return false;
            }

            if (SupportsLiveNativeSteering(_currentRunningProvider))
            {
                IAgentSession session = _agentSession;
                if (session == null)
                {
                    return false;
                }

#pragma warning disable VSSDK007 // Deliberately detached: the send completes with the whole turn
                ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
                {
                    await SendSteeringPromptToNativeAgentAsync(session, text);
                }).FileAndForget("claudecode/nativemode/steer");
#pragma warning restore VSSDK007
                return true;
            }

            if (!SupportsQueuedNativeFollowUps(_currentRunningProvider) ||
                !ReferenceEquals(_codexNativeQueueOwner, _agentSession))
            {
                return false;
            }

            _codexNativePromptQueue.Enqueue(text);
            ChatTranscript.SetQueuedMessageCount(_codexNativePromptQueue.Count);
            return true;
        }

        /// <summary>
        /// Accepts Codex Native follow-ups while a turn is active and drains them sequentially. A
        /// queued call returns immediately; the call that started the loop owns it until the queue is
        /// empty or the session changes.
        /// </summary>
        private async Task SendPromptToCodexNativeAsync(IAgentSession session, string text)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!ReferenceEquals(session, _agentSession))
            {
                return;
            }

            if (_codexNativeQueueOwner != null)
            {
                _codexNativePromptQueue.Enqueue(text);
                ChatTranscript.SetQueuedMessageCount(_codexNativePromptQueue.Count);
                return;
            }

            _codexNativeQueueOwner = session;

            try
            {
                string nextPrompt = text;

                while (ReferenceEquals(session, _agentSession) &&
                       ReferenceEquals(session, _codexNativeQueueOwner))
                {
                    var turnRendered = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    _codexNativeTurnRendered = turnRendered;

                    await SendSinglePromptToNativeAgentAsync(session, nextPrompt);
                    await turnRendered.Task;
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                    if (!ReferenceEquals(session, _agentSession) ||
                        !ReferenceEquals(session, _codexNativeQueueOwner) ||
                        _codexNativePromptQueue.Count == 0)
                    {
                        break;
                    }

                    nextPrompt = _codexNativePromptQueue.Dequeue();
                    ChatTranscript.SetQueuedMessageCount(_codexNativePromptQueue.Count);
                }
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                if (ReferenceEquals(session, _codexNativeQueueOwner))
                {
                    _codexNativeQueueOwner = null;
                    _codexNativeTurnRendered = null;
                }
            }
        }

        /// <summary>
        /// The Codex follow-up queue for a chat tab's own session. The panel overload only serves
        /// <see cref="_agentSession"/>, so a prompt sent to a Codex tab used to be dropped without a
        /// trace (a GitHub Issues fix chat never received its issue). Same loop, kept on the tab's
        /// <see cref="NativeChatSessionState"/>; a relaunch (<see cref="DisposeSessionAgent"/>) or
        /// closing the tab ends it.
        /// </summary>
        private async Task SendPromptToCodexNativeAsync(NativeChatSessionState sessionState, string text)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            IAgentSession session = sessionState.AgentSession;
            if (session == null)
            {
                return;
            }

            if (sessionState.IsCodexQueueOwner)
            {
                sessionState.CodexPromptQueue.Enqueue(text);
                sessionState.ChatTranscript?.SetQueuedMessageCount(sessionState.CodexPromptQueue.Count);
                return;
            }

            sessionState.IsCodexQueueOwner = true;

            try
            {
                string nextPrompt = text;

                while (ReferenceEquals(session, sessionState.AgentSession) && sessionState.IsCodexQueueOwner)
                {
                    var turnRendered = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    sessionState.CodexTurnRendered = turnRendered;

                    await SendSinglePromptToNativeAgentAsync(sessionState, nextPrompt);
                    await turnRendered.Task;
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                    if (!ReferenceEquals(session, sessionState.AgentSession) ||
                        !sessionState.IsCodexQueueOwner ||
                        sessionState.CodexPromptQueue.Count == 0)
                    {
                        break;
                    }

                    nextPrompt = sessionState.CodexPromptQueue.Dequeue();
                    sessionState.ChatTranscript?.SetQueuedMessageCount(sessionState.CodexPromptQueue.Count);
                }
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // A relaunch has already reset these, and the agent that replaced this one may own a
                // loop of its own by now.
                if (ReferenceEquals(session, sessionState.AgentSession))
                {
                    sessionState.IsCodexQueueOwner = false;
                    sessionState.CodexTurnRendered = null;
                }
            }
        }

        /// <summary>Runs one native turn and echoes its prompt in the transcript.</summary>
        /// <summary>Sends a prompt to a session-specific agent (multi-session support).</summary>
        private async Task SendSinglePromptToNativeAgentAsync(NativeChatSessionState sessionState, string text)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (sessionState?.ChatTranscript == null || sessionState.AgentSession == null)
                return;

            var userMessage = new ChatMessageViewModel(ChatMessageKind.User) { Text = text.TrimEnd() };
            userMessage.Complete();
            sessionState.ChatTranscript.Messages.Add(userMessage);

            // Sending is an explicit "show me the answer" request: re-arm following even when the
            // reader had scrolled up, or the new prompt and its reply stream below the viewport.
            sessionState.ChatTranscript.ScrollToLatest();

            sessionState.StreamingAssistantMessage = null;
            sessionState.StreamingThinkingMessage = null;

            sessionState.TurnOutputTokens = 0;
            sessionState.TurnInputTokens = 0;
            sessionState.TurnInFlight = true;
            SetChatTabStatus(sessionState, ChatTabStatus.Working);
            BeginAutoChatTitle(sessionState, sessionState.SelectedProvider, text);

            sessionState.ChatTranscript.BeginActivity();
            sessionState.ChatTranscript.SetBusy(sessionState.AgentSession.SupportsInterrupt);

            sessionState.TurnStartedUtc = DateTime.UtcNow;
            sessionState.TurnFinishConfig = _suppressNextNativeAgentFinish ? null : GetEffectiveAgentFinish();
            if (sessionState.TurnFinishConfig != null && !string.IsNullOrEmpty(sessionState.WorkspaceOverride))
            {
                // A GitHub issue tab runs in its own worktree, but the configured actions (build, run,
                // commit & push, ...) target the open solution — keep only the sound and the info bar.
                sessionState.TurnFinishConfig = NotifyOnlyAgentFinish(sessionState.TurnFinishConfig);
            }
            _suppressNextNativeAgentFinish = false;

            // "Track agent changes for review": snapshot before the agent can write anything
            IAgentSession reviewKey = sessionState.AgentSession;
            await BeginPendingReviewTurnAsync(reviewKey);

            try
            {
                await sessionState.AgentSession.SendAsync(text, sessionState.SessionCts?.Token ?? CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: send failed: {ex}");
                EndPendingReviewTurn(reviewKey);
                AddNativeMessageToSession(sessionState, ChatMessageKind.Error, DescribeNativeSendFailure(ex));
                sessionState.TurnInFlight = false;
                SetChatTabStatus(sessionState, ChatTabStatus.Error);
                sessionState.ChatTranscript.EndActivity(string.Empty);
                sessionState.ChatTranscript.SetStatus(string.Empty);
                sessionState.ChatTranscript.SetBusy(false);
            }
        }

        /// <summary>
        /// The "On Agent Finish" config with its action dropped: the sound and the info bar still
        /// fire, the build/run/commit action does not. Null in, null out.
        /// </summary>
        private static AgentFinishConfig NotifyOnlyAgentFinish(AgentFinishConfig full)
        {
            if (full == null)
                return null;

            return new AgentFinishConfig
            {
                Enabled = full.Enabled,
                PlaySound = full.PlaySound,
                PlayQuestionSound = full.PlayQuestionSound,
                ShowToast = full.ShowToast,
                IdleSeconds = full.IdleSeconds,
                Action = AgentFinishActionType.None
            };
        }

        /// <summary>
        /// A turn the agent started on its own (<see cref="AgentEventKind.TurnStarted"/>): Claude Code
        /// resuming once its background tasks finish, after the previous turn already printed "Done".
        /// Puts the tab back to running — clock, token count, Stop, tab glyph — so the end of this turn
        /// gets its own footer. Its finish only notifies: nobody asked for it, so a configured build or
        /// commit should not run off it. Not tracked for review — the snapshot could not precede the
        /// agent's first write.
        /// </summary>
        private void BeginUnpromptedNativeTurn()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_nativeTurnInFlight || ChatTranscript == null || _agentSession == null)
                return;

            _nativeTurnOutputTokens = 0;
            _nativeTurnInputTokens = 0;
            _nativeTurnInFlight = true;
            SetChatTabStatus(null, ChatTabStatus.Working);

            ChatTranscript.BeginActivity();
            ChatTranscript.SetBusy(_agentSession.SupportsInterrupt);

            _nativeTurnStartedUtc = DateTime.UtcNow;
            _nativeTurnFinishConfig = NotifyOnlyAgentFinish(GetEffectiveAgentFinish());
        }

        /// <summary>Per-tab counterpart of <see cref="BeginUnpromptedNativeTurn"/>.</summary>
        private void BeginUnpromptedNativeTurnForSession(NativeChatSessionState session)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (session.TurnInFlight || session.ChatTranscript == null || session.AgentSession == null)
                return;

            session.TurnOutputTokens = 0;
            session.TurnInputTokens = 0;
            session.TurnInFlight = true;
            SetChatTabStatus(session, ChatTabStatus.Working);

            session.ChatTranscript.BeginActivity();
            session.ChatTranscript.SetBusy(session.AgentSession.SupportsInterrupt);

            session.TurnStartedUtc = DateTime.UtcNow;
            session.TurnFinishConfig = NotifyOnlyAgentFinish(GetEffectiveAgentFinish());
        }

        private async Task SendSinglePromptToNativeAgentAsync(IAgentSession session, string text)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!ReferenceEquals(session, _agentSession))
            {
                return;
            }

            var userMessage = new ChatMessageViewModel(ChatMessageKind.User) { Text = text.TrimEnd() };
            userMessage.Complete();
            ChatTranscript.Messages.Add(userMessage);

            // Sending is an explicit "show me the answer" request: re-arm following even when the
            // reader had scrolled up, or the new prompt and its reply stream below the viewport.
            ChatTranscript.ScrollToLatest();

            _streamingAssistantMessage = null;
            _streamingThinkingMessage = null;

            _nativeTurnOutputTokens = 0;
            _nativeTurnInputTokens = 0;
            _nativeTurnInFlight = true;
            SetChatTabStatus(null, ChatTabStatus.Working);
            BeginAutoChatTitle(null, GetActiveOrSelectedProvider(), text);

            // A spinner and a running clock rather than a motionless "Working...": on a twenty-minute
            // turn there is otherwise no way to tell progress from a hang.
            ChatTranscript.BeginActivity();
            ChatTranscript.SetBusy(session.SupportsInterrupt);

            // "On Agent Finish" replacement for the console-idle watcher: capture the same config the
            // watcher would have been armed with, and let the protocol's end-of-turn event fire it.
            _nativeTurnStartedUtc = DateTime.UtcNow;
            _nativeTurnFinishConfig = _suppressNextNativeAgentFinish ? null : GetEffectiveAgentFinish();
            _suppressNextNativeAgentFinish = false;

            // "Track agent changes for review": snapshot before the agent can write anything
            await BeginPendingReviewTurnAsync(session);

            try
            {
                await session.SendAsync(text, _nativeSessionCts != null
                    ? _nativeSessionCts.Token
                    : CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: send failed: {ex}");
                EndPendingReviewTurn(session);
                AddNativeMessage(ChatMessageKind.Error, DescribeNativeSendFailure(ex));
                _nativeTurnInFlight = false;
                SetChatTabStatus(null, ChatTabStatus.Error);
                ChatTranscript.EndActivity(string.Empty);
                ChatTranscript.SetStatus(string.Empty);
                ChatTranscript.SetBusy(false);
            }
        }

        /// <summary>
        /// Hands the agent a prompt *during* a turn that is already running, as steering for the work in
        /// flight — the Devin/ACP path behind <see cref="SupportsLiveNativeSteering"/>.
        /// <para>
        /// Deliberately not <see cref="SendSinglePromptToNativeAgentAsync(IAgentSession, string)"/>: none
        /// of the turn bookkeeping may be redone here. Restarting the activity clock would reset the
        /// elapsed time the user is watching, and re-capturing the "On Agent Finish" config would arm a
        /// second notification for a turn that still ends exactly once. All this does is echo the message
        /// and put it on the wire; the original send is still awaiting the same turn's completion and
        /// keeps owning the footer, the clock and the finish action.
        /// </para>
        /// </summary>
        private async Task SendSteeringPromptToNativeAgentAsync(IAgentSession session, string text)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!ReferenceEquals(session, _agentSession))
            {
                return;
            }

            var userMessage = new ChatMessageViewModel(ChatMessageKind.User) { Text = text.TrimEnd() };
            userMessage.Complete();
            ChatTranscript.Messages.Add(userMessage);

            // Sending is an explicit "show me the answer" request: re-arm following even when the
            // reader had scrolled up, or the new prompt and its reply stream below the viewport.
            ChatTranscript.ScrollToLatest();

            // Closes the bubbles the agent was streaming into, so whatever it says after being steered
            // starts a new row *below* the message that steered it instead of being appended above it.
            _streamingAssistantMessage = null;
            _streamingThinkingMessage = null;

            try
            {
                await session.SendAsync(text, _nativeSessionCts != null
                    ? _nativeSessionCts.Token
                    : CancellationToken.None);
            }
            catch (Exception ex)
            {
                // No turn teardown here either: the send that started the turn owns that, and it fails
                // on the same fault when the session is really gone.
                Debug.WriteLine($"Native mode: steering send failed: {ex}");
                AddNativeMessage(ChatMessageKind.Error, DescribeNativeSendFailure(ex));
            }
        }

        /// <summary>Steering send for a chat tab's own session. See the panel overload for the rationale.</summary>
        private async Task SendSteeringPromptToNativeAgentAsync(NativeChatSessionState sessionState, string text)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (sessionState?.ChatTranscript == null || sessionState.AgentSession == null)
                return;

            var userMessage = new ChatMessageViewModel(ChatMessageKind.User) { Text = text.TrimEnd() };
            userMessage.Complete();
            sessionState.ChatTranscript.Messages.Add(userMessage);

            // Sending is an explicit "show me the answer" request: re-arm following even when the
            // reader had scrolled up, or the new prompt and its reply stream below the viewport.
            sessionState.ChatTranscript.ScrollToLatest();

            sessionState.StreamingAssistantMessage = null;
            sessionState.StreamingThinkingMessage = null;

            try
            {
                await sessionState.AgentSession.SendAsync(
                    text, sessionState.SessionCts?.Token ?? CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: steering send failed: {ex}");
                AddNativeMessageToSession(sessionState, ChatMessageKind.Error, DescribeNativeSendFailure(ex));
            }
        }

        /// <summary>
        /// A missing CLI already carries the whole explanation (what to install, where to set the path);
        /// anything else gets the generic prefix.
        /// </summary>
        private static string DescribeNativeSendFailure(Exception ex)
        {
            return ex is AgentCliNotFoundException
                ? ex.Message
                : L("The prompt could not be delivered: {0}", ex.Message);
        }

        /// <summary>Longest a side question is given before its process is killed.</summary>
        private const int SideQuestionTimeoutMs = 180000;

        /// <summary>
        /// Answers a <c>/btw</c> side question out of band. A second, short-lived CLI is launched with
        /// <c>--resume &lt;id&gt; --fork-session</c>: it reads the whole conversation for context but
        /// writes to a forked session id, so the live session's transcript is untouched and the turn in
        /// flight — if there is one — carries on unaware. That is what the command means in the TUI, and
        /// what the headless CLI refuses to do itself ("/btw isn't available in this environment").
        /// <para>
        /// Plain <c>--print</c>, so the answer is just text on stdout. None of the turn bookkeeping runs:
        /// no busy state, no activity clock, no "On Agent Finish" — a side question is not a turn.
        /// </para>
        /// </summary>
        private async Task AskSideQuestionAsync(string question)
        {
            ClaudeSessionOptions options = _nativeClaudeOptions;
            IAgentSession session = _agentSession;

            if (options == null || session == null || string.IsNullOrWhiteSpace(question))
            {
                return;
            }

            string workspace = await GetWorkspaceDirectoryAsync();

            var hostOptions = new JsonLineProcessOptions
            {
                FileName = ClaudeCommandBuilder.GetFileName(options),
                Arguments = ClaudeCommandBuilder.GetSideQuestionArguments(options, session.ResumableSessionId),
                WorkingDirectory = workspace
            };

            foreach (KeyValuePair<string, string> pair in options.EnvironmentOverrides)
            {
                hostOptions.EnvironmentOverrides[pair.Key] = pair.Value;
            }

            var answer = new StringBuilder();
            var stderr = new StringBuilder();
            var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            var host = new JsonLineProcessHost(hostOptions);

            EventHandler<string> onLine = delegate (object s, string line) { lock (answer) { answer.AppendLine(line); } };
            EventHandler<string> onError = delegate (object s, string line) { lock (stderr) { stderr.AppendLine(line); } };
            EventHandler<int> onExited = delegate (object s, int code) { exited.TrySetResult(code); };

            host.LineReceived += onLine;
            host.ErrorLineReceived += onError;
            host.Exited += onExited;

            try
            {
                await host.StartAsync(CancellationToken.None);

                // Over stdin, like the one-shot adapters: nothing to escape onto a command line and no
                // length limit. EOF is what tells the CLI the prompt is complete.
                await host.WriteLineAsync(question, CancellationToken.None);
                host.CloseInput();

                Task completed = await Task.WhenAny(exited.Task, Task.Delay(SideQuestionTimeoutMs));
                if (completed != exited.Task)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    AddNativeMessage(ChatMessageKind.Error, L("The side question timed out."));
                    return;
                }

                await host.WaitForOutputDrainAsync(2000);

                string text;
                lock (answer) { text = answer.ToString().Trim(); }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                if (text.Length > 0)
                {
                    AddNativeMessage(ChatMessageKind.Assistant, text);
                }
                else
                {
                    string detail;
                    lock (stderr) { detail = stderr.ToString().Trim(); }

                    AddNativeMessage(ChatMessageKind.Error, string.IsNullOrEmpty(detail)
                        ? L("The side question returned nothing.")
                        : L("The side question failed: {0}", detail));
                }

                ChatTranscript.ScrollToEndIfFollowing();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Side question failed: {ex}");

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                AddNativeMessage(ChatMessageKind.Error, L("The side question failed: {0}", ex.Message));
            }
            finally
            {
                host.LineReceived -= onLine;
                host.ErrorLineReceived -= onError;
                host.Exited -= onExited;

                try
                {
                    host.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Side question: host dispose failed: {ex.Message}");
                }
            }
        }

#pragma warning disable VSTHRD100 // Async void is required by the UI event signature
        private async void OnChatStopRequested(object sender, EventArgs e)
#pragma warning restore VSTHRD100
        {
            // The transcript that raised it identifies the session, so Esc/Stop in a tab interrupts
            // that tab's agent instead of the panel's.
            string owningSessionId = FindSessionByTranscript(sender as ChatTranscriptView)?.SessionId;

            if (owningSessionId != null)
            {
                await InterruptNativeAgentAsync(owningSessionId);
                return;
            }

            await InterruptNativeAgentAsync();
        }

        /// <summary>The parallel session a transcript belongs to; null for the panel's own chat.</summary>
        private NativeChatSessionState FindSessionByTranscript(ChatTranscriptView transcript)
        {
            if (transcript == null)
            {
                return null;
            }

            lock (_sessionLock)
            {
                return _nativeSessions.Values.FirstOrDefault(state => ReferenceEquals(state.ChatTranscript, transcript));
            }
        }

        /// <summary>Aborts the turn in flight for a specific session.</summary>
        private async Task InterruptNativeAgentAsync(string sessionId)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var sessionState = GetSession(sessionId);
            if (sessionState?.AgentSession == null || !sessionState.AgentSession.SupportsInterrupt)
                return;

            if (!sessionState.AgentSession.IsBusy)
            {
                await StopIdleSubagentsAsync(sessionState.AgentSession, sessionState.RunningAgents, sessionState.SessionCts);
                return;
            }

            try
            {
                if (SupportsQueuedNativeFollowUps(sessionState.SelectedProvider))
                {
                    sessionState.CancelledCodexPromptCount += ClearQueuedCodexNativePrompts(sessionState);
                }

                sessionState.ChatTranscript.SetBusy(false);
                sessionState.ChatTranscript.SetActivityLabel(L("Stopping..."));

                await sessionState.AgentSession.InterruptAsync(sessionState.SessionCts?.Token ?? CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: interrupt failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Aborts the turn in flight. The Claude adapter relaunches itself transparently afterwards.
        /// </summary>
        private async Task InterruptNativeAgentAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            IAgentSession session = _agentSession;
            if (session == null || !session.SupportsInterrupt)
            {
                return;
            }

            if (!session.IsBusy)
            {
                await StopIdleSubagentsAsync(session, _runningAgents, _nativeSessionCts);
                return;
            }

            try
            {
                if (SupportsQueuedNativeFollowUps(_currentRunningProvider))
                {
                    _cancelledCodexNativePromptCount += ClearQueuedCodexNativePrompts();
                }

                ChatTranscript.SetBusy(false);
                ChatTranscript.SetActivityLabel(L("Stopping..."));

                await session.InterruptAsync(_nativeSessionCts != null
                    ? _nativeSessionCts.Token
                    : CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: interrupt failed: {ex.Message}");
            }
        }

        /// <summary>Removes follow-ups that have not started and returns how many were discarded.</summary>
        private int ClearQueuedCodexNativePrompts()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            int count = _codexNativePromptQueue.Count;
            _codexNativePromptQueue.Clear();
            ChatTranscript?.SetQueuedMessageCount(0);
            return count;
        }

        /// <summary>Removes a chat tab's follow-ups that have not started and returns how many were discarded.</summary>
        private int ClearQueuedCodexNativePrompts(NativeChatSessionState sessionState)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            int count = sessionState.CodexPromptQueue.Count;
            sessionState.CodexPromptQueue.Clear();
            sessionState.ChatTranscript?.SetQueuedMessageCount(0);
            return count;
        }

        #endregion

        #region Native Mode Event Bridge

        /// <summary>
        /// Receives adapter events on a background thread and hands them to the UI thread.
        /// </summary>
        private void OnAgentEventReceived(object sender, AgentEvent agentEvent)
        {
            if (agentEvent == null || !ReferenceEquals(sender, _agentSession))
            {
                return;
            }

            // Enqueue-then-maybe-start instead of spawning an independent RunAsync per event: see the
            // ordering rationale on _pendingAgentEvents. Only the caller that flips the flag from 0 to 1
            // starts a drain loop; every other concurrent caller just leaves its event for that loop to
            // pick up, so at most one loop ever owns the queue.
            _pendingAgentEvents.Enqueue(new KeyValuePair<IAgentSession, AgentEvent>((IAgentSession)sender, agentEvent));
            if (Interlocked.CompareExchange(ref _agentEventPumpRunning, 1, 0) != 0)
            {
                return;
            }

#pragma warning disable VSSDK007, VSTHRD110 // Intentionally fire-and-forget; events arrive on the reader thread
            ThreadHelper.JoinableTaskFactory.RunAsync(DrainAgentEventQueueAsync).FileAndForget("claudecode/nativemode/event");
#pragma warning restore VSSDK007, VSTHRD110
        }

        /// <summary>
        /// Applies queued default-session events strictly in arrival order, one drain loop at a time.
        /// Re-arms itself if an event was enqueued in the narrow window between the loop emptying the
        /// queue and releasing <see cref="_agentEventPumpRunning"/>.
        /// </summary>
        private async Task DrainAgentEventQueueAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                while (_pendingAgentEvents.TryDequeue(out KeyValuePair<IAgentSession, AgentEvent> queued))
                {
                    // Queued by a process that has since been relaunched or replaced (a permission/model
                    // switch mid-reply): rendering it now would split the old reply around the restart
                    // notice ("T" / notice / "enía dos archivos").
                    if (!ReferenceEquals(queued.Key, _agentSession))
                        continue;

                    AgentEvent agentEvent = queued.Value;
                    try
                    {
                        ApplyAgentEvent(agentEvent);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Native mode: failed to render {agentEvent.Kind}: {ex}");
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _agentEventPumpRunning, 0);

                if (!_pendingAgentEvents.IsEmpty && Interlocked.CompareExchange(ref _agentEventPumpRunning, 1, 0) == 0)
                {
#pragma warning disable VSSDK007, VSTHRD110
                    ThreadHelper.JoinableTaskFactory.RunAsync(DrainAgentEventQueueAsync).FileAndForget("claudecode/nativemode/event");
#pragma warning restore VSSDK007, VSTHRD110
                }
            }
        }

        /// <summary>Processes an event for a specific session (multi-session event routing).</summary>
        private void ApplyAgentEventToSession(string sessionId, NativeChatSessionState session, AgentEvent agentEvent)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (session == null)
                return;

            // Process based on event kind
            switch (agentEvent.Kind)
            {
                case AgentEventKind.SessionStarted:
                    RememberAnnouncedSlashCommands(agentEvent.SlashCommands);
                    // Every tab refreshes its own caption/label: the saved title only becomes known once
                    // the agent reports its session id, and each session has a different one. Migrate
                    // first, so a relaunch's re-keyed title/color is what UpdateSessionTabCaption reads.
                    if (!string.IsNullOrEmpty(session.MigrationSourceSessionId) && !string.IsNullOrEmpty(agentEvent.SessionId))
                    {
                        MigrateSessionTitleAndColor(session.MigrationSourceSessionId, agentEvent.SessionId);
                        session.MigrationSourceSessionId = null;
                    }
                    UpdateSessionTabCaption(session);
                    SyncClaudeTranscript(session.SelectedProvider, agentEvent.SessionId ?? session.AgentSession?.SessionId,
                        agentEvent.Kind, () => UpdateSessionTabCaption(session));
                    RecordOpenChatTabs();
                    // An ACP agent's modes (OpenCode's primary agents) are only known once it is up.
                    if (session.AgentSession is AcpSession)
                        UpdateChatComposerState(session);
                    break;

                case AgentEventKind.AssistantText:
                    {
                        ApplyClaudeColorNotice(session.AgentSession?.SessionId, agentEvent.Text);
                        var msg = session.StreamingAssistantMessage;
                        AppendStreamingTextForSession(session, ref msg, ChatMessageKind.Assistant, agentEvent.Text, null);
                        session.StreamingAssistantMessage = msg;
                    }
                    break;

                case AgentEventKind.Thinking:
                    {
                        var msg = session.StreamingThinkingMessage;
                        AppendStreamingTextForSession(session, ref msg, ChatMessageKind.Thinking, agentEvent.Text, L("Thinking"));
                        session.StreamingThinkingMessage = msg;
                    }
                    break;

                case AgentEventKind.ToolCallStarted:
                    AddToolCallMessageToSession(session, agentEvent);
                    break;

                case AgentEventKind.ToolCallCompleted:
                    CompleteToolCallMessageForSession(session, agentEvent);
                    break;

                case AgentEventKind.SubagentStarted:
                case AgentEventKind.SubagentProgress:
                case AgentEventKind.SubagentCompleted:
                    ApplySubagentEvent(agentEvent, session.RunningAgents, session.ChatTranscript, session.PendingToolCalls);
                    break;

                case AgentEventKind.PermissionRequested:
                    ShowNativePermissionDialogForSession(session, agentEvent.PermissionRequest);
                    break;

                case AgentEventKind.InteractionRequested:
                    ShowNativeInteractionForSession(session, agentEvent.Interaction);
                    break;

                case AgentEventKind.UsageUpdated:
                    ApplyNativeLiveUsageForSession(session, agentEvent.Usage);
                    break;

                case AgentEventKind.RateLimitUpdated:
                    ApplyNativeRateLimitForSession(session, agentEvent.RateLimit);
                    break;

                case AgentEventKind.SessionError:
                    AddNativeMessageToSession(session, ChatMessageKind.Error, agentEvent.Text);
                    SetChatTabStatus(session, ChatTabStatus.Error);
                    break;

                case AgentEventKind.PromptSuggested:
                    // Late: the user already sent something else, so the suggestion answers the past.
                    if (!session.TurnInFlight && session.ChatTranscript != null)
                        session.ChatTranscript.PromptSuggestion = agentEvent.Text;
                    break;

                case AgentEventKind.TurnStarted:
                    BeginUnpromptedNativeTurnForSession(session);
                    break;

                case AgentEventKind.TurnCompleted:
                    try
                    {
                        CompleteNativeTurnForSession(session, agentEvent);
                    }
                    finally
                    {
                        session.CodexTurnRendered?.TrySetResult(true);
                    }
                    SaveAutoSessionName(session, writeTranscript: false);
                    SyncClaudeTranscript(session.SelectedProvider, session.AgentSession?.SessionId, agentEvent.Kind, null);
                    break;
            }
        }

        private void ApplyAgentEvent(AgentEvent agentEvent)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            switch (agentEvent.Kind)
            {
                case AgentEventKind.SessionStarted:
                    RememberAnnouncedSlashCommands(agentEvent.SlashCommands);
                    // Re-announced at the start of every turn — never treat it as a new conversation.
                    // Refreshed here (cheap, idempotent) so a resumed session's saved title shows up in
                    // the header above the transcript as soon as its id is known, not only after an
                    // explicit rename. Migrate first — see _nativeSessionMigrationSourceId.
                    if (!string.IsNullOrEmpty(_nativeSessionMigrationSourceId) && !string.IsNullOrEmpty(agentEvent.SessionId))
                    {
                        MigrateSessionTitleAndColor(_nativeSessionMigrationSourceId, agentEvent.SessionId);
                        _nativeSessionMigrationSourceId = null;
                    }
                    UpdateChatTabCaption();
                    SyncClaudeTranscript(_currentRunningProvider ?? _settings.SelectedProvider,
                        agentEvent.SessionId ?? _agentSession?.SessionId, agentEvent.Kind, UpdateChatTabCaption);
                    RecordOpenChatTabs();
                    // An ACP agent's modes (OpenCode's primary agents) are only known once it is up.
                    if (_agentSession is AcpSession)
                        UpdateChatComposerState();
                    break;

                case AgentEventKind.AssistantText:
                    ApplyClaudeColorNotice(_agentSession?.SessionId, agentEvent.Text);
                    AppendStreamingText(ref _streamingAssistantMessage, ChatMessageKind.Assistant, agentEvent.Text, null);
                    break;

                case AgentEventKind.Thinking:
                    AppendStreamingText(ref _streamingThinkingMessage, ChatMessageKind.Thinking, agentEvent.Text, L("Thinking"));
                    break;

                case AgentEventKind.ToolCallStarted:
                    AddToolCallMessage(agentEvent);
                    break;

                case AgentEventKind.ToolCallCompleted:
                    CompleteToolCallMessage(agentEvent);
                    break;

                case AgentEventKind.SubagentStarted:
                case AgentEventKind.SubagentProgress:
                case AgentEventKind.SubagentCompleted:
                    ApplySubagentEvent(agentEvent, _runningAgents, ChatTranscript, _pendingToolCalls);
                    break;

                case AgentEventKind.PermissionRequested:
                    ShowNativePermissionDialog(agentEvent.PermissionRequest);
                    break;

                case AgentEventKind.InteractionRequested:
                    ShowNativeInteraction(agentEvent.Interaction);
                    break;

                case AgentEventKind.UsageUpdated:
                    ApplyNativeLiveUsage(agentEvent.Usage);
                    break;

                case AgentEventKind.RateLimitUpdated:
                    ApplyNativeRateLimit(agentEvent.RateLimit);
                    break;

                case AgentEventKind.SessionError:
                    AddNativeMessage(ChatMessageKind.Error, agentEvent.Text);
                    SetChatTabStatus(null, ChatTabStatus.Error);
                    break;

                case AgentEventKind.PromptSuggested:
                    if (!_nativeTurnInFlight && ChatTranscript != null)
                        ChatTranscript.PromptSuggestion = agentEvent.Text;
                    break;

                case AgentEventKind.TurnStarted:
                    BeginUnpromptedNativeTurn();
                    break;

                case AgentEventKind.TurnCompleted:
                    try
                    {
                        CompleteNativeTurn(agentEvent);
                    }
                    finally
                    {
                        _codexNativeTurnRendered?.TrySetResult(true);
                    }
                    SaveAutoSessionName(null, writeTranscript: false);
                    SyncClaudeTranscript(_currentRunningProvider ?? _settings.SelectedProvider,
                        _agentSession?.SessionId, agentEvent.Kind, null);
                    break;
            }
        }

        /// <summary>
        /// Keeps a Claude Code native session in step with the CLI (issue #170): when the session
        /// starts, a name given to it in the CLI is picked up for the tab; after each turn, the
        /// transcript is made visible to the CLI's /resume picker. Background, best-effort, and a
        /// no-op for every other provider.
        /// </summary>
        private void SyncClaudeTranscript(AiProvider provider, string sessionId, AgentEventKind kind, Action refreshCaption)
        {
            if (!IsClaudeCodeSessionHistoryProvider(provider) || string.IsNullOrEmpty(sessionId)) return;

            if (kind == AgentEventKind.SessionStarted)
            {
                StartSessionHistoryTask(() => AdoptClaudeTranscriptTitleAsync(provider, sessionId, refreshCaption),
                    "claudecode/nativemode/adopttitle");
            }
            else if (kind == AgentEventKind.TurnCompleted)
            {
                StartSessionHistoryTask(() => MakeNativeSessionResumableInCliAsync(provider, sessionId),
                    "claudecode/nativemode/resumevisible");
                StartSessionHistoryTask(() => KeepClaudeTitleInTranscriptAsync(provider, sessionId),
                    "claudecode/nativemode/keeptitle");
            }
        }

        /// <summary>
        /// Appends a streamed chunk, opening a row on the first one. Passing the field by reference
        /// keeps the "current row" bookkeeping in one place for both text and thinking.
        /// </summary>
        private void AppendStreamingText(ref ChatMessageViewModel target, ChatMessageKind kind, string text, string header)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            if (target == null)
            {
                target = new ChatMessageViewModel(kind) { IsStreaming = true, Header = header ?? string.Empty };
                ChatTranscript.Messages.Add(target);
            }

            target.Append(text);
        }

        /// <summary>
        /// Characters of a tool result kept in the transcript. A whole-file Read or a verbose test run
        /// otherwise puts hundreds of kilobytes into a text box and stalls the layout for seconds.
        /// </summary>
        private const int MaxToolResultLength = 20000;

        private void AddToolCallMessage(AgentEvent agentEvent)
        {
            // A new tool call means the assistant's current sentence is finished; close it so the tool
            // row does not end up above still-growing text.
            FinishStreamingMessages();

            ChatMessageViewModel message = BuildToolCallMessage(agentEvent, deferDiff: false);

            if (!_runningAgents.TryHold(message, ChatTranscript.RunningAgents))
            {
                ChatTranscript.Messages.Add(message);
            }

            if (!string.IsNullOrEmpty(agentEvent.ToolCallId))
            {
                _pendingToolCalls[agentEvent.ToolCallId] = message;
            }
        }

        /// <summary>
        /// The running tool card for a tool call, shared by the default session, the parallel tabs and
        /// a replayed transcript. Collapsed, the row is one line — so that line has to say what the
        /// tool did and to what, not just "Edit". The presenter turns the raw payload into that line
        /// plus, for the editing tools, the diff shown when the row is opened; <paramref name="deferDiff"/>
        /// leaves that diff (and the change-count badge) until the card is first opened.
        /// </summary>
        private static ChatMessageViewModel BuildToolCallMessage(AgentEvent agentEvent, bool deferDiff)
        {
            ChatToolPresentation presentation = ChatToolPresenter.Describe(
                agentEvent.ToolName, agentEvent.ToolInputJson, includeDiff: !deferDiff);

            var message = new ChatMessageViewModel(ChatMessageKind.ToolCall)
            {
                ToolCallId = agentEvent.ToolCallId,
                ToolName = agentEvent.ToolName,
                Header = presentation.Title,
                ToolIcon = presentation.Icon,
                ToolTarget = ResolveToolTarget(agentEvent, presentation),
                ToolFilePath = ResolveToolFilePath(agentEvent, presentation),
                ToolBadge = presentation.Badge,
                ToolAccent = ChatToolAccents.For(presentation.Category),
                IsRunning = true
            };
            message.SetToolInput(agentEvent.ToolName, agentEvent.ToolInputJson);

            if (presentation.DiffDeferred)
            {
                string toolName = agentEvent.ToolName;
                string inputJson = agentEvent.ToolInputJson;
                message.SetDeferredDiff(() => ChatToolPresenter.Describe(toolName, inputJson, includeDiff: true));
            }
            else
            {
                message.SetDiff(presentation.Diff);
            }

            return message;
        }

        /// <summary>
        /// The file a tool call acted on: the adapter's own authoritative answer
        /// (<see cref="AgentEvent.ToolFilePath"/> — ACP's <c>locations</c>, Codex's <c>changes[].path</c>)
        /// when it gave one, else the presenter's guess from the raw JSON payload. Preferring the
        /// authoritative source matters for providers whose tool names or payload shapes the presenter
        /// was never built to recognize (every ACP agent, Codex's synthesized "File change"/"Command").
        /// </summary>
        private static string ResolveToolFilePath(AgentEvent agentEvent, ChatToolPresentation presentation)
        {
            return !string.IsNullOrEmpty(agentEvent.ToolFilePath) ? agentEvent.ToolFilePath : presentation.FilePath;
        }

        /// <summary>
        /// The collapsed row's target text. Falls back to the authoritative file path when the presenter
        /// found nothing to show — e.g. Codex's "File change" payload is a JSON array, which the
        /// presenter cannot pull field names out of — so a card is never left with an "open file" icon
        /// pointing at a file the row itself never mentions.
        /// </summary>
        private static string ResolveToolTarget(AgentEvent agentEvent, ChatToolPresentation presentation)
        {
            if (!string.IsNullOrEmpty(presentation.Subtitle))
            {
                return presentation.Subtitle;
            }

            return string.IsNullOrEmpty(agentEvent.ToolFilePath)
                ? string.Empty
                : ChatToolPresenter.ShortenPath(agentEvent.ToolFilePath);
        }

        private void CompleteToolCallMessage(AgentEvent agentEvent)
        {
            ChatMessageViewModel message;
            if (string.IsNullOrEmpty(agentEvent.ToolCallId) ||
                !_pendingToolCalls.TryGetValue(agentEvent.ToolCallId, out message))
            {
                return;
            }

            _pendingToolCalls.Remove(agentEvent.ToolCallId);

            if (_runningAgents.KeepsWaiting(message, agentEvent, ChatTranscript.Messages, ChatTranscript.RunningAgents))
            {
                return;
            }

            message.ToolResult = TruncateToolResult(agentEvent.ToolResult);
            message.IsError = agentEvent.IsError;
            message.IsRunning = false;

            // Failures open themselves: a collapsed row would hide the reason the agent gave up. The
            // agent usually recovers on its own, so this can be turned off in Settings.
            if (agentEvent.IsError && _settings?.ExpandFailedToolCalls != false)
            {
                message.IsExpanded = true;
            }
        }

        private static string TruncateToolResult(string result)
        {
            if (string.IsNullOrEmpty(result) || result.Length <= MaxToolResultLength)
            {
                return result;
            }

            return result.Substring(0, MaxToolResultLength) +
                   Environment.NewLine + Environment.NewLine +
                   L("… {0:N0} more characters not shown.", result.Length - MaxToolResultLength);
        }

        /// <summary>
        /// Puts a question / plan / permission card in the transcript. The agent is stopped on its side
        /// until the card is answered, so the status line says so rather than leaving "Working..." up.
        /// </summary>
        private void ShowNativeInteraction(AgentInteractionRequest request)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            // Deliberately does not reopen a tab the user closed (see ReopenClosedChatTab's doc
            // comment) — the card still renders into ChatTranscript below, so it is waiting there for
            // 💬 Show Chat the next time the user looks.
            ShowNativeInteractionCore(request, ChatTranscript, _nativeTurnFinishConfig);
        }

        /// <summary>
        /// Renders a question / plan / permission card in a parallel tab's own transcript rather than
        /// the panel's. Without this every prompt raised by a second session landed on the first tab,
        /// which showed nothing and blocked (issue #144). Also brings the owning tab forward so the
        /// waiting card is not hidden behind the tab the user happens to be looking at, unless
        /// <see cref="ClaudeCodeSettings.KeepFocusWhenChatNeedsInput"/> is on (issue #274).
        /// </summary>
        private void ShowNativeInteractionForSession(NativeChatSessionState session, AgentInteractionRequest request)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (session == null || session.ChatTranscript == null)
            {
                ShowNativeInteraction(request);
                return;
            }

            if (_settings?.KeepFocusWhenChatNeedsInput != true)
            {
                BringSessionTabToFront(session);
            }
            ShowNativeInteractionCore(request, session.ChatTranscript, session.TurnFinishConfig);
        }

        private void ShowNativeInteractionCore(
            AgentInteractionRequest request,
            ChatTranscriptView transcript,
            AgentFinishConfig finishConfig)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (request == null || transcript == null)
            {
                return;
            }

            if (ShouldPlayNativeQuestionSound(
                _currentRunningProvider,
                finishConfig,
                request))
            {
                // Unlike the terminal watcher, the structured channel emits each waiting interaction
                // once, so there is no polling episode to debounce.
                PlayQuestionSound();
            }

            // Close whatever text was streaming: the card belongs below the sentence that introduced it.
            NativeChatSessionState owner = ResolveSessionFromSender(transcript);
            if (owner != null)
            {
                FinishStreamingMessages(owner);
            }
            else
            {
                FinishStreamingMessages();
            }

            // An agent sometimes explains its options only in its thinking and goes straight to the
            // question: open that row, or the card arrives without the reasoning behind it.
            if (request.Kind == AgentInteractionKind.Question &&
                _settings?.ChatThinkingDisplay == ChatThinkingDisplay.OpenBeforeQuestion)
            {
                ChatMessageViewModel thinking = ChatThinkingRows.FindBeforeQuestion(transcript.Messages);
                if (thinking != null)
                {
                    thinking.IsExpanded = true;
                }
            }

            var interaction = new ChatInteractionViewModel(request);
            transcript.AddInteraction(interaction);
            SetChatTabStatus(owner, ChatTabStatus.WaitingForUser);

            // The label changes but the clock keeps running: the turn is still open, and the time spent
            // waiting for the user is part of how long it took.
            transcript.SetActivityLabel(interaction.IsPlanReview
                ? L("Waiting for you to review the plan...")
                : L("Waiting for your answer..."));
        }

        /// <summary>
        /// Selects a parallel session's document tab so a card that blocks its agent is not left
        /// unseen behind another tab. Best-effort — never throws into the event pump.
        /// <para>
        /// Also focuses that tab's composer, matching the default session's
        /// <see cref="ShowNativeChatTabAsync"/> path — otherwise a background tab brought forward
        /// this way (unlike the default session) never lands keyboard focus anywhere.
        /// </para>
        /// </summary>
        private void BringSessionTabToFront(NativeChatSessionState session)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (session?.Window != null && session.Window.IsAlive)
                {
                    session.Window.Show();
                    session.ChatTranscript?.FocusComposer();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: could not surface session tab: {ex.Message}");
            }
        }

        /// <summary>
        /// Whether a structured Claude interaction should play the distinct "waiting for you" sound.
        /// Questions, plan reviews and tool approvals all stop the turn for an answer, matching the
        /// terminal detector's selection/confirmation semantics.
        /// </summary>
        internal static bool ShouldPlayNativeQuestionSound(
            AiProvider? provider,
            AgentFinishConfig config,
            AgentInteractionRequest request)
        {
            return IsClaudeProvider(provider) &&
                   config != null &&
                   config.Enabled &&
                   config.PlayQuestionSound &&
                   request != null;
        }

        private void OnChatInteractionResolved(object sender, ChatInteractionViewModel interaction)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (interaction == null)
            {
                return;
            }

            // A parallel tab resolves its own card; fall back to the panel's transcript for the
            // panel session.
            NativeChatSessionState owner = ResolveSessionFromSender(sender);
            ChatTranscriptView transcript = owner?.ChatTranscript ?? ChatTranscript;

            if (transcript == null)
            {
                return;
            }

            ResumeWorkingChatTabStatus(owner);

            // Approving the plan is how a conversation leaves plan mode, so a resumed relaunch
            // (model/effort switch) must not put the agent straight back into planning. That is kept
            // for this conversation only: the saved choice stays Plan mode, so Restart and new chats
            // plan again instead of silently starting in Accept edits (#181). "Approve and skip
            // permissions" already switched the running CLI to bypass (#163) — no relaunch here, that
            // would stop the agent mid-plan, the very thing the plan card option exists to avoid. A
            // plain approval carried acceptEdits to the CLI the same way (see
            // ClaudeCommandBuilder.ResolvePlanApprovalMode) — without it the CLI fell back to its
            // pre-plan mode, "default", and asked before every edit while the selector read Accept
            // edits. Either mode lasts for this plan only: the end of the turn switches back to Plan
            // mode (#210).
            if (interaction.IsPlanReview && interaction.WasAccepted)
            {
                bool planning = owner != null
                    ? GetNativeClaudePermissionChoice(owner) == ClaudePermissionChoice.PlanMode
                    : GetNativeClaudePermissionChoice(_settings?.ClaudeDangerouslySkipPermissions == true) == ClaudePermissionChoice.PlanMode;

                ClaudePermissionChoice? exitChoice = interaction.WasApprovedAndSkippedPermissions
                    ? ClaudePermissionChoice.SkipPermissions
                    : interaction.WasApprovedInManualMode ? ClaudePermissionChoice.ManualMode
                    : planning ? ClaudePermissionChoice.AcceptEdits : (ClaudePermissionChoice?)null;

                // The approved mode is for this plan only (#210) unless the user turned the return
                // to Plan mode off (#268): then the conversation stays in it, as before #210.
                bool returnToPlan = _settings?.ReturnToPlanModeAfterPlan != false;

                if (exitChoice.HasValue)
                {
                    // Remember the mode to come back to once the turn that carries the plan out ends.
                    if (owner != null)
                    {
                        owner.PlanRestorePending = returnToPlan;
                        owner.PlanRestoreChoice = returnToPlan ? owner.PlanExitChoice : null;
                        owner.PlanRestoreFrom = returnToPlan ? exitChoice : null;
                        owner.PlanExitChoice = exitChoice;
                        UpdateChatComposerState(owner);
                    }
                    else
                    {
                        _nativePlanRestorePending = returnToPlan;
                        _nativePlanRestoreChoice = returnToPlan ? _nativePlanExitChoice : null;
                        _nativePlanRestoreFrom = returnToPlan ? exitChoice : null;
                        _nativePlanExitChoice = exitChoice;
                        UpdateChatComposerState();
                    }
                }

                // A mode picked while the agent was planning was waiting for exactly this (#193).
                CompleteDeferredPermissionSwitchOnPlanApproval(owner,
                    interaction.WasApprovedAndSkippedPermissions || interaction.WasApprovedInManualMode);
            }

            if (interaction.IsPlanReview && interaction.ApprovedModel.HasValue)
            {
                ApplyPlanApprovalModelSwitch(owner, interaction.ApprovedModel.Value);
            }

            // Empty hands the line back to the rotating verbs: the agent is working again.
            transcript.SetActivityLabel(string.Empty);
        }

        /// <summary>
        /// "Approve and switch model" on a plan card: plan with one model, build with another. Goes
        /// through the live <c>set_model</c> request — a relaunch would stop the agent mid-plan — and
        /// keeps the pick in the selector/settings either way, so if the live switch is refused the next
        /// relaunch still starts on it.
        /// </summary>
#pragma warning disable VSTHRD100 // Async void: called from a synchronous UI event handler
        private async void ApplyPlanApprovalModelSwitch(NativeChatSessionState owner, ClaudeModel model)
#pragma warning restore VSTHRD100
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                IAgentSession agentSession;
                string label;

                if (owner != null)
                {
                    if (owner.SelectedClaudeModel == model && string.IsNullOrWhiteSpace(owner.SelectedModel)) return;

                    owner.SelectedClaudeModel = model;
                    owner.SelectedModel = string.Empty;
                    UpdateChatComposerState(owner);
                    agentSession = owner.AgentSession;
                    label = GetChatModelLabel(owner);
                }
                else
                {
                    if (_settings == null) return;
                    if (_settings.SelectedClaudeModel == model &&
                        string.IsNullOrWhiteSpace(GetClaudeListedModelId(GetActiveOrSelectedProvider()))) return;

                    _settings.SelectedClaudeModel = model;
                    ClearClaudeListedModel();
                    UpdateModelSelection();
                    SaveSettings(nameof(ClaudeCodeSettings.SelectedClaudeModel));
                    UpdateChatComposerState();
                    agentSession = _agentSession;
                    label = GetChatModelLabel(GetActiveOrSelectedProvider());
                }

                bool switched = await TrySwitchClaudeModelAsync(agentSession, MapClaudeModelArgument(model));

                string message = switched
                    ? L("🤖 Switched to {0}.", label)
                    : L("🤖 Could not switch to {0} while the agent is working — it will be used the next time the agent restarts.", label);

                if (owner != null)
                {
                    AddNativeMessageToSession(owner, ChatMessageKind.Notice, message);
                }
                else
                {
                    AddNativeMessage(ChatMessageKind.Notice, message);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Plan approval model switch failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Folds a mid-turn usage snapshot into the running totals and refreshes the status line.
        /// </summary>
        private void ApplyNativeLiveUsage(AgentUsage usage)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (usage == null || ChatTranscript == null)
            {
                return;
            }

            _nativeTurnOutputTokens += usage.OutputTokens;

            // Not accumulated: every request re-sends the whole conversation, so the latest one is the
            // context size, and summing them would report a number several times too large.
            if (usage.InputTokens > 0) _nativeTurnInputTokens = usage.InputTokens;

            if (_settings?.ShowChatTokenCounts != false)
            {
                ChatTranscript.SetActivityDetail(
                    ChatFormatting.Tokens(_nativeTurnInputTokens, _nativeTurnOutputTokens));
            }
        }

        /// <summary>
        /// <see cref="ApplyNativeLiveUsage"/> for a chat tab: counts into the tab's own totals and its own
        /// status line, whichever tab sent the last prompt — parallel turns each keep counting.
        /// </summary>
        private void ApplyNativeLiveUsageForSession(NativeChatSessionState session, AgentUsage usage)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (usage == null || session?.ChatTranscript == null)
            {
                return;
            }

            session.TurnOutputTokens += usage.OutputTokens;

            // Latest, not summed — see ApplyNativeLiveUsage.
            if (usage.InputTokens > 0) session.TurnInputTokens = usage.InputTokens;

            if (_settings?.ShowChatTokenCounts != false)
            {
                session.ChatTranscript.SetActivityDetail(
                    ChatFormatting.Tokens(session.TurnInputTokens, session.TurnOutputTokens));
            }
        }

        private void CompleteNativeTurn(AgentEvent agentEvent)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            EndPendingReviewTurn(_agentSession);

            FinishStreamingMessages();
            ChatTranscript.SetBusy(false);

            // One turn, one firing: clearing it here means a stray end-of-turn event (the one-shot
            // adapters can emit one on relaunch) can't run the action a second time.
            AgentFinishConfig finishConfig = _nativeTurnFinishConfig;
            _nativeTurnFinishConfig = null;

            if (agentEvent.WasInterrupted)
            {
                AddNativeMessage(ChatMessageKind.Notice, L("Turn interrupted."));

                if (_cancelledCodexNativePromptCount > 0)
                {
                    AddNativeMessage(
                        ChatMessageKind.Notice,
                        _cancelledCodexNativePromptCount == 1
                            ? L("1 queued message was cancelled.")
                            : L("{0} queued messages were cancelled.", _cancelledCodexNativePromptCount));
                    _cancelledCodexNativePromptCount = 0;
                }
            }

            if (agentEvent.PermissionDenials != null && agentEvent.PermissionDenials.Count > 0)
            {
                // The stream-json protocol has no interactive approval, so a blocked tool is only
                // reported here. Without this line the agent looks like it silently ignored the request.
                var names = new List<string>();
                foreach (AgentPermissionDenial denial in agentEvent.PermissionDenials)
                {
                    names.Add(string.IsNullOrEmpty(denial.ToolName) ? L("tool") : denial.ToolName);
                }

                AddNativeMessage(ChatMessageKind.Notice,
                    L("Blocked for lack of permission: {0}. Enable \"Skip permissions\" in the agent menu to allow these tools.",
                    string.Join(", ", names)));
            }

            // The CLI's own duration is the honest one; the wall clock covers the adapters that report
            // none. Read before EndActivity, which stops the clock.
            TimeSpan elapsed = ResolveTurnDuration(agentEvent.Usage);
            bool wasInFlight = _nativeTurnInFlight;
            _nativeTurnInFlight = false;
            CompleteChatTabStatus(null);

            // Kept for the composer's usage popup, which reads the context window from the last turn.
            if (agentEvent.StatusLine != null)
            {
                _mainStatusLine = agentEvent.StatusLine;
                UpdateChatUsageIndicator(ChatTranscript, null, _currentRunningProvider);
            }

            // The status line goes away rather than repeating the footer that is about to land right
            // above it — the two sat adjacent and said the same thing twice.
            ChatTranscript.EndActivity(string.Empty);

            // A permanent footer for the turn: "how long did that take" is exactly the question asked
            // after scrolling back, and the status line is transient.
            if (wasInFlight)
            {
                ChatMessageViewModel footer = AddTurnFooter(ChatTranscript, agentEvent, elapsed,
                    SupportsQueuedCodexNativeChat(_currentRunningProvider));

                AppendClaudeStatusLine(footer, agentEvent, _currentRunningProvider,
                    _settings != null ? _settings.SelectedEffortLevel : EffortLevel.Auto,
                    ChatTranscript != null ? ChatTranscript.ActualWidth : 0);
            }

            // A permission pick that waited for the plan to end (#193) and no plan approval carried.
            ApplyDeferredNativePermissionSwitch();

            // An approved plan left Plan mode for that plan only (#210).
            RestoreNativeModeAfterApprovedPlan();

            FireNativeAgentFinish(finishConfig, agentEvent);
        }

        /// <summary>
        /// How long the turn took: the CLI's own measurement when it reports one, the wall clock
        /// otherwise. The live status clock is the fallback's source, so the footer and the ticking
        /// line it replaces never disagree.
        /// </summary>
        private TimeSpan ResolveTurnDuration(AgentUsage usage)
        {
            if (usage != null && usage.DurationMs > 0)
            {
                return TimeSpan.FromMilliseconds(usage.DurationMs);
            }

            TimeSpan onScreen = ChatTranscript != null ? ChatTranscript.ActivityElapsed : TimeSpan.Zero;

            return onScreen > TimeSpan.Zero ? onScreen : DateTime.UtcNow - _nativeTurnStartedUtc;
        }

        /// <summary>
        /// Runs the "On Agent Finish" notify/action for a turn that ended on a protocol event. This is
        /// the whole point of native mode for this feature: no AttachConsole, no screen hashing, no
        /// idle heuristic — the agent says when it is done.
        /// </summary>
        private void FireNativeAgentFinish(AgentFinishConfig cfg, AgentEvent agentEvent)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            // An interrupted turn is the user cancelling, not the agent finishing; building or running
            // on top of a half-applied edit would be actively harmful.
            if (cfg == null || !cfg.Enabled || agentEvent.WasInterrupted)
            {
                return;
            }

            AgentUsage usage = agentEvent.Usage;

            // The CLI's own duration is the honest one; the wall clock is only a fallback for adapters
            // that don't report it.
            TimeSpan duration = usage != null && usage.DurationMs > 0
                ? TimeSpan.FromMilliseconds(usage.DurationMs)
                : DateTime.UtcNow - _nativeTurnStartedUtc;

            int tokenDelta = usage != null ? usage.InputTokens + usage.OutputTokens : 0;
            string detailedTokenSummary =
                SupportsQueuedCodexNativeChat(_currentRunningProvider) &&
                usage != null &&
                (usage.InputTokens > 0 || usage.OutputTokens > 0)
                    ? ChatFormatting.CodexTokens(
                        usage.InputTokens,
                        usage.OutputTokens,
                        usage.CacheReadTokens)
                    : null;

#pragma warning disable VSSDK007, VSTHRD110 // Intentionally fire-and-forget; the turn is already over
            ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
            {
                await OnAgentTurnCompletedAsync(
                    cfg,
                    duration,
                    tokenDelta,
                    detailedTokenSummary);
            }).FileAndForget("claudecode/nativemode/agentfinish");
#pragma warning restore VSSDK007, VSTHRD110
        }

        private void FinishStreamingMessages()
        {
            if (_streamingAssistantMessage != null)
            {
                _streamingAssistantMessage.Complete();
                _streamingAssistantMessage = null;
            }

            if (_streamingThinkingMessage != null)
            {
                CompleteThinkingRow(_streamingThinkingMessage);
                _streamingThinkingMessage = null;
            }
        }

        private ChatMessageViewModel AddNativeMessage(ChatMessageKind kind, string text)
        {
            return AddNativeMessage(ChatTranscript, kind, text);
        }

        /// <summary>
        /// Adds a completed message to a specific transcript — the panel's own or a parallel tab's (a
        /// Session History resume into a tab replays the conversation there, not into the panel).
        /// </summary>
        private static ChatMessageViewModel AddNativeMessage(ChatTranscriptView transcript, ChatMessageKind kind, string text)
        {
            if (string.IsNullOrWhiteSpace(text) || transcript == null)
            {
                return null;
            }

            var message = new ChatMessageViewModel(kind) { Text = text };
            message.Complete();
            transcript.Messages.Add(message);
            return message;
        }

        /// <summary>
        /// Shows the user's own Claude Code status line under the turn footer (issue #188). Headless
        /// Claude never runs it, so the extension does, with the JSON the CLI would have sent; nothing is
        /// shown when no status line is configured or the command fails. Claude Code (WSL) reads the
        /// distro's settings and runs the command inside it, as the CLI there would.
        /// </summary>
        private void AppendClaudeStatusLine(ChatMessageViewModel footer, AgentEvent agentEvent,
            AiProvider? provider, EffortLevel effort, double transcriptWidth)
        {
            ClaudeStatusLineInput input = agentEvent.StatusLine;
            bool isWsl = provider == AiProvider.ClaudeCodeWSL;
            if (footer == null || input == null || (provider != AiProvider.ClaudeCode && !isWsl) || string.IsNullOrEmpty(input.Cwd))
            {
                return;
            }

            // The CLI reports the effort actually in force; "Auto" leaves it to the CLI, which the
            // extension cannot see, so the field is omitted. Ultracode runs at xhigh.
            string effortLevel = effort == EffortLevel.Ultracode ? "xhigh" : MapEffortArgument(effort);

            // COLUMNS lets a script size itself; approximate the transcript's width in characters.
            int columns = transcriptWidth > 0 ? (int)(transcriptWidth / 7.5) : 120;

#pragma warning disable VSSDK007, VSTHRD110 // Fire-and-forget: the footer is already on screen
            ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
            {
                string output = await Task.Run(async () =>
                {
                    if (isWsl)
                    {
                        // The stream reports a Linux cwd; settings are read through the distro's share.
                        WslLocation wsl = await ClaudeStatusLine.GetWslLocationAsync();
                        if (wsl == null)
                        {
                            return null;
                        }

                        string wslCommand = ClaudeStatusLine.ResolveCommand(
                            wsl.ToWindowsPath(ClaudeStatusLine.WslManagedSettingsPath),
                            wsl.ToWindowsPath(wsl.ConfigDirectory),
                            wsl.ToWindowsPath(input.Cwd));
                        if (wslCommand == null)
                        {
                            return null;
                        }

                        return await ClaudeStatusLine.RunInWslAsync(wslCommand, input.Build(effortLevel, wsl.ConfigDirectory),
                            input.Cwd, columns, CancellationToken.None);
                    }

                    string userDir = SlashCommandCatalog.GetUserClaudeDirectory();
                    string command = ClaudeStatusLine.ResolveCommand(ClaudeStatusLine.ManagedSettingsPath, userDir, input.Cwd);
                    if (command == null)
                    {
                        return null;
                    }

                    return await ClaudeStatusLine.RunAsync(command, input.Build(effortLevel, userDir),
                        input.Cwd, columns, CancellationToken.None);
                });

                if (string.IsNullOrEmpty(output))
                {
                    return;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                footer.Text = footer.Text + "\n" + output;
            }).FileAndForget("claudecode/nativemode/statusline");
#pragma warning restore VSSDK007, VSTHRD110
        }

        /// <summary>
        /// The one-line summary left in the transcript when a turn ends, mirroring what the CLI prints
        /// after a run. Codex keeps its cache and output breakdown because its reported input includes
        /// cached context; collapsing that to one unlabeled number makes short replies look implausibly
        /// expensive. Other providers retain the compact total.
        /// </summary>
        /// <summary>
        /// Adds the turn's footer to <paramref name="transcript"/>. The Modern icon style draws a
        /// Visual Studio status icon in front of it instead of the "✳" glyph; "Show token counts"
        /// off leaves the token figures out.
        /// </summary>
        private ChatMessageViewModel AddTurnFooter(ChatTranscriptView transcript, AgentEvent agentEvent, TimeSpan elapsed, bool showCodexBreakdown)
        {
            bool modern = _settings?.ChatIconStyle == ChatIconStyle.Modern;

            ChatMessageViewModel footer = AddNativeMessage(transcript, ChatMessageKind.Notice,
                FormatTurnFooter(
                    agentEvent.Usage,
                    elapsed,
                    agentEvent.WasInterrupted,
                    showCodexBreakdown,
                    _settings?.ShowChatTokenCounts != false,
                    withGlyph: !modern));

            if (footer != null && modern)
            {
                footer.NoticeIcon = agentEvent.WasInterrupted ? ChatNoticeIcon.Stopped : ChatNoticeIcon.Done;
            }

            return footer;
        }

        private static string FormatTurnFooter(
            AgentUsage usage,
            TimeSpan elapsed,
            bool wasInterrupted,
            bool showCodexBreakdown,
            bool showTokens,
            bool withGlyph)
        {
            string footer = (withGlyph ? "✳ " : string.Empty) + (wasInterrupted
                ? L("Stopped after {0}", ChatFormatting.Duration(elapsed))
                : L("Done in {0}", ChatFormatting.Duration(elapsed)));

            if (showTokens && usage != null && (usage.InputTokens > 0 || usage.OutputTokens > 0))
            {
                footer += " · " + (showCodexBreakdown
                    ? ChatFormatting.CodexTokens(
                        usage.InputTokens,
                        usage.OutputTokens,
                        usage.CacheReadTokens)
                    : ChatFormatting.Tokens(usage.InputTokens, usage.OutputTokens));
            }

            return footer;
        }

        /// <summary>
        /// Asks the user to approve a tool call. Only the ACP agents can reach this: their protocol has
        /// a real approval channel, unlike Claude's stream-json, which auto-denies and only reports the
        /// denial afterwards.
        /// <para>
        /// The agent is blocked while the dialog is up, so every exit path answers — closing the window
        /// counts as a refusal rather than leaving the CLI waiting forever.
        /// </para>
        /// </summary>
        private void ShowNativePermissionDialog(AgentPermissionRequest request)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            // Same as ShowNativeInteraction: does not reopen a tab the user closed.
            ShowNativePermissionDialog(request, ChatTranscript);
        }

        /// <summary>
        /// Same approval dialog, routed to a parallel session: the owning tab is brought forward and its
        /// status line reads "Waiting for your answer..." so the blocked agent is visible in the tab that
        /// raised it rather than only on the first one (issue #144).
        /// </summary>
        private void ShowNativePermissionDialogForSession(NativeChatSessionState session, AgentPermissionRequest request)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (session == null || session.ChatTranscript == null)
            {
                ShowNativePermissionDialog(request);
                return;
            }

            if (_settings?.KeepFocusWhenChatNeedsInput != true)
            {
                BringSessionTabToFront(session);
            }
            ShowNativePermissionDialog(request, session.ChatTranscript);
        }

        private void ShowNativePermissionDialog(AgentPermissionRequest request, ChatTranscriptView transcript)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (request == null || request.Options == null || request.Options.Count == 0)
            {
                request?.Cancel();
                return;
            }

            // Keep the originating transcript visibly blocked while the modal is up; the turn clock
            // keeps running, so waiting time still counts toward the turn.
            transcript?.SetActivityLabel(L("Waiting for your answer..."));
            NativeChatSessionState owner = ResolveSessionFromSender(transcript);
            SetChatTabStatus(owner, ChatTabStatus.WaitingForUser);

            GetThemeBrushes(out Brush themeBg, out Brush themeFg);

            var dialog = new Window
            {
                Title = L("Permission required"),
                SizeToContent = SizeToContent.Height,
                Width = 460,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = themeBg,
                Foreground = themeFg,
                ShowInTaskbar = false
            };
            try { dialog.Owner = Application.Current?.MainWindow; } catch (Exception) { }

            var layout = new StackPanel { Margin = new Thickness(16) };

            layout.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(request.Description) ? L("The agent is asking for permission.") : request.Description,
                TextWrapping = TextWrapping.Wrap,
                Foreground = themeFg,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 12)
            });

            if (!string.IsNullOrEmpty(request.ToolName) && request.ToolName != request.Description)
            {
                layout.Children.Add(new TextBlock
                {
                    Text = request.ToolName,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = themeFg,
                    Opacity = 0.8,
                    Margin = new Thickness(0, 0, 0, 12)
                });
            }

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            string chosenOptionId = null;
            Button refuseButton = null;

            foreach (AgentPermissionOption option in request.Options)
            {
                AgentPermissionOption current = option;

                var button = new Button
                {
                    Content = string.IsNullOrEmpty(current.Name) ? current.OptionId : current.Name,
                    MinWidth = 96,
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(6, 0, 0, 0),
                    Background = themeBg,
                    Foreground = themeFg,
                    BorderBrush = themeFg
                };

                button.Click += delegate
                {
                    chosenOptionId = current.OptionId;
                    dialog.Close();
                };

                buttons.Children.Add(button);

                if (refuseButton == null && current.Kind != null && current.Kind.StartsWith("reject", StringComparison.OrdinalIgnoreCase))
                {
                    refuseButton = button;
                }
            }

            layout.Children.Add(buttons);
            dialog.Content = layout;

            // Refusing is the safe default, so that is what Enter and Escape do.
            if (refuseButton != null)
            {
                refuseButton.IsDefault = true;
                refuseButton.IsCancel = true;
            }

            dialog.Closed += delegate
            {
                // Hand the status line back to the rotating verbs: the agent runs again once answered.
                transcript?.SetActivityLabel(string.Empty);
                ResumeWorkingChatTabStatus(owner);

                if (string.IsNullOrEmpty(chosenOptionId))
                {
                    request.Cancel();
                }
                else
                {
                    request.Respond(chosenOptionId);
                }
            };

            dialog.ShowDialog();
        }

        /// <summary>
        /// Feeds the inline usage bars from the agent's own stream instead of the usage page.
        /// <para>
        /// The stream says which window is under pressure and when it resets, but never a percentage —
        /// the fill of each bar still comes from the scraped snapshot. So this refreshes the reset text
        /// of the matching bar rather than inventing a number, and surfaces a throttling warning in the
        /// transcript, which the bars cannot express on their own.
        /// </para>
        /// </summary>
        private void ApplyNativeRateLimit(AgentRateLimit rateLimit)
        {
            if (rateLimit == null)
            {
                return;
            }

            ThreadHelper.ThrowIfNotOnUIThread();

            Debug.WriteLine($"Native mode rate limit: {rateLimit.Status}/{rateLimit.LimitType} resets={rateLimit.ResetsAtUnix}");

            try
            {
                bool weekly = !string.IsNullOrEmpty(rateLimit.LimitType) &&
                              rateLimit.LimitType.IndexOf("week", StringComparison.OrdinalIgnoreCase) >= 0;
                string resets = FormatRateLimitReset(rateLimit.ResetsAtUnix);

                if (!string.IsNullOrEmpty(resets))
                {
                    if (weekly)
                    {
                        if (InlineWeeklyReset != null) InlineWeeklyReset.Text = resets;
                    }
                    else
                    {
                        if (InlineSessionReset != null) InlineSessionReset.Text = resets;
                    }
                }

                string status = rateLimit.Status ?? string.Empty;
                if (status.Length == 0 || status.Equals("allowed", StringComparison.OrdinalIgnoreCase))
                {
                    _lastNativeRateLimitNotice = null;
                    return;
                }

                bool reached = status.IndexOf("reject", StringComparison.OrdinalIgnoreCase) >= 0;
                string notice = weekly
                    ? (reached ? L("The weekly usage limit was reached.") : L("Approaching the weekly usage limit."))
                    : (reached ? L("The session usage limit was reached.") : L("Approaching the session usage limit."));

                if (!string.IsNullOrEmpty(resets)) notice += " " + resets + ".";
                if (rateLimit.IsUsingOverage) notice += " " + L("Extra usage is being billed.");

                // The CLI repeats the event on every turn while the window stays hot; repeating the
                // notice would bury the conversation under it.
                if (string.Equals(_lastNativeRateLimitNotice, notice, StringComparison.Ordinal))
                {
                    return;
                }

                _lastNativeRateLimitNotice = notice;
                AddNativeMessage(ChatMessageKind.Notice, notice);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: failed to apply rate limit: {ex.Message}");
            }
        }

        /// <summary>Turns the stream's Unix reset stamp into the same "Resets ..." wording the bars use.</summary>
        private static string FormatRateLimitReset(long resetsAtUnix)
        {
            if (resetsAtUnix <= 0)
            {
                return string.Empty;
            }

            try
            {
                DateTime local = DateTimeOffset.FromUnixTimeSeconds(resetsAtUnix).ToLocalTime().DateTime;
                return local.Date == DateTime.Now.Date
                    ? L("Resets {0}", local.ToString("HH:mm", Loc.Culture))
                    : L("Resets {0}", local.ToString("ddd, HH:mm", Loc.Culture));
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>Appends streaming text to a specific session's transcript.</summary>
        private void AppendStreamingTextForSession(NativeChatSessionState session, ref ChatMessageViewModel target, ChatMessageKind kind, string text, string header)
        {
            if (string.IsNullOrEmpty(text))
                return;

            if (target == null)
            {
                target = new ChatMessageViewModel(kind) { IsStreaming = true, Header = header ?? string.Empty };
                session.ChatTranscript.Messages.Add(target);
            }

            // Append() feeds the internal buffer that Complete() renders from; assigning Text directly
            // leaves that buffer empty and the finished row renders blank.
            target.Append(text);
        }

        /// <summary>Adds a tool call message to a specific session's transcript.</summary>
        private void AddToolCallMessageToSession(NativeChatSessionState session, AgentEvent agentEvent)
        {
            FinishStreamingMessages(session);

            ChatMessageViewModel message = BuildToolCallMessage(agentEvent, deferDiff: false);
            if (!session.RunningAgents.TryHold(message, session.ChatTranscript.RunningAgents))
            {
                session.ChatTranscript.Messages.Add(message);
            }

            if (!string.IsNullOrEmpty(agentEvent.ToolCallId))
            {
                session.PendingToolCalls[agentEvent.ToolCallId] = message;
            }
        }

        /// <summary>Completes a tool call message in a specific session's transcript.</summary>
        private void CompleteToolCallMessageForSession(NativeChatSessionState session, AgentEvent agentEvent)
        {
            ChatMessageViewModel message;
            if (string.IsNullOrEmpty(agentEvent.ToolCallId) ||
                !session.PendingToolCalls.TryGetValue(agentEvent.ToolCallId, out message))
            {
                return;
            }

            session.PendingToolCalls.Remove(agentEvent.ToolCallId);

            if (session.RunningAgents.KeepsWaiting(message, agentEvent,
                session.ChatTranscript.Messages, session.ChatTranscript.RunningAgents))
            {
                return;
            }

            message.ToolResult = TruncateToolResult(agentEvent.ToolResult);
            message.IsError = agentEvent.IsError;
            message.IsRunning = false;

            if (agentEvent.IsError && _settings?.ExpandFailedToolCalls != false)
            {
                message.IsExpanded = true;
            }
        }

        /// <summary>Adds a status message to a specific session's transcript.</summary>
        private ChatMessageViewModel AddNativeMessageToSession(NativeChatSessionState session, ChatMessageKind kind, string text)
        {
            var msg = new ChatMessageViewModel(kind) { Text = text };
            session.ChatTranscript.Messages.Add(msg);
            return msg;
        }

        /// <summary>Applies rate limit to a specific session.</summary>
        private void ApplyNativeRateLimitForSession(NativeChatSessionState session, AgentRateLimit rateLimit)
        {
            if (rateLimit == null)
                return;

            Debug.WriteLine($"Native mode rate limit: {rateLimit.Status}/{rateLimit.LimitType} resets={rateLimit.ResetsAtUnix}");

            bool weekly = !string.IsNullOrEmpty(rateLimit.LimitType) &&
                          rateLimit.LimitType.IndexOf("week", StringComparison.OrdinalIgnoreCase) >= 0;
            string resets = FormatRateLimitReset(rateLimit.ResetsAtUnix);

            // "allowed" means the request was NOT limited — the CLI emits it on every turn. Announcing
            // it produced the bogus "Rate limited: allowed" line.
            string status = rateLimit.Status ?? string.Empty;
            if (status.Length == 0 || status.Equals("allowed", StringComparison.OrdinalIgnoreCase))
            {
                session.LastRateLimitNotice = null;
                return;
            }

            bool reached = status.IndexOf("reject", StringComparison.OrdinalIgnoreCase) >= 0;
            string message = weekly
                ? (reached ? L("The weekly usage limit was reached.") : L("Approaching the weekly usage limit."))
                : (reached ? L("The session usage limit was reached.") : L("Approaching the session usage limit."));

            if (!string.IsNullOrEmpty(resets)) message += " " + resets + ".";
            if (rateLimit.IsUsingOverage) message += " " + L("Extra usage is being billed.");

            // Repeated on every turn while the window stays hot; say it once.
            if (string.Equals(session.LastRateLimitNotice, message, StringComparison.Ordinal))
            {
                return;
            }

            session.LastRateLimitNotice = message;
            AddNativeMessageToSession(session, ChatMessageKind.Notice, message);
        }

        /// <summary>Completes a turn for a specific session.</summary>
        private void CompleteNativeTurnForSession(NativeChatSessionState session, AgentEvent agentEvent)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            EndPendingReviewTurn(session.AgentSession);

            FinishStreamingMessages(session);
            session.ChatTranscript.SetBusy(false);

            // One turn, one firing: cleared here so a stray end-of-turn event can't run it twice.
            AgentFinishConfig finishConfig = session.TurnFinishConfig;
            session.TurnFinishConfig = null;

            if (agentEvent.Usage != null)
            {
                session.TurnOutputTokens = agentEvent.Usage.OutputTokens;
                session.TurnInputTokens = agentEvent.Usage.InputTokens;
            }

            if (agentEvent.WasInterrupted)
            {
                AddNativeMessageToSession(session, ChatMessageKind.Notice, L("Turn interrupted."));

                if (session.CancelledCodexPromptCount > 0)
                {
                    AddNativeMessageToSession(
                        session,
                        ChatMessageKind.Notice,
                        session.CancelledCodexPromptCount == 1
                            ? L("1 queued message was cancelled.")
                            : L("{0} queued messages were cancelled.", session.CancelledCodexPromptCount));
                    session.CancelledCodexPromptCount = 0;
                }
            }

            if (agentEvent.PermissionDenials != null && agentEvent.PermissionDenials.Count > 0)
            {
                var names = new List<string>();
                foreach (AgentPermissionDenial denial in agentEvent.PermissionDenials)
                {
                    names.Add(string.IsNullOrEmpty(denial.ToolName) ? L("tool") : denial.ToolName);
                }

                AddNativeMessageToSession(session, ChatMessageKind.Notice,
                    L("Blocked for lack of permission: {0}. Enable \"Skip permissions\" in the agent menu to allow these tools.",
                    string.Join(", ", names)));
            }

            if (agentEvent.StatusLine != null)
            {
                session.LastStatusLine = agentEvent.StatusLine;
                UpdateChatUsageIndicator(session.ChatTranscript, session, session.SelectedProvider);
            }

            // Read before EndActivity, which stops the clock this falls back to.
            TimeSpan elapsed = ResolveTurnDurationForSession(session, agentEvent.Usage);
            bool wasInFlight = session.TurnInFlight;
            session.TurnInFlight = false;
            CompleteChatTabStatus(session);

            // Stops the spinner and the running clock. Without this the tab shows "Puzzling... 51s"
            // forever even though the turn already ended.
            session.ChatTranscript.EndActivity(string.Empty);

            if (wasInFlight)
            {
                ChatMessageViewModel footer = AddTurnFooter(session.ChatTranscript, agentEvent, elapsed,
                    SupportsQueuedCodexNativeChat(session.SelectedProvider));

                AppendClaudeStatusLine(footer, agentEvent, session.SelectedProvider,
                    session.SelectedEffortLevel, session.ChatTranscript.ActualWidth);
            }

            // A permission pick that waited for the plan to end (#193) and no plan approval carried.
            ApplyDeferredSessionPermissionSwitch(session);

            // An approved plan left Plan mode for that plan only (#210).
            RestoreSessionModeAfterApprovedPlan(session);

            FireNativeAgentFinish(finishConfig, agentEvent);
        }

        /// <summary>Turn duration scoped to one session: the CLI's own figure, else that tab's clock.</summary>
        private TimeSpan ResolveTurnDurationForSession(NativeChatSessionState session, AgentUsage usage)
        {
            if (usage != null && usage.DurationMs > 0)
            {
                return TimeSpan.FromMilliseconds(usage.DurationMs);
            }

            TimeSpan onScreen = session.ChatTranscript != null
                ? session.ChatTranscript.ActivityElapsed
                : TimeSpan.Zero;

            return onScreen > TimeSpan.Zero ? onScreen : DateTime.UtcNow - session.TurnStartedUtc;
        }

        /// <summary>Finishes streaming messages in a specific session.</summary>
        private void FinishStreamingMessages(NativeChatSessionState session)
        {
            // Complete() — not just IsStreaming = false: it is what hands the buffered text to the
            // markdown view, so a row closed without it stays blank.
            if (session.StreamingAssistantMessage != null)
            {
                session.StreamingAssistantMessage.Complete();
                session.StreamingAssistantMessage = null;
            }

            if (session.StreamingThinkingMessage != null)
            {
                CompleteThinkingRow(session.StreamingThinkingMessage);
                session.StreamingThinkingMessage = null;
            }
        }

        /// <summary>
        /// Closes a live thinking row and, with "Always open", opens it. Only once finished: the row's
        /// body renders from <c>RenderedText</c>, which stays empty while the thinking streams. Thinking
        /// replayed from a resumed transcript does not pass here and stays collapsed.
        /// </summary>
        private void CompleteThinkingRow(ChatMessageViewModel thinking)
        {
            thinking.Complete();

            if (_settings?.ChatThinkingDisplay == ChatThinkingDisplay.AlwaysOpen)
            {
                thinking.IsExpanded = true;
            }
        }

        #region Session Management Helpers

        /// <summary>
        /// Creates a new session and registers it. <paramref name="seed"/> is the tab whose "+" raised
        /// this (null for the panel's default session): when set, its own model/effort/permission/
        /// plan-mode snapshot is copied instead of the global <c>_settings</c>, so a new tab opened
        /// from a parallel session matches that session, not whatever the panel last had selected.
        /// <paramref name="configure"/> runs on that snapshot before the agent is created, so a model
        /// or effort it sets (a GitHub issue's fix chat) is already on the agent's launch flags.
        /// </summary>
        internal NativeChatSessionState CreateAndRegisterSession(AiProvider provider, string workspace, NativeChatSessionState seed = null,
            Action<NativeChatSessionState> configure = null, string resumeSessionId = null)
        {
            _sessionIdCounter++;
            string sessionId = $"session_{_sessionIdCounter}";
            int windowId = _sessionIdCounter;  // Use session counter as window ID (0 is first, 1 is second, etc.)

            // Create new transcript UI
            var transcript = new ChatTranscriptView();
            CopyForcedThemeResources(transcript);
            transcript.UseModernIcons = _settings?.ChatIconStyle == ChatIconStyle.Modern;
            transcript.CompactToolbar = _settings?.CompactChatToolbar == true;
            // The ⚡ flag defaults to true and nothing else refreshes it for a new tab — seed it here
            // so a tab opened with no custom commands configured does not show an empty ⚡ menu.
            transcript.SetCustomCommandsMenuHasItems(_settings?.CustomCommands?.Count > 0);

            // Bundle into session state with window ID. AgentSession is attached below, once this
            // tab's own launch-option snapshot exists for CreateAgentSession to read (v163.0): a
            // parallel tab's model/effort/permission selectors mutate these fields independently of
            // Settings from here on, which is what lets one tab run Opus while another runs Sonnet.
            var state = new NativeChatSessionState(sessionId, null, transcript, windowId);
            state.SelectedProvider = provider;
            state.SelectedModel = seed != null ? seed.SelectedModel : GetSelectedProviderModelId(provider);
            state.SelectedClaudeModel = seed?.SelectedClaudeModel ?? _settings?.SelectedClaudeModel ?? ClaudeModel.Sonnet;
            state.SelectedEffortLevel = seed?.SelectedEffortLevel ?? _settings?.SelectedEffortLevel ?? EffortLevel.High;
            state.SelectedCodexReasoningLevel = seed?.SelectedCodexReasoningLevel ?? _settings?.SelectedCodexReasoningLevel ?? CodexReasoningLevel.Default;
            state.SkipPermissions = seed?.SkipPermissions ?? GetChatPermissionSkipFlag(provider) ?? false;
            state.PlanMode = seed != null ? seed.PlanMode : (IsClaudeProvider(provider) && _settings?.ClaudePlanMode == true);
            state.AutoPermissions = seed != null ? seed.AutoPermissions : (IsClaudeProvider(provider) && _settings?.ClaudeAutoPermissions == true);
            state.ManualMode = seed != null ? seed.ManualMode : (IsClaudeProvider(provider) && _settings?.ClaudeManualMode == true);

            state.StartedWorkspace = workspace;

            configure?.Invoke(state);

            // Create agent session from this tab's own snapshot rather than the global settings.
            var agentSession = CreateAgentSession(provider, workspace, state, resumeSessionId);
            state.DeferAgentLaunch = false;
            if (agentSession == null)
                return null;

            state.AgentSession = agentSession;
            AttachSessionEventHandler(state);

            // A rename made before this tab's first turn (still the throwaway seed id) must still
            // survive the id being confirmed — see NativeChatSessionState.MigrationSourceSessionId.
            state.MigrationSourceSessionId = agentSession.SessionId;

            // Register in sessions dict
            lock (_sessionLock)
            {
                _nativeSessions[sessionId] = state;
                _activeSessionId = sessionId;
            }

            return state;
        }

        /// <summary>
        /// Wires a session's event pump to whichever <see cref="IAgentSession"/> currently sits in
        /// <see cref="NativeChatSessionState.AgentSession"/>. Called both when a tab is first created
        /// and again by <see cref="RelaunchSessionAsync"/> after a relaunch replaces the process — the
        /// handler closes over the exact instance passed in, so <c>ReferenceEquals</c> in the callback
        /// rejects a stray event from a process this session already tore down (same trap the default
        /// session's <c>OnAgentEventReceived</c> guards against).
        /// </summary>
        private void AttachSessionEventHandler(NativeChatSessionState state)
        {
            IAgentSession agentSession = state?.AgentSession;
            if (agentSession == null) return;

            string sessionId = state.SessionId;
            EventHandler<AgentEvent> handler = (sender, agentEvent) =>
            {
                if (agentEvent == null || !ReferenceEquals(sender, agentSession))
                    return;

                state.PendingEvents.Enqueue(new KeyValuePair<IAgentSession, AgentEvent>(agentSession, agentEvent));
                if (Interlocked.CompareExchange(ref state.EventPumpRunning, 1, 0) != 0)
                    return;

#pragma warning disable VSSDK007, VSTHRD110 // Intentionally fire-and-forget; events arrive on the reader thread
                ThreadHelper.JoinableTaskFactory.RunAsync(() => DrainSessionEventQueueAsync(sessionId, state))
                    .FileAndForget("claudecode/nativemode/event");
#pragma warning restore VSSDK007, VSTHRD110
            };

            state.EventHandler = handler;
            agentSession.Received += handler;
        }

        /// <summary>
        /// Tears down a session's agent process in place — unsubscribes the event pump, disposes the
        /// process and its cancellation token, and clears per-turn/queue state — without touching the
        /// transcript UI or removing the session from <see cref="_nativeSessions"/>. Used by
        /// <see cref="RelaunchSessionAsync"/>, which needs the old process gone before its replacement
        /// starts; full tab teardown instead goes through <see cref="NativeChatSessionState.Dispose"/>.
        /// </summary>
        private void DisposeSessionAgent(NativeChatSessionState state)
        {
            IAgentSession agentSession = state.AgentSession;
            state.AgentSession = null;

            if (agentSession != null && state.EventHandler != null)
            {
                agentSession.Received -= state.EventHandler;
            }
            state.EventHandler = null;

            if (agentSession != null)
            {
                try
                {
                    agentSession.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Native mode: session {state.SessionId} dispose failed: {ex.Message}");
                }
            }

            try
            {
                state.SessionCts?.Cancel();
                state.SessionCts?.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Native mode: session {state.SessionId} token dispose failed: {ex.Message}");
            }
            state.SessionCts = null;

            state.CodexPromptQueue.Clear();
            state.CancelledCodexPromptCount = 0;
            state.IsCodexQueueOwner = false;
            state.CodexTurnRendered?.TrySetResult(true);
            state.CodexTurnRendered = null;
        }

        /// <summary>
        /// Applies a session's queued events strictly in arrival order, one drain loop at a time. Mirrors
        /// <see cref="DrainAgentEventQueueAsync"/> for the default session — see the ordering rationale
        /// on <see cref="NativeChatSessionState.PendingEvents"/>.
        /// </summary>
        private async Task DrainSessionEventQueueAsync(string sessionId, NativeChatSessionState state)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                while (state.PendingEvents.TryDequeue(out KeyValuePair<IAgentSession, AgentEvent> queued))
                {
                    // Left behind by a process this tab has since relaunched (see DrainAgentEventQueueAsync).
                    if (!ReferenceEquals(queued.Key, state.AgentSession))
                        continue;

                    AgentEvent agentEvent = queued.Value;
                    try
                    {
                        ApplyAgentEventToSession(sessionId, state, agentEvent);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Native mode: failed to apply event to session {sessionId}: {ex}");
                    }
                }
            }
            finally
            {
                Volatile.Write(ref state.EventPumpRunning, 0);

                if (!state.PendingEvents.IsEmpty && Interlocked.CompareExchange(ref state.EventPumpRunning, 1, 0) == 0)
                {
#pragma warning disable VSSDK007, VSTHRD110
                    ThreadHelper.JoinableTaskFactory.RunAsync(() => DrainSessionEventQueueAsync(sessionId, state))
                        .FileAndForget("claudecode/nativemode/event");
#pragma warning restore VSSDK007, VSTHRD110
                }
            }
        }

        #endregion

        #endregion
    }
}
