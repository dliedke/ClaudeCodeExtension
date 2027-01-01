/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Builds the headless command line used by the Claude Code native-mode adapter
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;

namespace ClaudeCodeVS.Agents
{
    /// <summary>
    /// Everything the Claude adapter needs to launch the CLI. Filled in by the Controls layer, which
    /// owns the settings; kept as plain data so <c>Agents</c> stays free of Visual Studio types.
    /// </summary>
    public class ClaudeSessionOptions
    {
        /// <summary>
        /// Executable to run, unquoted. On Windows this is the resolved
        /// <c>%USERPROFILE%\.local\bin\claude.exe</c>, a user-configured custom path, or plain
        /// <c>claude</c>. Ignored when <see cref="UseWsl"/> is true (the distro resolves it).
        /// </summary>
        public string ExecutablePath { get; set; } = "claude";

        /// <summary>Run inside WSL instead of natively.</summary>
        public bool UseWsl { get; set; }

        /// <summary>
        /// Working directory translated to a WSL path (<c>/mnt/c/...</c>). Required when
        /// <see cref="UseWsl"/> is true; the Windows path still goes to the process itself.
        /// </summary>
        public string WslWorkingDirectory { get; set; } = string.Empty;

        /// <summary>
        /// Session id the extension generates up front. Passing it in makes the CLI name its JSONL
        /// transcript after it, which is what lets the existing Session History window find and resume
        /// a conversation that happened in native mode.
        /// </summary>
        public string SessionId { get; set; } = string.Empty;

        /// <summary>When set, resumes that session instead of starting a new one.</summary>
        public string ResumeSessionId { get; set; } = string.Empty;

        /// <summary>
        /// When true, <c>StartAsync</c> only records the working directory and the CLI is launched by
        /// the first prompt. Used for chat tabs reopened with the solution, so several restored tabs
        /// don't start several Claude processes at once.
        /// </summary>
        public bool DeferLaunch { get; set; }

        /// <summary>Model alias (<c>sonnet</c>, <c>opus</c>, <c>haiku</c>). Empty means the CLI default.</summary>
        public string Model { get; set; } = string.Empty;

        /// <summary>
        /// Context window to use for the chat's usage display, or 0 to trust the CLI's reported
        /// <c>modelUsage.contextWindow</c>. Set by the Controls layer for a custom endpoint whose real
        /// window is known (DeepSeek's 1M, for example), so the ring does not inherit the CLI's 200k
        /// fallback for a model it does not recognize.
        /// </summary>
        public int ContextWindowOverride { get; set; }

        /// <summary>
        /// Effort level (<c>low</c>, <c>medium</c>, <c>high</c>, <c>xhigh</c>, <c>max</c>,
        /// <c>ultracode</c>). Empty means the CLI default.
        /// <para>
        /// A launch flag rather than the <c>/effort</c> slash command: the command sets it "for this
        /// session only", so it was silently lost on every relaunch (model switch, permission switch,
        /// interrupt recovery) while the composer still showed the old level. An unknown value only
        /// earns a warning on stderr, so a future CLI dropping a level degrades to the default instead
        /// of failing the launch.
        /// </para>
        /// </summary>
        public string Effort { get; set; } = string.Empty;

        /// <summary>
        /// The language Claude answers in — the CLI's own <c>language</c> setting (e.g. <c>portuguese</c>),
        /// sent as <c>--settings {"language":…}</c>. Empty sends nothing, leaving it to the user's
        /// settings.json. Measured on CLI 2.1.339: honoured in <c>--print</c> stream-json mode, and
        /// <c>apply_flag_settings</c> switches it live (see <c>ClaudeStreamJsonSession.SetLanguageAsync</c>).
        /// </summary>
        public string Language { get; set; } = string.Empty;

        /// <summary>
        /// Maps the existing <c>ClaudeDangerouslySkipPermissions</c> setting: bypass every check.
        /// Mutually exclusive with <see cref="PermissionMode"/>, but <b>not</b> with
        /// <see cref="InteractivePermissions"/>: the tool approvals go away, the questions do not.
        /// </summary>
        public bool DangerouslySkipPermissions { get; set; }

