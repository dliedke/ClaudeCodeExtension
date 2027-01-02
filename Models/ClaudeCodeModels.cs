/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Data models and enums for Claude Code extension
 *
 * *******************************************************************************************************************/

using System;

namespace ClaudeCodeVS
{
    /// <summary>
    /// AI Provider types supported by the extension.
    /// Explicit ordinals preserve previously-serialized SelectedProvider values
    /// in user settings across removals (ordinal 6 was QwenCode, now retired).
    /// </summary>
    public enum AiProvider
    {
        ClaudeCode = 0,
        ClaudeCodeWSL = 1,
        Codex = 2,
        CodexNative = 3,
        CursorAgent = 4,
        CursorAgentNative = 5,
        // 6 = QwenCode (removed in v10.12)
        OpenCode = 7,
        Devin = 8,
        Pi = 9,
        Antigravity = 10,
        Reasonix = 11,
        DevinNative = 12,
        // A new ordinal, not the retired 6: a settings file still carrying 6 from v10.11 or
        // earlier must keep falling back to Claude Code rather than silently launching Qwen Code.
        QwenCode = 13,
        Grok = 14
    }

    /// <summary>
    /// Claude model types for Claude Code and Claude Code WSL
    /// </summary>
    public enum ClaudeModel
    {
        Opus,
        Sonnet,
        Haiku,
        Fable,
        OpusPlan
    }

    /// <summary>
    /// Effort levels for Claude Code reasoning
    /// </summary>
    public enum EffortLevel
    {
        Auto,
        Low,
        Medium,
        High,
        Max,
        // Appended after Max to keep the existing persisted integer values stable
        // (Auto=0..Max=4). The slider order (see _effortSliderOrder) presents:
        // Auto, Low, Medium, High, XHigh ("Extra High"), Max, Ultracode (Auto again since v280.0).
        // Ultracode maps to /effort ultracode (xhigh effort + dynamic workflows).
        XHigh,
        Ultracode
    }

    /// <summary>
    /// Reasoning levels accepted by Codex through <c>model_reasoning_effort</c>.
    /// </summary>
    public enum CodexReasoningLevel
    {
        /// <summary>Let the selected model choose its own default reasoning level.</summary>
        Default,
        Low,
        Medium,
        High,
        XHigh,
        Max,
        Ultra
    }


    /// <summary>
    /// Theme preference for the extension's terminal panel.
    /// Controls whether the terminal colors follow Visual Studio's theme
    /// or are forced to dark/light regardless of the IDE.
    /// </summary>
    public enum ThemePreference
    {
        /// <summary>
        /// Automatically follow the Visual Studio IDE theme (default behavior)
        /// </summary>
        Automatic,

        /// <summary>
        /// Always use dark theme regardless of VS IDE theme
        /// </summary>
        Dark,

        /// <summary>
        /// Always use light theme regardless of VS IDE theme
        /// </summary>
        Light,

        /// <summary>
        /// Use a specific user-chosen background color regardless of VS IDE theme.
        /// The color is stored in <see cref="ClaudeCodeSettings.CustomThemeColorArgb"/>.
        /// </summary>
        Custom
    }
    /// <summary>
    /// Terminal emulator type for the embedded terminal
    /// </summary>
    public enum TerminalType
    {
        /// <summary>
        /// Windows built-in Command Prompt (conhost.exe)
        /// </summary>
        CommandPrompt,

        /// <summary>
        /// Windows Terminal (modern terminal with better emoji/unicode support)
        /// </summary>
        WindowsTerminal
    }

    /// <summary>
    /// Orientation of the split between the prompt panel and the embedded terminal.
    /// Horizontal = stacked (top/bottom, the classic layout); Vertical = side-by-side
    /// (left/right). Combined with <see cref="ClaudeCodeSettings.InvertLayout"/> this
    /// yields the four "prompt panel position" choices: Top, Bottom, Left, Right.
    /// </summary>
    public enum LayoutOrientation
    {
        /// <summary>Prompt and terminal stacked vertically (top/bottom split).</summary>
        Horizontal,

        /// <summary>Prompt and terminal placed side by side (left/right split).</summary>
        Vertical
    }

    /// <summary>
    /// Action automatically performed when the AI agent finishes a turn
    /// (used by the "On Agent Finish" feature). Claude Code only.
    /// </summary>
    public enum AgentFinishActionType
    {
        None,
        BuildSolution,
        RebuildSolution,
        Run,
        RunWithoutDebugging,
        RunTests,
        RunScript,
        SendToAgent
    }

    /// <summary>
    /// Features that the user can promote from the toolbar dropdown menus to a
    /// dedicated one-click toolbar button. A feature listed in
    /// <see cref="ClaudeCodeSettings.VisibleToolbarButtons"/> appears as a button and is
    /// removed from its dropdown menu; otherwise it stays in the "⚙" menu. See
    /// ClaudeCodeControl.ProviderManagement.cs (RefreshToolbarLayout).
    /// </summary>
    public enum ToolbarButton
    {
        UpdateAgent,
        DetachTerminal,
        RestartAgent,
        ViewChanges,
        SessionHistory,
        ShowUsage,
        SetWorkingDirectory,
        SendBuildErrors,
        GenerateCommitMessage,
        GenerateCommitMessageAndPush,
        RecommendModel,
        GitHubIssues,

        // v280.0: the toolbar's own controls, so they can be moved like the features. Appended at the
        // end because the settings file stores the ordinal. They are positions in ToolbarButtonOrder,
        // never entries of VisibleToolbarButtons: ☰ is shown per ShowToolsMenuButton, ⚡ whenever a
        // custom command exists, and ⚙ always.

        /// <summary>☰ Tools: the dropdown of every feature not promoted to a button.</summary>
        ToolsMenu,

        /// <summary>⚡ Custom Commands.</summary>
        CustomCommands,

        /// <summary>⚙ Settings / code agent selection. Always shown.</summary>
        Settings,

        // v291.0: the two remaining panel-only controls, so nothing in the toolbar is outside the order
        // any more. Appended for the same ordinal reason. Shown by the mode, never promoted: 📎 goes with
        // the panel's prompt box, 🤖 with the embedded terminal.

        /// <summary>📎 Attach / Insert Content menu of the panel's prompt box.</summary>
        AttachMenu,

        /// <summary>🤖 Model / effort / permissions menu of the embedded terminal.</summary>
        ModelMenu
    }

    /// <summary>
    /// Look of the native chat's icons: the chat tab status glyphs, the composer toolbar, the live
    /// spinner and the turn footer. Classic keeps the original Unicode/emoji glyphs; Modern uses
    /// Visual Studio's own icon set and colored status emoji.
    /// </summary>
    public enum ChatIconStyle
    {
        Classic,
        Modern
    }

    /// <summary>
    /// When the native chat opens a thinking row by itself. Thinking is the agent's working space and
    /// stays collapsed, but an agent sometimes explains a choice only there and goes straight to a
    /// question card, leaving the card without its context.
    /// </summary>
    public enum ChatThinkingDisplay
    {
        /// <summary>Thinking rows stay collapsed until clicked.</summary>
        Collapsed,

        /// <summary>The thinking row right before a question card opens with the card.</summary>
        OpenBeforeQuestion,

        /// <summary>Every live thinking row opens once it is finished.</summary>
        AlwaysOpen
    }

    /// <summary>
    /// What the right-hand column of the native chat's welcome card shows when a new conversation opens.
    /// </summary>
    public enum WelcomeCardContent
    {
        /// <summary>Neither: the card shows only the agent, model and workspace.</summary>
        Nothing,

        /// <summary>The getting-started tips only; the recent conversations are not read.</summary>
        TipsOnly,

        /// <summary>The workspace's recent conversations only, with no tips (not even when there are none).</summary>
        RecentOnly,

        /// <summary>Recent conversations with the tips behind a "Show tips" link, or the tips when there are none.</summary>
        RecentAndTips
    }

    /// <summary>
    /// What a chat tab shows in front of its caption while its session works, in the Modern icon
    /// style. The caption is plain text, so only emoji can carry color, and none comes as a blue
    /// animation: the choice is a blue static icon or an animated one in its own colors.
    /// </summary>
    public enum ChatWorkingTabIcon
    {
        /// <summary>🔄, static, blue.</summary>
        Arrows,

        /// <summary>🕐 → 🕛, twelve frames.</summary>
        Clock,

