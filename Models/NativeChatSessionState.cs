/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Encapsulates state for a single native-mode chat session
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ClaudeCodeVS.Agents;
using ClaudeCodeVS.UI;

namespace ClaudeCodeVS
{
    /// <summary>
    /// Bundles all session-specific state: agent process, transcript UI, streaming buffers, turn state,
    /// and settings snapshot. Enables independent sessions to run in parallel.
    /// </summary>
    public class NativeChatSessionState
    {
        public NativeChatSessionState(string sessionId, IAgentSession agentSession, ChatTranscriptView transcript, int windowId = 0)
        {
            SessionId = sessionId;
            AgentSession = agentSession;
            ChatTranscript = transcript;
            WindowId = windowId;
            PendingToolCalls = new Dictionary<string, ChatMessageViewModel>(StringComparer.Ordinal);
            CodexPromptQueue = new Queue<string>();
            AttachedFiles = new List<string>();
            SessionCts = new CancellationTokenSource();
        }

        public string SessionId { get; }
        public int WindowId { get; }
        public IAgentSession AgentSession { get; set; }
        public ChatTranscriptView ChatTranscript { get; set; }

        /// <summary>The tab hosting this session (its own VS tab or one inside the single chat window),
        /// so its caption can be kept in sync.</summary>
        public IChatTabHost Window { get; set; }

        /// <summary>
        /// Files staged in this tab's composer (📎, drag &amp; drop, pasted images). Per-session, so an
        /// attachment made in one chat is never sent by another; the panel keeps its own global list.
        /// </summary>
        public List<string> AttachedFiles { get; }

        // Streaming state (per-turn)
        public ChatMessageViewModel StreamingAssistantMessage { get; set; }
        public ChatMessageViewModel StreamingThinkingMessage { get; set; }
        public Dictionary<string, ChatMessageViewModel> PendingToolCalls { get; }

        /// <summary>This chat's running subagents and their cards.</summary>
        internal ClaudeCodeControl.RunningAgentRows RunningAgents { get; } = new ClaudeCodeControl.RunningAgentRows();

        // Turn state
        public DateTime TurnStartedUtc { get; set; }
        public bool TurnInFlight { get; set; }
        public int TurnOutputTokens { get; set; }
        public int TurnInputTokens { get; set; }
        public AgentFinishConfig TurnFinishConfig { get; set; }

        /// <summary>What the tab shows in front of its caption (working, waiting, done, error).</summary>
        public ChatTabStatus TabStatus { get; set; }

        /// <summary>Title taken from the conversation's topic while the user has not named the tab.</summary>
        public string AutoTitle { get; set; }

        /// <summary>Identifies the AI title call in flight; null when none. A reset makes a late answer stale.</summary>
        public object AutoTitleRequest { get; set; }

        /// <summary>
        /// AI title waiting to become the session's name (Claude Code) because the agent had no session
        /// id yet when it arrived; saved at the end of the turn. Null when nothing is waiting.
        /// </summary>
        public string PendingSessionName { get; set; }
        public string LastRateLimitNotice { get; set; }

        /// <summary>
        /// The status line the last completed turn reported (context window in use). Feeds the composer's
        /// usage popup; null until a turn completes, and again after Clear Chat.
        /// </summary>
        public ClaudeStatusLineInput LastStatusLine { get; set; }

        // Codex native queue (one-shot agents)
        public Queue<string> CodexPromptQueue { get; }
        public bool IsCodexQueueOwner { get; set; }
        public TaskCompletionSource<bool> CodexTurnRendered { get; set; }
        public int CancelledCodexPromptCount { get; set; }

        // Lifecycle
        public CancellationTokenSource SessionCts { get; set; }

        /// <summary>
        /// The previous <see cref="IAgentSession.SessionId"/> this tab's agent is carrying forward
        /// through a resume, or the current agent's own (still-unconfirmed) id when it isn't resuming
        /// anything — null once consumed. The CLI is the authority on the id and can hand back a
        /// different one on every relaunch even for the same conversation (see
        /// <c>ClaudeStreamJsonSession.SessionId</c>); since custom titles/colors are keyed by that id
        /// (and shared with the Session History window, so they can't switch to a synthetic key
        /// instead), the next confirmed <c>SessionStarted</c> event migrates the stored entry from this
        /// id to the new one rather than orphaning it. Set by <c>RelaunchSessionAsync</c> and consumed
        /// (cleared) by <c>ApplyAgentEventToSession</c>.
        /// </summary>
        public string MigrationSourceSessionId { get; set; }

        /// <summary>
        /// Directory this tab's agent runs in instead of the solution's workspace, or null. Set for a
        /// GitHub issue fix tab, whose agent works in the issue's own git worktree; relaunches (model,
        /// effort, permission switch, "New chat") keep it.
        /// </summary>
        public string WorkspaceOverride { get; set; }

        /// <summary>
        /// Workspace directory the tab was opened for. Only tabs of the current workspace are
        /// remembered for reopening — a tab left open across a solution switch belongs to the old one.
        /// </summary>
        public string StartedWorkspace { get; set; }

        /// <summary>
        /// Set while a tab reopened with the solution builds its agent: a Claude agent then waits for
        /// the first prompt to launch its CLI. Cleared right after, so relaunches start normally.
        /// </summary>
        public bool DeferAgentLaunch { get; set; }