        /// <summary>
        /// Used only when <see cref="DangerouslySkipPermissions"/> is false. <c>acceptEdits</c> is the
        /// default: verified to let file writes through while still gating the riskier tools.
        /// <c>plan</c> puts the session in plan mode. <c>auto</c> hands the per-tool prompt/allow
        /// decision to the CLI itself instead of always gating on file writes.
        /// <para>
        /// Always sent (the flag is only omitted when skipping permissions), so the launch mode is the
        /// extension's choice and not the user's <c>permissions.defaultMode</c> from their Claude
        /// settings.json — <c>auto</c> makes that mode *reachable* from the composer, it does not hand
        /// the decision back to settings.json. Honouring that file would mean a choice that sends no
        /// <c>--permission-mode</c> at all, which the composer does not currently offer.
        /// </para>
        /// </summary>
        public string PermissionMode { get; set; } = "acceptEdits";

        /// <summary>
        /// Routes permission decisions back to us over the stdio control channel.
        /// <para>
        /// Measured: this is also what makes the CLI offer <c>AskUserQuestion</c> and
        /// <c>ExitPlanMode</c> at all. Without it neither appears in the tool inventory, so plan mode
        /// can be entered but never approved and the agent replies that the tools are not available in
        /// this environment.
        /// </para>
        /// <para>
        /// Applies to <see cref="DangerouslySkipPermissions"/> sessions too — there the channel carries
        /// those two tools, plus the occasional tool call the CLI still wants confirmed.
        /// </para>
        /// </summary>
        public bool InteractivePermissions { get; set; } = true;

        /// <summary>
        /// Read on every tool approval while the session skips permissions: true allows it without a
        /// card. A callback, not a value, so the setting applies to chats already open. Null = always ask.
        /// </summary>
        public Func<bool> AutoApproveToolsWhenSkippingPermissions { get; set; }

        /// <summary>
        /// Whether a request from the CLI is allowed without the user. Tool approvals only: questions and
        /// plans are the user's to answer, including a question without options, which arrives as a tool
        /// approval. Never outside skip-permissions, nor once the user picked another mode that is
        /// waiting for the plan to end.
        /// </summary>
        public bool ShouldAutoApprove(AgentInteractionRequest interaction, string pendingPlanExitMode)
        {
            return interaction != null &&
                   interaction.Kind == AgentInteractionKind.ToolApproval &&
                   interaction.ToolName != "AskUserQuestion" &&
                   DangerouslySkipPermissions &&
                   string.IsNullOrEmpty(pendingPlanExitMode) &&
                   AutoApproveToolsWhenSkippingPermissions?.Invoke() == true;
        }

        /// <summary>
        /// Ask the CLI for token-level deltas. On (the default) the UI streams text as it is produced;
        /// off, each assistant message lands in one piece.
        /// </summary>
        public bool IncludePartialMessages { get; set; } = true;

        /// <summary>
        /// Ask the CLI to suggest the user's next prompt after each turn
        /// (<see cref="AgentEventKind.PromptSuggested"/>). Not part of the command line — it rides the
        /// <c>initialize</c> request, see <see cref="ClaudeEditHook.BuildInitializeRequest"/>. Read at
        /// launch only: the CLI has no live switch for it.
        /// </summary>
        public bool PromptSuggestions { get; set; }

        /// <summary>
        /// Environment variables for the child process, chiefly the registry-refreshed PATH — a CLI
        /// installed after Visual Studio started is invisible to the PATH we inherited.
        /// </summary>
        public IDictionary<string, string> EnvironmentOverrides { get; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// User-supplied extra flags appended verbatim after the ones the extension builds
        /// (Settings → CLI Paths → "Extra launch arguments"). Passed through unquoted, so the user
        /// owns the syntax; empty adds nothing. Lets a session opt into CLI capabilities the
        /// extension does not model — <c>--chrome</c>, <c>--add-dir</c>, <c>--mcp-config</c>, …
        /// </summary>
        public string ExtraArguments { get; set; } = string.Empty;

        /// <summary>
        /// Called with the file paths a Write/Edit/MultiEdit/NotebookEdit call is about to modify,
        /// before the CLI touches them. Returns null to let the edit proceed, or a reason to block it
        /// (shown to the model). Null (the default) registers no hook at all, so sessions that do not
        /// need one pay no round trip per edit. Not part of the command line — it rides the control
        /// channel; see <see cref="ClaudeEditHook"/>. If the callback throws, the session lets the edit
        /// proceed rather than blocking work on a bug in the host.
        /// </summary>
        public Func<IReadOnlyList<string>, System.Threading.Tasks.Task<string>> BeforeFileEdit { get; set; }
    }