        /// <summary>🌑 → 🌘, eight frames.</summary>
        Moon
    }

    /// <summary>
    /// One native chat tab remembered for <see cref="ClaudeCodeSettings.ReopenChatTabsWithSolution"/>:
    /// which agent conversation it showed and the tab's own model/effort/permission choices. The
    /// title and color need no copy — they are stored by conversation id already.
    /// </summary>
    public class SavedChatTab
    {
        public AiProvider Provider { get; set; }

        /// <summary>The CLI's conversation id, resumed when the tab is reopened.</summary>
        public string SessionId { get; set; } = string.Empty;

        /// <summary>The main chat tab, which follows the global settings; the rest are parallel tabs.</summary>
        public bool IsDefault { get; set; }

        /// <summary>Automatic tab title (first prompt or AI topic), so the caption is right before the first turn.</summary>
        public string Title { get; set; } = string.Empty;

        public string SelectedModel { get; set; } = string.Empty;
        public ClaudeModel SelectedClaudeModel { get; set; } = ClaudeModel.Sonnet;
        public EffortLevel SelectedEffortLevel { get; set; } = EffortLevel.High;
        public CodexReasoningLevel SelectedCodexReasoningLevel { get; set; } = CodexReasoningLevel.Default;
        public bool SkipPermissions { get; set; }
        public bool PlanMode { get; set; }
        public bool AutoPermissions { get; set; }
        public bool ManualMode { get; set; }
    }

    /// <summary>
    /// User-defined shortcut for a frequently sent prompt or slash command.
    /// Surfaced in a dropdown next to the toolbar so the user can dispatch
    /// canned prompts (e.g. "/codex-review", "explain this file") to the
    /// active code agent without retyping them.
    /// </summary>
    public class CustomCommand
    {
        /// <summary>
        /// Display label shown in the toolbar dropdown menu.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Literal text sent to the terminal when the menu item is clicked.
        /// May be a slash command, a free-form prompt, or any string the
        /// active agent understands.
        /// </summary>
        public string Command { get; set; } = string.Empty;
    }

    /// <summary>
    /// Configuration for the "On Agent Finish" feature: optional sound + visible
    /// notification and an action (build/run/tests/script/chained command) triggered
    /// when a Claude Code turn completes. Detection rides the JSONL transcript, so the
    /// feature is Claude Code only. See ClaudeCodeControl.AgentCompletion.cs.
    /// </summary>
    public class AgentFinishConfig
    {
        /// <summary>Master switch. When false the completion watcher never arms.</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>Play a system sound when the agent finishes.</summary>
        public bool PlaySound { get; set; } = true;

        /// <summary>
        /// Play a distinct sound when the agent stops and waits for the user's answer
        /// (a yes/no confirmation or a selection menu) instead of finishing the turn.
        /// Uses a different tone than <see cref="PlaySound"/> so the two are audibly
        /// distinguishable. Independent of <see cref="PlaySound"/>. Default false.
        /// </summary>
        public bool PlayQuestionSound { get; set; } = false;

        /// <summary>Show a Visual Studio info bar when the agent finishes.</summary>
        public bool ShowToast { get; set; } = true;

        /// <summary>
        /// Seconds the terminal must stay idle (no on-screen change) before a turn is
        /// considered complete. Guards against firing during brief pauses mid-turn.
        /// Clamped to 2–120 in the UI. Native mode has no console to watch — the agent's
        /// protocol says when the turn ended — so it forces this to 1.
        /// </summary>
        public int IdleSeconds { get; set; } = 5;

        /// <summary>Action to run when the agent finishes.</summary>
        public AgentFinishActionType Action { get; set; } = AgentFinishActionType.None;

        /// <summary>
        /// Script path (for <see cref="AgentFinishActionType.RunScript"/>) or literal
        /// command text (for <see cref="AgentFinishActionType.SendToAgent"/>). Ignored
        /// by the built-in Visual Studio actions.
        /// </summary>
        public string ScriptOrCommand { get; set; } = string.Empty;

        /// <summary>
        /// When true, script windows opened by <see cref="AgentFinishActionType.RunScript"/>
        /// close automatically after the script finishes. When false, they stay open so
        /// the output can be read.
        /// </summary>
        public bool AutoCloseScript { get; set; } = false;

        /// <summary>
        /// When true, <see cref="AgentFinishActionType.Run"/> and
        /// <see cref="AgentFinishActionType.RunWithoutDebugging"/> clean the solution before launching.
        /// </summary>
        public bool CleanBeforeRun { get; set; } = true;

        /// <summary>
        /// When true, <see cref="AgentFinishActionType.Run"/> and
        /// <see cref="AgentFinishActionType.RunWithoutDebugging"/> rebuild the solution before launching.
        /// </summary>
        public bool RebuildBeforeRun { get; set; } = true;

        /// <summary>Only run the action when the agent actually changed files (git working tree dirty).</summary>
        public bool RequireFileChanges { get; set; } = false;

        /// <summary>
        /// When true, the action is offered as a button on the notification and runs
        /// only if the user clicks it. When false it runs automatically.
        /// </summary>
        public bool Confirm { get; set; } = true;

        /// <summary>
        /// Optional text sent to the agent after <see cref="Action"/> completes
        /// successfully (e.g. "Commit and push the changes"). Ignored when empty, or
        /// when <see cref="Action"/> is <see cref="AgentFinishActionType.None"/> or
        /// <see cref="AgentFinishActionType.SendToAgent"/> (that action already sends
        /// text, so a second one would race the agent's next turn). When
        /// <see cref="Confirm"/> is true, this fires from its own follow-up
        /// notification/button shown after the main action's button is confirmed,
        /// rather than silently chaining behind the first click.
        /// </summary>
        public string FollowUpSendToAgent { get; set; } = string.Empty;

        /// <summary>
        /// When true, the follow-up step runs the built-in "Generate Commit Message" action
        /// (the same flow as the toolbar/☰ Tools button) instead of sending
        /// <see cref="FollowUpSendToAgent"/> as literal text. Set via the follow-up field's
        /// "Generate Commit Message" preset; picking the other preset or typing custom text
        /// clears it back to a literal text send.
        /// </summary>
        public bool FollowUpGenerateCommitMessage { get; set; } = false;

        /// <summary>
        /// When true, the follow-up step runs the built-in "Generate Commit Message, Commit and
        /// Push" action (the same flow as the toolbar/☰ Tools button) instead of sending
        /// <see cref="FollowUpSendToAgent"/> as literal text or just drafting the message. Set via
        /// the follow-up field's "Generate Commit Message, Commit and Push" preset; mutually
        /// exclusive with <see cref="FollowUpGenerateCommitMessage"/> — picking either preset or
        /// typing custom text clears both back to a literal text send.
        /// </summary>
        public bool FollowUpGenerateCommitMessageAndPush { get; set; } = false;
    }

    /// <summary>
    /// Summary metadata for a persisted Claude Code or Codex session. Claude sessions are loaded
    /// from their JSONL transcripts; Codex summaries come from App Server's thread API. Built
    /// in-memory by the session-history dialog, never persisted.
    /// </summary>
    public class SessionInfo
    {
        /// <summary>Session UUID (also the JSONL filename without extension).</summary>
        public string SessionId { get; set; } = string.Empty;

        /// <summary>Absolute path to the JSONL transcript on disk.</summary>
        public string FilePath { get; set; } = string.Empty;

        /// <summary>First user-typed message in the session, trimmed for the list preview.</summary>
        public string Preview { get; set; } = string.Empty;

        /// <summary>
        /// Claude Code only: git branch the session was last on, as the transcript records it. Empty
        /// outside a git repository or when the provider does not record it.
        /// </summary>
        public string GitBranch { get; set; } = string.Empty;

        /// <summary>
        /// User-assigned custom title for this session (issue #95). Empty when the user has
        /// not renamed the session, in which case <see cref="Preview"/> is shown instead.
        /// Loaded from <see cref="ClaudeCodeSettings.SessionCustomTitles"/>; not parsed from
        /// the transcript.
        /// </summary>
        public string CustomTitle { get; set; } = string.Empty;

        /// <summary>
        /// The session's effective name: the user-assigned <see cref="CustomTitle"/> when set,
        /// otherwise the first-prompt <see cref="Preview"/>. Always non-empty for a parsed
        /// session (ParseSessionFile substitutes "(no user messages)"), so the exported
        /// transcript's Title field is never absent.
        /// </summary>
        public string DisplayTitle =>
            !string.IsNullOrWhiteSpace(CustomTitle) ? CustomTitle : Preview;

