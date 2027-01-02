/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Settings management for Claude Code extension
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Windows;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        #region Settings Fields

        /// <summary>
        /// Configuration file name (normal Visual Studio instance)
        /// </summary>
        private const string ConfigurationFileName = "claudecode-settings.json";

        /// <summary>
        /// Full path to the configuration file.
        /// When Visual Studio runs as an experimental instance (devenv /rootsuffix Exp — e.g. an
        /// F5 debug session of this extension), the file name is suffixed with the root suffix
        /// ("claudecode-settings.Exp.json"). Both instances otherwise share the single
        /// %LocalAppData% path, so without this the F5 build and the installed extension would
        /// read/write the same file and overwrite each other's settings (notably the terminal
        /// type, which is not in VolatileSettingsFields).
        /// </summary>
        private static readonly string ConfigurationPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClaudeCodeExtension",
            GetConfigurationFileName());

        /// <summary>
        /// Returns the settings file name, suffixed with the Visual Studio root suffix when
        /// running under an experimental instance (devenv launched with "/rootsuffix &lt;name&gt;",
        /// which is how F5 starts this extension). This isolates the F5 debug build's settings from
        /// the installed extension running in the normal VS instance. Falls back to the plain file
        /// name for a normal instance or on any error.
        /// </summary>
        private static string GetConfigurationFileName()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    string a = args[i];
                    if (!string.IsNullOrEmpty(a) && (a[0] == '/' || a[0] == '-')
                        && string.Equals(a.Substring(1), "rootsuffix", StringComparison.OrdinalIgnoreCase))
                    {
                        string suffix = args[i + 1];
                        if (!string.IsNullOrWhiteSpace(suffix))
                        {
                            // Keep only letters/digits so the suffix is a safe file-name fragment.
                            var sb = new System.Text.StringBuilder(suffix.Length);
                            foreach (char c in suffix)
                            {
                                if (char.IsLetterOrDigit(c)) sb.Append(c);
                            }
                            if (sb.Length > 0)
                            {
                                return $"claudecode-settings.{sb}.json";
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"GetConfigurationFileName error: {ex.Message}");
            }
            return ConfigurationFileName;
        }

        /// <summary>
        /// Current settings instance
        /// </summary>
        private ClaudeCodeSettings _settings;

        /// <summary>
        /// Flag to prevent saving settings during initialization
        /// </summary>
        private bool _isInitializing = true;

        /// <summary>
        /// Set to true during Dispose/CleanupResources so the final SaveSettings
        /// call persists volatile per-instance fields (provider, model, effort).
        /// During normal operation these fields are excluded from disk writes so
        /// that multiple VS instances do not overwrite each other's selections.
        /// </summary>
        private bool _isShuttingDown = false;

        /// <summary>
        /// The settings as this window last read them from or wrote them to disk. SaveSettings writes
        /// only what differs from it, merged over the file's current content, so a window that still
        /// holds old values in memory never undoes a change another window saved. Null when there is
        /// no usable snapshot (load failed) — the next save then writes everything.
        /// </summary>
        private Newtonsoft.Json.Linq.JObject _settingsOnDisk;

        /// <summary>
        /// Settings properties that represent per-instance state (which provider
        /// and model the user chose in THIS VS window). During normal operation
        /// SaveSettings preserves whatever the disk file already has for these
        /// fields, avoiding cross-instance overwrites. On shutdown the current
        /// values are persisted so the next single-instance launch picks them up.
        /// </summary>
        private static readonly string[] VolatileSettingsFields = new[]
        {
            nameof(ClaudeCodeSettings.SelectedProvider),
            nameof(ClaudeCodeSettings.SelectedClaudeModel),
            nameof(ClaudeCodeSettings.SelectedDevinModel),
            nameof(ClaudeCodeSettings.SelectedEffortLevel),
            nameof(ClaudeCodeSettings.SelectedCodexReasoningLevel)
        };

        #endregion

        #region Settings Management

        /// <summary>
        /// Loads settings from the configuration file
        /// </summary>
        /// <summary>Loads the native chat's UI language (<see cref="ClaudeCodeSettings.ChatLanguage"/>).</summary>
        private void ApplyChatLanguage()
        {
            try
            {
                UI.Loc.SetLanguage(_settings?.ChatLanguage);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Chat language load failed, staying in English: {ex.Message}");
                UI.Loc.SetLanguage(UI.Loc.EnglishLanguage);
            }
        }

        /// <summary>
        /// Puts the panel and the open chats into the language just applied, without reopening them. The
        /// XAML captions already followed through their bindings; this redoes the text built in code —
        /// panel captions set at run time, the toolbar tooltips mirrored into the chat composers, the
        /// usage bar notice, the last-prompt hint, attachment chips, selector captions, tab captions,
        /// status line, pending cards and, while it is still up, the welcome card; an open GitHub Issues
        /// window is retranslated in place. The Code Changes and Claude Usage windows follow
        /// <see cref="UI.Loc.LanguageChanged"/> themselves, and the Settings dialog retranslates itself
        /// while a language is previewed. Other menus and dialogs are built when opened.
        /// </summary>
        private void RefreshChatLanguage()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                // RefreshToolbarLayout also redoes the detach caption and copies the promoted buttons'
                // tooltips into every chat composer again (the copies are plain text, not bindings).
                RefreshToolbarLayout();
                UpdateSetWorkingDirectoryMenuHeader();
                UpdateEffortSelection();
                if (InlineWeeklyLabel != null) InlineWeeklyLabel.Text = UI.Loc.Retranslate(InlineWeeklyLabel.Text);
                UpdateInlineUsageStaleNotice();
                UpdateLastPromptHint();
                RefreshAllAttachmentChips();
                if (_gitHubIssuesWindow != null) UI.LocTree.Retranslate(_gitHubIssuesWindow);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Panel language refresh failed: {ex.Message}");
            }

            try
            {
                if (ChatTranscript != null)
                {
                    ChatTranscript.RefreshLanguage();
                    if (IsNativeModeActive)
                    {
                        UpdateChatComposerState(ChatTranscript);
                        if (ChatTranscript.IsWelcomeVisible)
                        {
                            ShowChatWelcome(ChatTranscript, null);
                        }
                    }

                    UpdateChatTabCaption();
                }

                List<NativeChatSessionState> sessions;
                lock (_sessionLock)
                {
                    sessions = new List<NativeChatSessionState>(_nativeSessions.Values);
                }

                foreach (NativeChatSessionState session in sessions)
                {
                    if (session.ChatTranscript == null)
                    {
                        continue;
                    }

                    session.ChatTranscript.RefreshLanguage();
                    UpdateChatComposerState(session);
                    if (session.ChatTranscript.IsWelcomeVisible)
                    {
                        ShowChatWelcome(session.ChatTranscript, session.WorkspaceOverride ?? session.StartedWorkspace);
                    }

                    UpdateSessionTabCaption(session);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Chat language refresh failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Redraws every welcome card still on screen (main chat and parallel tabs), so a new
        /// <see cref="ClaudeCodeSettings.WelcomeCardContent"/> choice shows at once instead of from the next chat.
        /// </summary>
        private void RefreshOpenWelcomeCards()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (ChatTranscript != null && IsNativeModeActive && ChatTranscript.IsWelcomeVisible)
                {
                    ShowChatWelcome(ChatTranscript, null);
                }

                List<NativeChatSessionState> sessions;
                lock (_sessionLock)
                {
                    sessions = new List<NativeChatSessionState>(_nativeSessions.Values);
                }

                foreach (NativeChatSessionState session in sessions)
                {
                    if (session.ChatTranscript != null && session.ChatTranscript.IsWelcomeVisible)
                    {
                        ShowChatWelcome(session.ChatTranscript, session.WorkspaceOverride ?? session.StartedWorkspace);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Welcome card refresh failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Shows or hides the 🎤 voice typing button on every open chat (main chat and parallel tabs)
        /// after <see cref="ClaudeCodeSettings.ShowVoiceTypingButton"/> changes or is loaded; new parallel chats read it on construction.
        /// </summary>
        private void RefreshVoiceTypingButtons()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                ChatTranscript?.ApplyVoiceTypingButton();

                List<NativeChatSessionState> sessions;
                lock (_sessionLock)
                {
                    sessions = new List<NativeChatSessionState>(_nativeSessions.Values);
                }

                foreach (NativeChatSessionState session in sessions)
                {
                    session.ChatTranscript?.ApplyVoiceTypingButton();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Voice typing button refresh failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Reads only <see cref="ClaudeCodeSettings.ChatLanguage"/> straight from the settings file, for
        /// the constructor: the full <see cref="LoadSettings"/> runs after the XAML is already built. The
        /// package also calls it at startup, so command text and restored tool windows come up translated.
        /// </summary>
        internal static void ApplyChatLanguageFromSettingsFile()
        {
            try
            {
                string language = null;
                if (File.Exists(ConfigurationPath))
                {
                    language = (string)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(ConfigurationPath))["ChatLanguage"];
                }

                UI.Loc.SetLanguage(language);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Early chat language load failed: {ex.Message}");
            }
        }

        private void LoadSettings()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (File.Exists(ConfigurationPath))
                {
                    var json = File.ReadAllText(ConfigurationPath);

                    // ObjectCreationHandling.Replace: properties seeded with a non-empty
                    // default list (e.g. VisibleProviders) must be REPLACED by the saved
                    // values, not appended to. With the default (Auto) handling, Newtonsoft
                    // adds the deserialized items on top of the initializer items, so the list
                    // grows by the seed size on every load — which made the (then hand-edited)
                    // Devin model menu show the model list repeated over and over.
                    var loadSettings = new JsonSerializerSettings
                    {
                        ObjectCreationHandling = ObjectCreationHandling.Replace
                    };
                    _settings = JsonConvert.DeserializeObject<ClaudeCodeSettings>(json, loadSettings) ?? new ClaudeCodeSettings();

                    // Snapshot before the fix-ups below, so what they heal counts as a change and
                    // reaches disk with the next save.
                    _settingsOnDisk = Newtonsoft.Json.Linq.JObject.FromObject(_settings);

                    // Heal settings files already corrupted by the append-on-load bug above:
                    // collapse accumulated duplicate entries while preserving order.
                    DedupePreservingOrder(_settings.VisibleProviders);
                    DedupePreservingOrder(_settings.VisibleToolbarButtons);
                    MigrateSessionHistoryButton(_settings);
                    MigrateAutoGitPullDefaultOff(_settings, json);
                    MigrateVoiceTypingDefaultOn(_settings, json);

                    // Retired providers (e.g. QwenCode ordinal 6) deserialize into
                    // a numeric value that is no longer a declared enum member.
                    // Fall back to Claude Code so the extension still launches.
                    if (!Enum.IsDefined(typeof(AiProvider), _settings.SelectedProvider))
                    {
                        _settings.SelectedProvider = AiProvider.ClaudeCode;
                    }

                    if (!Enum.IsDefined(
                        typeof(CodexReasoningLevel),
                        _settings.SelectedCodexReasoningLevel))
                    {
                        _settings.SelectedCodexReasoningLevel = CodexReasoningLevel.Default;
                    }

                    // Seed the durable effort baseline from disk. Max/Ultracode are
                    // session-only and should never have been persisted; if an older
                    // config still carries one, fall back to High so the slider starts
                    // from a durable level rather than re-entering a transient mode.
                    _lastPersistableEffortLevel = IsSessionOnlyEffort(_settings.SelectedEffortLevel)
                        ? EffortLevel.High
                        : _settings.SelectedEffortLevel;
                    if (IsSessionOnlyEffort(_settings.SelectedEffortLevel))
                    {
                        _settings.SelectedEffortLevel = EffortLevel.High;
                    }

                    // One-time migration (issue #115): versions <= 73 stored the user's Ctrl+Scroll
                    // zoom as TerminalZoomDelta and replayed it on every launch, keeping the terminal
                    // text small enough that long CLI lists (e.g. Claude Code's session/background
                    // list) fit without the selected row scrolling out of view. v74 replaced that with
                    // the explicit "Console font size" setting and stopped replaying the old delta, so
                    // on upgrade those users silently lost their smaller text and the list navigation
                    // regressed. Carry a saved delta over to the equivalent console font size once.
                    MigrateLegacyTerminalZoomDelta(json);

                    // One-time cleanup: versions <= 121 offered Reasonix a hard-coded model list made
                    // of DeepSeek *model ids*, but Reasonix's --model takes the *provider name* from
                    // the user's own config.toml. A selection made from that list is rejected with
                    // "unknown model" and takes native mode down with it, so it has to go before the
                    // first launch — the catalog refresh that would drop it only runs when the model
                    // menu is opened.
                    DropRetiredReasonixModelSelection();

                    // One-time cleanup (v277.0): reopening chat tabs with the solution is off for everyone.
                    DropRetiredReopenChatTabsSetting();
                }
                else
                {
                    _settings = new ClaudeCodeSettings();

                    // Seed a starter custom command for fresh installs only — existing
                    // settings files are never touched, so a user's own list is never
                    // silently appended to on upgrade.
                    _settings.CustomCommands.Add(new CustomCommand
                    {
                        Name = "Commit & Push",
                        Command = "Commit and push the changes"
                    });

                    // Save the default settings to create the file
                    SaveDefaultSettings();
                }

                // Before any chat UI is built: the transcript's XAML reads its text on construction.
                ApplyChatLanguage();
                UI.ChatTranscriptView.PlainWorkingStatus = _settings.PlainChatWorkingStatus;
                UI.ChatTranscriptView.ShowVoiceTypingButton = _settings.ShowVoiceTypingButton;
                UI.CodeHighlighting.Enabled = _settings.HighlightChatCodeBlocks;

                double restoredPosition = ResolveRestoredSplitterPosition(_settings.SplitterPosition);
                if (restoredPosition > 0)
                {
                    // Write the healed value back so a position captured while the prompt
                    // section was collapsed cannot survive another save (issue #151 round 13).
                    _settings.SplitterPosition = restoredPosition;
                    SetSplitterPosition(restoredPosition);

                    // Re-apply after first layout pass completes — during Loaded the
                    // control may not have its final size yet, so the pixel value can
                    // be overridden by WPF layout recalculation
                    double savedPos = restoredPosition;
#pragma warning disable VSTHRD001, VSTHRD110
                    _ = Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Loaded,
                        new Action(() => SetSplitterPosition(savedPos)));
#pragma warning restore VSTHRD001, VSTHRD110
                }

                // Only apply if user has explicitly set a font size (0 = use VS default)
                if (_settings.PromptFontSize >= 8)
                {
                    PromptTextBox.FontSize = _settings.PromptFontSize;
                }

                // LoadSettings re-runs (settings backup load), so re-evaluate the "Keep last prompt
                // visible" hint against the value just read.
                RefreshLastPromptHints();

                // The main chat is built by the control's XAML, before the settings are read.
                RefreshVoiceTypingButtons();

                // Restore the color the agent was last launched with so theme-
                // change prompts work correctly across VS restarts. The value
                // is overwritten the next time the embedded terminal launches.
                if (_settings.LastAgentTerminalColorArgb != 0)
                {
                    _terminalAgentColor = System.Drawing.Color.FromArgb(_settings.LastAgentTerminalColorArgb);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error loading settings: {ex.Message}");
                _settings = new ClaudeCodeSettings();
                _settingsOnDisk = null;
            }
        }

        /// <summary>
        /// Removes duplicate entries from a list in place, keeping the first occurrence of each
        /// value. Used to repair settings files that accumulated repeated entries from the
        /// earlier append-on-deserialize bug (see LoadSettings).
        /// </summary>
        private static void DedupePreservingOrder<T>(System.Collections.Generic.List<T> list)
        {
            if (list == null || list.Count < 2) return;

            var seen = new System.Collections.Generic.HashSet<T>();
            int writeIndex = 0;
            for (int readIndex = 0; readIndex < list.Count; readIndex++)
            {
                if (seen.Add(list[readIndex]))
                {
                    list[writeIndex++] = list[readIndex];
                }
            }
            if (writeIndex < list.Count)
            {
                list.RemoveRange(writeIndex, list.Count - writeIndex);
            }
        }

        /// <summary>
        /// v280.0: the chat composer's 🕘 (always shown until then) became the Session History toolbar
        /// button, which follows the promotion setting like any other feature. Promote Session History once,
        /// on the first load of a settings file from before that, so no existing user loses the 🕘; after
        /// that the user's own choice in Settings → Toolbar stands. Also drops the toolbar's own controls
        /// (☰ ⚡ ⚙) from the promoted list — they are positions, never promoted features.
        /// </summary>
        internal static void MigrateSessionHistoryButton(ClaudeCodeSettings settings)
        {
            if (settings == null) return;

            if (settings.VisibleToolbarButtons == null)
            {
                settings.VisibleToolbarButtons = new System.Collections.Generic.List<ToolbarButton>();
            }

            settings.VisibleToolbarButtons.RemoveAll(b => !IsToolbarFeature(b));

            if (!settings.SessionHistoryButtonMigrated)
            {
                if (!settings.VisibleToolbarButtons.Contains(ToolbarButton.SessionHistory))
                {
                    settings.VisibleToolbarButtons.Add(ToolbarButton.SessionHistory);
                }

                settings.SessionHistoryButtonMigrated = true;
            }
        }

        /// <summary>
        /// v309.0 (issue #264): "Pull from git before the first prompt" became opt-in. Settings files
        /// from earlier versions always saved it as true (the old default), so a true there says
        /// nothing about the user's choice: turn it off once, on the first load of a file that has no
        /// <see cref="ClaudeCodeSettings.AutoGitPullDefaultOffMigrated"/> key. The key is written with
        /// the next save, after which the user's own choice stands.
        /// </summary>
        internal static void MigrateAutoGitPullDefaultOff(ClaudeCodeSettings settings, string diskJson)
        {
            if (settings == null || string.IsNullOrWhiteSpace(diskJson)) return;

            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(diskJson);
                if (obj.TryGetValue(nameof(ClaudeCodeSettings.AutoGitPullDefaultOffMigrated),
                        StringComparison.OrdinalIgnoreCase, out _))
                {
                    return;
                }

                settings.AutoGitPullBeforePrompt = false;
                settings.AutoGitPullDefaultOffMigrated = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MigrateAutoGitPullDefaultOff: {ex.Message}");
            }
        }

        /// <summary>
        /// v343.0: the voice typing button became on by default. Earlier files saved the old default
        /// (false) whether or not the user ever saw the setting, so it is turned on once, on the first
        /// load of a file without the <see cref="ClaudeCodeSettings.VoiceTypingDefaultOnMigrated"/> key.
        /// The key is written with the next save, after which the user's own choice stands.
        /// </summary>
        internal static void MigrateVoiceTypingDefaultOn(ClaudeCodeSettings settings, string diskJson)
        {
            if (settings == null || string.IsNullOrWhiteSpace(diskJson)) return;

            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(diskJson);
                if (obj.TryGetValue(nameof(ClaudeCodeSettings.VoiceTypingDefaultOnMigrated),
                        StringComparison.OrdinalIgnoreCase, out _))
                {
                    return;
                }

                settings.ShowVoiceTypingButton = true;
                settings.VoiceTypingDefaultOnMigrated = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MigrateVoiceTypingDefaultOn: {ex.Message}");
            }
        }

        /// <summary>
        /// Clears a Reasonix model selection left over from the retired hard-coded list (versions
        /// &lt;= 121). Those were DeepSeek model ids (<c>deepseek-chat</c> and friends), while Reasonix's
        /// <c>--model</c> takes the name of a <c>[[providers]]</c> block in the user's own config — so
        /// the launch flag was built from a value the agent rejects, which killed the ACP session at
        /// <c>session/new</c> and dropped the user back to the terminal. Clearing it starts Reasonix on
        /// its configured default until the model menu is opened and the real list is discovered.
        /// Whitelist-free on purpose: any id can only have come from that retired list, and the worst
        /// case is one re-pick from a menu that now shows what the machine actually has.
        /// </summary>
        private void DropRetiredReasonixModelSelection()
        {
            try
            {
                if (_settings?.SelectedProviderModels == null) return;

                string key = AiProvider.Reasonix.ToString();
                if (!_settings.SelectedProviderModels.ContainsKey(key)) return;

                // The catalog cache is the marker for "already migrated": it only exists once the new
                // discovery has run, and anything it kept has been validated against the real list.
                if (_settings.ModelCatalogs != null && _settings.ModelCatalogs.ContainsKey(key)) return;

                Debug.WriteLine("Dropping the retired Reasonix model selection " +
                    $"'{_settings.SelectedProviderModels[key]}' — it came from the removed hard-coded list.");
                _settings.SelectedProviderModels.Remove(key);
                SaveSettings();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Reasonix model selection cleanup error: {ex.Message}");
            }
        }

        /// <summary>
        /// Drops the retired <c>ReopenChatTabsOnSolutionOpen</c> setting (v262.0-v276.0, on by default)
        /// that the extension-data bag would otherwise keep writing back, and forgets the chat tab lists
        /// it saved, so turning <see cref="ClaudeCodeSettings.ReopenChatTabsWithSolution"/> on later never
        /// reopens a stale list from before the upgrade. Runs once: the field is gone after the next save.
        /// </summary>
        private void DropRetiredReopenChatTabsSetting()
        {
            const string retiredField = "ReopenChatTabsOnSolutionOpen";
            if (_settings?.AdditionalData == null || !_settings.AdditionalData.Remove(retiredField))
            {
                return;
            }

            _settings.WorkspaceChatTabs?.Clear();
        }

        /// <summary>
        /// Migrates the retired <c>TerminalZoomDelta</c> setting (versions &lt;= 73) to the current
        /// <see cref="ClaudeCodeSettings.ConsoleFontSizePt"/> (issue #115). The old delta was a signed
        /// count of Ctrl+Scroll notches replayed on every launch; adopting the equivalent console font
        /// size keeps the terminal opening at the smaller text those users relied on so long CLI lists
        /// still fit. Only applies when the user has not already chosen an explicit console font size.
        /// The retired fields are stripped from the on-disk file (preserving every other value verbatim,
        /// so multi-instance volatile fields are untouched) so the migration runs exactly once.
        /// </summary>
        private void MigrateLegacyTerminalZoomDelta(string diskJson)
        {
            try
            {
                if (_settings == null || string.IsNullOrWhiteSpace(diskJson))
                {
                    return;
                }

                var obj = Newtonsoft.Json.Linq.JObject.Parse(diskJson);

                // Retired fields — referenced by literal name since they no longer exist on the model.
                const string legacyZoomDeltaField = "TerminalZoomDelta";
                const string legacyAutoZoomField = "DisableStartupAutoZoom";

                // Absent field => already migrated (or a fresh file) — nothing to do.
                if (!obj.TryGetValue(legacyZoomDeltaField,
                        StringComparison.OrdinalIgnoreCase, out var deltaToken))
                {
                    return;
                }

                int delta = deltaToken.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                    ? (int)deltaToken
                    : 0;
                int currentPt = obj.Value<int?>(nameof(ClaudeCodeSettings.ConsoleFontSizePt)) ?? 0;

                // Only adopt the old zoom when the user has no explicit console font size yet;
                // an explicit choice (including a deliberate reset to default) always wins.
                if (delta != 0 && currentPt == 0)
                {
                    int pt = LegacyZoomDeltaToConsoleFontPt(delta);
                    _settings.ConsoleFontSizePt = pt;
                    obj[nameof(ClaudeCodeSettings.ConsoleFontSizePt)] = pt;
                }

                // Drop the retired fields so the migration is one-shot and a later "use default"
                // choice can never be re-overwritten by re-running this on the next load.
                obj.Remove(legacyZoomDeltaField);
                obj.Remove(legacyAutoZoomField);

                File.WriteAllText(ConfigurationPath, SerializeJsonIndented(obj));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TerminalZoomDelta migration error: {ex.Message}");
            }
        }

        /// <summary>
        /// Converts a legacy persisted Ctrl+Scroll zoom (signed notch count) to the equivalent console
        /// font size in points. Each notch changed the conhost cell height by 2px (ConhostZoomStepPx)
        /// from the ~16px (12pt) default, so <c>cellHeightPx = 16 + delta * 2</c>; the px-to-pt
        /// conversion (and its [6..36] clamp) is reused from <see cref="ConsoleCellHeightPxToFontPt"/>.
        /// </summary>
        internal static int LegacyZoomDeltaToConsoleFontPt(int delta)
        {
            const int defaultCellHeightPx = 16;   // conhost's default Cascadia Mono cell height (~12pt)
            const int conhostZoomStepPx = 2;       // must match ConhostZoomStepPx
            int cellHeightPx = defaultCellHeightPx + delta * conhostZoomStepPx;
            return ConsoleCellHeightPxToFontPt(cellHeightPx);
        }

        /// <summary>
        /// Saves default settings to create the initial configuration file
        /// </summary>
        private void SaveDefaultSettings()
        {
            try
            {
                var directory = Path.GetDirectoryName(ConfigurationPath);
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonConvert.SerializeObject(_settings, Formatting.Indented);
                File.WriteAllText(ConfigurationPath, json);
                _settingsOnDisk = Newtonsoft.Json.Linq.JObject.FromObject(_settings);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error saving default settings: {ex.Message}");
            }
        }

        /// <summary>
        /// Saves current settings to the configuration file
        /// </summary>
        /// <param name="volatileFieldJustChanged">
        /// The name (via <c>nameof</c>) of a <see cref="VolatileSettingsFields"/> entry the caller just
        /// set on <see cref="_settings"/> as a direct, explicit user pick (e.g. choosing a model from a
        /// menu). That one field is written straight to disk immediately instead of being preserved
        /// from whatever is already there, so the pick survives even if this window never reaches a
        /// clean shutdown — the only other time volatile fields are written for real. Every other
        /// volatile field is still preserved from disk as before. Null (the default) preserves all of
        /// them, unchanged from prior behavior.
        /// </param>
        private void SaveSettings(string volatileFieldJustChanged = null)
        {
            try
            {
                // Don't save settings during initialization to prevent overwriting with default values
                if (_isInitializing)
                {
                    return;
                }

                if (_settings == null)
                    _settings = new ClaudeCodeSettings();

                // Only update splitter position if we can get a usable value.
                // Skip when terminal is detached because the grid layout is collapsed
                // and FindSplitterPosition would return the full control height.
                // Skip when the prompt box is hidden for the same reason: the prompt
                // slot is Auto-collapsed to the controls row, so saving here would
                // replace the user's real split size with the collapsed height. The
                // test is the effective hidden state, not the HidePromptPanel setting:
                // the native-mode auto-hide collapses the same slot with that setting
                // still off, which is how a 6px position reached disk (issue #151 round 13).
                var splitterPosition = FindSplitterPosition();
                if (splitterPosition.HasValue &&
                    ShouldPersistSplitterPosition(splitterPosition.Value, _isTerminalDetached, PromptBoxIsHidden))
                {
                    _settings.SplitterPosition = splitterPosition.Value;
                }

                // Save to file
                var directory = Path.GetDirectoryName(ConfigurationPath);
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var current = Newtonsoft.Json.Linq.JObject.FromObject(_settings);

                // Max and Ultracode are session-only. Whenever the live level is one of
                // them, persist the last durable level instead so the next VS launch does
                // not re-enter a transient effort mode. This matters on shutdown, where
                // volatile fields are NOT preserved from disk and the in-memory
                // (possibly session-only) value would otherwise be written.
                if (IsSessionOnlyEffort(_settings.SelectedEffortLevel))
                {
                    current[nameof(ClaudeCodeSettings.SelectedEffortLevel)] =
                        (int)_lastPersistableEffortLevel;
                }

                // Several VS windows share this file. Write only what this window changed since
                // it last read or wrote the file, over what is on disk now, so its stale copy of
                // everything else never undoes another window's save (e.g. a Settings OK there).
                string diskJson = null;
                try
                {
                    if (File.Exists(ConfigurationPath))
                    {
                        diskJson = File.ReadAllText(ConfigurationPath);
                    }
                }
                catch (Exception diskEx)
                {
                    Debug.WriteLine($"Could not read disk settings for merge: {diskEx.Message}");
                }

                var toSave = MergeChangedSettings(current, _settingsOnDisk, diskJson);

                if (_isShuttingDown)
                {
                    // On shutdown this window's provider/model/effort win, so the next
                    // launch picks up this instance's choices.
                    foreach (var field in VolatileSettingsFields)
                    {
                        if (current.TryGetValue(field, out var value))
                        {
                            toSave[field] = value.DeepClone();
                        }
                    }
                }
                else
                {
                    // During normal operation the volatile per-instance fields (provider,
                    // model, effort) keep whatever the file has, so windows do not overwrite
                    // each other's selections.
                    PreserveVolatileFieldsFromDisk(toSave, diskJson, volatileFieldJustChanged);
                }

                var json = SerializeJsonIndented(toSave);
                File.WriteAllText(ConfigurationPath, json);
                _settingsOnDisk = current;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error saving settings: {ex.Message}");
            }
        }

        /// <summary>
        /// What one window writes to the shared settings file: the file's current content
        /// (<paramref name="diskJson"/>) with every value this window changed since
        /// <paramref name="snapshot"/> (what it last read or wrote) replaced by its value in
        /// <paramref name="current"/>. Objects (dictionaries such as session titles or per-solution
        /// settings) are merged key by key, so two windows adding different keys both keep theirs;
        /// a key this window removed is removed. Lists are replaced whole. Without a snapshot or a
        /// readable file the result is <paramref name="current"/> — writing everything this window
        /// has is better than losing every setting.
        /// </summary>
        internal static Newtonsoft.Json.Linq.JObject MergeChangedSettings(
            Newtonsoft.Json.Linq.JObject current, Newtonsoft.Json.Linq.JObject snapshot, string diskJson)
        {
            if (current == null)
                return null;

            Newtonsoft.Json.Linq.JObject disk = null;
            if (snapshot != null && !string.IsNullOrWhiteSpace(diskJson))
            {
                try
                {
                    disk = Newtonsoft.Json.Linq.JObject.Parse(diskJson);
                }
                catch (Exception diskEx)
                {
                    Debug.WriteLine($"Could not read disk settings for merge: {diskEx.Message}");
                }
            }

            if (disk == null)
                return (Newtonsoft.Json.Linq.JObject)current.DeepClone();

            ApplyChangedValues(disk, current, snapshot);
            return disk;
        }

        private static void ApplyChangedValues(
            Newtonsoft.Json.Linq.JObject target, Newtonsoft.Json.Linq.JObject current, Newtonsoft.Json.Linq.JObject snapshot)
        {
            foreach (var property in current.Properties())
            {
                snapshot.TryGetValue(property.Name, out var before);
                target.TryGetValue(property.Name, out var onDisk);

                if (before != null && Newtonsoft.Json.Linq.JToken.DeepEquals(property.Value, before))
                {
                    // Unchanged here: keep the file's value, but fill in a field the file lacks.
                    if (onDisk == null)
                        target[property.Name] = property.Value.DeepClone();
                    continue;
                }

                if (property.Value is Newtonsoft.Json.Linq.JObject currentObj &&
                    before is Newtonsoft.Json.Linq.JObject beforeObj &&
                    onDisk is Newtonsoft.Json.Linq.JObject diskObj)
                {
                    ApplyChangedValues(diskObj, currentObj, beforeObj);
                    continue;
                }

                target[property.Name] = property.Value.DeepClone();
            }

            foreach (var property in snapshot.Properties())
            {
                if (!current.ContainsKey(property.Name))
                    target.Remove(property.Name);
            }
        }

        /// <summary>
        /// Copies the volatile per-instance fields (provider, model, effort) from the settings
        /// already on disk over the values about to be written, so a second Visual Studio window
        /// does not clobber the selections made in the first one. Unreadable or corrupt disk
        /// content leaves <paramref name="toSave"/> untouched — writing this instance's values is
        /// better than losing every setting.
        /// </summary>
        /// <param name="fieldJustChanged">
        /// A <see cref="VolatileSettingsFields"/> entry to skip: this window just changed it as a
        /// direct user pick, so <paramref name="toSave"/>'s own value is the one that should reach
        /// disk instead of whatever another window last wrote there.
        /// </param>
        internal static void PreserveVolatileFieldsFromDisk(Newtonsoft.Json.Linq.JObject toSave, string diskJson, string fieldJustChanged = null)
        {
            if (toSave == null || string.IsNullOrWhiteSpace(diskJson))
                return;

            try
            {
                var diskObj = Newtonsoft.Json.Linq.JObject.Parse(diskJson);

                foreach (var field in VolatileSettingsFields)
                {
                    if (field == fieldJustChanged)
                        continue;

                    if (diskObj.TryGetValue(field, out var diskValue))
                    {
                        toSave[field] = diskValue;
                    }
                }
            }
            catch (Exception diskEx)
            {
                Debug.WriteLine($"Could not read disk settings for merge: {diskEx.Message}");
            }
        }

        /// <summary>
        /// Serializes any object (including a <see cref="Newtonsoft.Json.Linq.JToken"/>) to indented
        /// JSON. Always route JSON writes through here rather than calling
        /// <c>JToken.ToString(Formatting)</c>: serialization must not depend on a member that only
        /// exists in a specific Newtonsoft.Json build. Visual Studio pre-loads its own
        /// Newtonsoft.Json (all 13.0.x share AssemblyVersion 13.0.0.0), which wins assembly
        /// resolution over the one shipped with the extension; a mismatched overload otherwise
        /// threw "Method not found" at runtime (issue #112).
        /// </summary>
        internal static string SerializeJsonIndented(object value)
        {
            return JsonConvert.SerializeObject(value, Formatting.Indented);
        }

        #endregion

        #region Splitter Position Management

        /// <summary>
        /// True when the MainGrid is configured for a side-by-side (Vertical)
        /// split — i.e. it has been rebuilt with three columns instead of the
        /// default three rows. The grid configuration is the source of truth so
        /// the splitter math stays correct even before settings are applied.
        /// </summary>
        private bool LayoutGridIsVertical => MainGrid != null && MainGrid.ColumnDefinitions.Count >= 3;

        /// <summary>
        /// Finds the current splitter position in pixels — the size of the first
        /// slot (top row for a horizontal split, left column for a vertical one).
        /// </summary>
        /// <returns>The pixel size of the first slot, or null if unable to determine</returns>
        private double? FindSplitterPosition()
        {
            try
            {
                var grid = MainGrid;
                if (grid == null)
                {
                    return null;
                }

                if (LayoutGridIsVertical)
                {
                    if (grid.ColumnDefinitions.Count >= 3 && this.ActualWidth > 0)
                    {
                        double leftWidth = grid.ColumnDefinitions[0].ActualWidth;
                        if (leftWidth > 0)
                        {
                            return leftWidth;
                        }
                    }
                    return null;
                }

                if (grid.RowDefinitions.Count >= 3 && this.ActualHeight > 0)
                {
                    // ActualHeight is always the real rendered pixel height,
                    // regardless of whether the row uses Star or Pixel GridLength
                    double topHeight = grid.RowDefinitions[0].ActualHeight;
                    if (topHeight > 0)
                    {
                        return topHeight;
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error finding splitter position: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Sets the splitter position to the specified pixel height, clamped so
        /// the splitter and the opposite row always remain visible.
        /// </summary>
        /// <param name="position">The desired pixel size for the first slot
        /// (top row for a horizontal split, left column for a vertical one)</param>
        private void SetSplitterPosition(double position)
        {
            try
            {
                var grid = MainGrid;
                if (grid == null || position <= 0)
                {
                    return;
                }

                // While the prompt box is hidden its slot must stay Auto-collapsed
                // (see ApplyPromptPanelHiddenState). LoadSettings re-runs on every
                // tool-window tab activation and re-applies the saved splitter position
                // through a deferred dispatcher call, which would resize the collapsed
                // slot back to the saved pixel height and leave a dead blank strip
                // where the prompt box used to be (issue #101). The effective hidden
                // state is what matters, not the setting: the native-mode auto-hide
                // collapses the same slot (issue #151 round 13).
                if (PromptBoxIsHidden)
                {
                    return;
                }

                if (LayoutGridIsVertical)
                {
                    if (grid.ColumnDefinitions.Count >= 3)
                    {
                        // Refresh the live MaxWidth constraint before applying
                        UpdateSplitterBoundaries();

                        double clamped = ClampSplitterPosition(position);

                        // Set absolute width for the left column, keep the right
                        // column as star to fill remaining space.
                        grid.ColumnDefinitions[0].Width = new GridLength(clamped, GridUnitType.Pixel);
                        grid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
                    }
                    return;
                }

                if (grid.RowDefinitions.Count >= 3)
                {
                    // Refresh the live MaxHeight constraint before applying
                    UpdateSplitterBoundaries();

                    double clamped = ClampSplitterPosition(position);

                    // Set absolute height for the top row
                    grid.RowDefinitions[0].Height = new GridLength(clamped, GridUnitType.Pixel);
                    // Keep the bottom row as star to fill remaining space
                    grid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error setting splitter position: {ex.Message}");
            }
        }

        /// <summary>
        /// Updates the top row's MaxHeight so WPF (and the GridSplitter during
        /// drag) cannot let the top row grow large enough to push the splitter
        /// or the bottom row out of the visible area.
        /// Returns the maximum allowed top-row height, or null when the control
        /// hasn't been measured yet.
        /// </summary>
        private double? UpdateSplitterBoundaries()
        {
            try
            {
                var grid = MainGrid;
                if (grid == null)
                {
                    return null;
                }

                if (LayoutGridIsVertical)
                {
                    if (grid.ColumnDefinitions.Count < 3)
                    {
                        return null;
                    }

                    double controlWidth = this.ActualWidth;
                    if (controlWidth <= 0)
                    {
                        return null;
                    }

                    double splitterWidth = grid.ColumnDefinitions[1].ActualWidth;
                    if (splitterWidth <= 0)
                    {
                        splitterWidth = 4;
                    }

                    double otherMinWidth = grid.ColumnDefinitions[2].MinWidth;
                    double leftMinWidth = grid.ColumnDefinitions[0].MinWidth;

                    double maxAllowedW = controlWidth - splitterWidth - otherMinWidth;
                    if (maxAllowedW < leftMinWidth)
                    {
                        maxAllowedW = leftMinWidth;
                    }

                    // Apply as MaxWidth so WPF enforces it even during a live drag
                    grid.ColumnDefinitions[0].MaxWidth = maxAllowedW;

                    var leftCol = grid.ColumnDefinitions[0];
                    if (leftCol.Width.GridUnitType == GridUnitType.Pixel &&
                        leftCol.Width.Value > maxAllowedW)
                    {
                        leftCol.Width = new GridLength(maxAllowedW, GridUnitType.Pixel);
                    }

                    return maxAllowedW;
                }

                if (grid.RowDefinitions.Count < 3)
                {
                    return null;
                }

                double controlHeight = this.ActualHeight;
                if (controlHeight <= 0)
                {
                    return null;
                }

                double splitterHeight = grid.RowDefinitions[1].ActualHeight;
                if (splitterHeight <= 0)
                {
                    splitterHeight = 4;
                }

                double otherMinHeight = grid.RowDefinitions[2].MinHeight;
                double topMinHeight = grid.RowDefinitions[0].MinHeight;

                double maxAllowed = controlHeight - splitterHeight - otherMinHeight;
                if (maxAllowed < topMinHeight)
                {
                    maxAllowed = topMinHeight;
                }

                // Apply as MaxHeight so WPF enforces it even during a live drag
                grid.RowDefinitions[0].MaxHeight = maxAllowed;

                // If the current explicit Pixel height already exceeds the new cap,
                // snap it back into range now — MaxHeight alone caps rendered size
                // but leaves RowDefinition.Height.Value stale, which later save/load
                // passes would then persist as the out-of-range value.
                var topRow = grid.RowDefinitions[0];
                if (topRow.Height.GridUnitType == GridUnitType.Pixel &&
                    topRow.Height.Value > maxAllowed)
                {
                    topRow.Height = new GridLength(maxAllowed, GridUnitType.Pixel);
                }

                return maxAllowed;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error updating splitter boundaries: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Clamps a desired top-row pixel height so the splitter row and the
        /// bottom row (respecting its MinHeight) always remain visible within
        /// the control's current rendered height.
        /// Returns the original value unchanged when the control has not been
        /// measured yet (ActualHeight == 0).
        /// </summary>
        private double ClampSplitterPosition(double position)
        {
            try
            {
                var grid = MainGrid;
                if (grid == null)
                {
                    return position;
                }

                if (LayoutGridIsVertical)
                {
                    if (grid.ColumnDefinitions.Count < 3)
                    {
                        return position;
                    }

                    double controlWidth = this.ActualWidth;
                    if (controlWidth <= 0)
                    {
                        return position;
                    }

                    double splitterWidth = grid.ColumnDefinitions[1].ActualWidth;
                    if (splitterWidth <= 0)
                    {
                        splitterWidth = 4;
                    }

                    double otherMinWidth = grid.ColumnDefinitions[2].MinWidth;
                    double leftMinWidth = grid.ColumnDefinitions[0].MinWidth;

                    double maxAllowedW = controlWidth - splitterWidth - otherMinWidth;
                    if (maxAllowedW < leftMinWidth)
                    {
                        maxAllowedW = leftMinWidth;
                    }

                    if (position > maxAllowedW)
                    {
                        return maxAllowedW;
                    }
                    if (position < leftMinWidth)
                    {
                        return leftMinWidth;
                    }
                    return position;
                }

                if (grid.RowDefinitions.Count < 3)
                {
                    return position;
                }

                double controlHeight = this.ActualHeight;
                if (controlHeight <= 0)
                {
                    return position;
                }

                double splitterHeight = grid.RowDefinitions[1].ActualHeight;
                if (splitterHeight <= 0)
                {
                    splitterHeight = 4;
                }

                double otherMinHeight = grid.RowDefinitions[2].MinHeight;
                double topMinHeight = grid.RowDefinitions[0].MinHeight;

                double maxAllowed = controlHeight - splitterHeight - otherMinHeight;
                if (maxAllowed < topMinHeight)
                {
                    maxAllowed = topMinHeight;
                }

                if (position > maxAllowed)
                {
                    return maxAllowed;
                }
                if (position < topMinHeight)
                {
                    return topMinHeight;
                }
                return position;
            }
            catch
            {
                return position;
            }
        }

        /// <summary>
        /// Saves the splitter position after WPF has applied the final layout.
        /// This is required because GridSplitter uses a preview adorner while dragging,
        /// so the row ActualHeight can still be stale inside DragCompleted.
        /// </summary>
        private void SaveSplitterPositionAfterLayout()
        {
#pragma warning disable VSTHRD001, VSTHRD110
            _ = Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() =>
                {
                    MainGrid?.UpdateLayout();

                    var splitterPosition = FindSplitterPosition();
                    if (splitterPosition.HasValue &&
                        ShouldPersistSplitterPosition(splitterPosition.Value, _isTerminalDetached, PromptBoxIsHidden))
                    {
                        if (_settings == null)
                        {
                            _settings = new ClaudeCodeSettings();
                        }

                        _settings.SplitterPosition = splitterPosition.Value;
                    }

                    SaveSettings();
                }));
#pragma warning restore VSTHRD001, VSTHRD110
        }

        /// <summary>
        /// Handles splitter drag completed event to save the new position
        /// </summary>
        private void MainGridSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            SaveSplitterPositionAfterLayout();
        }

        /// <summary>
        /// Live drag of the grip on the bottom edge of the prompt box. Grows or
        /// shrinks the prompt area by moving the same prompt/terminal split the
        /// main splitter controls — the controls/chips/usage rows below the box
        /// are fixed height, so the top row tracks the box height 1:1. Only the
        /// default top/bottom layout enables the grip (see
        /// <see cref="SetPromptResizeGripVisible"/>).
        /// </summary>
        private void PromptResizeGrip_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
        {
            try
            {
                if (LayoutGridIsVertical || _settings?.InvertLayout == true)
                {
                    return;
                }

                var grid = MainGrid;
                if (grid == null || grid.RowDefinitions.Count < 3)
                {
                    return;
                }

                double current = grid.RowDefinitions[0].ActualHeight;
                if (current <= 0)
                {
                    return;
                }

                double target = current + e.VerticalChange;

                // The main split allows collapsing the prompt to 0 (to hide the
                // panel), but the grip should never shrink the box below a usable
                // size. Floor at the box's MinHeight plus the fixed controls/chips/
                // usage rows below it (the part of the section that isn't the box).
                double minTopRow = GetMinPromptTopRowHeight();
                if (target < minTopRow)
                {
                    target = minTopRow;
                }

                SetSplitterPosition(target);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error resizing prompt area via grip: {ex.Message}");
            }
        }

        /// <summary>
        /// Persists the prompt area size after a grip drag, reusing the same
        /// deferred-save path as the main splitter.
        /// </summary>
        private void PromptResizeGrip_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            SaveSplitterPositionAfterLayout();
        }

        /// <summary>
        /// Minimum height for the prompt section's top row when resized via the
        /// grip: the box's MinHeight (so the input stays usable) plus the fixed
        /// rows below it (controls, file chips, inline usage). Computed from live
        /// sizes so it adapts when the usage bars or chips are shown/hidden.
        /// </summary>
        private double GetMinPromptTopRowHeight()
        {
            try
            {
                double sectionHeight = PromptSectionGrid?.ActualHeight ?? 0;
                double boxHeight = PromptGroupBox?.ActualHeight ?? 0;

                // Everything in the section that isn't the prompt box (these rows
                // are Auto-sized, so their height is constant as the box resizes).
                double fixedBelow = sectionHeight - boxHeight;
                if (fixedBelow < 0)
                {
                    fixedBelow = 0;
                }

                double boxMin = 80;
                if (PromptSectionGrid != null && PromptSectionGrid.RowDefinitions.Count > 0)
                {
                    double declared = PromptSectionGrid.RowDefinitions[0].MinHeight;
                    if (declared > 0)
                    {
                        boxMin = declared;
                    }
                }

                return fixedBelow + boxMin;
            }
            catch
            {
                return 80;
            }
        }

        /// <summary>
        /// Shows the prompt-box resize grip only in the default top/bottom layout,
        /// where dragging the box edge meaningfully trades space with the terminal
        /// below it. Hidden for inverted (prompt on bottom) and side-by-side
        /// layouts, where the box edge isn't adjacent to the terminal boundary.
        /// </summary>
        private void SetPromptResizeGripVisible(bool visible)
        {
            if (PromptResizeGrip != null)
            {
                PromptResizeGrip.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>
        /// Handles control size changes to re-apply the top-row MaxHeight cap
        /// and re-clamp the splitter position. Prevents the top row from
        /// overflowing when the tool window is shrunk or its content is grown
        /// after a larger splitter position was saved.
        /// </summary>
        private void ClaudeCodeControl_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                // A vertical split is constrained by width; a horizontal one by height.
                bool relevantChange = LayoutGridIsVertical ? e.WidthChanged : e.HeightChanged;
                if (!relevantChange || _isTerminalDetached)
                {
                    return;
                }

                // Re-applies both the Max size cap and any needed snap-back
                UpdateSplitterBoundaries();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error clamping splitter on size change: {ex.Message}");
            }
        }

        #endregion

        #region Settings Application

        /// <summary>
        /// Applies loaded settings to the UI elements
        /// </summary>
        private void ApplyLoadedSettings()
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();

            // Apply forced theme if configured (before layout so colors are right)
            ApplyForcedThemeResources();

            // Apply layout inversion if enabled
            ApplyLayout();

            // Reflect Send-with-Enter setting on the Send button visibility. Suppressed while the chat
            // has its own tab — RefreshToolbarLayout (called by UpdateProviderSelection below) is what
            // actually owns that state, and would just collapse this again if it disagreed.
            if (_settings != null && !IsChatDetachedToOwnTab)
            {
                SendPromptButton.Visibility = ShouldShowSendButton ? Visibility.Visible : Visibility.Collapsed;
            }

            // Update provider selection and title
            UpdateProviderSelection();

            // Apply the user's configured order to the toolbar feature buttons + Tools dropdown.
            ReorderToolbarControls();

            // Apply visible-providers filter to the agent menu (default shows
            // only Claude Code; user-configured providers and the active one
            // also appear).
            ApplyProviderMenuVisibility();

            // Update model selection
            UpdateModelSelection();

            // Update effort selection
            UpdateEffortSelection();

            // Color the inline usage bars to match the current theme
            UpdateInlineUsageBarColors();

            // Show the custom-commands toolbar button when entries are configured
            RefreshCustomCommandsButton();

            // Show the session-history button only for Claude Code providers
            RefreshSessionHistoryButton();

            // Start/stop the live subagent count to match its setting
            RefreshSubagentCountMonitor();
        }

        #endregion

        #region Layout

        /// <summary>
        /// Applies the current layout: a Horizontal (top/bottom) or Vertical
        /// (left/right) split between the prompt panel and the terminal, with the
        /// two swapped when <see cref="ClaudeCodeSettings.InvertLayout"/> is set.
        /// Combined, the four results place the prompt panel on the Top, Bottom,
        /// Left, or Right.
        /// </summary>
        private void ApplyLayout()
        {
            try
            {
                bool invert = _settings?.InvertLayout == true;
                bool vertical = _settings?.SelectedLayoutOrientation == LayoutOrientation.Vertical;

                // Rebuild the MainGrid as rows or columns (only when it differs),
                // then orient the splitter to match.
                ConfigureMainGridForOrientation(vertical);
                ConfigureSplitterForOrientation(vertical);

                if (vertical)
                {
                    ApplyVerticalLayout(invert);
                }
                else
                {
                    ApplyHorizontalLayout(invert);
                }

                // The first slot's Min size just changed; refresh the Max cap so
                // the splitter can't be pushed out of view in the new layout.
                UpdateSplitterBoundaries();

                // Layer the "Hide prompt input box" state on top of the base layout.
                ApplyPromptPanelHiddenState();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error applying layout: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies the "Hide prompt input box" state (<see cref="ClaudeCodeSettings.HidePromptPanel"/>),
        /// combined with the native-mode auto-hide (<see cref="ClaudeCodeSettings.AutoHidePromptInNativeMode"/>,
        /// see <see cref="ShouldHidePromptBox"/>): collapses just the multi-line text box so the terminal
        /// reclaims the space it occupied. The controls row (Send/Attach, Restart, Model, "⚙" menu), file
        /// chips, and inline usage bars stay visible and reachable so the user can always turn the box
        /// back on. Called at the end of <see cref="ApplyLayout"/>, so it runs after every layout rebuild
        /// (startup, orientation/position change), and again whenever the chat moves between the panel
        /// and its own tab (<c>ShowNativeChatTabAsync</c>/<c>ReturnNativeChatToPanel</c> in NativeChat.cs).
        /// <para>
        /// While the chat is docked back in the panel (not in its own tab), the prompt box is never
        /// auto-hidden even in native mode: the composer there only shows its action row
        /// (<c>ComposerMode.ActionsOnly</c>), not a text input, so the prompt box is still the only
        /// place to type (issue #151).
        /// </para>
        /// </summary>
        private void ApplyPromptPanelHiddenState()
        {
            try
            {
                if (_settings == null || PromptGroupBox == null || PromptSectionGrid == null || MainGrid == null)
                {
                    return;
                }

                bool hidden = ShouldHidePromptBox(_settings.HidePromptPanel, IsNativeModeActive, _chatIsInTab, _settings.AutoHidePromptInNativeMode);

                PromptGroupBox.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
                MainGridSplitter.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
                if (hidden)
                {
                    SetPromptResizeGripVisible(false);
                }

                bool vertical = LayoutGridIsVertical;
                int promptSlot = vertical
                    ? System.Windows.Controls.Grid.GetColumn(PromptSectionGrid)
                    : System.Windows.Controls.Grid.GetRow(PromptSectionGrid);
                int terminalSlot = vertical
                    ? System.Windows.Controls.Grid.GetColumn(TerminalGroupBox)
                    : System.Windows.Controls.Grid.GetRow(TerminalGroupBox);

                if (hidden)
                {
                    // Collapse the box's own row inside PromptSectionGrid so its
                    // MinHeight (80px) doesn't reserve dead space above the controls row.
                    int boxRow = System.Windows.Controls.Grid.GetRow(PromptGroupBox);
                    if (boxRow >= 0 && boxRow < PromptSectionGrid.RowDefinitions.Count)
                    {
                        PromptSectionGrid.RowDefinitions[boxRow].MinHeight = 0;
                        PromptSectionGrid.RowDefinitions[boxRow].Height = new GridLength(0);
                    }

                    // Shrink the outer slot to fit the remaining controls/chips/usage
                    // rows, and let the terminal fill everything freed up.
                    if (vertical)
                    {
                        MainGrid.ColumnDefinitions[promptSlot].Width = GridLength.Auto;
                        MainGrid.ColumnDefinitions[terminalSlot].Width = new GridLength(1, GridUnitType.Star);
                    }
                    else
                    {
                        MainGrid.RowDefinitions[promptSlot].Height = GridLength.Auto;
                        MainGrid.RowDefinitions[terminalSlot].Height = new GridLength(1, GridUnitType.Star);
                    }
                    return;
                }

                // Not hidden: restore the box's own row inside PromptSectionGrid — it was
                // zeroed out above while collapsed, and a stale 0-height row would keep the
                // now-Visible GroupBox invisible even though its own Visibility is restored.
                int boxRowRestore = System.Windows.Controls.Grid.GetRow(PromptGroupBox);
                if (boxRowRestore >= 0 && boxRowRestore < PromptSectionGrid.RowDefinitions.Count)
                {
                    PromptSectionGrid.RowDefinitions[boxRowRestore].MinHeight = 80;
                    PromptSectionGrid.RowDefinitions[boxRowRestore].Height = new GridLength(1, GridUnitType.Star);
                }

                // Restore the resize grip (only meaningful in the default top/bottom
                // layout) — it was force-hidden above while collapsed, and a direct
                // un-hide toggle doesn't otherwise go through ApplyLayout's order
                // functions, which are what normally set this.
                SetPromptResizeGripVisible(!vertical && _settings.InvertLayout != true);

                // Only restore sizing if the outer slot is still the Auto size we
                // collapsed it to (i.e. we're transitioning back from hidden).
                // Otherwise leave whatever ApplyLayout/ApplyLayoutSettingsChange just
                // configured (proportional split or saved pixel position) untouched.
                bool wasAutoCollapsed = vertical
                    ? MainGrid.ColumnDefinitions[promptSlot].Width.GridUnitType == GridUnitType.Auto
                    : MainGrid.RowDefinitions[promptSlot].Height.GridUnitType == GridUnitType.Auto;
                if (!wasAutoCollapsed)
                {
                    return;
                }

                double restored = ResolveRestoredSplitterPosition(_settings.SplitterPosition);
                if (restored > 0)
                {
                    _settings.SplitterPosition = restored;
                    SetSplitterPosition(restored);
                }
                else if (vertical)
                {
                    MainGrid.ColumnDefinitions[promptSlot].Width = new GridLength(1, GridUnitType.Star);
                    MainGrid.ColumnDefinitions[terminalSlot].Width = new GridLength(2, GridUnitType.Star);
                }
                else
                {
                    MainGrid.RowDefinitions[promptSlot].Height = new GridLength(1, GridUnitType.Star);
                    MainGrid.RowDefinitions[terminalSlot].Height = new GridLength(2, GridUnitType.Star);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error applying prompt panel hidden state: {ex.Message}");
            }
        }

        /// <summary>
        /// Pure decision behind <see cref="ApplyPromptPanelHiddenState"/>, split out so it is testable
        /// without a WPF tree. The explicit "Hide prompt input box" setting is terminal-only: native mode
        /// ignores it (its ⚙ menu entry is hidden there too, so it could not be turned back on). The
        /// native-mode auto-hide only kicks in once the chat has actually left for its own tab, because a
        /// chat still docked in the panel relies on the same prompt box to type into (its own composer
        /// only shows the action row there).
        /// </summary>
        internal static bool ShouldHidePromptBox(bool hidePromptPanel, bool nativeActive, bool chatInTab, bool autoHideInNative)
        {
            return nativeActive ? chatInTab && autoHideInNative : hidePromptPanel;
        }

        /// <summary>
        /// The prompt box's effective hidden state — what <see cref="ApplyPromptPanelHiddenState"/> just
        /// did, as opposed to the <c>HidePromptPanel</c> setting on its own.
        /// </summary>
        private bool PromptBoxIsHidden
        {
            get
            {
                return _settings != null &&
                       ShouldHidePromptBox(_settings.HidePromptPanel, IsNativeModeActive, _chatIsInTab, _settings.AutoHidePromptInNativeMode);
            }
        }

        /// <summary>
        /// Smallest prompt-section height worth remembering. Matches the prompt box row's own MinHeight,
        /// so anything under it cannot be a split the user dragged — it is the collapsed section measured
        /// while the box was hidden.
        /// </summary>
        internal const double MinUsableSplitterPosition = 80.0;

        /// <summary>
        /// Whether a measured prompt-section height is worth writing to disk. A collapsed section measures
        /// a few pixels tall, and persisting that silently restores a panel with no prompt box, no controls
        /// row and therefore no settings button on the next launch — issue #151 round 13, where a saved 6.0
        /// kept reproducing a "blank panel" that three rounds of visibility fixes could not touch.
        /// </summary>
        internal static bool ShouldPersistSplitterPosition(double measured, bool terminalDetached, bool promptBoxHidden)
        {
            return !terminalDetached && !promptBoxHidden && measured >= MinUsableSplitterPosition;
        }

        /// <summary>
        /// The position to actually restore from settings. 0 (or less) means "never set" and keeps the
        /// caller's proportional-split fallback; anything positive but below
        /// <see cref="MinUsableSplitterPosition"/> is a collapsed height that an older build persisted, and
        /// is healed back to the default rather than reproducing an unusable panel.
        /// </summary>
        internal static double ResolveRestoredSplitterPosition(double saved)
        {
            if (saved <= 0)
            {
                return 0;
            }

            return saved >= MinUsableSplitterPosition ? saved : ClaudeCodeSettings.DefaultSplitterPosition;
        }

        /// <summary>
        /// Lays out the prompt panel and terminal stacked vertically (top/bottom).
        /// When inverted, the terminal is on top and the prompt on the bottom.
        /// </summary>
        private void ApplyHorizontalLayout(bool invert)
        {
            // All three children share the single column in a row-based grid.
            System.Windows.Controls.Grid.SetColumn(PromptSectionGrid, 0);
            System.Windows.Controls.Grid.SetColumn(TerminalGroupBox, 0);
            System.Windows.Controls.Grid.SetColumn(MainGridSplitter, 0);
            System.Windows.Controls.Grid.SetRow(MainGridSplitter, 1);

            // MinHeight 0 on both panel rows so the splitter can be dragged all
            // the way to either end, collapsing either panel.
            MainGrid.RowDefinitions[0].MinHeight = 0;
            MainGrid.RowDefinitions[2].MinHeight = 0;

            if (invert)
            {
                // Terminal on top (row 0), prompt on bottom (row 2)
                System.Windows.Controls.Grid.SetRow(PromptSectionGrid, 2);
                System.Windows.Controls.Grid.SetRow(TerminalGroupBox, 0);

                TerminalGroupBox.Margin = new Thickness(6, 6, 6, 0);
                PromptSectionGrid.Margin = new Thickness(6, 6, 6, 6);

                // Hide terminal GroupBox header (redundant with tool window title)
                ShowTerminalHeader(false);

                // Box edge isn't adjacent to the terminal here — hide the grip
                SetPromptResizeGripVisible(false);

                // Buttons+chips near the splitter, prompt box below
                ApplyPromptSectionInvertedOrder();
            }
            else
            {
                // Default: Prompt on top (row 0), terminal on bottom (row 2)
                System.Windows.Controls.Grid.SetRow(PromptSectionGrid, 0);
                System.Windows.Controls.Grid.SetRow(TerminalGroupBox, 2);

                PromptSectionGrid.Margin = new Thickness(6, 6, 6, 0);
                TerminalGroupBox.Margin = new Thickness(6);

                ShowTerminalHeader(true);

                // Prompt box sits directly above the terminal — enable the grip
                SetPromptResizeGripVisible(true);

                ApplyPromptSectionDefaultOrder();
            }
        }

        /// <summary>
        /// Lays out the prompt panel and terminal side by side (left/right).
        /// When inverted, the terminal is on the left and the prompt on the right
        /// (the most common request: prompt panel docked on the right-hand side).
        /// </summary>
        private void ApplyVerticalLayout(bool invert)
        {
            // All three children share the single row in a column-based grid.
            System.Windows.Controls.Grid.SetRow(PromptSectionGrid, 0);
            System.Windows.Controls.Grid.SetRow(TerminalGroupBox, 0);
            System.Windows.Controls.Grid.SetRow(MainGridSplitter, 0);
            System.Windows.Controls.Grid.SetColumn(MainGridSplitter, 1);

            // MinWidth 0 on both panel columns so the splitter can be dragged all
            // the way to either edge, collapsing either panel.
            MainGrid.ColumnDefinitions[0].MinWidth = 0;
            MainGrid.ColumnDefinitions[2].MinWidth = 0;

            int promptColumn = invert ? 2 : 0;
            int terminalColumn = invert ? 0 : 2;
            System.Windows.Controls.Grid.SetColumn(PromptSectionGrid, promptColumn);
            System.Windows.Controls.Grid.SetColumn(TerminalGroupBox, terminalColumn);

            // Even margins on both panels around the 4px splitter.
            PromptSectionGrid.Margin = new Thickness(6);
            TerminalGroupBox.Margin = new Thickness(6);

            // Side by side, the terminal header is not redundant — keep it visible.
            ShowTerminalHeader(true);

            // Box edge isn't adjacent to the terminal boundary here — hide the grip
            SetPromptResizeGripVisible(false);

            // Prompt box on top of its panel, controls below (the natural order).
            ApplyPromptSectionDefaultOrder();
        }

        /// <summary>
        /// Rebuilds the MainGrid definitions for the requested orientation, but
        /// only when the grid is not already configured that way (so repeated
        /// ApplyLayout calls don't wipe the live splitter sizes). Horizontal uses
        /// three rows (prompt / splitter / terminal); Vertical uses three columns.
        /// </summary>
        private void ConfigureMainGridForOrientation(bool vertical)
        {
            if (vertical)
            {
                if (MainGrid.ColumnDefinitions.Count >= 3)
                {
                    return; // already column-based
                }

                MainGrid.RowDefinitions.Clear();
                MainGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition
                {
                    Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star)
                });

                MainGrid.ColumnDefinitions.Clear();
                MainGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition
                {
                    Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star),
                    MinWidth = 0
                });
                MainGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition
                {
                    Width = new System.Windows.GridLength(4)
                });
                MainGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition
                {
                    Width = new System.Windows.GridLength(2, System.Windows.GridUnitType.Star),
                    MinWidth = 0
                });
            }
            else
            {
                if (MainGrid.ColumnDefinitions.Count == 0 && MainGrid.RowDefinitions.Count >= 3)
                {
                    return; // already row-based (the XAML default)
                }

                MainGrid.ColumnDefinitions.Clear();
                MainGrid.RowDefinitions.Clear();
                MainGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition
                {
                    Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star),
                    MinHeight = 0
                });
                MainGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition
                {
                    Height = new System.Windows.GridLength(4)
                });
                MainGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition
                {
                    Height = new System.Windows.GridLength(2, System.Windows.GridUnitType.Star),
                    MinHeight = 0
                });
            }
        }

        /// <summary>
        /// Orients the GridSplitter so it resizes rows (a horizontal bar the user
        /// drags up/down) or columns (a vertical bar dragged left/right).
        /// </summary>
        private void ConfigureSplitterForOrientation(bool vertical)
        {
            if (vertical)
            {
                MainGridSplitter.Width = 4;
                MainGridSplitter.Height = double.NaN;
                MainGridSplitter.ResizeDirection = System.Windows.Controls.GridResizeDirection.Columns;
                MainGridSplitter.HorizontalAlignment = HorizontalAlignment.Center;
                MainGridSplitter.VerticalAlignment = VerticalAlignment.Stretch;
                MainGridSplitter.Cursor = System.Windows.Input.Cursors.SizeWE;
            }
            else
            {
                MainGridSplitter.Height = 4;
                MainGridSplitter.Width = double.NaN;
                MainGridSplitter.ResizeDirection = System.Windows.Controls.GridResizeDirection.Rows;
                MainGridSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
                MainGridSplitter.VerticalAlignment = VerticalAlignment.Center;
                MainGridSplitter.Cursor = System.Windows.Input.Cursors.SizeNS;
            }
        }

        /// <summary>
        /// Prompt section in its natural order: prompt box on top, then the
        /// controls row, file chips, and inline usage bars below.
        /// </summary>
        private void ApplyPromptSectionDefaultOrder()
        {
            System.Windows.Controls.Grid.SetRow(PromptGroupBox, 0);
            System.Windows.Controls.Grid.SetRow(ControlsRow, 1);
            System.Windows.Controls.Grid.SetRow(CheckboxRow, 2);
            PromptSectionGrid.RowDefinitions[0].Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star);
            PromptSectionGrid.RowDefinitions[0].MinHeight = 80;
            PromptSectionGrid.RowDefinitions[2].Height = new System.Windows.GridLength(0, System.Windows.GridUnitType.Auto);
            PromptSectionGrid.RowDefinitions[2].MinHeight = 0;

            CheckboxRow.Margin = new Thickness(0, 4, 0, 2);
            ControlsRow.Margin = new Thickness(0, 4, 0, 0);
            PromptGroupBox.Margin = new Thickness(0, 0, 0, 2);
        }

        /// <summary>
        /// Prompt section reordered for the inverted horizontal layout: the
        /// buttons and file chips sit at the top (next to the splitter) and the
        /// prompt box fills the space below.
        /// </summary>
        private void ApplyPromptSectionInvertedOrder()
        {
            System.Windows.Controls.Grid.SetRow(CheckboxRow, 0);
            System.Windows.Controls.Grid.SetRow(ControlsRow, 1);
            System.Windows.Controls.Grid.SetRow(PromptGroupBox, 2);
            PromptSectionGrid.RowDefinitions[0].Height = new System.Windows.GridLength(0, System.Windows.GridUnitType.Auto);
            PromptSectionGrid.RowDefinitions[0].MinHeight = 0;
            PromptSectionGrid.RowDefinitions[2].Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star);
            PromptSectionGrid.RowDefinitions[2].MinHeight = 80;

            CheckboxRow.Margin = new Thickness(0, 0, 0, 4);
            ControlsRow.Margin = new Thickness(0, 0, 0, 4);
            PromptGroupBox.Margin = new Thickness(0, 2, 0, 0);
        }

        /// <summary>
        /// Shows or hides the terminal GroupBox header. Hidden only when the
        /// terminal is on top (inverted horizontal layout), where the header is
        /// redundant with the tool window title.
        /// </summary>
        private void ShowTerminalHeader(bool show)
        {
            if (show)
            {
                TerminalGroupBox.Header = new System.Windows.Controls.TextBlock
                {
                    Text = GetCurrentProviderName(),
                    Opacity = 0.93
                };
            }
            else
            {
                TerminalGroupBox.Header = null;
            }
        }

        /// <summary>
        /// Applies the user's layout choice (orientation and/or invert) and
        /// re-balances the splitter so the layout looks natural after the change,
        /// giving the terminal the larger share. Called from the consolidated
        /// Settings dialog when the prompt panel position is changed.
        /// </summary>
        internal void ApplyLayoutSettingsChange()
        {
            if (_settings == null) return;

            // Reconfigure the grid for the new orientation/invert first.
            ApplyLayout();

            bool invert = _settings.InvertLayout;

            // Reset to proportional sizing so the layout looks natural after the
            // change. The terminal slot gets the larger (2*) share; the prompt the
            // smaller (1*). The terminal is the first slot when inverted.
            if (LayoutGridIsVertical)
            {
                MainGrid.ColumnDefinitions[0].Width = new System.Windows.GridLength(invert ? 2 : 1, System.Windows.GridUnitType.Star);
                MainGrid.ColumnDefinitions[2].Width = new System.Windows.GridLength(invert ? 1 : 2, System.Windows.GridUnitType.Star);
            }
            else
            {
                MainGrid.RowDefinitions[0].Height = new System.Windows.GridLength(invert ? 2 : 1, System.Windows.GridUnitType.Star);
                MainGrid.RowDefinitions[2].Height = new System.Windows.GridLength(invert ? 1 : 2, System.Windows.GridUnitType.Star);
            }

            // The proportional reset above always targets a Star split; re-collapse
            // the prompt box if "Hide prompt input box" is on, since ApplyLayout's
            // own hidden-state pass (already run above) would otherwise be
            // overwritten by the reset just performed.
            ApplyPromptPanelHiddenState();
        }

        #endregion
    }
}