    /// <summary>
    /// The permission states the native-mode composer offers for Claude, as one value instead of the
    /// four independent bools the settings and the per-tab snapshots store.
    /// </summary>
    public enum ClaudePermissionChoice
    {
        /// <summary>The <c>acceptEdits</c> default: file writes go through, the riskier tools are gated.</summary>
        AcceptEdits = 0,

        /// <summary>The CLI's own <c>auto</c> mode decides per tool call whether to prompt.</summary>
        Auto,

        /// <summary>Plan mode: research and propose, then ask before acting.</summary>
        PlanMode,

        /// <summary><c>--dangerously-skip-permissions</c>: nothing is gated.</summary>
        SkipPermissions,

        /// <summary>
        /// The CLI's own <c>manual</c> mode: asks before every tool call, with no standing allow for
        /// any tool (not even file edits). The extension's genuine "ask every time" mode — distinct
        /// from <see cref="AcceptEdits"/>, which already lets file writes through.
        /// </summary>
        ManualMode
    }

    /// <summary>
    /// Turns <see cref="ClaudeSessionOptions"/> into an executable plus an argument string.
    /// <para>
    /// Separate from the session itself so the argument layout can be unit-tested without launching a
    /// process — the flag set is the part most likely to drift as the CLI evolves.
    /// </para>
    /// </summary>
    public static class ClaudeCommandBuilder
    {
        /// <summary>
        /// Collapses the four mutually exclusive permission flags (plan / skip / auto / manual) into
        /// the single state they stand for. The menu keeps them exclusive, so in practice this only
        /// decides what a contradictory combination means — but every surface that reads the flags has
        /// to agree on that, or the UI names a mode the session is not running in: an auto-before-skip
        /// caption read "Auto" while the process launched <c>--dangerously-skip-permissions</c>, which
        /// is the more dangerous of the two. Hence one resolver, used by the launch, the composer
        /// caption and the menu checkmarks alike.
        /// <para>
        /// Precedence, from the launch flags that were here first: plan wins (it is the CLI asking
        /// before it acts, which the others would bypass), then skip, then auto, then manual, then the
        /// <c>acceptEdits</c> default.
        /// </para>
        /// </summary>
        public static ClaudePermissionChoice ResolvePermissionChoice(bool planMode, bool skipPermissions, bool autoPermissions, bool manualMode)
        {
            if (planMode) return ClaudePermissionChoice.PlanMode;
            if (skipPermissions) return ClaudePermissionChoice.SkipPermissions;
            if (autoPermissions) return ClaudePermissionChoice.Auto;
            if (manualMode) return ClaudePermissionChoice.ManualMode;

            return ClaudePermissionChoice.AcceptEdits;
        }

        /// <summary>
        /// The <c>--permission-mode</c> value for a resolved choice.
        /// <see cref="ClaudePermissionChoice.SkipPermissions"/> has none — it launches with
        /// <c>--dangerously-skip-permissions</c>, which makes <see cref="BuildFlags"/> drop the mode
        /// entirely — so it maps to the same <c>acceptEdits</c> default as "Accept edits".
        /// <see cref="ClaudePermissionChoice.ManualMode"/> maps to the CLI's own <c>manual</c> mode —
        /// the real "ask before every tool call", with no standing allow even for file edits (verified
        /// against CLI 2.1.278, whose <c>--permission-mode</c> choices are <c>acceptEdits</c>,
        /// <c>auto</c>, <c>bypassPermissions</c>, <c>manual</c>, <c>dontAsk</c> and <c>plan</c> — there
        /// is no <c>default</c> value).
        /// </summary>
        public static string ToPermissionMode(ClaudePermissionChoice choice)
        {
            switch (choice)
            {
                case ClaudePermissionChoice.PlanMode: return "plan";
                case ClaudePermissionChoice.Auto: return "auto";
                case ClaudePermissionChoice.ManualMode: return "manual";
                default: return "acceptEdits";
            }
        }

        /// <summary>
        /// The <c>set_permission_mode</c> value that puts an already-running session into
        /// <paramref name="choice"/> (issue #193). Same as <see cref="ToPermissionMode"/> except
        /// <see cref="ClaudePermissionChoice.SkipPermissions"/>, which at launch is a separate flag but
        /// live is the <c>bypassPermissions</c> mode.
        /// </summary>
        public static string ToLivePermissionMode(ClaudePermissionChoice choice)
        {
            return choice == ClaudePermissionChoice.SkipPermissions
                ? "bypassPermissions"
                : ToPermissionMode(choice);
        }