        /// <summary>
        /// Count of user + assistant messages, or -1 when the provider's list API does not return a
        /// count without loading the full transcript.
        /// </summary>
        public int MessageCount { get; set; }

        /// <summary>Sum of input + output tokens, or -1 when unavailable from the list API.</summary>
        public int TokenCount { get; set; }

        /// <summary>File mtime — used to sort the list newest-first.</summary>
        public System.DateTime LastModified { get; set; }

        /// <summary>Working directory recorded in the transcript (the original cwd of the session).</summary>
        public string Cwd { get; set; } = string.Empty;

        /// <summary>Provider and environment that own this session.</summary>
        public AiProvider Provider { get; set; }

        /// <summary>
        /// Claude Code only: the name stored in the transcript itself (its last <c>custom-title</c>
        /// record, set in the CLI or synced from here). Null when the transcript has none.
        /// </summary>
        public string TranscriptTitle { get; set; }

        /// <summary>
        /// Claude Code only (issue #276): the directory, inside another git worktree of the same
        /// repository, whose project folder holds this session. Empty for the open workspace's own sessions.
        /// </summary>
        public string WorktreePath { get; set; } = string.Empty;
    }

    /// <summary>
    /// A user-defined label that can be put on a session in Session History (issue #278): a name,
    /// a color and whether sessions carrying it are left out while the list shows all labels.
    /// </summary>
    public class SessionLabel
    {
        /// <summary>Stable id the session assignments point to, so renaming a label keeps them.</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>Name shown on the badge and in the menus.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Badge color, "#RRGGBB".</summary>
        public string Color { get; set; } = string.Empty;

        /// <summary>
        /// When true, sessions with this label are hidden while the label filter is "All labels"
        /// (e.g. "Done"); choosing the label itself in the filter still lists them.
        /// </summary>
        public bool HideInList { get; set; }
    }

    /// <summary>
    /// Represents a single prompt history entry with optional file attachments
    /// </summary>
    public class PromptHistoryEntry
    {
        /// <summary>
        /// The prompt text
        /// </summary>
        public string Text { get; set; } = string.Empty;

        /// <summary>
        /// File paths that were attached when the prompt was sent
        /// </summary>
        public System.Collections.Generic.List<string> FilePaths { get; set; } = new System.Collections.Generic.List<string>();
    }

    /// <summary>
    /// A provider's model list as last read from its CLI, with the moment it was read. Cached in
    /// the settings file so the model menu opens filled in instead of starting a process every
    /// time — the lists only change when the CLI is updated.
    /// </summary>
    public class ModelCatalogCache
    {
        public System.Collections.Generic.List<Agents.ModelOption> Models { get; set; }
            = new System.Collections.Generic.List<Agents.ModelOption>();

        /// <summary>UTC timestamp of the CLI call that produced <see cref="Models"/>.</summary>
        public System.DateTime FetchedUtc { get; set; }
    }

    /// <summary>
    /// Settings configuration for Claude Code extension
    /// </summary>
    public class ClaudeCodeSettings
    {
        /// <summary>
        /// Captures any unknown JSON properties so that older DLL versions
        /// do not silently discard settings added by newer versions.
        /// </summary>
        [Newtonsoft.Json.JsonExtensionData]
        public System.Collections.Generic.IDictionary<string, Newtonsoft.Json.Linq.JToken> AdditionalData { get; set; }

        /// <summary>
        /// If true, Enter key sends the prompt (Shift+Enter for newline).
        /// If false, Enter inserts a newline and the Send button is shown to submit.
        /// </summary>
        public bool SendWithEnter { get; set; } = true;

        /// <summary>
        /// If true (and <see cref="SendWithEnter"/> is false), Ctrl+Enter sends the prompt
        /// while plain Enter inserts a newline. Lets users avoid accidentally sending an
        /// incomplete prompt with a stray Enter tap while still having a keyboard send shortcut.
        /// Ignored when <see cref="SendWithEnter"/> is true. See issue #70.
        /// </summary>
        public bool SendWithCtrlEnter { get; set; } = false;

        /// <summary>
        /// If true, the panel's ▶ Send button ("Button only" mode) sits in the toolbar strip just left
        /// of 📎, where it lived before v227.0, instead of the bottom-right corner of the prompt box.
        /// The native chat composer's own Send button is not affected.
        /// </summary>
        public bool SendButtonInToolbar { get; set; } = false;

        /// <summary>
        /// If true, prompts above ~1 KB are written to a temp file and only a file reference
        /// (`Prompt content saved to: &lt;path&gt;`) is pasted into the terminal. This avoids the
        /// conhost INPUT_RECORD buffer overflow that truncates the front of large pastes and
        /// preserves the `Files attached:` list which would otherwise fall off the front.
        /// If false, the prompt is pasted inline regardless of size (legacy behavior).
        /// See issue #48.
        /// </summary>
        public bool SendLargePromptsAsFile { get; set; } = false;

        /// <summary>
        /// If true, the clipboard is never used to send a prompt. The assembled prompt is always
        /// written to a temp file and only a short file reference is injected into the terminal via
        /// OS-level Unicode keystrokes (SendInput). For users whose clipboard is held by another app
        /// (clipboard managers, RDP redirection, security tooling) so paste-based sending fails.
        /// If false, the normal clipboard paste path is used. See issue #61.
        /// </summary>
        public bool DisableClipboardSend { get; set; } = false;

        /// <summary>
        /// When true, "Send Selection" only inserts the file reference (path + line numbers)
        /// without the code block. Default false.
        /// </summary>
        public bool SendSelectionReferenceOnly { get; set; } = false;

        /// <summary>
        /// When true, the empty prompt box (panel or chat tab) shows the last prompt sent there, dimmed
        /// (issue #201) — a reminder of what the agent is working on while its output scrolls by.
        /// It is display only: typing replaces it and it is never sent. Default false.
        /// </summary>
        public bool KeepLastPromptVisible { get; set; } = false;

        /// <summary>
        /// When true (the default, as in Claude Code's own VS Code extension), native-mode Claude chats
        /// ask the CLI to suggest the next prompt after each answer. Shown dimmed in the empty prompt
        /// box, taken with Tab. Read when a chat launches; turning it off also hides it at once. Also
        /// covers the suggestions of Qwen Code and Grok (experimental, not tested against the real CLIs).
        /// </summary>
        public bool PromptSuggestionsEnabled { get; set; } = true;

        /// <summary>
        /// When true, typing "- " or "* " at the start of a line in the prompt box (panel and chat
        /// composer) turns it into a "• " bullet, as Claude.ai does; a new line continues the list.
        /// The bullet is sent as typed. Default false (opt-in). Issue #269, see UI/PromptBulletLists.cs.
        /// </summary>
        public bool AutoBulletPromptLists { get; set; } = false;

        /// <summary>
        /// "@" file picker on/off. When false, typing "@" in the prompt is plain text: no popup and
        /// no workspace indexing. Default true. See ClaudeCodeControl.AtMention.cs.
        /// </summary>
        public bool AtMentionEnabled { get; set; } = true;

        /// <summary>
        /// "@" file picker: file types to list (e.g. ".cs, .lua"); empty = every file. Folders are
        /// shown only when they contain a matching file. Issue #174. See ClaudeCodeControl.AtMention.cs.
        /// </summary>
        public string AtMentionFileTypes { get; set; } = string.Empty;

        /// <summary>
        /// "@" file picker: extra folders to leave out of the index, on top of the built-in list
        /// (bin, obj, .git, node_modules, ...). A bare name ("Plugins") is excluded at any depth; a
        /// path ("Assets/Plugins") only there. Empty = built-in list only. Issue #174.
        /// </summary>
        public string AtMentionExcludedFolders { get; set; } = string.Empty;

        /// <summary>
        /// When true, whenever a Visual Studio build finishes with one or more errors, the
        /// errors (and warnings, for context) are automatically formatted and sent to the
        /// active code agent's prompt so it can fix them. Opt-in, default false. Only sends
        /// when an agent terminal is running and at least one error is present. See
        /// ClaudeCodeControl.BuildErrors.cs.
        /// </summary>
        public bool AutoSendBuildErrorsToAgent { get; set; } = false;