        /// <summary>GitHub issue this tab is fixing (0 for an ordinary chat); used for the tab caption and to find the tab again.</summary>
        public int IssueNumber { get; set; }

        /// <summary>Title of <see cref="IssueNumber"/>, shown in the tab caption.</summary>
        public string IssueTitle { get; set; }

        // Claude-specific
        public ClaudeSessionOptions ClaudeOptions { get; set; }

        // Session settings snapshot. Seeded from the global settings at CreateAndRegisterSession
        // time, then mutated independently by this tab's own selector menus (v163.0) — never written
        // back to Settings, which is why a parallel tab can run Opus while the panel stays on Sonnet.
        public AiProvider SelectedProvider { get; set; }
        public string SelectedModel { get; set; }
        public ClaudeModel SelectedClaudeModel { get; set; }
        public EffortLevel SelectedEffortLevel { get; set; }
        public CodexReasoningLevel SelectedCodexReasoningLevel { get; set; }
        public bool SkipPermissions { get; set; }
        public bool PlanMode { get; set; }
        public bool AutoPermissions { get; set; }
        public bool ManualMode { get; set; }

        /// <summary>
        /// Session mode picked in this tab's "Mode" selector (an ACP agent's mode — OpenCode's primary
        /// agent), re-applied when the tab's agent is relaunched. Empty: the agent's own default.
        /// </summary>
        public string AcpModeId { get; set; }

        /// <summary>
        /// The mode this tab's conversation moved to when its plan was approved, or null. Overrides the
        /// four flags above until the tab starts a fresh conversation or the user picks a mode (#181).
        /// </summary>
        public ClaudePermissionChoice? PlanExitChoice { get; set; }

        /// <summary>
        /// Set when this tab's plan was approved out of Plan mode: the mode the approval moved to
        /// (<see cref="PlanRestoreFrom"/> — Accept edits, or Skip permissions) is for that plan only
        /// (issue #210), so the end of the turn puts <see cref="PlanExitChoice"/> back to
        /// <see cref="PlanRestoreChoice"/> — the mode the conversation was in before the approval,
        /// normally Plan mode again.
        /// </summary>
        public bool PlanRestorePending { get; set; }
        public ClaudePermissionChoice? PlanRestoreChoice { get; set; }
        public ClaudePermissionChoice? PlanRestoreFrom { get; set; }

        /// <summary>
        /// A permission pick that waits for this tab's plan to end (issue #193): the notice to show
        /// when it applies, and the agent session it was picked for (a relaunch replaces it, and the
        /// new one already launches with the pick).
        /// </summary>
        public string DeferredPermissionNotice { get; set; }
        public IAgentSession DeferredPermissionAgent { get; set; }

        /// <summary>
        /// Serializes this session's own relaunches (model/effort/permission switch, "New chat").
        /// Deliberately separate from the panel's <c>_nativeLifecycleSemaphore</c>: that one also
        /// guards a full agent switch, which never touches a parallel session, so sharing it would
        /// make an unrelated tab's relaunch wait on this tab for no reason.
        /// </summary>
        public SemaphoreSlim RelaunchLock { get; } = new SemaphoreSlim(1, 1);

        // Event handler for cleanup
        internal EventHandler<AgentEvent> EventHandler { get; set; }

        /// <summary>
        /// Events queued for this session, drained strictly in arrival order by the pump in
        /// <c>ClaudeCodeControl.NativeMode.cs</c>. An independent fire-and-forget
        /// <c>SwitchToMainThreadAsync</c> per event has no ordering guarantee once anything on the main
        /// thread pumps a nested message loop (a modal permission dialog, for one), so this queue plus
        /// <see cref="EventPumpRunning"/> is what guarantees streamed text renders in the order the
        /// agent sent it. Each event carries the process that raised it, so the drain drops what a
        /// relaunched process left behind.
        /// </summary>
        internal readonly ConcurrentQueue<KeyValuePair<IAgentSession, AgentEvent>> PendingEvents =
            new ConcurrentQueue<KeyValuePair<IAgentSession, AgentEvent>>();

        /// <summary>1 while a drain loop owns <see cref="PendingEvents"/>; guards against a second loop starting. Plain field (not a property) so it can be passed to Interlocked by ref.</summary>
        internal int EventPumpRunning;

        public void Dispose()
        {
            try { ChatTranscript?.AbandonPendingInteractions(); } catch { }
            try { PendingToolCalls.Clear(); } catch { }
            try { RunningAgents.Reset(ChatTranscript?.RunningAgents); } catch { }
            try { CodexPromptQueue.Clear(); } catch { }
            try { CodexTurnRendered?.TrySetResult(true); } catch { }
            try { while (PendingEvents.TryDequeue(out _)) { } } catch { }
            try { AttachedFiles.Clear(); } catch { }
            try { if (AgentSession != null && EventHandler != null) AgentSession.Received -= EventHandler; } catch { }
            try { AgentSession?.Dispose(); } catch { }
            try { SessionCts?.Cancel(); SessionCts?.Dispose(); } catch { }
            try { RelaunchLock?.Dispose(); } catch { }
            ChatTranscript = null;
            AgentSession = null;
            Window = null;
        }
    }
}