        /// <summary>
        /// Whether a permission pick has to wait instead of reaching the running session at once
        /// (issue #193): leaving plan mode while a turn is running. Applied live, the agent reads it
        /// as "planning is over" and starts making changes from a plan nobody approved, so the switch
        /// waits for the plan's approval or the end of the turn. Every other switch, entering plan
        /// mode included, applies at once.
        /// </summary>
        /// <param name="liveMode">The session's current mode as the CLI last reported it.</param>
        public static bool ShouldWaitForPlanToEnd(string liveMode, ClaudePermissionChoice target, bool turnInFlight)
        {
            return turnInFlight &&
                string.Equals(liveMode, "plan", StringComparison.Ordinal) &&
                target != ClaudePermissionChoice.PlanMode;
        }

        /// <summary>
        /// The mode a plain "Approve" on a plan card moves the session to, or null to leave it to the
        /// CLI. A pick made while the agent was planning wins (issue #193). Otherwise, when the
        /// extension put the session in plan mode (launched or switched there), the approval carries
        /// <c>acceptEdits</c> — the mode the composer shows for the approved plan. Measured on CLI
        /// 2.1.328: an approval without a mode returns the session to its pre-plan mode, which for a
        /// session launched in plan is <c>default</c>, so every edit after the approval asked for
        /// permission while the selector read "Accept edits" (issue #210 follow-up). A plan the agent
        /// entered on its own (any other launch mode) is left to the CLI, which returns to that mode —
        /// the one the selector already shows.
        /// </summary>
        /// <param name="pendingMode">A mode picked while planning, or null.</param>
        /// <param name="sessionMode">The mode the extension last launched or switched the session to.</param>
        /// <param name="skipPermissions">Whether the extension last put the session in bypass.</param>
        public static string ResolvePlanApprovalMode(string pendingMode, string sessionMode, bool skipPermissions)
        {
            if (!string.IsNullOrWhiteSpace(pendingMode))
            {
                return pendingMode;
            }

            return !skipPermissions && string.Equals(sessionMode, "plan", StringComparison.Ordinal)
                ? "acceptEdits"
                : null;
        }

        /// <summary>Executable to hand to <see cref="System.Diagnostics.ProcessStartInfo"/>.</summary>
        public static string GetFileName(ClaudeSessionOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            return options.UseWsl
                ? "wsl.exe"
                : (string.IsNullOrWhiteSpace(options.ExecutablePath) ? "claude" : options.ExecutablePath);
        }

        /// <summary>
        /// Full argument string. For WSL the whole thing is wrapped in
        /// <c>bash -lic "cd &lt;dir&gt; &amp;&amp; claude ..."</c> — a login shell, because the CLI is
        /// usually installed by a version manager that only puts it on PATH from the profile scripts.
        /// </summary>
        public static string GetArguments(ClaudeSessionOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            string flags = BuildFlags(options, options.UseWsl);

            if (!options.UseWsl)
            {
                return flags;
            }

            var inner = new StringBuilder();
            inner.Append("cd ").Append(QuoteForBash(options.WslWorkingDirectory)).Append(" && claude ").Append(flags);

            return "bash -lic " + QuoteForWindowsArgument(inner.ToString());
        }

        /// <summary>
        /// Command line for a one-shot side question — the <c>/btw</c> command. Plain <c>--print</c>,
        /// so the answer arrives as text on stdout and no event stream has to be parsed; the question
        /// itself goes in over stdin, which keeps quoting and length out of the picture.
        /// <para>
        /// <c>--resume &lt;id&gt; --fork-session</c> is the whole point: the fork gives the question the
        /// entire conversation as context while writing to a **new** session id, so the transcript the
        /// live session owns is left byte-for-byte untouched (measured) and the running turn never sees
        /// a second writer. Without a resumable id the question is asked with no context rather than
        /// not at all — that is still an answer, and there is no conversation to lose.
        /// </para>
        /// </summary>
        public static string GetSideQuestionArguments(ClaudeSessionOptions options, string resumeSessionId)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            bool isWsl = options.UseWsl;

            var flags = new StringBuilder("--print");

            if (!string.IsNullOrWhiteSpace(resumeSessionId))
            {
                flags.Append(" --resume ").Append(QuoteArgument(resumeSessionId, isWsl));
                flags.Append(" --fork-session");
            }

            // Answered by the model the conversation is running on, so a side question does not
            // silently come back from a different one.
            if (!string.IsNullOrWhiteSpace(options.Model))
            {
                flags.Append(" --model ").Append(QuoteArgument(options.Model, isWsl));
            }