        /// <summary>
        /// When true, the first user-initiated prompt for a workspace runs `git pull` in its
        /// repository, so the agent never starts editing code that is already out of date on the
        /// remote. Opt-in, default false since v309.0 (issue #264: an unexpected pull surprised users
        /// who merge coworkers' changes by hand). Once per repository per session, not per prompt.
        /// Skipped when there is no repository, no tracking branch, or a turn is already in flight.
        /// See ClaudeCodeControl.GitSync.cs.
        /// </summary>
        public bool AutoGitPullBeforePrompt { get; set; } = false;

        /// <summary>
        /// One-time migration marker (v309.0): settings files written before it always carried
        /// <see cref="AutoGitPullBeforePrompt"/> = true (the old default), so the first load of such a
        /// file turns auto-pull off. True by default so a fresh install is never "migrated"; an old
        /// file is recognized by this key being absent. See MigrateAutoGitPullDefaultOff.
        /// </summary>
        public bool AutoGitPullDefaultOffMigrated { get; set; } = true;

        /// <summary>
        /// When true, unhandled runtime exceptions caught by the Visual Studio debugger are
        /// automatically formatted (type, message, stack trace) and sent to the active code
        /// agent's prompt so it can fix them. Opt-in, default false. Only sends when an agent
        /// terminal is running and the break is an unhandled exception. See
        /// ClaudeCodeControl.RuntimeErrors.cs.
        /// </summary>
        public bool AutoSendRuntimeErrorsToAgent { get; set; } = false;

        /// <summary>
        /// When true, Claude Code in native mode has each file checked out through Visual Studio's
        /// source control before the agent writes it, in solutions bound to TFVC (Azure DevOps /
        /// Team Foundation Server). Default true; a no-op for every other repository. If the checkout
        /// fails the edit is blocked and the agent is told to ask the user. See
        /// ClaudeCodeControl.TfvcCheckout.cs.
        /// </summary>
        public bool AutoTfvcCheckout { get; set; } = true;

        /// <summary>
        /// Pixel height the prompt section starts at, and the value a corrupt saved
        /// position is healed back to (see ClaudeCodeControl.ResolveRestoredSplitterPosition).
        /// </summary>
        public const double DefaultSplitterPosition = 236.0;

        /// <summary>
        /// Saved position of the grid splitter (in pixels)
        /// </summary>
        public double SplitterPosition { get; set; } = DefaultSplitterPosition;

        /// <summary>
        /// Currently selected AI provider
        /// </summary>
        public AiProvider SelectedProvider { get; set; } = AiProvider.ClaudeCode;

        /// <summary>
        /// If true, the panel shows a native chat transcript instead of the embedded terminal, driven
        /// by the agent CLI's headless JSON protocol. One global switch rather than one per provider:
        /// providers with no structured channel simply keep using the terminal.
        /// On by default (since v179.0) — native chat is now the standard first-run experience;
        /// existing users keep whatever they already had saved in their settings file.
        /// </summary>
        public bool UseNativeMode { get; set; } = true;

        /// <summary>
        /// If true, the panel's prompt box auto-collapses while native mode is on and the chat is
        /// showing in its own document tab — that tab's composer is a full replacement for it, so
        /// the panel box would just be a second, out-of-sync place to type. Ignored (the prompt box
        /// stays visible) whenever the chat is docked back in the panel: there it is still the only
        /// input surface, and the composer only shows its action row (see
        /// <see cref="ClaudeCodeControl"/>'s <c>ResolveComposerMode</c>). On by default —
        /// this is the panel decluttering issue #151 asked for. Independent of
        /// <see cref="HidePromptPanel"/>, which hides the box unconditionally.
        /// </summary>
        public bool AutoHidePromptInNativeMode { get; set; } = true;

        /// <summary>
        /// If true, the panel itself is hidden once native mode's chat is showing in its own document
        /// tab — by then the panel holds nothing but the usage bars and a Show Chat button. It comes
        /// back whenever the chat docks back into it or native mode ends, and View &gt; Other Windows
        /// &gt; Claude Code Extension still shows it on demand. On by default.
        /// </summary>
        public bool AutoHidePanelInNativeMode { get; set; } = true;

        /// <summary>
        /// If true, every native-mode chat opens as a tab inside one "Claude Code Chat" window
        /// (<c>ChatContainerToolWindow</c>), whose position VS remembers, instead of each chat being
        /// its own VS document tab placed wherever VS decides. Read when the first chat tab of a Visual
        /// Studio session is created, so a change applies after a restart. Default false.
        /// </summary>
        public bool ChatTabsInOneWindow { get; set; } = false;

        /// <summary>
        /// If true, each native chat tab shows what its session is doing in front of its caption:
        /// working, waiting for the user's answer, done or error. On by default.
        /// </summary>
        public bool ShowChatTabStatus { get; set; } = true;

        /// <summary>
        /// If true, a parallel native chat tab that stops for a question, plan review or permission is
        /// not brought forward (nor its composer focused): the tab the user is typing in keeps focus and
        /// the waiting tab is marked only by its status glyph. Off by default (issue #274).
        /// </summary>
        public bool KeepFocusWhenChatNeedsInput { get; set; } = false;

        /// <summary>
        /// Icon set of the native chat: tab status glyphs, composer toolbar, live spinner and turn
        /// footer. Classic by default, so an update changes nothing until the user opts in.
        /// </summary>
        public ChatIconStyle ChatIconStyle { get; set; } = ChatIconStyle.Classic;

        /// <summary>Chat tab icon while the session works, in the Modern icon style. Clock by default.</summary>
        public ChatWorkingTabIcon ChatWorkingTabIcon { get; set; } = ChatWorkingTabIcon.Clock;

        /// <summary>
        /// If true, the native chat shows token counts in the live status line and in each turn's
        /// footer. The composer's usage ring is not affected. On by default.
        /// </summary>
        public bool ShowChatTokenCounts { get; set; } = true;

        /// <summary>
        /// If true, a tool call that fails (a command with a non-zero exit code, an edit that did not
        /// apply) opens its card in the native chat by itself. Off leaves it collapsed, still marked as
        /// failed. On by default.
        /// </summary>
        public bool ExpandFailedToolCalls { get; set; } = true;

        /// <summary>
        /// If true (default), a Claude Code native chat shows each running subagent and its current step
        /// above the status line, and puts it into the conversation with its report when it ends. Off
        /// leaves the Agent card where it was called. Applies to subagents started afterwards.
        /// </summary>
        public bool ShowRunningSubagents { get; set; } = true;

        /// <summary>
        /// If true (default), a Claude Code native chat goes back to Plan mode once the turn that
        /// carried out an approved plan ends (issue #210). False keeps the conversation in the mode the
        /// plan was approved with — Accept edits, Manual or Skip permissions (issue #268). New chats
        /// and Restart still start in the saved choice either way.
        /// </summary>
        public bool ReturnToPlanModeAfterPlan { get; set; } = true;

        /// <summary>
        /// If true, a Claude Code native chat in Skip permissions mode allows the tool permissions the CLI
        /// still asks for; plans and questions keep waiting for the user. Off by default — it removes the
        /// last confirmation before a risky command.
        /// </summary>
        public bool AutoApproveToolsWhenSkippingPermissions { get; set; } = false;

        /// <summary>
        /// When the native chat opens a thinking row by itself: never (default), only the one right
        /// before a question card, or every live one once finished. Thinking replayed from a resumed
        /// transcript always stays collapsed.
        /// </summary>
        public ChatThinkingDisplay ChatThinkingDisplay { get; set; } = ChatThinkingDisplay.Collapsed;

        /// <summary>
        /// If true, the native chat's live status line always says "Thinking…" instead of rotating
        /// through playful verbs ("Pondering…", "Noodling…"). Off by default.
        /// </summary>
        public bool PlainChatWorkingStatus { get; set; }

        /// <summary>
        /// Native chat: code blocks are syntax highlighted like the Visual Studio editor colours the same
        /// language, in the current theme's Fonts and Colors (diff blocks: added/removed lines). On by default.
        /// </summary>
        public bool HighlightChatCodeBlocks { get; set; } = true;

        /// <summary>
        /// Native chat file links: file types (e.g. ".sql, .html, .pdf") that open in their default
        /// Windows program instead of a Visual Studio editor. Empty (default) = every file opens in
        /// Visual Studio as before. Program and script types are never opened this way. Issue #271.
        /// </summary>
        public string ChatLinkExternalFileTypes { get; set; } = string.Empty;

        /// <summary>
        /// Native chat composer: shows a 🎤 button that opens Windows voice typing (Win+H) on the
        /// prompt box. On by default since v343.0. The CLI's own voice mode only exists in the terminal.
        /// </summary>
        public bool ShowVoiceTypingButton { get; set; } = true;

        /// <summary>
        /// One-time migration marker (v343.0): earlier settings files always carried
        /// <see cref="ShowVoiceTypingButton"/>, normally as the old default (false), so the first load of
        /// a file without this key turns the button on. True by default so a fresh install is never
        /// "migrated". See MigrateVoiceTypingDefaultOn.
        /// </summary>
        public bool VoiceTypingDefaultOnMigrated { get; set; } = true;

        /// <summary>
        /// What the welcome card of a new native chat shows beside the agent details: nothing, the tips,
        /// the recent conversations, or both. Default <see cref="WelcomeCardContent.RecentAndTips"/>
        /// (the behavior before the setting existed).
        /// </summary>
        public WelcomeCardContent WelcomeCardContent { get; set; } = WelcomeCardContent.RecentAndTips;

        /// <summary>
        /// If true, the native chat's toolbar sits inside the message box, under the text: the session
        /// actions fold into the ⋯ menu, the selectors follow, and ⚡ ☰ ⚙ sit at the right end. Off by default.
        /// </summary>
        public bool CompactChatToolbar { get; set; }

        /// <summary>
        /// If true, the native chat tabs open when a solution (or folder) was last closed come back the
        /// next time it opens, each resuming its conversation. Claude Code, Codex and Devin only — the
        /// agents that can resume. Off by default (v277.0). It replaced the v262.0 setting
        /// <c>ReopenChatTabsOnSolutionOpen</c>, which was on by default, under a new name so existing
        /// installs start with it off too; see <c>DropRetiredReopenChatTabsSetting</c>.
        /// </summary>
        public bool ReopenChatTabsWithSolution { get; set; }

        /// <summary>
        /// The chat tabs to reopen, keyed by workspace directory (lowercase), in tab order with the main
        /// chat first. Rewritten whenever a tab's conversation id becomes known or a tab is closed.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<SavedChatTab>> WorkspaceChatTabs { get; set; } =
            new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<SavedChatTab>>();

        /// <summary>
        /// Language of the native chat's UI: "auto" (the Visual Studio UI language), "en", or a culture
        /// code with a translation file (embedded lang/&lt;code&gt;.json or one in
        /// %LocalAppData%\ClaudeCodeExtension\lang). Applies to chats opened afterwards. Default "auto".
        /// </summary>
        public string ChatLanguage { get; set; } = "auto";

        /// <summary>
        /// If true, a chat tab without a user-assigned name is named after its topic: the first prompt,
        /// or an AI-generated title when <see cref="AutoTitleChatTabsWithAi"/> is on. A rename always
        /// wins. On by default.
        /// </summary>
        public bool AutoTitleChatTabs { get; set; } = true;

        /// <summary>
        /// If true (and <see cref="AutoTitleChatTabs"/> is on), Claude Code chats get their title from a
        /// one-shot call to a low-cost model instead of the first words of the prompt. Other agents keep
        /// the prompt-based title. On by default.
        /// </summary>
        public bool AutoTitleChatTabsWithAi { get; set; } = true;

        /// <summary>
        /// Zoom factor of the native-mode chat tab, set with Ctrl+Scroll. 1.0 is 100%.
        /// </summary>
        public double NativeChatZoom { get; set; } = 1.0;

        /// <summary>
        /// Height in pixels of the chat tab's prompt box, set by dragging its top edge.
        /// </summary>
        public double NativeChatComposerHeight { get; set; } = 72;

        /// <summary>
        /// Font family of the native-mode chat. Unlike the console font this may be proportional —
        /// the chat is laid out by WPF, not on a fixed character grid.
        /// </summary>
        public string NativeChatFontFaceName { get; set; } = "Segoe UI";

        /// <summary>
        /// Font size (points) of the native-mode chat. Ctrl+Scroll zoom applies on top of it.
        /// </summary>
        public double NativeChatFontSizePt { get; set; } = 12.0;

        /// <summary>
        /// If true, Claude Code starts in plan mode: it researches and proposes a plan, and only makes
        /// changes after the plan is approved. The user's choice, not the running session's state:
        /// approving a plan leaves plan mode for that conversation only and never clears this, so
        /// Restart and new chats start planning again (#181). Terminal mode passes
        /// <c>--permission-mode plan</c> ("Claude Code: Start in Plan Mode").
        /// </summary>
        public bool ClaudePlanMode { get; set; } = false;

        /// <summary>
        /// If true, starts Claude Code with <c>--permission-mode auto</c>: the CLI decides per tool call
        /// whether to prompt, instead of the extension's own "Accept edits" (acceptEdits) default.
        /// Native mode only. Mutually exclusive with <see cref="ClaudePlanMode"/>,
        /// <see cref="ClaudeDangerouslySkipPermissions"/> and <see cref="ClaudeManualMode"/> — picking
        /// one of the four turns the others off.
        /// </summary>
        public bool ClaudeAutoPermissions { get; set; } = false;

        /// <summary>
        /// If true, starts Claude Code with <c>--permission-mode manual</c>: the CLI's own "ask before
        /// every tool call" mode, with no standing allow for any tool — not even file edits, which is
        /// what tells it apart from the extension's own "Accept edits" (acceptEdits) default. Native
        /// mode only. Mutually exclusive with <see cref="ClaudePlanMode"/>,
        /// <see cref="ClaudeDangerouslySkipPermissions"/> and <see cref="ClaudeAutoPermissions"/> —
        /// picking one of the four turns the others off.
        /// </summary>
        public bool ClaudeManualMode { get; set; } = false;

        /// <summary>
        /// Which AI providers should be listed in the agent selection menu.
        /// Defaults to Claude Code only so the menu stays short out-of-the-box.
        /// The currently selected provider is always shown in the menu regardless
        /// of this list, so users who had a different provider configured before
        /// upgrading don't lose access to it.
        /// </summary>
        public System.Collections.Generic.List<AiProvider> VisibleProviders { get; set; }
            = new System.Collections.Generic.List<AiProvider> { AiProvider.ClaudeCode };

        /// <summary>
        /// Which features are promoted to one-click toolbar buttons. A feature listed here
        /// appears as a dedicated toolbar button and is removed from its "⚙" dropdown menu;
        /// features not listed remain in the menu. Defaults to Restart only, preserving the
        /// historical always-visible Restart button. See ClaudeCodeControl.ProviderManagement.cs
        /// (RefreshToolbarLayout).
        /// </summary>
        public System.Collections.Generic.List<ToolbarButton> VisibleToolbarButtons { get; set; }
            = new System.Collections.Generic.List<ToolbarButton> { ToolbarButton.RestartAgent, ToolbarButton.SessionHistory };

        /// <summary>
        /// Whether the ☰ Tools button is shown (v280.0, Settings → Toolbar). While it is hidden, the
        /// features not promoted to a button are not reachable anywhere — the Toolbar tab says so.
        /// </summary>
        public bool ShowToolsMenuButton { get; set; } = true;

        /// <summary>
        /// One-time migration flag (v280.0): the chat composer's always-present 🕘 became the Session
        /// History toolbar button, so on the first load Session History is promoted once — otherwise the
        /// 🕘 every existing user had in the chat would disappear.
        /// </summary>
        public bool SessionHistoryButtonMigrated { get; set; }

        /// <summary>
        /// User-defined display order of the configurable toolbar features. Drives both the toolbar
        /// button order and the order inside the ☰ Tools dropdown. Empty/partial lists are completed
        /// with the default order at runtime (see GetEffectiveToolbarOrder). Configured in the
        /// Settings → Toolbar tab.
        /// </summary>
        public System.Collections.Generic.List<ToolbarButton> ToolbarButtonOrder { get; set; }
            = new System.Collections.Generic.List<ToolbarButton>();

        /// <summary>
        /// Currently selected Claude model (for Claude Code and Claude Code WSL providers)
        /// </summary>
        public ClaudeModel SelectedClaudeModel { get; set; } = ClaudeModel.Sonnet;