            // And in the conversation's language.
            AppendLanguageSettings(flags, options, isWsl);

            if (!isWsl)
            {
                return flags.ToString();
            }

            var inner = new StringBuilder();
            inner.Append("cd ").Append(QuoteForBash(options.WslWorkingDirectory)).Append(" && claude ").Append(flags);

            return "bash -lic " + QuoteForWindowsArgument(inner.ToString());
        }

        /// <summary>
        /// Command line for "Recommend AI Model": a one-shot <c>--print</c> call to the advisor model
        /// that only classifies the prompt it reads from stdin and answers with
        /// <see cref="ModelRecommender.JsonSchema"/>. Everything that would slow it down or let it act
        /// is switched off: <c>--system-prompt</c> replaces the full agent prompt with the rubric,
        /// <c>--tools ""</c> stops it exploring the repository, <c>--strict-mcp-config</c> skips the
        /// user's MCP servers and <c>--disable-slash-commands</c> drops the skills listing. The project's
        /// CLAUDE.md is still read from the working directory, which is what lets the advice account for
        /// the project's own conventions. <c>--no-session-persistence</c> keeps the call out of
        /// Session History. Measured (CLI 2.1.285): 6–9 s, one result line with a
        /// <c>structured_output</c> object.
        /// </summary>
        public static string GetModelRecommendationArguments(ClaudeSessionOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            bool isWsl = options.UseWsl;

            var flags = new StringBuilder("--print");
            flags.Append(" --model ").Append(QuoteArgument(ModelRecommender.AdvisorModel, isWsl));
            flags.Append(" --effort ").Append(QuoteArgument(ModelRecommender.AdvisorEffort, isWsl));
            flags.Append(" --output-format json");
            flags.Append(" --json-schema ").Append(QuoteArgument(ModelRecommender.JsonSchema, isWsl));
            flags.Append(" --system-prompt ").Append(QuoteArgument(ModelRecommender.SystemPrompt, isWsl));
            flags.Append(" --tools ").Append(QuoteArgument(string.Empty, isWsl));
            flags.Append(" --strict-mcp-config --no-session-persistence --disable-slash-commands");

            if (!isWsl)
            {
                return flags.ToString();
            }

            var inner = new StringBuilder();
            inner.Append("cd ").Append(QuoteForBash(options.WslWorkingDirectory)).Append(" && claude ").Append(flags);

            return "bash -lic " + QuoteForWindowsArgument(inner.ToString());
        }

        /// <summary>
        /// One-shot <c>--print</c> that names a chat tab (<see cref="SessionTitleGenerator"/>): the
        /// low-cost model, no tools, no MCP servers, nothing saved to the session history. The request
        /// comes over stdin and the answer is forced into <see cref="SessionTitleGenerator.JsonSchema"/>.
        /// Run outside the workspace (see <c>GenerateAiChatTitleAsync</c>) so no project CLAUDE.md pulls
        /// the model into answering the request.
        /// </summary>
        public static string GetSessionTitleArguments(ClaudeSessionOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            bool isWsl = options.UseWsl;

            var flags = new StringBuilder("--print");
            flags.Append(" --model ").Append(QuoteArgument(SessionTitleGenerator.TitleModel, isWsl));
            flags.Append(" --output-format json");
            flags.Append(" --json-schema ").Append(QuoteArgument(SessionTitleGenerator.JsonSchema, isWsl));
            flags.Append(" --system-prompt ").Append(QuoteArgument(SessionTitleGenerator.SystemPrompt, isWsl));
            flags.Append(" --tools ").Append(QuoteArgument(string.Empty, isWsl));
            flags.Append(" --strict-mcp-config --no-session-persistence --disable-slash-commands");

            if (!isWsl)
            {
                return flags.ToString();
            }

            var inner = new StringBuilder();
            inner.Append("cd ").Append(QuoteForBash(options.WslWorkingDirectory)).Append(" && claude ").Append(flags);

            return "bash -lic " + QuoteForWindowsArgument(inner.ToString());
        }