        /// <summary>
        /// Model id chosen for Devin, e.g. <c>claude-opus-5-high</c>. Kept apart from
        /// <see cref="SelectedProviderModels"/> because Devin (WSL) and Devin (native) run the same
        /// CLI against the same account and share one pick. The list it is chosen from comes from
        /// <c>devin models list</c>; empty means Devin's own default model.
        /// </summary>
        public string SelectedDevinModel { get; set; } = string.Empty;

        /// <summary>
        /// The Devin models starred as favorites, most recently starred first, so the model picker
        /// and the model menu can offer them without a trip through 31 families. Ids, same as
        /// <see cref="SelectedDevinModel"/>; user-curated (star icon in the picker), not capped.
        /// </summary>
        public System.Collections.Generic.List<string> FavoriteDevinModels { get; set; }
            = new System.Collections.Generic.List<string>();

        /// <summary>
        /// Model chosen per provider, keyed by the <see cref="AiProvider"/> name. Holds the id the
        /// CLI expects (<c>gpt-5.6-sol</c>, <c>opencode/big-pickle</c>, <c>anthropic/claude-opus-4-8</c>).
        /// An absent or empty entry means "whatever the CLI defaults to". Claude and Devin are not in
        /// here — they keep <see cref="SelectedClaudeModel"/> and <see cref="SelectedDevinModel"/>.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> SelectedProviderModels { get; set; }
            = new System.Collections.Generic.Dictionary<string, string>();

        /// <summary>
        /// Model lists as last read from each provider's CLI, keyed by the <see cref="AiProvider"/>
        /// name. Refreshed in the background when older than a day, and by "Refresh Models" in the
        /// model menu.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, ModelCatalogCache> ModelCatalogs { get; set; }
            = new System.Collections.Generic.Dictionary<string, ModelCatalogCache>();

        /// <summary>
        /// Settings dialog: the last searches that found something (most recent first).
        /// </summary>
        public System.Collections.Generic.List<string> RecentSettingsSearches { get; set; } = new System.Collections.Generic.List<string>();

        /// <summary>
        /// List of previously sent prompts with optional file attachments (most recent last)
        /// </summary>
        public System.Collections.Generic.List<PromptHistoryEntry> PromptHistory { get; set; } = new System.Collections.Generic.List<PromptHistoryEntry>();

        /// <summary>
        /// CLI version last announced in a native-mode welcome, keyed by <see cref="AiProvider"/> name.
        /// Lets a self-update between sessions surface a one-line "updated to vX — changelog" notice, the
        /// way the terminal greeting does. An absent key means nothing has been recorded yet, so the
        /// first run after this shipped is silent rather than claiming an update.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> LastSeenCliVersions { get; set; }
            = new System.Collections.Generic.Dictionary<string, string>();

        /// <summary>
        /// If true, automatically opens the Changes view, expands files, and enables auto-scroll when a prompt is sent
        /// Only applies when the project is in a git repository
        /// </summary>
        public bool AutoOpenChangesOnPrompt { get; set; } = false;

        /// <summary>
        /// If true, every file the agent changes is held for review in the Changes view (issue #183): its
        /// content from before the agent first touched it is kept in memory until the user keeps or undoes
        /// the change. Off by default; when off nothing is snapshotted and the Changes view only shows git.
        /// Only applies when the project is in a git repository.
        /// </summary>
        public bool PendingReviewEnabled { get; set; } = false;

        /// <summary>
        /// Last scope picked in the Changes view while <see cref="PendingReviewEnabled"/> is on:
        /// true = "Pending review" (agent changes not yet kept/undone), false = "All uncommitted (git)".
        /// </summary>
        public bool ChangesViewPendingScope { get; set; } = true;

        /// <summary>
        /// If true, starts Claude Code with the --dangerously-skip-permissions parameter
        /// Applies to Claude Code (Windows) and Claude Code (WSL)
        /// </summary>
        public bool ClaudeDangerouslySkipPermissions { get; set; } = false;

        /// <summary>
        /// Native mode only: the language Claude Code answers in (the CLI's own <c>language</c> setting,
        /// e.g. <c>portuguese</c>, <c>japanese</c>). Passed as <c>--settings {"language":…}</c> on every
        /// native Claude launch and applied live to open chats. Empty = no flag, so the CLI's own
        /// settings.json (what the terminal's /config "Language" writes) decides.
        /// </summary>
        public string ClaudeResponseLanguage { get; set; } = string.Empty;

        /// <summary>
        /// Legacy compatibility toggle for Codex startup automation.
        /// If true, starts Codex with --ask-for-approval never.
        /// Applies to Codex (Windows native) and Codex (WSL).
        /// </summary>
        public bool CodexFullAuto { get; set; } = false;

        /// <summary>
        /// If true, starts Devin with --permission-mode dangerous.
        /// Applies to Devin (WSL).
        /// </summary>
        public bool DevinDangerousMode { get; set; } = false;

        /// <summary>
        /// If true, starts Antigravity with the --dangerously-skip-permissions parameter
        /// Applies to Antigravity (Windows native).
        /// </summary>
        public bool AntigravityDangerouslySkipPermissions { get; set; } = false;

        /// <summary>
        /// If true, starts Qwen Code with --yolo (terminal) or in its "yolo" session mode (native
        /// mode) so every tool call is approved automatically.
        /// </summary>
        public bool QwenCodeYoloMode { get; set; } = false;

        /// <summary>
        /// If true, starts Grok with --always-approve (terminal and native mode) so every tool
        /// call is approved automatically.
        /// </summary>
        public bool GrokAlwaysApprove { get; set; } = false;

        /// <summary>
        /// If true, starts Cursor Agent with --yolo to skip all approvals.
        /// Applies to Cursor Agent (Windows native) and Cursor Agent (WSL).
        /// </summary>
        public bool CursorAgentAutoRun { get; set; } = false;

        /// <summary>
        /// Currently selected effort level for Claude Code
        /// </summary>
        public EffortLevel SelectedEffortLevel { get; set; } = EffortLevel.Auto;

        /// <summary>
        /// Currently selected Codex reasoning level. Default leaves the choice to the model.
        /// </summary>
        public CodexReasoningLevel SelectedCodexReasoningLevel { get; set; } = CodexReasoningLevel.Default;

        /// <summary>
        /// Custom working directory for the terminal.
        /// Can be an absolute path or a path relative to the solution directory.
        /// When empty or null, the default solution/project directory is used.
        /// Acts as the fallback for any solution without an entry in
        /// <see cref="ProjectWorkingDirectories"/> (and for "Open Folder" workspaces,
        /// which have no solution name to key an override by).
        /// </summary>
        public string CustomWorkingDirectory { get; set; } = "";

        /// <summary>
        /// Per-solution custom working directory overrides, keyed by solution name
        /// (the .sln file name without extension). When the current solution name
        /// has an entry here it takes precedence over <see cref="CustomWorkingDirectory"/>;
        /// otherwise the global default is used. Lets each solution remember its own
        /// working directory instead of sharing one extension-wide value. See issue #100.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> ProjectWorkingDirectories { get; set; }
            = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Per-provider custom CLI executable paths, keyed by <see cref="AiProvider"/>.
        /// When an entry is present and non-empty, it overrides the default executable
        /// detection/launch for that provider (instead of relying on PATH or the built-in
        /// native install location). Native providers expect a full Windows path
        /// (e.g. C:\Tools\claude.exe); WSL providers expect a Linux path or command
        /// (e.g. /home/user/.local/bin/claude). Empty/missing entries fall back to the
        /// default behavior.
        /// </summary>
        public System.Collections.Generic.Dictionary<AiProvider, string> CustomExecutablePaths { get; set; }
            = new System.Collections.Generic.Dictionary<AiProvider, string>();

        /// <summary>
        /// Per-provider extra command-line arguments appended verbatim to the agent's launch
        /// command, keyed by <see cref="AiProvider"/>. Applies to both the embedded terminal and
        /// native mode. Empty/missing entries add nothing. The text is passed through unquoted, so
        /// the user is responsible for valid shell syntax (e.g. <c>--chrome</c>,
        /// <c>--add-dir "C:\repo"</c>). Native providers get the text appended to the Windows
        /// command line; WSL providers get it inside the <c>bash -lic "..."</c> string.
        /// </summary>
        public System.Collections.Generic.Dictionary<AiProvider, string> ExtraLaunchArgs { get; set; }
            = new System.Collections.Generic.Dictionary<AiProvider, string>();

        /// <summary>
        /// Terminal emulator to use (Command Prompt or Windows Terminal)
        /// Defaults to Command Prompt for compatibility
        /// </summary>
        public TerminalType SelectedTerminalType { get; set; } = TerminalType.CommandPrompt;

        /// <summary>
        /// Console font face name applied to the embedded terminal. Defaults to "Cascadia Mono". Users on
        /// systems whose scripts need glyphs Cascadia Mono lacks (Chinese, Japanese, Korean, etc.) can set a
        /// font that renders those scripts crisply (e.g. "MS Gothic", "NSimSun", "Malgun Gothic"). Empty falls
        /// back to "Cascadia Mono". For Command Prompt the font is written to the console registry before
        /// conhost launches; for Windows Terminal a dedicated profile carrying the font is launched via wt -p
        /// (only when a non-default font is chosen).
        /// </summary>
        public string ConsoleFontFaceName { get; set; } = "Cascadia Mono";

        /// <summary>
        /// Console font size (in points) applied to the embedded terminal. 0 means "use the terminal's own
        /// default size". For Command Prompt the point size is converted to a pixel cell height and written to
        /// the console registry before conhost launches; for Windows Terminal it is written as font.size (points)
        /// on the dedicated profile. Ctrl+Scroll still adjusts the size live from this base.
        /// </summary>
        public int ConsoleFontSizePt { get; set; } = 0;

        /// <summary>
        /// Whether the embedded terminal is kept on the code page it was launched with (UTF-8 / 65001).
        /// The code page belongs to the console and is shared with everything the agent spawns, so a child
        /// process that changes it - PowerShell's [Console]::OutputEncoding, a chcp inside a shell command,
        /// some .NET CLI tools - leaves the terminal decoding every later byte with the wrong one until it
        /// is restarted. While enabled, the completion watcher puts the launch code page back as soon as it
        /// notices the drift. Turn this off if an agent workflow deliberately switches the console to a
        /// different code page and needs it to stay there.
        /// </summary>
        public bool KeepTerminalCodePage { get; set; } = true;

        /// <summary>
        /// Whether the terminal is currently detached into a separate tool window tab
        /// </summary>
        /// <summary>
        /// Whether the panel toolbar strip sits at the right edge of its row instead of starting
        /// flush against the scroll arrow. Off by default, which is the layout introduced in v177
        /// when every button moved into the single scroller. Users who prefer the pre-v177 look,
        /// where the feature buttons sat on the right, can turn it on. Alignment only decides where
        /// a strip narrower than the row sits; once the buttons no longer fit, the row scrolls the
        /// same way either way.
        /// </summary>
        public bool ToolbarButtonsRightAligned { get; set; } = false;

        public bool IsTerminalDetached { get; set; } = false;

        /// <summary>
        /// Font size for the prompt text box (in WPF device-independent units, range 8–24).
        /// 0 means "use VS default" (not yet changed by user).
        /// </summary>
        public double PromptFontSize { get; set; } = 0.0;

        /// <summary>
        /// If true, the layout is inverted, swapping the prompt and terminal slots
        /// within the active orientation. For a Horizontal split this puts the
        /// terminal on top and the prompt on the bottom; for a Vertical split it
        /// puts the terminal on the left and the prompt on the right.
        /// Default is false (prompt first: top, or left).
        /// </summary>
        public bool InvertLayout { get; set; } = false;

        /// <summary>
        /// Whether the prompt panel and terminal are stacked (Horizontal, top/bottom —
        /// the classic layout) or placed side by side (Vertical, left/right).
        /// Combined with <see cref="InvertLayout"/> this determines whether the prompt
        /// panel sits on the Top, Bottom, Left, or Right.
        /// </summary>
        public LayoutOrientation SelectedLayoutOrientation { get; set; } = LayoutOrientation.Horizontal;

        /// <summary>
        /// When true, collapses the multi-line prompt text box so only the
        /// terminal (plus the always-reachable controls row: Send/Attach,
        /// Restart, Model, and the "⚙" menu) is shown, freeing the space the
        /// box occupied for the terminal. Default is false.
        /// </summary>
        public bool HidePromptPanel { get; set; } = false;

        /// <summary>
        /// Theme preference for the terminal panel.
        /// Automatic = follow VS IDE theme (default), Dark = always dark, Light = always light.
        /// </summary>
        public ThemePreference SelectedThemePreference { get; set; } = ThemePreference.Automatic;

        /// <summary>
        /// ARGB value of the background color used when
        /// <see cref="SelectedThemePreference"/> is <see cref="ThemePreference.Custom"/>.
        /// Defaults to #F4ECFF (a light lavender). Text color is derived
        /// automatically from this color's brightness.
        /// </summary>
        public int CustomThemeColorArgb { get; set; } = unchecked((int)0xFFF4ECFF);

        /// <summary>
        /// ARGB value of the terminal panel color the AI agent was last
        /// launched with. Persisted so the "Theme changed -- restart agent?"
        /// prompt can be skipped when the new color matches what the agent
        /// already has. 0 = not yet set.
        /// </summary>
        public int LastAgentTerminalColorArgb { get; set; } = 0;

        /// <summary>
        /// When true, the "Theme changed. Restart the AI code agent?" prompt
        /// is suppressed entirely. Useful for users who automatically swap
        /// themes mid-session (e.g. VS debugging theme on F5) and do not want
        /// to be asked every time.
        /// </summary>
        public bool SkipThemeRestartPrompt { get; set; } = false;

        /// <summary>
        /// When true, Claude Code in the embedded terminal is started with the theme that suits the
        /// terminal's background whenever its own theme (<c>/theme</c>) does not. Claude Code colors text
        /// from that setting and cannot see the background, so a light theme in a dark terminal drew
        /// some text black on black. Applies to that launch only; the CLI's settings file is not changed.
        /// </summary>
        public bool MatchClaudeThemeToTerminal { get; set; } = true;

        /// <summary>
        /// User-defined custom commands surfaced in the toolbar custom-commands
        /// dropdown. Empty list hides the dropdown button entirely.
        /// </summary>
        public System.Collections.Generic.List<CustomCommand> CustomCommands { get; set; } = new System.Collections.Generic.List<CustomCommand>();

        /// <summary>
        /// Legacy global "On Agent Finish" configuration (before v222.0). No longer applied at
        /// runtime — the feature is per solution only (<see cref="ProjectAgentFinish"/>). Kept so
        /// the dialog can pre-fill a solution that has no settings of its own yet.
        /// </summary>
        public AgentFinishConfig AgentFinish { get; set; } = new AgentFinishConfig();

        /// <summary>
        /// Per-solution "On Agent Finish" settings, keyed by solution name (the .sln file
        /// name without extension, or the folder name in Open Folder mode). A solution
        /// without an entry here has the feature off.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, AgentFinishConfig> ProjectAgentFinish { get; set; }
            = new System.Collections.Generic.Dictionary<string, AgentFinishConfig>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Auto-refresh interval (seconds) for the Claude usage tool window's
        /// embedded WebView2. 0 = manual refresh only.
        /// </summary>
        public int UsageAutoRefreshSeconds { get; set; } = 0;

        /// <summary>
        /// Persisted across sessions: true when the user had the Claude usage
        /// tool window open at last shutdown. Used to auto-reopen it on the
        /// next solution load.
        /// </summary>
        public bool UsageWindowOpened { get; set; } = false;

        /// <summary>
        /// Persisted across sessions: true when Visual Studio last shut down with the native chat tab
        /// open and the panel closed. Neither window is in the restored layout then (the panel was
        /// closed, the chat tab is transient), so the package starts the panel itself at the next load
        /// and closes it again once the chat tab is back (issue #209).
        /// </summary>
        public bool RestoreChatWithoutPanel { get; set; } = false;

        /// <summary>
        /// If true, the inline mini usage bars are shown in the prompt panel
        /// when usage data has been successfully scraped. Hidden silently
        /// when scraping fails or the user is not signed in.
        /// </summary>
        public bool ShowInlineUsageBars { get; set; } = true;

        /// <summary>
        /// If true, the panel toolbar shows a live count of the subagents Claude Code is running
        /// (read from its session transcripts), with their descriptions in the tooltip. Claude Code only;
        /// off by default.
        /// </summary>
        public bool ShowSubagentCount { get; set; } = false;