        private static string BuildFlags(ClaudeSessionOptions options, bool isWsl)
        {
            var sb = new StringBuilder();

            // The four flags that make the CLI a bidirectional JSON peer instead of a TUI:
            // --print drops the interactive renderer, the two --*-format flags select NDJSON in both
            // directions, and --verbose is what makes it emit the per-event stream rather than only a
            // final summary.
            sb.Append("--print --input-format stream-json --output-format stream-json --verbose");

            if (options.IncludePartialMessages)
            {
                sb.Append(" --include-partial-messages");
            }

            // --resume wins over --session-id: passing both makes the CLI reject the launch.
            if (!string.IsNullOrWhiteSpace(options.ResumeSessionId))
            {
                sb.Append(" --resume ").Append(QuoteArgument(options.ResumeSessionId, isWsl));
            }
            else if (!string.IsNullOrWhiteSpace(options.SessionId))
            {
                sb.Append(" --session-id ").Append(QuoteArgument(options.SessionId, isWsl));
            }

            if (!string.IsNullOrWhiteSpace(options.Model))
            {
                sb.Append(" --model ").Append(QuoteArgument(options.Model, isWsl));
            }

            if (!string.IsNullOrWhiteSpace(options.Effort))
            {
                sb.Append(" --effort ").Append(QuoteArgument(options.Effort, isWsl));
            }

            AppendLanguageSettings(sb, options, isWsl);

            if (options.DangerouslySkipPermissions)
            {
                sb.Append(" --dangerously-skip-permissions");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(options.PermissionMode))
                {
                    sb.Append(" --permission-mode ").Append(QuoteArgument(options.PermissionMode, isWsl));
                }

                // Makes bypass a mode the running session may switch into later — it does not turn it
                // on. Without it the CLI refuses the switch ("not launched with
                // --dangerously-skip-permissions"), which is what "Approve and skip permissions" on a
                // plan card relies on (issue #163).
                sb.Append(" --allow-dangerously-skip-permissions");
            }

            // Outside the branch above on purpose: the prompt tool coexists with
            // --dangerously-skip-permissions (measured). Under bypassPermissions the CLI never asks
            // about Bash, Edit or Write, but it still routes AskUserQuestion and ExitPlanMode over the
            // channel, flagged "requires_user_interaction". Tying the flag to the permission checks is
            // what left both tools out of the inventory in skip-permissions mode, so the agent
            // answered "No such tool available: AskUserQuestion" instead of showing the picker.
            if (options.InteractivePermissions)
            {
                sb.Append(" --permission-prompt-tool stdio");
            }

            // Appended last so a user flag can override an earlier one the CLI resolves last-wins, and
            // raw because the user writes it as a shell fragment (it may carry its own quoting).
            if (!string.IsNullOrWhiteSpace(options.ExtraArguments))
            {
                sb.Append(' ').Append(options.ExtraArguments.Trim());
            }

            return sb.ToString();
        }

        /// <summary>
        /// Appends <c>--settings {"language":…}</c> for <see cref="ClaudeSessionOptions.Language"/>. Skipped
        /// when it is empty, or when the user's own extra arguments already pass <c>--settings</c>: the CLI
        /// keeps only one of them, and the user's explicit flag wins (same rule as the terminal theme).
        /// </summary>
        private static void AppendLanguageSettings(StringBuilder sb, ClaudeSessionOptions options, bool isWsl)
        {
            string language = options.Language?.Trim();
            if (string.IsNullOrEmpty(language))
            {
                return;
            }

            if (!string.IsNullOrEmpty(options.ExtraArguments) &&
                options.ExtraArguments.IndexOf("--settings", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }

            string json = JsonConvert.SerializeObject(new { language });
            sb.Append(" --settings ").Append(QuoteArgument(json, isWsl));
        }

        private static string QuoteArgument(string value, bool isWsl)
        {
            return isWsl ? QuoteForBash(value) : QuoteForWindowsArgument(value);
        }

        /// <summary>Wraps in single quotes, escaping embedded ones the POSIX way.</summary>
        internal static string QuoteForBash(string value)
        {
            if (value == null) value = string.Empty;
            return "'" + value.Replace("'", "'\\''") + "'";
        }

        /// <summary>
        /// Quotes for the Windows command-line parser: backslashes immediately before the closing quote
        /// have to be doubled, otherwise they escape it and swallow the rest of the argument.
        /// </summary>
        internal static string QuoteForWindowsArgument(string value)
        {
            if (value == null) value = string.Empty;

            var sb = new StringBuilder("\"");
            int backslashes = 0;

            foreach (char c in value)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }

                if (c == '"')
                {
                    sb.Append('\\', (backslashes * 2) + 1);
                    backslashes = 0;
                    sb.Append('"');
                    continue;
                }

                sb.Append('\\', backslashes);
                backslashes = 0;
                sb.Append(c);
            }

            sb.Append('\\', backslashes * 2);
            sb.Append('"');

            return sb.ToString();
        }
    }
}