        /// <summary>
        /// User-assigned custom titles for Claude Code sessions, keyed by session UUID
        /// (the JSONL filename without extension). When an entry exists it replaces the
        /// auto-generated preview in the session-history list, and it persists across
        /// Visual Studio restarts (issue #95). Empty/removed entries fall back to the
        /// transcript's first user message.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> SessionCustomTitles { get; set; }
            = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Session ids whose <see cref="SessionCustomTitles"/> entry is the AI title of a new chat
        /// (v276.0) rather than a name the user gave it. Such a session is still shown by its title,
        /// but it does not count as renamed: the "Renamed only" filter and the session title bar
        /// above the chat leave it out. Renaming the session (here or in Claude Code) removes the id.
        /// </summary>
        public System.Collections.Generic.HashSet<string> SessionAutoTitleIds { get; set; }
            = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Remembered state of the "Renamed only" filter toggle in the Session History
        /// window, so it persists across Visual Studio restarts (issue #95).
        /// </summary>
        public bool SessionHistoryRenamedOnly { get; set; } = false;

        /// <summary>
        /// Session History "Other worktrees" toggle (issue #276): also list the Claude Code sessions
        /// recorded in the other git worktrees of the workspace's repository. On by default, like the
        /// CLI's own /resume picker.
        /// </summary>
        public bool SessionHistoryIncludeWorktrees { get; set; } = true;

        /// <summary>
        /// Labels the user can put on sessions in Session History (issue #278). Null until the label
        /// menu is first used, when a starter list is created (and can then be edited freely).
        /// </summary>
        public System.Collections.Generic.List<SessionLabel> SessionLabels { get; set; }

        /// <summary>
        /// The label put on each session, keyed by session id the same way as
        /// <see cref="SessionCustomTitles"/>; the value is a <see cref="SessionLabel.Id"/>.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> SessionLabelAssignments { get; set; }
            = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Remembered label filter of the Session History list: empty = all labels, "none" = sessions
        /// without a label, otherwise a <see cref="SessionLabel.Id"/>.
        /// </summary>
        public string SessionHistoryLabelFilter { get; set; } = string.Empty;

        /// <summary>
        /// User-assigned custom title colors ("#RRGGBB") for native mode sessions, keyed the same
        /// way as <see cref="SessionCustomTitles"/>. Set from the color swatch next to the session
        /// name header above the native chat transcript; missing/empty entries fall back to the
        /// default accent color.
        /// </summary>
        public System.Collections.Generic.Dictionary<string, string> SessionTitleColors { get; set; }
            = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Default native mode color ("#RRGGBB") for sessions that have no color of their own in
        /// <see cref="SessionTitleColors"/>. Set from Settings → Appearance → Native Color Schema;
        /// empty means the built-in accent blue.
        /// </summary>
        public string DefaultNativeSessionColor { get; set; } = string.Empty;

        /// <summary>
        /// Remembered sort order for the Session History list, so the chosen ordering persists
        /// across Visual Studio restarts (issue #114). One of: "modified" (newest activity first,
        /// the default), "oldest" (oldest activity first), "tokens" (most tokens first),
        /// "messages" (most messages first), "title" (custom title A–Z).
        /// </summary>
        public string SessionHistorySortMode { get; set; } = "modified";

        /// <summary>
        /// Last successfully scraped inline usage payload (JSON serialized
        /// <see cref="UsageSnapshot"/>). Restored on startup so the bars
        /// render immediately with stale data while a fresh fetch runs.
        /// </summary>
        public string LastUsageJson { get; set; } = "";

        /// <summary>
        /// Timestamp (UTC ISO 8601) of the last successful usage scrape.
        /// </summary>
        public string LastUsageTimestamp { get; set; } = "";
    }

    /// <summary>
    /// Inline usage data scraped from claude.ai/settings/usage.
    /// Labels and reset texts are kept verbatim from the page so the original
    /// localization (Portuguese, English, etc.) is preserved in the UI.
    /// </summary>
    public class UsageSnapshot
    {
        /// <summary>"Sessão atual" / "Current session" — verbatim label from claude.ai.</summary>
        public string SessionLabel { get; set; } = "";

        /// <summary>"Reinicia em 2 h 36 min" / "Resets in ..." — verbatim text from claude.ai.</summary>
        public string SessionReset { get; set; } = "";

        /// <summary>Session usage percentage (0-100), parsed from aria-valuenow.</summary>
        public int SessionPercent { get; set; }

        /// <summary>"Todos os modelos" / "All models" — verbatim label from claude.ai.</summary>
        public string WeeklyLabel { get; set; } = "";

        /// <summary>"Reinicia ter., 20:00" / "Resets ..." — verbatim text from claude.ai.</summary>
        public string WeeklyReset { get; set; } = "";

        /// <summary>Weekly usage percentage (0-100), parsed from aria-valuenow.</summary>
        public int WeeklyPercent { get; set; }

        /// <summary>
        /// true when the page has no weekly meter (usage-based seats with a spend limit only,
        /// issue #182) — the inline weekly row is hidden. Negative on purpose so snapshots cached
        /// by older versions (field absent → false) keep showing their weekly row.
        /// </summary>
        public bool NoWeeklyLimit { get; set; }

        /// <summary>true when extra-usage billing is enabled and the section was found on the page.</summary>
        public bool HasExtraUsage { get; set; }

        /// <summary>"R$110.71 spent" — verbatim label from the extra-usage row.</summary>
        public string ExtraUsageSpent { get; set; } = "";

        /// <summary>"Resets May 1" — verbatim reset text from the extra-usage row.</summary>
        public string ExtraUsageReset { get; set; } = "";

        /// <summary>Extra usage percentage parsed from the "X% used" text. May exceed 100.</summary>
        public int ExtraUsagePercent { get; set; }

        /// <summary>
        /// "R$0" / "$12.50" — verbatim balance from the header of the "Usage credits" section.
        /// Empty when the section or its amount was not found.
        /// </summary>
        public string UsageCreditsBalance { get; set; } = "";

        /// <summary>
        /// true when the page shows a Fable usage meter: the plan includes Fable (Max, premium
        /// seats), so it works without usage credits (issue #272). null in snapshots cached by
        /// older versions.
        /// </summary>
        public bool? HasFableLimit { get; set; }

        /// <summary>
        /// E-mail address of the claude.ai account whose usage this is. Empty when it could not be
        /// read, and in snapshots cached by older versions.
        /// </summary>
        public string AccountEmail { get; set; } = "";

        /// <summary>
        /// true only when the usage-credits balance was read and is zero; an empty or unreadable
        /// balance is not.
        /// </summary>
        public bool HasNoUsageCredits() => IsZeroCreditBalance(UsageCreditsBalance);

        /// <summary>
        /// false only when the plan has no Fable allowance of its own and the usage-credits balance
        /// is zero. Anything unknown keeps Fable offered.
        /// </summary>
        public bool IsFableOffered() => HasFableLimit != false || !HasNoUsageCredits();

        /// <summary>
        /// true when <paramref name="balance"/> holds at least one digit and every digit is zero
        /// ("R$0", "$0.00", "0,00 €"). Currency symbols and separators are ignored.
        /// </summary>
        public static bool IsZeroCreditBalance(string balance)
        {
            if (string.IsNullOrWhiteSpace(balance)) return false;

            bool sawDigit = false;
            foreach (char c in balance)
            {
                if (c < '0' || c > '9') continue;
                if (c != '0') return false;
                sawDigit = true;
            }

            return sawDigit;
        }
    }

    /// <summary>
    /// Recognizes the claude.ai pages the Claude Usage tab deals with. Pure, so it can be tested
    /// without a WebView2.
    /// </summary>
    public static class ClaudeUsagePage
    {
        /// <summary>
        /// true on the usage view: the old <c>/settings/usage</c> route, and the settings dialog
        /// claude.ai now opens over another page, addressed by the fragment
        /// (<c>/new#settings/usage</c>).
        /// </summary>
        public static bool IsUsagePage(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri) return false;
            if (!uri.Host.Equals("claude.ai", StringComparison.OrdinalIgnoreCase)) return false;
            if ((uri.AbsolutePath ?? "").StartsWith("/settings/usage", StringComparison.OrdinalIgnoreCase)) return true;
            string fragment = (uri.Fragment ?? "").TrimStart('#');
            return fragment.StartsWith("settings/usage", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>true on claude.ai's sign-in and sign-out paths.</summary>
        public static bool IsAuthPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("/logout", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("/magic-link", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("/auth", StringComparison.OrdinalIgnoreCase);
        }
    }
}
