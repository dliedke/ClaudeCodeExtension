/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Consolidated Settings dialog. Groups the previously scattered toggles
 *          (Send with Enter, Send large prompts as file, Auto-open Changes,
 *          Invert Layout, Terminal Type, Theme, plus the
 *          new "skip theme restart prompt" opt-out) under a single screen
 *          accessible from the ⚙ menu's "Settings..." entry.
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        #region Settings Dialog Entry Point

        /// <summary>
        /// Handles the "Settings..." menu item click. Opens the consolidated
        /// settings dialog and applies any changes the user confirmed.
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void SettingsMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) _settings = new ClaudeCodeSettings();

            try
            {
                await ShowConsolidatedSettingsDialogAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error opening Settings dialog: {ex.Message}");
                MessageBox.Show(L("Error opening Settings dialog: {0}", ex.Message),
                    L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion

        #region Settings Dialog UI

        /// <summary>
        /// Shows the extension in <paramref name="setting"/> while the Settings dialog is still open: the
        /// panel, the open chats and tool windows follow as on OK, and the dialog's own captions are
        /// retranslated in place. Nothing is saved — OK stores the choice, Cancel restores the saved one.
        /// </summary>
        private void PreviewChatLanguage(string setting, Window settingsDialog)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                UI.Loc.SetLanguage(setting);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Language preview failed: {ex.Message}");
                return;
            }

            RefreshChatLanguage();

            try
            {
                UI.LocTree.Retranslate(settingsDialog);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Settings dialog language refresh failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds and shows the consolidated settings dialog, then applies the
        /// chosen values. The dialog is organized into tabs (On Agent Finish, Prompt, Automation,
        /// Terminal, Native mode, Toolbar, Appearance, CLI Paths, Backup). Restart-requiring changes (terminal type,
        /// theme) trigger a single terminal restart at the end if needed.
        /// </summary>
        private async System.Threading.Tasks.Task ShowConsolidatedSettingsDialogAsync()
        {
            GetThemeBrushes(out Brush themeBg, out Brush themeFg);
            ResourceDictionary comboRes = BuildThemedComboResources(themeBg, themeFg);
            ResourceDictionary tabRes = BuildThemedTabResources(themeBg, themeFg);

            // Snapshot the current values so we can detect what changed on OK.
            bool origSendWithEnter            = _settings.SendWithEnter;
            bool origSendWithCtrlEnter        = _settings.SendWithCtrlEnter;
            bool origSendButtonInToolbar      = _settings.SendButtonInToolbar;
            bool origSendLargeAsFile          = _settings.SendLargePromptsAsFile;
            bool origDisableClipboardSend     = _settings.DisableClipboardSend;
            bool origSendSelectionRefOnly     = _settings.SendSelectionReferenceOnly;
            bool origKeepLastPromptVisible    = _settings.KeepLastPromptVisible;
            bool origAtMentionEnabled         = _settings.AtMentionEnabled;
            string origAtFileTypes            = _settings.AtMentionFileTypes ?? string.Empty;
            string origAtExcludedFolders      = _settings.AtMentionExcludedFolders ?? string.Empty;
            bool origAutoSendBuildErrors      = _settings.AutoSendBuildErrorsToAgent;
            bool origAutoSendRuntimeErrors    = _settings.AutoSendRuntimeErrorsToAgent;
            bool origAutoOpenChanges          = _settings.AutoOpenChangesOnPrompt;
            bool origPendingReview            = _settings.PendingReviewEnabled;
            bool origAutoGitPull              = _settings.AutoGitPullBeforePrompt;
            bool origUseNativeMode            = _settings.UseNativeMode;
            bool origInvertLayout             = _settings.InvertLayout;
            LayoutOrientation origOrientation = _settings.SelectedLayoutOrientation;
            bool origHidePromptPanel          = _settings.HidePromptPanel;
            bool origAutoHidePromptInNative   = _settings.AutoHidePromptInNativeMode;
            bool origAutoHidePanelInNative    = _settings.AutoHidePanelInNativeMode;
            TerminalType origTerminalType     = _settings.SelectedTerminalType;
            string origConsoleFont            = string.IsNullOrWhiteSpace(_settings.ConsoleFontFaceName)
                                                ? "Cascadia Mono" : _settings.ConsoleFontFaceName;
            int  origConsoleFontSize          = _settings.ConsoleFontSizePt;
            string origChatFont               = string.IsNullOrWhiteSpace(_settings.NativeChatFontFaceName)
                                                ? "Segoe UI" : _settings.NativeChatFontFaceName;
            double origChatFontSize           = _settings.NativeChatFontSizePt <= 0 ? 12 : _settings.NativeChatFontSizePt;
            ThemePreference origThemePref     = _settings.SelectedThemePreference;
            int  origCustomColorArgb          = _settings.CustomThemeColorArgb;
            bool origSkipThemePrompt          = _settings.SkipThemeRestartPrompt;
            bool origMatchClaudeTheme         = _settings.MatchClaudeThemeToTerminal;
            string origDefaultNativeColor     = _settings.DefaultNativeSessionColor ?? string.Empty;
            bool origShowInlineBars           = _settings.ShowInlineUsageBars;
            bool origShowSubagentCount        = _settings.ShowSubagentCount;
            // 30s is no longer selectable; a legacy JSON value below 1m floors to it.
            int  origAutoRefresh              = _settings.UsageAutoRefreshSeconds;
            if (origAutoRefresh > 0 && origAutoRefresh < 60) origAutoRefresh = 60;
            int  origFontSize                 = (int)Math.Round(PromptTextBox?.FontSize ?? 12.0);
            if (origFontSize < 8) origFontSize = 12;
            if (origFontSize > 24) origFontSize = 24;
            var origVisibleToolbarButtons = new List<ToolbarButton>(
                _settings.VisibleToolbarButtons ?? new List<ToolbarButton>());
            var origToolbarOrder = GetEffectiveToolbarOrder();
            bool origToolbarRightAligned = _settings.ToolbarButtonsRightAligned;

            var dialog = new Window
            {
                Title = L("Claude Code Extension - Settings"),
                Width = 840,
                Height = 720,
                // Resizable for long tabs; it never gets smaller than the size it was designed at.
                MinWidth = 840,
                MinHeight = 720,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResize,
                Background = themeBg,
                Foreground = themeFg,
                ShowInTaskbar = false
            };
            try { dialog.Owner = Application.Current?.MainWindow; } catch { }

            var rootGrid = new Grid { Margin = new Thickness(14) };
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var tabs = new TabControl { Background = themeBg, BorderBrush = themeFg };
            if (tabRes["tabControl"] is Style tabCtrlStyle) tabs.Style = tabCtrlStyle;
            Grid.SetRow(tabs, 1);
            rootGrid.Children.Add(tabs);

            // Search across every tab (Ctrl+F): matches captions, tooltips and choices in the language
            // shown (and in English), hides what does not match and the tabs left empty.
            var settingsSearch = new UI.SettingsSearchFilter(tabs);
            var searchBox = new TextBox
            {
                Style = UI.ThemedDialog.LoadStyle("ThemedDialogSearchBoxStyle"),
                Tag = L("Search settings…"),
                ToolTip = MakeToolTip(L("Finds a setting in any tab by its name, its description or its choices. Ctrl+F jumps here, Esc clears the search.")),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var noMatchText = new TextBlock
            {
                Text = L("No setting matches the search."),
                Foreground = themeFg,
                Opacity = 0.75,
                Margin = new Thickness(4, 12, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Visibility = Visibility.Collapsed
            };
            Grid.SetRow(searchBox, 0);
            Grid.SetRow(noMatchText, 1);
            rootGrid.Children.Add(searchBox);
            rootGrid.Children.Add(noMatchText);

            void ApplySettingsSearch()
            {
                bool any = settingsSearch.Apply(searchBox.Text) > 0;
                tabs.Visibility = any ? Visibility.Visible : Visibility.Hidden;
                noMatchText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            }

            // Recent searches, listed under the empty focused box. Saved at once rather than with OK: they
            // are not a setting, and Cancel should not lose them.
            void SaveRecentSearches(IReadOnlyList<string> recents)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (recents.SequenceEqual(_settings.RecentSettingsSearches ?? new List<string>())) return;
                _settings.RecentSettingsSearches = recents.ToList();
                SaveSettings();
            }

            // A search that found something is kept as soon as the typing pauses; leaving the box, Esc
            // and closing the dialog do not wait for the pause.
            var searchTyping = new UI.SettingsSearchTyping();
            var searchPause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            void RememberSearch()
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                searchPause.Stop();
                if (searchBox.Text.Trim().Length > 0 && noMatchText.Visibility != Visibility.Visible)
                {
                    SaveRecentSearches(searchTyping.Record(
                        _settings.RecentSettingsSearches ?? new List<string>(), searchBox.Text));
                }
            }

            searchPause.Tick += (s, ea) => RememberSearch();
            searchBox.TextChanged += (s, ea) =>
            {
                ApplySettingsSearch();
                searchPause.Stop();
                if (searchBox.Text.Length > 0) searchPause.Start();
                else searchTyping.Reset();
            };
            var recentSearches = new UI.SettingsSearchRecentsPopup(
                rootGrid, searchBox, themeBg, themeFg, ComputeAtHoverBrush(themeBg),
                () => _settings.RecentSettingsSearches,
                () => SaveRecentSearches(new List<string>()));
            searchBox.LostKeyboardFocus += (s, ea) => RememberSearch();
            searchBox.PreviewKeyDown += (s, ea) =>
            {
                if (recentSearches.HandleKey(ea.Key))
                {
                    ea.Handled = true;
                    return;
                }

                // Esc empties the search first; only an empty box lets it close the dialog.
                if (ea.Key == Key.Escape && searchBox.Text.Length > 0)
                {
                    RememberSearch();
                    searchBox.Clear();
                    // Otherwise the list would need one more Esc before the dialog closes.
                    recentSearches.Hide();
                    ea.Handled = true;
                }
            };
            dialog.PreviewMouseDown += (s, ea) =>
            {
                if (!searchBox.IsMouseOver && !recentSearches.IsMouseOver) recentSearches.Hide();
            };
            dialog.LocationChanged += (s, ea) => recentSearches.Hide();
            dialog.SizeChanged += (s, ea) => recentSearches.Hide();
            dialog.Closing += (s, ea) =>
            {
                recentSearches.Hide();
                RememberSearch();
            };
            dialog.PreviewKeyDown += (s, ea) =>
            {
                if (ea.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    searchBox.Focus();
                    searchBox.SelectAll();
                    ea.Handled = true;
                }
            };

            // Helper: build a scrollable tab page and return its content stack.
            StackPanel AddTab(string header)
            {
                var pageStack = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(12) };
                var pageScroll = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = pageStack
                };
                tabs.Items.Add(new TabItem { Header = header, Content = pageScroll });
                return pageStack;
            }

            // ===================== On Agent Finish tab (first) =====================
            // The most used setting, so it opens first. Configured per solution: with no solution
            // open the tab only shows a hint and agentFinishEditor is null.
            var agentFinishStack = AddTab(L("On Agent Finish"));
            var agentFinishEditor = BuildAgentFinishSettingsContent(agentFinishStack, themeBg, themeFg);

            // Under Windows Terminal the watcher attaches to the ConPTY console client resolved at
            // launch and reads the real screen buffer (UI Automation is only a fallback). The hint
            // below notes the WT support. Shown/hidden live by SyncAgentFinishAvailability().
            var afWtHint = new TextBlock
            {
                Text = L("Windows Terminal is supported — detection reads the terminal's console buffer (with a UI Automation fallback) and may be slightly less reliable than Command Prompt."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(20, 2, 0, 4)
            };
            if (agentFinishEditor != null) agentFinishStack.Children.Add(afWtHint);

            // ========================= Prompt tab =========================
            var promptStack = AddTab(L("Prompt"));

            promptStack.Children.Add(MakeSectionHeader(L("Send prompt with"), themeFg));

            var sendEnterRadio = MakeRadioButton(
                L("Enter — sends the prompt (Shift+Enter inserts a newline)"),
                origSendWithEnter, themeFg, "sendKey");
            var sendCtrlEnterRadio = MakeRadioButton(
                L("Ctrl+Enter — sends the prompt (Enter inserts a newline)"),
                !origSendWithEnter && origSendWithCtrlEnter, themeFg, "sendKey");
            var sendButtonRadio = MakeRadioButton(
                L("Button only — Enter inserts a newline, click Send to submit"),
                !origSendWithEnter && !origSendWithCtrlEnter, themeFg, "sendKey");
            sendCtrlEnterRadio.ToolTip = MakeToolTip(
                L("Avoids accidentally sending an incomplete prompt with a stray Enter tap, while keeping a keyboard send shortcut (Ctrl+Enter)."));
            promptStack.Children.Add(sendEnterRadio);
            promptStack.Children.Add(sendCtrlEnterRadio);
            promptStack.Children.Add(sendButtonRadio);

            // Where the ▶ Send button sits in "Button only" mode: the prompt box corner (default since
            // v227.0) or the toolbar strip with the other buttons, as before.
            var sendButtonInToolbarCheck = MakeCheckBox(
                L("Show the Send button in the toolbar instead of the prompt box"),
                L("Places the Send button with the other toolbar buttons, as in earlier versions. Applies to the prompt box above the terminal when \"Button only\" is selected."),
                origSendButtonInToolbar, themeFg);
            sendButtonInToolbarCheck.Margin = new Thickness(20, sendButtonInToolbarCheck.Margin.Top, sendButtonInToolbarCheck.Margin.Right, sendButtonInToolbarCheck.Margin.Bottom);
            sendButtonInToolbarCheck.IsEnabled = sendButtonRadio.IsChecked == true;
            sendButtonRadio.Checked += (s, e) => sendButtonInToolbarCheck.IsEnabled = true;
            sendButtonRadio.Unchecked += (s, e) => sendButtonInToolbarCheck.IsEnabled = false;
            promptStack.Children.Add(sendButtonInToolbarCheck);

            promptStack.Children.Add(MakeSectionHeader(L("Prompt sending"), themeFg));

            var largeAsFileCheck = MakeCheckBox(
                L("Send large prompts as file"),
                L("When enabled, prompts above ~1 KB are saved to a temp file and only the file path is sent. Avoids paste truncation of large content."),
                origSendLargeAsFile, themeFg);
            promptStack.Children.Add(largeAsFileCheck);

            var disableClipboardCheck = MakeCheckBox(
                L("Disable clipboard (type prompts instead of pasting)"),
                L("When enabled, the clipboard is never used to send a prompt. The prompt is saved to a temp file and only a short file reference is typed into the terminal via simulated keystrokes. Use this if another app (clipboard manager, Remote Desktop, security tool) holds the clipboard and breaks normal paste-based sending.\n\nAvailable only with the Command Prompt terminal type — Windows Terminal does not accept the simulated keystrokes this uses."),
                origDisableClipboardSend, themeFg);
            promptStack.Children.Add(disableClipboardCheck);

            // Hint shown only while Windows Terminal is selected, explaining why the toggle is greyed out.
            var disableClipboardWtHint = new TextBlock
            {
                Text = L("Not available with Windows Terminal (works only with Command Prompt)."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(20, 0, 0, 0)
            };
            promptStack.Children.Add(disableClipboardWtHint);

            var sendSelectionRefOnlyCheck = MakeCheckBox(
                L("Send selection as reference only (no code)"),
                L("When enabled, \"Send Selection\" only inserts the file path and line numbers (e.g. \"File: foo.cs (lines 10-15)\"), without the selected code. The AI agent reads the file directly."),
                origSendSelectionRefOnly, themeFg);
            promptStack.Children.Add(sendSelectionRefOnlyCheck);

            var keepLastPromptCheck = MakeCheckBox(
                L("Keep last prompt visible"),
                L("When enabled, the prompt box shows the last prompt you sent, dimmed, until you start typing — so you can see what the agent is working on while its output scrolls by. It is only a reminder and is never sent again; press Ctrl+Up to edit and resend it."),
                origKeepLastPromptVisible, themeFg);
            promptStack.Children.Add(keepLastPromptCheck);

            var promptSuggestionsCheck = MakeCheckBox(
                L("Suggest the next prompt"),
                L("After an answer, the agent suggests your next prompt. It appears dimmed in the empty prompt box; press Tab to use it. Works in native mode with Claude Code and, experimentally, with Qwen Code and Grok. Each suggestion uses a few extra tokens. For Claude Code, turning this on applies to chats started afterwards."),
                _settings.PromptSuggestionsEnabled, themeFg);
            promptStack.Children.Add(promptSuggestionsCheck);

            var autoBulletCheck = MakeCheckBox(
                L("Turn \"- \" at the start of a line into a bullet (•)"),
                L("When enabled, typing \"- \" or \"* \" at the start of a line in the prompt box makes it a bullet, as in Claude.ai. A new line continues the list and a new line on an empty bullet ends it. Press Backspace right after the bullet to keep the \"- \" instead."),
                _settings.AutoBulletPromptLists, themeFg);
            promptStack.Children.Add(autoBulletCheck);

            // Prompt font size
            promptStack.Children.Add(MakeSectionHeader(L("Prompt font size"), themeFg));
            promptStack.Children.Add(new TextBlock
            {
                Text = L("Font size of the prompt input box (also adjustable with Ctrl+Scroll)."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 4)
            });
            var fontSizeCombo = MakeThemedComboBox(comboRes, themeFg);
            fontSizeCombo.Width = 90;
            fontSizeCombo.HorizontalAlignment = HorizontalAlignment.Left;
            fontSizeCombo.Margin = new Thickness(4, 0, 0, 4);
            for (int pt = 8; pt <= 24; pt++)
            {
                var item = new ComboBoxItem { Content = pt + " pt", Tag = pt };
                if (comboRes["cbi"] is Style cbiStyle) item.Style = cbiStyle;
                if (pt == origFontSize) item.IsSelected = true;
                fontSizeCombo.Items.Add(item);
            }
            promptStack.Children.Add(fontSizeCombo);

            promptStack.Children.Add(MakeSectionHeader(L("@ file picker"), themeFg));
            var atMentionEnabledCheck = MakeCheckBox(
                L("Show the @ file picker"),
                L("When enabled, typing \"@\" in the prompt lists the workspace's files and folders so you can insert a path. Turn it off to type \"@\" as plain text; the workspace is then never indexed."),
                origAtMentionEnabled, themeFg);
            promptStack.Children.Add(atMentionEnabledCheck);
            promptStack.Children.Add(new TextBlock
            {
                Text = L("Narrow the files listed when typing \"@\" in the prompt. Files ignored by .gitignore are always left out. Separate entries with commas."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 4)
            });

            TextBox AddAtMentionField(string label, string tooltip, string value)
            {
                var row = new Grid { Margin = new Thickness(4, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var labelBlock = new TextBlock
                {
                    Text = label,
                    Foreground = themeFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = MakeToolTip(tooltip)
                };
                var box = new TextBox
                {
                    Text = value,
                    Height = 24,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Background = themeBg,
                    Foreground = themeFg,
                    BorderBrush = themeFg,
                    ToolTip = MakeToolTip(tooltip)
                };
                Grid.SetColumn(box, 1);
                row.Children.Add(labelBlock);
                row.Children.Add(box);
                promptStack.Children.Add(row);
                return box;
            }

            var atFileTypesBox = AddAtMentionField(
                L("Only these file types:"),
                L("File extensions the \"@\" picker lists, e.g. \".cs, .lua\". Leave empty to list every file. Folders are shown only when they contain a matching file."),
                origAtFileTypes);
            var atExcludedFoldersBox = AddAtMentionField(
                L("Skip these folders:"),
                L("Folders the \"@\" picker leaves out, e.g. \"Plugins, Assets/ThirdParty\". A bare name is skipped wherever it appears; a path only at that location. bin, obj, node_modules and similar build folders are always skipped."),
                origAtExcludedFolders);

            // ========================= Automation tab =========================
            var automationStack = AddTab(L("Automation"));

            automationStack.Children.Add(MakeSectionHeader(L("Changes"), themeFg));

            // Auto-open Changes only applies inside git repos, but we keep the
            // checkbox visible so users can pre-toggle the setting before
            // opening a git-tracked solution. The label hints at that.
            var autoOpenCheck = MakeCheckBox(
                L("Auto-open Changes on Send"),
                L("Automatically open the Changes view, expand files, and enable auto-scroll when a prompt is sent. Only applies when the project is in a git repository."),
                origAutoOpenChanges, themeFg);
            automationStack.Children.Add(autoOpenCheck);

            var pendingReviewCheck = MakeCheckBox(
                L("Track agent changes for review (Keep/Undo)"),
                L("Keep each file the agent changes on a review list in the Changes view, with Keep and Undo buttons per file. Undo restores the file to how it was before the agent first changed it. Snapshots live in memory only. Only applies when the project is in a git repository."),
                origPendingReview, themeFg);
            automationStack.Children.Add(pendingReviewCheck);

            automationStack.Children.Add(MakeSectionHeader(L("Git"), themeFg));

            var autoGitPullCheck = MakeCheckBox(
                L("Pull from git before the first prompt"),
                L("Runs \"git pull\" in the solution's repository before the first prompt you send, so the agent never starts editing code that is already out of date on the remote. Runs once per solution per Visual Studio session, not on every prompt. Skipped when the project is not in a git repository, the branch has no remote to pull from, or the agent is still working on the previous message. If the pull ends in conflicts, the conflicted files are described to the agent and it is asked to resolve them before doing what you asked."),
                origAutoGitPull, themeFg);
            automationStack.Children.Add(autoGitPullCheck);

            var autoTfvcCheckoutCheck = MakeCheckBox(
                L("Check out TFVC files before Claude edits them (native mode)"),
                L("In a solution bound to Team Foundation Version Control (Azure DevOps / TFS), Claude Code in native mode has each read-only file checked out through Visual Studio before it writes to it, so it never has to clear the read-only flag itself. If a checkout fails, for example because someone else has the file locked, the edit is blocked and Claude is told to ask you. Has no effect on other repositories or other agents. Applies from the next chat session."),
                _settings.AutoTfvcCheckout, themeFg);
            automationStack.Children.Add(autoTfvcCheckoutCheck);

            automationStack.Children.Add(MakeSectionHeader(L("Plan mode"), themeFg));

            var returnToPlanModeCheck = MakeCheckBox(
                L("Return to Plan mode after an approved plan (Claude Code, native mode)"),
                L("Once the agent has carried out a plan you approved, the chat goes back to Plan mode, so the next request is planned first too. Turn this off to stay in the mode you approved the plan with (Accept edits, Manual mode or Skip permissions) for the rest of the conversation. New chats always start in the mode chosen in the chat's permission selector."),
                _settings.ReturnToPlanModeAfterPlan, themeFg);
            automationStack.Children.Add(returnToPlanModeCheck);

            automationStack.Children.Add(MakeSectionHeader(L("Skip permissions"), themeFg));

            var autoApproveToolsCheck = MakeCheckBox(
                L("Allow every tool automatically in Skip permissions mode (Claude Code, native mode)"),
                L("Claude Code still asks before some tool calls while a chat is in Skip permissions mode. Turn this on to allow them without asking you. Plans and questions still wait for your answer. This includes commands Claude Code considers risky, so use it only where you can undo what the agent does."),
                _settings.AutoApproveToolsWhenSkippingPermissions, themeFg);
            automationStack.Children.Add(autoApproveToolsCheck);

            automationStack.Children.Add(MakeSectionHeader(L("Build errors"), themeFg));

            var autoSendBuildErrorsCheck = MakeCheckBox(
                L("Auto-send build errors to the agent"),
                L("When a Visual Studio build finishes with errors, automatically send the errors (and warnings, for context) to the active code agent so it can fix them. Only sends when an agent terminal is running and the build actually has errors."),
                origAutoSendBuildErrors, themeFg);
            automationStack.Children.Add(autoSendBuildErrorsCheck);

            var autoSendRuntimeErrorsCheck = MakeCheckBox(
                L("Auto-send runtime errors to the agent"),
                L("While debugging, when the application hits an unhandled runtime exception, automatically send the exception (type, message, and stack trace) to the active code agent so it can fix it. Only sends when an agent terminal is running."),
                origAutoSendRuntimeErrors, themeFg);
            automationStack.Children.Add(autoSendRuntimeErrorsCheck);

            automationStack.Children.Add(MakeSectionHeader(L("Skills"), themeFg));
            automationStack.Children.Add(new TextBlock
            {
                Text = L("Installs the Caveman skill (ultra-compressed replies) with \"npx skills add JuliusBrussee/caveman -g\" in a command prompt, " +
                       "then reloads the code agent when you close it. Closes this window first, discarding unsaved changes. Claude Code only.\n" +
                       "Note: Windows and WSL keep their skills separately, so install it for each one you use (WSL needs Node.js/npx inside the distro)."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 6)
            });
            bool? installCavemanWsl = null;
            var installCavemanPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (bool forWsl in new[] { false, true })
            {
                var installCavemanButton = new Button
                {
                    Content = forWsl ? L("Install Caveman (WSL)...") : L("Install Caveman (Windows)..."),
                    Height = 30,
                    MinWidth = 220,
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(4, 2, 6, 4)
                };
                Style installCavemanButtonStyle = GetDialogButtonStyle();
                if (installCavemanButtonStyle != null) installCavemanButton.Style = installCavemanButtonStyle;
                else { installCavemanButton.Background = themeBg; installCavemanButton.Foreground = themeFg; installCavemanButton.BorderBrush = themeFg; }
                installCavemanButton.Click += (s, args) =>
                {
                    installCavemanWsl = forWsl;
                    dialog.DialogResult = false;
                };
                installCavemanPanel.Children.Add(installCavemanButton);
            }
            automationStack.Children.Add(installCavemanPanel);

            automationStack.Children.Add(MakeSectionHeader("OpenPets", themeFg));
            automationStack.Children.Add(new TextBlock
            {
                Text = L("Downloads the latest OpenPets desktop pet release for Windows from GitHub, shows the download progress, checks it against the " +
                       "release's published checksum, and then starts its installer. Closes this window first, discarding unsaved changes."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 6)
            });
            bool installOpenPetsRequested = false;
            var installOpenPetsButton = new Button
            {
                Content = L("Install latest OpenPets (Windows)..."),
                Height = 30,
                MinWidth = 220,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(4, 2, 6, 4),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Style installOpenPetsButtonStyle = GetDialogButtonStyle();
            if (installOpenPetsButtonStyle != null) installOpenPetsButton.Style = installOpenPetsButtonStyle;
            else { installOpenPetsButton.Background = themeBg; installOpenPetsButton.Foreground = themeFg; installOpenPetsButton.BorderBrush = themeFg; }
            installOpenPetsButton.Click += (s, args) =>
            {
                installOpenPetsRequested = true;
                dialog.DialogResult = false;
            };
            automationStack.Children.Add(installOpenPetsButton);

            // ================= Terminal tab + Native mode tab =================
            // Each mode has its own tab with only its own settings (v280.0; the former Layout tab was split
            // between them, the general options went to Prompt, Toolbar and Appearance). A banner on top
            // says whether that mode is the one in use and offers to switch to it; the tab of the mode not
            // in use stays readable but disabled. The switch is not applied until OK, like everything else.
            var terminalPage = AddTab(L("Terminal"));
            var nativePage = AddTab(L("Native mode"));

            // The mode itself: no longer a visible checkbox (the banners switch it), kept as the state the
            // rest of the dialog already listens to (terminal type, On Agent Finish, OK).
            var nativeModeCheck = new CheckBox { IsChecked = _settings.UseNativeMode };

            // The Terminal tab's banner has a second button (v292.0): in native mode it docks the chat into
            // the panel or moves it back to its own tab, because the panel layout settings on this tab
            // (prompt panel position, toolbar alignment) also apply while the chat is docked.
            ModeBanner terminalBanner = MakeModeBanner(L("Use the terminal"), null, dialog, themeBg, themeFg, secondaryCaption: L("Attach chat to Panel"));
            ModeBanner nativeBanner = MakeModeBanner(L("Use native mode"),
                L("The panel shows the conversation with the agent as a chat, driven by the agent's own structured protocol instead of a console window. Answers stream in, tool calls and their results are shown as collapsible cards, and token usage and cost are reported for each turn.\n\nAgents without a structured channel keep using the embedded terminal automatically."),
                dialog, themeBg, themeFg);
            terminalBanner.Switch.Click += (s, e) => nativeModeCheck.IsChecked = false;
            nativeBanner.Switch.Click += (s, e) => nativeModeCheck.IsChecked = true;
            terminalPage.Children.Add(terminalBanner.Root);
            nativePage.Children.Add(nativeBanner.Root);

            var terminalStack = new StackPanel { Orientation = Orientation.Vertical };
            var nativeStack = new StackPanel { Orientation = Orientation.Vertical };
            terminalPage.Children.Add(terminalStack);
            nativePage.Children.Add(nativeStack);

            // Fixed section order on each tab, whatever order the controls are built in below.
            StackPanel AddSection(StackPanel page)
            {
                var section = new StackPanel { Orientation = Orientation.Vertical };
                page.Children.Add(section);
                return section;
            }
            var terminalPanelSection = AddSection(terminalStack);   // prompt panel position, toolbar alignment — the panel's layout, in use with the chat docked too
            var terminalOnlySection = AddSection(terminalStack);    // "the rest is terminal only" notice (native mode, chat docked)
            var terminalPromptSection = AddSection(terminalStack);  // prompt box
            var terminalTypeSection = AddSection(terminalStack);    // terminal type, fonts, encoding
            var nativeTabsSection = AddSection(nativeStack);
            var nativeWindowSection = AddSection(nativeStack);
            var nativeDisplaySection = AddSection(nativeStack);
            var nativeIconsSection = AddSection(nativeStack);
            var nativeFontSection = AddSection(nativeStack);
            nativeTabsSection.Children.Add(MakeSectionHeader(L("Chat tabs"), themeFg));
            nativeWindowSection.Children.Add(MakeSectionHeader(L("Chat window"), themeFg));
            nativeDisplaySection.Children.Add(MakeSectionHeader(L("Chat display"), themeFg));

            // Below the panel layout settings while the chat is docked in native mode: everything from
            // here down needs the embedded terminal.
            ModeBanner terminalOnlyNotice = MakeModeBanner(L("Use the terminal"), null, dialog, themeBg, themeFg);
            terminalOnlyNotice.Root.Margin = new Thickness(0, 10, 0, 6);
            terminalOnlyNotice.Switch.Click += (s, e) => nativeModeCheck.IsChecked = false;
            terminalOnlySection.Children.Add(terminalOnlyNotice.Root);

            void SyncModeBanners()
            {
                bool native = nativeModeCheck.IsChecked == true;
                TerminalTabState state = ResolveTerminalTabState(native, _chatIsInTab, IsNativeModeActive);

                terminalBanner.Show(state.BannerActive,
                    state.ChatDocked
                        ? L("Native mode is in use with the chat docked in the panel.")
                        : L("The embedded terminal is in use."),
                    L("Native mode is in use and the chat is in its own tab, so these settings do not apply right now."));
                // With the chat docked, *Use the terminal* lives in the notice below; the banner keeps only
                // the way out of that state (see ResolveTerminalTabState).
                terminalBanner.Switch.Visibility = state.TerminalSwitchVisible ? Visibility.Visible : Visibility.Collapsed;
                terminalBanner.Secondary.Visibility = state.ToggleVisible ? Visibility.Visible : Visibility.Collapsed;
                terminalBanner.Secondary.Content = state.ChatDocked ? L("Detach chat to Tab") : L("Attach chat to Panel");

                nativeBanner.Show(native, L("Native mode is in use."),
                    L("The embedded terminal is in use, so these settings do not apply right now."));

                terminalPanelSection.IsEnabled = state.LayoutEnabled;
                terminalOnlyNotice.Show(false, string.Empty, L("The settings below apply to the embedded terminal only."));
                terminalOnlySection.Visibility = state.NoticeVisible ? Visibility.Visible : Visibility.Collapsed;
                terminalPromptSection.IsEnabled = state.TerminalOnlyEnabled;
                terminalTypeSection.IsEnabled = state.TerminalOnlyEnabled;
                nativeStack.IsEnabled = native;
            }
            nativeModeCheck.Checked += (s, e) => SyncModeBanners();
            nativeModeCheck.Unchecked += (s, e) => SyncModeBanners();

            // Dock / undock the live chat right from the dialog, then redo the banner for the new state.
            terminalBanner.Secondary.Click += (s, e) =>
            {
#pragma warning disable VSSDK007, VSTHRD110
                _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    try
                    {
                        await ToggleChatTabAsync();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Error toggling the chat tab from Settings: {ex.Message}");
                    }
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    SyncModeBanners();
                });
#pragma warning restore VSSDK007, VSTHRD110
            };
            SyncModeBanners();

            // General options that used to sit on the Layout tab; added to their tabs when those are built.
            var languageSection = new StackPanel { Orientation = Orientation.Vertical };
            var subagentSection = new StackPanel { Orientation = Orientation.Vertical };

            terminalPanelSection.Children.Add(MakeSectionHeader(L("Prompt panel position"), themeFg));
            terminalPanelSection.Children.Add(new TextBlock
            {
                Text = L("Where the prompt panel (input box and usage bars) is docked relative to the terminal."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 4)
            });

            // Map the current orientation + invert to one of four positions.
            bool origVertical = origOrientation == LayoutOrientation.Vertical;
            var topRadio = MakeRadioButton(L("Top (default) — prompt above, terminal below"),
                !origVertical && !origInvertLayout, themeFg, "promptPosition");
            var bottomRadio = MakeRadioButton(L("Bottom — terminal above, prompt below"),
                !origVertical && origInvertLayout, themeFg, "promptPosition");
            var leftRadio = MakeRadioButton(L("Left — prompt on the left, terminal on the right"),
                origVertical && !origInvertLayout, themeFg, "promptPosition");
            var rightRadio = MakeRadioButton(L("Right — terminal on the left, prompt on the right"),
                origVertical && origInvertLayout, themeFg, "promptPosition");
            terminalPanelSection.Children.Add(topRadio);
            terminalPanelSection.Children.Add(bottomRadio);
            terminalPanelSection.Children.Add(leftRadio);
            terminalPanelSection.Children.Add(rightRadio);

            // Lives here, not on the Toolbar tab (v291.0): it only moves the panel's button strip, which
            // the chat tab replaces in native mode — so this tab's "does not apply right now" banner
            // and greying are the right context for it.
            terminalPanelSection.Children.Add(MakeSectionHeader(L("Toolbar alignment"), themeFg));
            var toolbarRightAlignCheck = MakeCheckBox(
                L("Align the toolbar buttons to the right edge"),
                L("By default the button strip starts on the left, next to the scroll arrow. Turn this on to " +
                "push it to the right edge of the row instead, the way the feature buttons sat before the " +
                "toolbar became a single scrollable strip. Scrolling when the buttons no longer fit is " +
                "unaffected either way."),
                _settings.ToolbarButtonsRightAligned, themeFg);
            terminalPanelSection.Children.Add(toolbarRightAlignCheck);

            terminalPromptSection.Children.Add(MakeSectionHeader(L("Prompt input box"), themeFg));
            var hidePromptPanelCheck = MakeCheckBox(
                L("Hide prompt input box (terminal only)"),
                L("Collapses the multi-line prompt text box so the terminal fills the space it occupied. " +
                "The controls row (Send/Attach, Restart, Model, and this ⚙ menu), file chips, and usage bars " +
                "stay visible so you can turn it back on here or from the ⚙ menu."),
                origHidePromptPanel, themeFg);
            terminalPromptSection.Children.Add(hidePromptPanelCheck);

            var autoHidePromptInNativeCheck = MakeCheckBox(
                L("Hide prompt box while the native chat is in its own tab"),
                L("In native mode, the chat tab's own composer carries the agent/model/effort/permission " +
                "selectors, so this panel's prompt box auto-collapses once the chat leaves for its tab. " +
                "It comes back automatically whenever the chat is docked back in the panel."),
                origAutoHidePromptInNative, themeFg);
            nativeWindowSection.Children.Add(autoHidePromptInNativeCheck);

            var autoHidePanelInNativeCheck = MakeCheckBox(
                L("Hide this panel while the native chat is in its own tab"),
                L("Once the chat opens in its own tab the panel only holds the usage bars, so it is hidden. " +
                "It comes back when the chat is docked back or native mode is turned off, and " +
                "View > Other Windows > Claude Code Extension shows it at any time."),
                origAutoHidePanelInNative, themeFg);
            nativeWindowSection.Children.Add(autoHidePanelInNativeCheck);

            var chatTabsInOneWindowCheck = MakeCheckBox(
                L("Show all chats in one window (applies after restarting Visual Studio)"),
                L("Every native chat opens as a tab inside a single \"Claude Code\" window. Visual Studio " +
                  "remembers where that window is docked, also while debugging, instead of placing each chat " +
                  "tab among the code tabs on its own. Closing the window only hides it; the chats keep running."),
                _settings.ChatTabsInOneWindow, themeFg);
            nativeWindowSection.Children.Add(chatTabsInOneWindowCheck);

            // Usage bars live in the prompt panel, so their two toggles sit on this tab instead of a
            // tab of their own (the former Usage tab, folded in in v223.0).
            promptStack.Children.Add(MakeSectionHeader(L("Usage bars"), themeFg));
            var showBarsCheck = MakeCheckBox(
                L("Show inline usage bars"),
                L("Show the mini session/weekly usage bars in the prompt panel. Only applies when a Claude Code provider is active."),
                origShowInlineBars, themeFg);
            promptStack.Children.Add(showBarsCheck);

            var autoRefreshCheck = MakeCheckBox(
                L("Auto-refresh usage in the background"),
                L("Refresh usage data every 1 minute in the background, even while the Claude Usage tab is closed or unfocused. Off refreshes only when the usage window is open or refreshed manually."),
                origAutoRefresh > 0, themeFg);
            promptStack.Children.Add(autoRefreshCheck);

            subagentSection.Children.Add(MakeSectionHeader(L("Subagents"), themeFg));
            var showSubagentCountCheck = MakeCheckBox(
                L("Show active subagent count (Claude Code)"),
                L("Show a live count of the subagents Claude Code is running in the panel toolbar, next to the toolbar buttons. Hover it to see what each one is working on. Hidden while no subagent is running. Claude Code only."),
                origShowSubagentCount, themeFg);
            subagentSection.Children.Add(showSubagentCountCheck);

            var showChatTabStatusCheck = MakeCheckBox(
                L("Show the session status on each chat tab"),
                L("Puts a symbol in front of each chat tab's name, so you can tell from the tab strip what every session is doing: ⏳ working, ❓ waiting for your answer, ✳ done, ❌ error."),
                _settings.ShowChatTabStatus, themeFg);
            nativeTabsSection.Children.Add(showChatTabStatusCheck);

            var keepFocusWhenChatNeedsInputCheck = MakeCheckBox(
                L("Do not switch to a chat tab that needs input"),
                L("When another chat stops for a question, plan review or permission, the tab you are typing in keeps the focus. The waiting tab is only marked by its status symbol."),
                _settings.KeepFocusWhenChatNeedsInput, themeFg);
            nativeTabsSection.Children.Add(keepFocusWhenChatNeedsInputCheck);

            var autoTitleCheck = MakeCheckBox(
                L("Automatically name chat tabs after the topic"),
                L("A chat tab you have not renamed takes its name from your first message in it. Renaming the session always wins."),
                _settings.AutoTitleChatTabs, themeFg);
            nativeTabsSection.Children.Add(autoTitleCheck);

            var autoTitleAiCheck = MakeCheckBox(
                L("Use a low-cost AI model to generate the topic"),
                L("Claude Code chats get a short title written by a low-cost model (Claude Haiku) from your first message, instead of its first words. One small extra call per chat. Other agents keep the first-words title."),
                _settings.AutoTitleChatTabsWithAi, themeFg);
            autoTitleAiCheck.Margin = new Thickness(20, autoTitleAiCheck.Margin.Top, autoTitleAiCheck.Margin.Right, autoTitleAiCheck.Margin.Bottom);
            autoTitleAiCheck.IsEnabled = autoTitleCheck.IsChecked == true;
            autoTitleCheck.Checked += (s, e) => autoTitleAiCheck.IsEnabled = true;
            autoTitleCheck.Unchecked += (s, e) => autoTitleAiCheck.IsEnabled = false;
            nativeTabsSection.Children.Add(autoTitleAiCheck);

            var showTokenCountsCheck = MakeCheckBox(
                L("Show token counts in the chat"),
                L("Shows how many tokens each turn used, live while the agent works and in the line left after the turn. The usage ring on the chat toolbar is not affected."),
                _settings.ShowChatTokenCounts, themeFg);
            nativeDisplaySection.Children.Add(showTokenCountsCheck);

            var highlightCodeBlocksCheck = MakeCheckBox(
                L("Syntax highlighting in code blocks"),
                L("Colors the code blocks in the chat like the Visual Studio editor colors the same language, in the colors of the current theme (Tools > Options > Fonts and Colors). Turn it off to show code blocks in plain text."),
                _settings.HighlightChatCodeBlocks, themeFg);
            nativeDisplaySection.Children.Add(highlightCodeBlocksCheck);

            var expandFailedToolsCheck = MakeCheckBox(
                L("Open failed tool calls automatically"),
                L("A tool call that fails (for example a command that ends with an error) opens its card in the chat so you see why. The agent usually reads the error and tries another way; turn this off to keep those cards closed — they still show the failed mark."),
                _settings.ExpandFailedToolCalls, themeFg);
            nativeDisplaySection.Children.Add(expandFailedToolsCheck);

            var showRunningSubagentsCheck = MakeCheckBox(
                L("Show running subagents above the status line"),
                L("While a Claude Code subagent works, the bottom of the chat shows what it is doing right now, how many tools it has used and for how long. When it finishes, it moves into the conversation together with its report. Applies to subagents started afterwards."),
                _settings.ShowRunningSubagents, themeFg);
            nativeDisplaySection.Children.Add(showRunningSubagentsCheck);

            var thinkingRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 4, 0, 4) };
            thinkingRow.Children.Add(new TextBlock
            {
                Text = L("Thinking in the chat:"),
                Foreground = themeFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var thinkingCombo = MakeThemedComboBox(comboRes, themeFg);
            thinkingCombo.Width = 260;
            thinkingCombo.ToolTip = MakeToolTip(
                L("Thinking is the agent's own reasoning and is shown as a collapsed row. An agent sometimes explains its options only there and then asks a question; " +
                  "\"Open when followed by a question\" opens that row together with the question card. Any row can still be opened or closed by clicking it."));
            foreach (var (mode, label) in new[]
            {
                (ChatThinkingDisplay.Collapsed, L("Keep collapsed")),
                (ChatThinkingDisplay.OpenBeforeQuestion, L("Open when followed by a question")),
                (ChatThinkingDisplay.AlwaysOpen, L("Always open"))
            })
            {
                var item = new ComboBoxItem { Content = label, Tag = mode };
                if (comboRes["cbi"] is Style cbiStyle) item.Style = cbiStyle;
                if (mode == _settings.ChatThinkingDisplay) item.IsSelected = true;
                thinkingCombo.Items.Add(item);
            }
            thinkingRow.Children.Add(thinkingCombo);
            nativeDisplaySection.Children.Add(thinkingRow);

            var welcomeContentRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 4, 0, 4) };
            welcomeContentRow.Children.Add(new TextBlock
            {
                Text = L("When a new chat opens, show:"),
                Foreground = themeFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var welcomeContentCombo = MakeThemedComboBox(comboRes, themeFg);
            welcomeContentCombo.Width = 260;
            welcomeContentCombo.ToolTip = MakeToolTip(
                L("What the welcome card of a new chat shows beside the agent, model and folder. Recent conversations are listed for Claude Code only. " +
                  "With \"Recent conversations + tips\" the tips stay behind a \"Show tips\" link while there are conversations to list."));
            foreach (var (content, label) in new[]
            {
                (WelcomeCardContent.Nothing, L("Nothing")),
                (WelcomeCardContent.TipsOnly, L("Tips only")),
                (WelcomeCardContent.RecentOnly, L("Recent conversations only")),
                (WelcomeCardContent.RecentAndTips, L("Recent conversations + tips"))
            })
            {
                var item = new ComboBoxItem { Content = label, Tag = content };
                if (comboRes["cbi"] is Style cbiStyle) item.Style = cbiStyle;
                if (content == _settings.WelcomeCardContent) item.IsSelected = true;
                welcomeContentCombo.Items.Add(item);
            }
            welcomeContentRow.Children.Add(welcomeContentCombo);
            nativeDisplaySection.Children.Add(welcomeContentRow);

            var plainWorkingStatusCheck = MakeCheckBox(
                L("Plain working status (always \"Thinking…\")"),
                L("While the agent works, the status line always says \"Thinking…\" instead of rotating through playful words like \"Pondering…\" or \"Noodling…\". The spinner and the clock still show it is working."),
                _settings.PlainChatWorkingStatus, themeFg);
            nativeDisplaySection.Children.Add(plainWorkingStatusCheck);

            var voiceTypingCheck = MakeCheckBox(
                L("Show voice typing button (🎤) in the chat"),
                L("Adds a microphone button to the chat message box. It opens Windows voice typing (the same as Win+H), so you can dictate your prompt; the text is typed into the message box and nothing is sent until you send it. The ▶ send button shows next to it, and the Insert key sends too."),
                _settings.ShowVoiceTypingButton, themeFg);
            nativeDisplaySection.Children.Add(voiceTypingCheck);

            // Issue #271: file links of these types open in their default Windows program.
            string externalLinkTypesTip = L("File links in the chat to these file types open in their default Windows program instead of Visual Studio, e.g. \".sql, .html, .pdf\". Leave empty to open every file in Visual Studio. Program and script files always open in Visual Studio.");
            var externalLinkTypesRow = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(4, 4, 0, 4) };
            externalLinkTypesRow.Children.Add(new TextBlock
            {
                Text = L("Open file links in the default Windows program for:"),
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
                ToolTip = MakeToolTip(externalLinkTypesTip)
            });
            var externalLinkTypesBox = new TextBox
            {
                Text = _settings.ChatLinkExternalFileTypes ?? string.Empty,
                Height = 24,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg,
                ToolTip = MakeToolTip(externalLinkTypesTip)
            };
            externalLinkTypesRow.Children.Add(externalLinkTypesBox);
            nativeDisplaySection.Children.Add(externalLinkTypesRow);

            var compactToolbarCheck = MakeCheckBox(
                L("Compact chat toolbar (inside the message box)"),
                L("The chat toolbar moves inside the message box, under the text, as in most chat apps: restart, rename, color and attach are grouped in the ⋯ menu after ✚ new chat, the model, effort and permission selectors follow, and custom commands, tools and settings sit at the right end."),
                _settings.CompactChatToolbar, themeFg);
            nativeDisplaySection.Children.Add(compactToolbarCheck);

            languageSection.Children.Add(MakeSectionHeader(L("Language"), themeFg));
            var chatLanguageRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 4, 0, 4) };
            chatLanguageRow.Children.Add(new TextBlock
            {
                Text = L("Language:"),
                Foreground = themeFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var chatLanguageCombo = MakeThemedComboBox(comboRes, themeFg);
            chatLanguageCombo.Width = 220;
            chatLanguageCombo.ToolTip = MakeToolTip(
                L("Language of the whole extension: panel, menus, dialogs, messages and the chat tabs. Automatic follows the Visual Studio language. " +
                  "Add or correct a language by putting a <code>.json file in {0}. Applies at once, open windows and chats included.",
                  UI.Loc.UserLanguageFolder));
            var languageChoices = new List<(string Code, string Label)>
            {
                (UI.Loc.AutomaticLanguage, L("Automatic (Visual Studio language)")),
                (UI.Loc.EnglishLanguage, "English")
            };
            foreach (string code in UI.Loc.AvailableLanguages())
            {
                if (!string.Equals(code, UI.Loc.EnglishLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    languageChoices.Add((code, UI.Loc.DisplayName(code)));
                }
            }
            string origChatLanguage = string.IsNullOrWhiteSpace(_settings.ChatLanguage) ? UI.Loc.AutomaticLanguage : _settings.ChatLanguage;
            foreach (var (code, label) in languageChoices)
            {
                var item = new ComboBoxItem { Content = label, Tag = code };
                if (comboRes["cbi"] is Style cbiStyle) item.Style = cbiStyle;
                if (string.Equals(code, origChatLanguage, StringComparison.OrdinalIgnoreCase)) item.IsSelected = true;
                chatLanguageCombo.Items.Add(item);
            }
            // The language takes effect the moment it is picked: the panel, the open chats and tool
            // windows and this dialog switch at once. OK keeps it; Cancel puts the saved one back.
            bool languagePreviewed = false;
            chatLanguageCombo.SelectionChanged += (s, ea) =>
            {
                if (chatLanguageCombo.SelectedItem is ComboBoxItem picked && picked.Tag is string pickedCode)
                {
                    languagePreviewed = true;
                    PreviewChatLanguage(pickedCode, dialog);
                    searchBox.Tag = L("Search settings…");
                    searchBox.ToolTip = MakeToolTip(L("Finds a setting in any tab by its name, its description or its choices. Ctrl+F jumps here, Esc clears the search."));
                    noMatchText.Text = L("No setting matches the search.");
                    ApplySettingsSearch();
                }
            };
            chatLanguageRow.Children.Add(chatLanguageCombo);
            languageSection.Children.Add(chatLanguageRow);

            nativeIconsSection.Children.Add(MakeSectionHeader(L("Chat icons"), themeFg));
            var classicIconsRadio = MakeRadioButton(L("Classic — text symbols and emoji"),
                _settings.ChatIconStyle != ChatIconStyle.Modern, themeFg, "chatIconStyle");
            var modernIconsRadio = MakeRadioButton(L("Modern — Visual Studio icons and colored status on the tabs"),
                _settings.ChatIconStyle == ChatIconStyle.Modern, themeFg, "chatIconStyle");
            modernIconsRadio.ToolTip = MakeToolTip(
                L("The chat toolbar uses Visual Studio's own icons, the live status shows a rotating ring, and each chat tab shows ✅ done, ❌ error, ❓ waiting for your answer and the working icon chosen below."));
            nativeIconsSection.Children.Add(classicIconsRadio);
            nativeIconsSection.Children.Add(modernIconsRadio);

            var workingIconRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 2, 0, 4) };
            workingIconRow.Children.Add(new TextBlock
            {
                Text = L("Working icon on the tab:"),
                Foreground = themeFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var workingIconCombo = MakeThemedComboBox(comboRes, themeFg);
            workingIconCombo.Width = 220;
            foreach (var (icon, label) in new[]
            {
                (ChatWorkingTabIcon.Arrows, L("🔄  Arrows (blue, still)")),
                (ChatWorkingTabIcon.Clock, L("🕐  Clock (animated)")),
                (ChatWorkingTabIcon.Moon, L("🌓  Moon (animated)"))
            })
            {
                var item = new ComboBoxItem { Content = label, Tag = icon };
                if (comboRes["cbi"] is Style cbiStyle) item.Style = cbiStyle;
                if (icon == _settings.ChatWorkingTabIcon) item.IsSelected = true;
                workingIconCombo.Items.Add(item);
            }
            workingIconRow.Children.Add(workingIconCombo);
            workingIconRow.IsEnabled = modernIconsRadio.IsChecked == true;
            modernIconsRadio.Checked += (s, e) => workingIconRow.IsEnabled = true;
            modernIconsRadio.Unchecked += (s, e) => workingIconRow.IsEnabled = false;
            nativeIconsSection.Children.Add(workingIconRow);

            var reopenChatTabsCheck = MakeCheckBox(
                L("Reopen chat tabs when the solution opens"),
                L("The chat tabs open when you closed the solution or Visual Studio come back the next time you open it, each continuing its conversation with the earlier messages shown. A reopened tab starts its agent only when you send it a message. Claude Code, Codex and Devin only. A tab you close yourself is not reopened; Session History still has it."),
                _settings.ReopenChatTabsWithSolution, themeFg);
            nativeTabsSection.Children.Insert(1, reopenChatTabsCheck);

            terminalTypeSection.Children.Add(MakeSectionHeader(L("Terminal type"), themeFg));
            var cmdRadio = MakeRadioButton(L("Command Prompt (default)"),
                origTerminalType == TerminalType.CommandPrompt, themeFg, "terminalType");
            var wtRadio = MakeRadioButton(L("Windows Terminal (better emoji/unicode support)"),
                origTerminalType == TerminalType.WindowsTerminal, themeFg, "terminalType");
            terminalTypeSection.Children.Add(cmdRadio);
            terminalTypeSection.Children.Add(wtRadio);
            terminalTypeSection.Children.Add(new TextBlock
            {
                Text = L("Note: Windows Terminal must be installed (winget install Microsoft.WindowsTerminal)."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(20, 2, 0, 0)
            });

            // Native mode never opens a console, so offering Windows Terminal there only invites the
            // "wt.exe was not found" prompt for a terminal that is never launched. The whole Terminal tab
            // is disabled in native mode (SyncModeBanners); the type is also put back on Command Prompt.
            void SyncTerminalTypeAvailability()
            {
                bool native = nativeModeCheck.IsChecked == true;

                if (native)
                {
                    cmdRadio.IsChecked = true;
                }

                // On Agent Finish tab: native mode pins the idle seconds to 1, terminal mode reopens the box.
                agentFinishEditor?.SetNativeMode(native);
            }
            nativeModeCheck.Checked += (s, e) => SyncTerminalTypeAvailability();
            nativeModeCheck.Unchecked += (s, e) => SyncTerminalTypeAvailability();
            SyncTerminalTypeAvailability();

            // ---- Chat font (native mode) ----
            nativeFontSection.Children.Add(MakeSectionHeader(L("Chat font"), themeFg));
            nativeFontSection.Children.Add(new TextBlock
            {
                Text = L("Font of the native-mode chat. Every installed font is listed, proportional ones included: " +
                       "the chat is laid out by Windows, not on the fixed character grid a console needs, so nothing " +
                       "comes out jumbled. Code blocks and diffs keep a monospaced face so their columns still line up. " +
                       "Ctrl+Scroll over the chat zooms on top of this size and is remembered separately."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 4)
            });

            string chosenChatFont = origChatFont;

            var chatFontSearchBox = new TextBox
            {
                Width = 300,
                Height = 24,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg,
                Margin = new Thickness(4, 0, 0, 4)
            };
            nativeFontSection.Children.Add(chatFontSearchBox);

            Style themedListBoxStyle = BuildThemedListBoxStyle();
            var chatFontList = new ListBox
            {
                Width = 300,
                MaxHeight = 150,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg,
                Margin = new Thickness(4, 0, 0, 4),
                Style = themedListBoxStyle
            };
            nativeFontSection.Children.Add(chatFontList);

            var chatFontPreview = new TextBlock
            {
                Text = "AaBbCc 0123  你好世界  こんにちは  안녕하세요",
                FontSize = 16,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 0, 4)
            };
            nativeFontSection.Children.Add(chatFontPreview);

            var chatFontSizeCombo = MakeThemedComboBox(comboRes, themeFg);
            chatFontSizeCombo.Width = 110;
            chatFontSizeCombo.HorizontalAlignment = HorizontalAlignment.Left;
            chatFontSizeCombo.Margin = new Thickness(4, 0, 0, 4);
            for (int pt = (int)UI.ChatTranscriptView.MinChatFontSize; pt <= (int)UI.ChatTranscriptView.MaxChatFontSize; pt++)
            {
                var item = new ComboBoxItem { Content = pt + " pt", Tag = pt };
                if (comboRes["cbi"] is Style chatCbi) item.Style = chatCbi;
                if (pt == (int)Math.Round(origChatFontSize)) item.IsSelected = true;
                chatFontSizeCombo.Items.Add(item);
            }
            if (chatFontSizeCombo.SelectedItem == null) chatFontSizeCombo.SelectedIndex = 0;
            nativeFontSection.Children.Add(chatFontSizeCombo);

            // ---- Console font (searchable picker with live preview) ----
            terminalTypeSection.Children.Add(MakeSectionHeader(L("Console font"), themeFg));
            terminalTypeSection.Children.Add(new TextBlock
            {
                Text = L("Font applied to the embedded terminal (Command Prompt and Windows Terminal). " +
                       "Defaults to Cascadia Mono. Only monospaced fonts are listed — consoles draw text on a " +
                       "fixed cell grid, so a proportional font comes out jumbled. On systems whose scripts " +
                       "Cascadia Mono can't render (Chinese, Japanese, Korean, etc.), pick a monospaced font " +
                       "that covers your script — for example MS Gothic or NSimSun. Search by name; the list " +
                       "and preview render in each font."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 4)
            });

            // chosenFont holds the picker's current value, read on OK. The search box filters the list;
            // selecting an item updates chosenFont and the live preview below.
            string chosenFont = origConsoleFont;

            var fontSearchBox = new TextBox
            {
                Width = 300,
                Height = 24,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg,
                Margin = new Thickness(4, 0, 0, 4)
            };
            terminalTypeSection.Children.Add(fontSearchBox);

            var fontList = new ListBox
            {
                Width = 300,
                MaxHeight = 150,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg,
                Margin = new Thickness(4, 0, 0, 4),
                Style = themedListBoxStyle
            };
            terminalTypeSection.Children.Add(fontList);

            var showAllFontsCheck = MakeCheckBox(
                L("Show all fonts (including proportional ones)"),
                L("Proportional fonts are hidden by default because the terminal renders them jumbled. " +
                "Check this only if you need a face the monospace filter misses."),
                !IsMonospaceFont(origConsoleFont), themeFg);
            terminalTypeSection.Children.Add(showAllFontsCheck);

            var fontPreview = new TextBlock
            {
                Text = "AaBbCc 0123  你好世界  こんにちは  안녕하세요",
                FontSize = 16,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 0, 4)
            };
            terminalTypeSection.Children.Add(fontPreview);

            // Shown only while a proportional face is selected: that is exactly the state that produces the
            // jumbled terminal text of issue #105, so say so where the user can still change their mind.
            var fontWarning = new TextBlock
            {
                Text = L("⚠ This font is not monospaced. The terminal will render its text jumbled, with gaps " +
                       "after narrow letters and overlapping wide ones."),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0x9B, 0x2B)),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(4, 0, 0, 4)
            };
            terminalTypeSection.Children.Add(fontWarning);

            // Populate with installed font families (sorted, distinct). Each item renders its own name in
            // its own face so the dropdown doubles as a preview; Segoe UI is a fallback for name glyphs.
            var installedFonts = System.Windows.Media.Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();

            void ApplyPreviewFont(string face)
            {
                try { fontPreview.FontFamily = new FontFamily(face + ", Segoe UI"); }
                catch { fontPreview.FontFamily = new FontFamily("Segoe UI"); }
                fontWarning.Visibility = IsMonospaceFont(face) ? Visibility.Collapsed : Visibility.Visible;
            }

            foreach (string face in installedFonts)
            {
                bool isMono = IsMonospaceFont(face);
                var item = new ListBoxItem
                {
                    Content = new TextBlock
                    {
                        Text = isMono ? face : face + "  ⚠",
                        FontFamily = new FontFamily(face + ", Segoe UI")
                    },
                    Tag = face,
                    Foreground = themeFg,
                    Background = Brushes.Transparent,
                    ToolTip = MakeToolTip(isMono ? null : L("Not monospaced — the terminal will render this font jumbled."))
                };
                fontList.Items.Add(item);
                if (string.Equals(face, chosenFont, StringComparison.OrdinalIgnoreCase))
                {
                    item.IsSelected = true;
                }
            }
            ApplyPreviewFont(chosenFont);

            fontList.SelectionChanged += (s, e) =>
            {
                if (fontList.SelectedItem is ListBoxItem li && li.Tag is string face)
                {
                    chosenFont = face;
                    ApplyPreviewFont(face);
                }
            };

            // Live filter: an item shows when its name contains the search text (case-insensitive) AND it is
            // either monospaced, explicitly allowed by the "show all" toggle, or the currently selected face
            // (which must stay visible so a proportional font already in the settings can be seen and changed).
            void RefreshFontFilter()
            {
                string q = fontSearchBox.Text?.Trim() ?? string.Empty;
                bool showAll = showAllFontsCheck.IsChecked == true;
                foreach (ListBoxItem li in fontList.Items)
                {
                    string face = li.Tag as string;
                    bool matchesSearch = q.Length == 0 ||
                        face?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                    bool allowed = showAll || IsMonospaceFont(face) ||
                        string.Equals(face, chosenFont, StringComparison.OrdinalIgnoreCase);
                    li.Visibility = matchesSearch && allowed ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            fontSearchBox.TextChanged += (s, e) => RefreshFontFilter();
            showAllFontsCheck.Checked += (s, e) => RefreshFontFilter();
            showAllFontsCheck.Unchecked += (s, e) => RefreshFontFilter();
            RefreshFontFilter();

            // Scroll the current selection into view each time the tab is shown (a tab's content is loaded
            // again on every switch). ScrollIntoView's RequestBringIntoView would bubble past the list's own
            // scroll viewer into the page's, which then scrolled the whole tab down to the (mid-page) list.
            // Until v280.0 the page was put back at the top afterwards, which showed as the scrollbar
            // jumping on every switch to the tab; now the list keeps the request to itself.
            KeepScrollIntoViewInside(fontList);
            fontList.Loaded += (s, e) =>
            {
                if (fontList.SelectedItem != null) fontList.ScrollIntoView(fontList.SelectedItem);
            };

            // ---- Chat font picker (same list, no monospace filter and no warning) ----
            void ApplyChatPreviewFont(string face)
            {
                try { chatFontPreview.FontFamily = new FontFamily(face + ", Segoe UI"); }
                catch { chatFontPreview.FontFamily = new FontFamily("Segoe UI"); }
            }

            foreach (string face in installedFonts)
            {
                var item = new ListBoxItem
                {
                    Content = new TextBlock
                    {
                        Text = face,
                        FontFamily = new FontFamily(face + ", Segoe UI")
                    },
                    Tag = face,
                    Foreground = themeFg,
                    Background = Brushes.Transparent
                };
                chatFontList.Items.Add(item);
                if (string.Equals(face, chosenChatFont, StringComparison.OrdinalIgnoreCase))
                {
                    item.IsSelected = true;
                }
            }
            ApplyChatPreviewFont(chosenChatFont);

            chatFontList.SelectionChanged += (s, e) =>
            {
                if (chatFontList.SelectedItem is ListBoxItem li && li.Tag is string face)
                {
                    chosenChatFont = face;
                    ApplyChatPreviewFont(face);
                }
            };

            void RefreshChatFontFilter()
            {
                string q = chatFontSearchBox.Text?.Trim() ?? string.Empty;
                foreach (ListBoxItem li in chatFontList.Items)
                {
                    string face = li.Tag as string;
                    bool matchesSearch = q.Length == 0 ||
                        face?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                    li.Visibility = matchesSearch ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            chatFontSearchBox.TextChanged += (s, e) => RefreshChatFontFilter();

            KeepScrollIntoViewInside(chatFontList);
            chatFontList.Loaded += (s, e) =>
            {
                if (chatFontList.SelectedItem != null) chatFontList.ScrollIntoView(chatFontList.SelectedItem);
            };

            // ---- Console font size ----
            terminalTypeSection.Children.Add(MakeSectionHeader(L("Console font size"), themeFg));
            terminalTypeSection.Children.Add(new TextBlock
            {
                Text = L("Font size (in points) of the embedded terminal. \"Default\" keeps the terminal's own " +
                       "sizing. In Command Prompt, Ctrl+Scroll over the terminal updates this size " +
                       "automatically, so the zoom you settle on is kept for the next session. In Windows " +
                       "Terminal, Ctrl+Scroll only lasts for the current session — set the size here."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 4)
            });
            var consoleFontSizeCombo = MakeThemedComboBox(comboRes, themeFg);
            consoleFontSizeCombo.Width = 110;
            consoleFontSizeCombo.HorizontalAlignment = HorizontalAlignment.Left;
            consoleFontSizeCombo.Margin = new Thickness(4, 0, 0, 4);
            {
                var defaultItem = new ComboBoxItem { Content = L("Default"), Tag = 0 };
                if (comboRes["cbi"] is Style cbiStyle) defaultItem.Style = cbiStyle;
                if (origConsoleFontSize <= 0) defaultItem.IsSelected = true;
                consoleFontSizeCombo.Items.Add(defaultItem);
                for (int pt = ConsoleFontSizeMinPt; pt <= ConsoleFontSizeMaxPt; pt++)
                {
                    var item = new ComboBoxItem { Content = pt + " pt", Tag = pt };
                    if (comboRes["cbi"] is Style cbiStyle2) item.Style = cbiStyle2;
                    if (pt == origConsoleFontSize) item.IsSelected = true;
                    consoleFontSizeCombo.Items.Add(item);
                }
            }
            terminalTypeSection.Children.Add(consoleFontSizeCombo);

            terminalTypeSection.Children.Add(MakeSectionHeader(L("Encoding"), themeFg));

            var keepCodePageCheck = MakeCheckBox(
                L("Keep the terminal on its launch code page (UTF-8)"),
                L("The console's code page is shared with every process the agent starts. A command that changes it - " +
                "PowerShell's [Console]::OutputEncoding, a chcp inside a shell command, some .NET CLI tools - leaves it " +
                "changed after it exits, and from then on the terminal renders mojibake until it is restarted.\n\n" +
                "While this is on, the code page is put back as soon as the drift is noticed. Turn it off if an agent " +
                "workflow deliberately switches the console to a different code page and needs it to stay there."),
                _settings.KeepTerminalCodePage, themeFg);
            terminalTypeSection.Children.Add(keepCodePageCheck);

            // "Disable clipboard" relies on simulated keystrokes that only conhost (Command Prompt)
            // accepts, so the toggle is enabled only while Command Prompt is selected. Keep it in sync
            // with the terminal-type radios live, and uncheck it when switching to Windows Terminal so
            // an unavailable setting can't be saved as enabled. (The checkbox lives on the Prompt tab.)
            void SyncDisableClipboardAvailability()
            {
                bool cmdSelected = cmdRadio.IsChecked == true;
                disableClipboardCheck.IsEnabled = cmdSelected;
                disableClipboardCheck.Opacity = cmdSelected ? 1.0 : 0.5;
                disableClipboardWtHint.Visibility = cmdSelected ? Visibility.Collapsed : Visibility.Visible;
                if (!cmdSelected)
                {
                    disableClipboardCheck.IsChecked = false;
                }
            }
            cmdRadio.Checked += (s, e) => SyncDisableClipboardAvailability();
            wtRadio.Checked += (s, e) => SyncDisableClipboardAvailability();
            SyncDisableClipboardAvailability();

            // "On Agent Finish" works under Windows Terminal (ConPTY console-buffer read, UIA
            // fallback), so its options stay enabled for both terminal types. Under Windows
            // Terminal an informational hint is shown. Kept in sync with the terminal-type radios live.
            void SyncAgentFinishAvailability()
            {
                bool cmdSelected = cmdRadio.IsChecked == true;
                afWtHint.Visibility = cmdSelected ? Visibility.Collapsed : Visibility.Visible;
            }
            cmdRadio.Checked += (s, e) => SyncAgentFinishAvailability();
            wtRadio.Checked += (s, e) => SyncAgentFinishAvailability();
            SyncAgentFinishAvailability();

            // ====================== Appearance tab (theme) ======================
            // The language of the whole extension opens it; it used to sit on the former Layout tab.
            int appearanceTabIndex = tabs.Items.Count;
            var themeStack = AddTab(L("Appearance"));
            themeStack.Children.Add(languageSection);

            themeStack.Children.Add(MakeSectionHeader(L("Theme"), themeFg));
            var autoRadio = MakeRadioButton(L("Automatic (follow Visual Studio theme)"),
                origThemePref == ThemePreference.Automatic, themeFg, "themePref");
            var darkRadio = MakeRadioButton(L("Dark"),
                origThemePref == ThemePreference.Dark, themeFg, "themePref");
            var lightRadio = MakeRadioButton(L("Light"),
                origThemePref == ThemePreference.Light, themeFg, "themePref");
            var customRadio = MakeRadioButton(L("Custom background color"),
                origThemePref == ThemePreference.Custom, themeFg, "themePref");
            themeStack.Children.Add(autoRadio);
            themeStack.Children.Add(darkRadio);
            themeStack.Children.Add(lightRadio);
            themeStack.Children.Add(customRadio);

            // Custom color row: hex text box + live swatch + "Pick..." button.
            // Initialized from the saved custom color (#RRGGBB).
            int initialCustomArgb = origCustomColorArgb == 0 ? unchecked((int)0xFFF4ECFF) : origCustomColorArgb;
            var initialCustom = System.Drawing.Color.FromArgb(initialCustomArgb);

            var customRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(24, 2, 0, 4)
            };

            var swatch = new Border
            {
                Width = 26,
                Height = 22,
                BorderThickness = new Thickness(1),
                BorderBrush = themeFg,
                Background = new SolidColorBrush(Color.FromRgb(initialCustom.R, initialCustom.G, initialCustom.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };

            var hexBox = new TextBox
            {
                Text = $"#{initialCustom.R:X2}{initialCustom.G:X2}{initialCustom.B:X2}",
                Width = 90,
                Height = 24,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg,
                VerticalAlignment = VerticalAlignment.Center
            };

            var pickButton = new Button
            {
                Content = L("Pick..."),
                Height = 24,
                MinWidth = 64,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(10, 0, 10, 0)
            };
            if (GetDialogButtonStyle() is Style pbStyle) pickButton.Style = pbStyle;

            // Try to parse the hex box (#RGB or #RRGGBB). Returns null when invalid.
            System.Drawing.Color? ParseHex(string s)
            {
                if (string.IsNullOrWhiteSpace(s)) return null;
                s = s.Trim().TrimStart('#');
                if (s.Length == 3)
                    s = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
                if (s.Length != 6) return null;
                if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out int rgb))
                    return null;
                return System.Drawing.Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            }

            void UpdateSwatchFromHex()
            {
                var c = ParseHex(hexBox.Text);
                if (c.HasValue)
                    swatch.Background = new SolidColorBrush(Color.FromRgb(c.Value.R, c.Value.G, c.Value.B));
            }
            hexBox.TextChanged += (s, ea) => UpdateSwatchFromHex();

            pickButton.Click += (s, ea) =>
            {
                var current = ParseHex(hexBox.Text) ?? initialCustom;
                using (var cd = new System.Windows.Forms.ColorDialog
                {
                    FullOpen = true,
                    Color = current
                })
                {
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        hexBox.Text = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        customRadio.IsChecked = true;
                    }
                }
            };

            customRow.Children.Add(swatch);
            customRow.Children.Add(hexBox);
            customRow.Children.Add(pickButton);
            themeStack.Children.Add(customRow);

            var matchClaudeThemeCheck = MakeCheckBox(
                L("Match Claude Code's theme to the terminal background"),
                L("Claude Code colors its text from its own theme (/theme), not from the terminal it runs in. A light " +
                "Claude Code theme inside a dark terminal, or the reverse, makes some text unreadable - for example " +
                "the question of a multiple-choice prompt.\n\n" +
                "While this is on, Claude Code is started in the embedded terminal with the dark or light theme that " +
                "suits the background whenever its own theme does not; a daltonized or ANSI theme keeps its variant. " +
                "This applies to that launch only - Claude Code's settings file is not changed. Skipped when the extra " +
                "launch arguments already contain --settings."),
                origMatchClaudeTheme, themeFg);
            matchClaudeThemeCheck.Margin = new Thickness(4, 10, 0, 0);
            themeStack.Children.Add(matchClaudeThemeCheck);

            var skipPromptCheck = MakeCheckBox(
                L("Don't ask to restart the AI agent when the theme changes"),
                L("Suppresses the \"Theme changed. Restart the AI code agent?\" pop-up. Useful when Visual Studio automatically switches themes (for example, the debugging theme triggered by F5)."),
                origSkipThemePrompt, themeFg);
            skipPromptCheck.Margin = new Thickness(4, 10, 0, 0);
            themeStack.Children.Add(skipPromptCheck);

            // Native Color Schema: default accent color for native mode chat sessions that have no
            // color of their own. Empty text = built-in blue.
            themeStack.Children.Add(MakeSectionHeader(L("Native Color Schema"), themeFg));
            themeStack.Children.Add(new TextBlock
            {
                Text = L("Default color for native mode sessions. A color picked for a single session (palette button in the chat) still wins."),
                Foreground = themeFg,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 4)
            });

            const string builtInNativeColor = "#1C8AE0"; // matches ChatAccentBrush's XAML default
            string initialNativeHex = string.IsNullOrEmpty(origDefaultNativeColor) ? builtInNativeColor : origDefaultNativeColor;
            var initialNative = ParseHex(initialNativeHex) ?? ParseHex(builtInNativeColor).Value;

            var nativeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(4, 2, 0, 4)
            };

            var nativeSwatch = new Border
            {
                Width = 26,
                Height = 22,
                BorderThickness = new Thickness(1),
                BorderBrush = themeFg,
                Background = new SolidColorBrush(Color.FromRgb(initialNative.R, initialNative.G, initialNative.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };

            var nativeHexBox = new TextBox
            {
                Text = $"#{initialNative.R:X2}{initialNative.G:X2}{initialNative.B:X2}",
                Width = 90,
                Height = 24,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg,
                VerticalAlignment = VerticalAlignment.Center
            };
            nativeHexBox.TextChanged += (s, ea) =>
            {
                var c = ParseHex(nativeHexBox.Text);
                if (c.HasValue)
                    nativeSwatch.Background = new SolidColorBrush(Color.FromRgb(c.Value.R, c.Value.G, c.Value.B));
            };

            var nativePickButton = new Button
            {
                Content = L("Pick..."),
                Height = 24,
                MinWidth = 64,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(10, 0, 10, 0)
            };
            if (GetDialogButtonStyle() is Style npStyle) nativePickButton.Style = npStyle;
            nativePickButton.Click += (s, ea) =>
            {
                using (var cd = new System.Windows.Forms.ColorDialog
                {
                    FullOpen = true,
                    Color = ParseHex(nativeHexBox.Text) ?? initialNative
                })
                {
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        nativeHexBox.Text = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                    }
                }
            };

            var nativeResetButton = new Button
            {
                Content = L("Reset"),
                Height = 24,
                MinWidth = 64,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(10, 0, 10, 0)
            };
            if (GetDialogButtonStyle() is Style nrStyle) nativeResetButton.Style = nrStyle;
            nativeResetButton.Click += (s, ea) => nativeHexBox.Text = builtInNativeColor;

            nativeRow.Children.Add(nativeSwatch);
            nativeRow.Children.Add(nativeHexBox);
            nativeRow.Children.Add(nativePickButton);
            nativeRow.Children.Add(nativeResetButton);
            themeStack.Children.Add(nativeRow);

            // ========================= Toolbar tab =========================
            var toolbarStack = AddTab(L("Toolbar"));
            var toolbarTab = BuildToolbarButtonsTabContent(toolbarStack, themeFg, dialog, nativeModeCheck);
            var toolbarButtonChecks = toolbarTab.Checks;
            var toolbarRowsPanel = toolbarTab.RowsPanel;

            // The subagent count shows next to the toolbar buttons (and in the chat composer), in both
            // modes, so it lives here rather than on a mode's tab.
            toolbarStack.Children.Add(subagentSection);

            // Toolbar comes before Appearance in the tab strip; it is built after it only because the
            // Appearance tab's code comes first in this method.
            object toolbarTabItem = tabs.Items[tabs.Items.Count - 1];
            tabs.Items.Remove(toolbarTabItem);
            tabs.Items.Insert(appearanceTabIndex, toolbarTabItem);

            // ========================= CLI Paths tab =========================
            var cliPathsStack = AddTab(L("CLI Paths"));
            var cliPathEditors = BuildCliPathsTabContent(cliPathsStack, themeBg, themeFg);
            cliPathsStack.Children.Add(new Border { Height = 12 });
            var launchArgEditors = BuildLaunchArgumentsSectionContent(cliPathsStack, themeBg, themeFg);

            // ========================= Backup tab (last) =========================
            // Loading a file replaces everything, so it closes this dialog without applying its
            // controls (they still show the old values) and runs the import once it's gone.
            var backupStack = AddTab(L("Backup"));
            Newtonsoft.Json.Linq.JObject pendingImport = null;
            BuildSettingsBackupTabContent(backupStack, themeBg, themeFg, imported =>
            {
                pendingImport = imported;
                dialog.DialogResult = false;
            });

            // ---- Button row ----
            var buttonPanel = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            buttonPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttonPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            buttonPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(buttonPanel, 2);

            Style buttonStyle = GetDialogButtonStyle();

            var resetButton = new Button
            {
                Content = L("Reset to Defaults"),
                Height = 32,
                MinWidth = 140,
                Padding = new Thickness(18, 0, 18, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(resetButton, 0);

            var okCancelPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(okCancelPanel, 2);

            var okButton = new Button
            {
                Content = "OK",
                Width = 90,
                Height = 32,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            var cancelButton = new Button
            {
                Content = L("Cancel"),
                Width = 90,
                Height = 32,
                IsCancel = true
            };
            if (buttonStyle != null)
            {
                okButton.Style = buttonStyle;
                cancelButton.Style = buttonStyle;
                resetButton.Style = buttonStyle;
            }
            else
            {
                okButton.Background = themeBg; okButton.Foreground = themeFg; okButton.BorderBrush = themeFg;
                cancelButton.Background = themeBg; cancelButton.Foreground = themeFg; cancelButton.BorderBrush = themeFg;
                resetButton.Background = themeBg; resetButton.Foreground = themeFg; resetButton.BorderBrush = themeFg;
            }
            okButton.Click += (s, ea) =>
            {
                // Warn (and keep the dialog open) if a native CLI path doesn't exist on disk.
                if (!ConfirmCliPathsBeforeClose(cliPathEditors)) return;
                dialog.DialogResult = true;
            };

            // Reset to Defaults: restore every control on this dialog to its default value.
            // Nothing is persisted until the user confirms with OK.
            void SelectComboByTag(ComboBox combo, int tagValue)
            {
                foreach (var obj in combo.Items)
                {
                    if (obj is ComboBoxItem ci && ci.Tag is int t && t == tagValue)
                    {
                        ci.IsSelected = true;
                        return;
                    }
                }
            }
            resetButton.Click += (s, ea) =>
            {
                if (MessageBox.Show(
                        L("Reset all settings shown here to their defaults?"),
                        L("Reset to Defaults"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;

                sendEnterRadio.IsChecked = true;          // Send with Enter
                largeAsFileCheck.IsChecked = false;
                disableClipboardCheck.IsChecked = false;
                sendSelectionRefOnlyCheck.IsChecked = false;
                atMentionEnabledCheck.IsChecked = true;
                atFileTypesBox.Text = string.Empty;
                atExcludedFoldersBox.Text = string.Empty;
                autoOpenCheck.IsChecked = false;
                pendingReviewCheck.IsChecked = false;
                SelectComboByTag(fontSizeCombo, 12);
                topRadio.IsChecked = true;                // Top layout
                cmdRadio.IsChecked = true;                // Command Prompt
                autoRadio.IsChecked = true;               // Automatic theme
                hexBox.Text = "#F4ECFF";                  // default custom color
                skipPromptCheck.IsChecked = false;
                showBarsCheck.IsChecked = true;
                autoRefreshCheck.IsChecked = false;       // Off
                showSubagentCountCheck.IsChecked = false;
                agentFinishEditor?.Reset();               // Off for this solution

                // CLI Paths tab: default is no custom path (use detection) for every provider,
                // and no extra launch arguments.
                foreach (var tb in cliPathEditors.Values)
                    tb.Text = "";
                foreach (var tb in launchArgEditors.Values)
                    tb.Text = "";

                // Toolbar tab: default promotes Restart and Session History (🕘) to buttons and shows ☰,
                // in default order. ⚡ keeps showing whether a custom command exists, ⚙ stays checked.
                foreach (var kv in toolbarButtonChecks)
                {
                    if (kv.Key == ToolbarButton.CustomCommands || kv.Key == ToolbarButton.Settings) continue;
                    kv.Value.IsChecked = kv.Key == ToolbarButton.RestartAgent ||
                                         kv.Key == ToolbarButton.SessionHistory ||
                                         kv.Key == ToolbarButton.ToolsMenu;
                }
                for (int i = DefaultToolbarButtonOrder.Length - 1; i >= 0; i--)
                {
                    var id = DefaultToolbarButtonOrder[i];
                    var row = toolbarRowsPanel.Children.OfType<Border>()
                        .FirstOrDefault(b => b.Tag is ToolbarButton tb && tb == id);
                    if (row != null)
                    {
                        toolbarRowsPanel.Children.Remove(row);
                        toolbarRowsPanel.Children.Insert(0, row);
                    }
                }
            };

            okCancelPanel.Children.Add(okButton);
            okCancelPanel.Children.Add(cancelButton);
            buttonPanel.Children.Add(resetButton);
            buttonPanel.Children.Add(okCancelPanel);
            rootGrid.Children.Add(buttonPanel);

            dialog.Content = rootGrid;

            if (dialog.ShowDialog() != true)
            {
                // Cancel - no changes applied (a confirmed "Load All Settings" also lands here)
                if (languagePreviewed)
                {
                    // Back to the saved language, everywhere the preview reached.
                    ApplyChatLanguage();
                    RefreshChatLanguage();
                }

                if (pendingImport != null)
                {
                    await ApplyImportedConfigurationAsync(pendingImport);
                }
                else if (installCavemanWsl.HasValue)
                {
                    await InstallCavemanAsync(installCavemanWsl.Value);
                }
                else if (installOpenPetsRequested)
                {
                    await InstallOpenPetsAsync();
                }
                return;
            }

            // ---- Collect new values ----
            bool newSendWithEnter     = sendEnterRadio.IsChecked == true;
            bool newSendWithCtrlEnter = sendCtrlEnterRadio.IsChecked == true;
            bool newSendLargeAsFile = largeAsFileCheck.IsChecked == true;
            bool newDisableClipboardSend = disableClipboardCheck.IsChecked == true;
            bool newSendSelectionRefOnly = sendSelectionRefOnlyCheck.IsChecked == true;
            bool newKeepLastPromptVisible = keepLastPromptCheck.IsChecked == true;
            bool newAutoSendBuildErrors = autoSendBuildErrorsCheck.IsChecked == true;
            bool newAutoSendRuntimeErrors = autoSendRuntimeErrorsCheck.IsChecked == true;
            bool newAutoOpenChanges = autoOpenCheck.IsChecked == true;
            bool newPendingReview = pendingReviewCheck.IsChecked == true;

            // Turning review tracking off discards the pending list, so ask first when something is on it.
            if (origPendingReview && !newPendingReview)
            {
                int pendingCount = await GetPendingReviewCountAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (pendingCount > 0 && !ConfirmPendingReviewAction(
                        ClaudeCodeVS.Diff.PendingReviewMessages.BuildTurnOffQuestion(pendingCount),
                        L("Track Agent Changes for Review"),
                        defaultNo: true))
                {
                    newPendingReview = true;
                }
            }

            bool newAutoGitPull = autoGitPullCheck.IsChecked == true;
            bool newAutoTfvcCheckout = autoTfvcCheckoutCheck.IsChecked == true;
            int newFontSize = (fontSizeCombo.SelectedItem as ComboBoxItem)?.Tag is int fs ? fs : origFontSize;
            // Map the selected position back to orientation + invert.
            bool newVertical = leftRadio.IsChecked == true || rightRadio.IsChecked == true;
            bool newInvertLayout = bottomRadio.IsChecked == true || rightRadio.IsChecked == true;
            LayoutOrientation newOrientation = newVertical
                ? LayoutOrientation.Vertical
                : LayoutOrientation.Horizontal;
            bool newHidePromptPanel = hidePromptPanelCheck.IsChecked == true;
            bool newAutoHidePromptInNative = autoHidePromptInNativeCheck.IsChecked == true;
            bool newAutoHidePanelInNative = autoHidePanelInNativeCheck.IsChecked == true;
            bool newUseNativeMode = nativeModeCheck.IsChecked == true;
            bool newToolbarRightAligned = toolbarRightAlignCheck.IsChecked == true;
            bool newKeepTerminalCodePage = keepCodePageCheck.IsChecked == true;
            // Native mode launches no console at all, so the terminal type is pinned rather than left
            // pointing at a Windows Terminal that would never be started (and never be validated).
            TerminalType newTerminalType = !newUseNativeMode && wtRadio.IsChecked == true
                ? TerminalType.WindowsTerminal
                : TerminalType.CommandPrompt;
            string newChatFont = string.IsNullOrWhiteSpace(chosenChatFont) ? "Segoe UI" : chosenChatFont.Trim();
            double newChatFontSize = (chatFontSizeCombo.SelectedItem as ComboBoxItem)?.Tag is int chatPt
                ? chatPt
                : origChatFontSize;
            string newConsoleFont = string.IsNullOrWhiteSpace(chosenFont)
                ? "Cascadia Mono" : chosenFont.Trim();
            int newConsoleFontSize = (consoleFontSizeCombo.SelectedItem as ComboBoxItem)?.Tag is int cfs ? cfs : origConsoleFontSize;
            ThemePreference newThemePref =
                darkRadio.IsChecked   == true ? ThemePreference.Dark   :
                lightRadio.IsChecked  == true ? ThemePreference.Light  :
                customRadio.IsChecked == true ? ThemePreference.Custom :
                                                ThemePreference.Automatic;

            // Parse the custom hex; fall back to the original color if invalid.
            int newCustomColorArgb = origCustomColorArgb == 0 ? unchecked((int)0xFFF4ECFF) : origCustomColorArgb;
            {
                var parsed = ParseHex(hexBox.Text);
                if (parsed.HasValue)
                    newCustomColorArgb = parsed.Value.ToArgb();
                else if (newThemePref == ThemePreference.Custom)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(
                        L("The custom background color is not a valid hex value (use #RRGGBB, e.g. #F4ECFF).\n\n" +
                        "Keeping the previous color."),
                        L("Invalid Color"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            bool newSkipThemePrompt = skipPromptCheck.IsChecked == true;
            bool newMatchClaudeTheme = matchClaudeThemeCheck.IsChecked == true;

            // Invalid hex keeps the previous default; the built-in blue is stored as empty.
            string newDefaultNativeColor = origDefaultNativeColor;
            {
                var parsedNative = ParseHex(nativeHexBox.Text);
                if (parsedNative.HasValue)
                {
                    string hex = $"#{parsedNative.Value.R:X2}{parsedNative.Value.G:X2}{parsedNative.Value.B:X2}";
                    newDefaultNativeColor = string.Equals(hex, builtInNativeColor, StringComparison.OrdinalIgnoreCase)
                        ? string.Empty
                        : hex;
                }
            }
            bool newShowInlineBars = showBarsCheck.IsChecked == true;
            bool newShowSubagentCount = showSubagentCountCheck.IsChecked == true;
            int newAutoRefresh = autoRefreshCheck.IsChecked == true ? 60 : 0;
            var newToolbarOrder = ReadToolbarRowOrder(toolbarRowsPanel);
            var (newVisibleToolbarButtons, newShowToolsMenu) = ResolveToolbarSelection(newToolbarOrder,
                toolbarButtonChecks.ToDictionary(kv => kv.Key, kv => kv.Value.IsChecked == true));

            // ---- Validate Windows Terminal availability before persisting ----
            // Skipped under native mode: the block above already pinned the type to Command Prompt.
            if (!newUseNativeMode &&
                newTerminalType == TerminalType.WindowsTerminal &&
                newTerminalType != origTerminalType)
            {
                bool wtAvailable = await IsWindowsTerminalAvailableAsync();
                if (!wtAvailable)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(
                        L("Windows Terminal (wt.exe) was not found in PATH.\n\n" +
                        "To install, open Command Prompt as Administrator and run:\n\n" +
                        "    winget install --id Microsoft.WindowsTerminal -e\n\n" +
                        "After installing, restart Visual Studio and try again.\n\n" +
                        "Reverting Terminal Type to Command Prompt."),
                        L("Windows Terminal Not Found"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    newTerminalType = TerminalType.CommandPrompt;
                }
            }

            // ---- Apply settings ----
            _settings.SendWithEnter           = newSendWithEnter;
            _settings.SendWithCtrlEnter       = newSendWithCtrlEnter;
            _settings.SendButtonInToolbar     = sendButtonInToolbarCheck.IsChecked == true;
            _settings.SendLargePromptsAsFile  = newSendLargeAsFile;
            _settings.DisableClipboardSend    = newDisableClipboardSend;
            _settings.SendSelectionReferenceOnly = newSendSelectionRefOnly;
            _settings.KeepLastPromptVisible   = newKeepLastPromptVisible;
            _settings.PromptSuggestionsEnabled = promptSuggestionsCheck.IsChecked == true;
            RefreshLastPromptHints();
            _settings.AutoBulletPromptLists   = autoBulletCheck.IsChecked == true;
            _settings.AtMentionEnabled =atMentionEnabledCheck.IsChecked == true;
            _settings.AtMentionFileTypes = (atFileTypesBox.Text ?? string.Empty).Trim();
            _settings.AtMentionExcludedFolders = (atExcludedFoldersBox.Text ?? string.Empty).Trim();
            _settings.AutoSendBuildErrorsToAgent = newAutoSendBuildErrors;
            _settings.AutoSendRuntimeErrorsToAgent = newAutoSendRuntimeErrors;
            _settings.AutoOpenChangesOnPrompt = newAutoOpenChanges;
            _settings.PendingReviewEnabled    = newPendingReview;
            _settings.AutoGitPullBeforePrompt = newAutoGitPull;
            _settings.AutoTfvcCheckout        = newAutoTfvcCheckout;
            _settings.InvertLayout            = newInvertLayout;
            _settings.SelectedLayoutOrientation = newOrientation;
            _settings.HidePromptPanel         = newHidePromptPanel;
            _settings.AutoHidePromptInNativeMode = newAutoHidePromptInNative;
            _settings.AutoHidePanelInNativeMode = newAutoHidePanelInNative;
            _settings.ChatTabsInOneWindow = chatTabsInOneWindowCheck.IsChecked == true;
            _settings.SelectedTerminalType    = newTerminalType;
            _settings.UseNativeMode           = newUseNativeMode;

            // Turned off: forget the remembered tabs, so turning it back on never reopens a stale list.
            _settings.ReopenChatTabsWithSolution = reopenChatTabsCheck.IsChecked == true;
            if (!_settings.ReopenChatTabsWithSolution)
            {
                _settings.WorkspaceChatTabs?.Clear();
            }
            _settings.ToolbarButtonsRightAligned = newToolbarRightAligned;
            _settings.ConsoleFontFaceName     = newConsoleFont;
            _settings.ConsoleFontSizePt       = newConsoleFontSize;
            _settings.KeepTerminalCodePage    = newKeepTerminalCodePage;
            _settings.NativeChatFontFaceName  = newChatFont;
            _settings.NativeChatFontSizePt    = newChatFontSize;

            // The chat is a WPF control, so a font change is live — no relaunch, unlike the console.
            ApplyChatAppearance();

            // On Agent Finish (first tab) for the open solution. Saved before the native-mode block
            // below so a native-mode switch in the same OK also pins its idle window.
            agentFinishEditor?.Save();

            // With native mode on there is no console to watch: the agent reports the end of a turn, so
            // the idle window drops to its minimum instead of sitting at a value that no longer applies.
            if (newUseNativeMode)
            {
                if (_settings.AgentFinish != null) _settings.AgentFinish.IdleSeconds = 1;

                if (_settings.ProjectAgentFinish != null)
                {
                    foreach (var projectFinish in _settings.ProjectAgentFinish.Values)
                    {
                        if (projectFinish != null) projectFinish.IdleSeconds = 1;
                    }
                }
            }
            _settings.SelectedThemePreference = newThemePref;
            _settings.CustomThemeColorArgb    = newCustomColorArgb;
            _settings.SkipThemeRestartPrompt  = newSkipThemePrompt;
            _settings.MatchClaudeThemeToTerminal = newMatchClaudeTheme;
            _settings.DefaultNativeSessionColor = newDefaultNativeColor;
            _settings.ShowInlineUsageBars    = newShowInlineBars;
            _settings.ShowSubagentCount      = newShowSubagentCount;

            // Chat tab captions only need a refresh; a new AI/title choice applies from the next chat.
            ChatIconStyle newChatIconStyle = modernIconsRadio.IsChecked == true ? ChatIconStyle.Modern : ChatIconStyle.Classic;
            ChatWorkingTabIcon newWorkingTabIcon = (workingIconCombo.SelectedItem as ComboBoxItem)?.Tag is ChatWorkingTabIcon pickedIcon
                ? pickedIcon
                : _settings.ChatWorkingTabIcon;
            bool chatIconStyleChanged = newChatIconStyle != _settings.ChatIconStyle;
            bool chatTabCaptionsChanged = (showChatTabStatusCheck.IsChecked == true) != _settings.ShowChatTabStatus
                                          || (autoTitleCheck.IsChecked == true) != _settings.AutoTitleChatTabs
                                          || chatIconStyleChanged
                                          || newWorkingTabIcon != _settings.ChatWorkingTabIcon;
            _settings.ShowChatTabStatus       = showChatTabStatusCheck.IsChecked == true;
            _settings.KeepFocusWhenChatNeedsInput = keepFocusWhenChatNeedsInputCheck.IsChecked == true;
            _settings.AutoTitleChatTabs       = autoTitleCheck.IsChecked == true;
            _settings.AutoTitleChatTabsWithAi = autoTitleAiCheck.IsChecked == true;
            _settings.ShowChatTokenCounts     = showTokenCountsCheck.IsChecked == true;
            _settings.ExpandFailedToolCalls   = expandFailedToolsCheck.IsChecked == true;
            _settings.ShowRunningSubagents    = showRunningSubagentsCheck.IsChecked == true;
            _settings.ReturnToPlanModeAfterPlan = returnToPlanModeCheck.IsChecked == true;
            _settings.AutoApproveToolsWhenSkippingPermissions = autoApproveToolsCheck.IsChecked == true;
            if ((thinkingCombo.SelectedItem as ComboBoxItem)?.Tag is ChatThinkingDisplay thinkingDisplay)
            {
                _settings.ChatThinkingDisplay = thinkingDisplay;
            }
            if ((welcomeContentCombo.SelectedItem as ComboBoxItem)?.Tag is WelcomeCardContent welcomeContent &&
                welcomeContent != _settings.WelcomeCardContent)
            {
                _settings.WelcomeCardContent = welcomeContent;
                RefreshOpenWelcomeCards();
            }
            _settings.PlainChatWorkingStatus  = plainWorkingStatusCheck.IsChecked == true;
            UI.ChatTranscriptView.PlainWorkingStatus = _settings.PlainChatWorkingStatus;
            _settings.HighlightChatCodeBlocks = highlightCodeBlocksCheck.IsChecked == true;
            UI.CodeHighlighting.Enabled = _settings.HighlightChatCodeBlocks; // open code blocks follow at once
            if (_settings.ShowVoiceTypingButton != (voiceTypingCheck.IsChecked == true))
            {
                _settings.ShowVoiceTypingButton = voiceTypingCheck.IsChecked == true;
                UI.ChatTranscriptView.ShowVoiceTypingButton = _settings.ShowVoiceTypingButton;
                RefreshVoiceTypingButtons();
            }
            _settings.ChatLinkExternalFileTypes = (externalLinkTypesBox.Text ?? string.Empty).Trim();

            // Open chats switch at once: their XAML captions follow on their own, the rest is redone here.
            string newChatLanguage = (chatLanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? origChatLanguage;
            if (!string.Equals(newChatLanguage, origChatLanguage, StringComparison.OrdinalIgnoreCase))
            {
                _settings.ChatLanguage = newChatLanguage;
                ApplyChatLanguage();
                RefreshChatLanguage();
            }
            _settings.ChatIconStyle           = newChatIconStyle;
            _settings.ChatWorkingTabIcon      = newWorkingTabIcon;
            bool compactToolbarChanged = (compactToolbarCheck.IsChecked == true) != _settings.CompactChatToolbar;
            _settings.CompactChatToolbar = compactToolbarCheck.IsChecked == true;
            if (chatIconStyleChanged || compactToolbarChanged)
            {
                ApplyChatIconStyle();
            }
            if (chatIconStyleChanged)
            {
                RefreshAllAttachmentChips();
            }
            _settings.UsageAutoRefreshSeconds = newAutoRefresh;
            _settings.PromptFontSize          = newFontSize;
            bool origShowToolsMenu = _settings.ShowToolsMenuButton;
            _settings.VisibleToolbarButtons   = newVisibleToolbarButtons;
            _settings.ToolbarButtonOrder      = newToolbarOrder;
            _settings.ShowToolsMenuButton     = newShowToolsMenu;
            // The Toolbar tab now holds the user's own choice about Session History (🕘), so the one-time
            // promotion of v280.0 must never run over it (see MigrateSessionHistoryButton).
            _settings.SessionHistoryButtonMigrated = true;

            // Apply order changes to the live controls, then swap features between buttons and the
            // ☰ Tools dropdown.
            bool toolbarOrderChanged = !newToolbarOrder.SequenceEqual(origToolbarOrder);
            bool toolbarVisibleChanged = !newVisibleToolbarButtons.OrderBy(b => b).SequenceEqual(origVisibleToolbarButtons.OrderBy(b => b)) ||
                                         newShowToolsMenu != origShowToolsMenu;
            if (toolbarOrderChanged)
            {
                ReorderToolbarControls();
            }
            bool toolbarAlignmentChanged = newToolbarRightAligned != origToolbarRightAligned;
            if (toolbarOrderChanged || toolbarVisibleChanged || toolbarAlignmentChanged)
            {
                RefreshToolbarLayout();
            }

            // Custom CLI executable paths (CLI Paths tab). Mutates _settings.CustomExecutablePaths
            // and returns the providers whose path actually changed.
            var changedCliProviders = ApplyCliPathChanges(cliPathEditors);
            bool cliPathsChanged = changedCliProviders.Count > 0;
            // Only the active provider's path change warrants relaunching the terminal.
            bool activeCliPathChanged = changedCliProviders.Contains(_settings.SelectedProvider);

            // Extra launch arguments (same tab). Applies to the embedded terminal and native mode
            // alike, so any change to the active provider's arguments warrants a relaunch.
            var changedLaunchArgProviders = ApplyLaunchArgumentsChanges(launchArgEditors);
            bool activeLaunchArgsChanged = changedLaunchArgProviders.Contains(_settings.SelectedProvider);

            // Send button visibility tied to SendWithEnter. Suppressed while the chat has its own tab —
            // that button lives next to the now-hidden panel prompt box and has nothing to act on.
            if (!IsChatDetachedToOwnTab)
            {
                SendPromptButton.Visibility = ShouldShowSendButton
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            ApplySendButtonPlacement();
            ApplyChatSendKeySettings();

            // Apply prompt font size immediately
            if (PromptTextBox != null) PromptTextBox.FontSize = newFontSize;

            if (newPendingReview != origPendingReview)
            {
                OnPendingReviewSettingChanged();
            }

            // Layout change (position and/or orientation)
            if (newInvertLayout != origInvertLayout || newOrientation != origOrientation)
            {
                ApplyLayoutSettingsChange();
            }

            // Hide/show the prompt input box
            if (newHidePromptPanel != origHidePromptPanel || newAutoHidePromptInNative != origAutoHidePromptInNative)
            {
                ApplyPromptPanelHiddenState();
            }

            if (newAutoHidePanelInNative != origAutoHidePanelInNative)
            {
                if (newAutoHidePanelInNative)
                {
                    HidePanelIfChatInOwnTab();
                }
                else
                {
                    RestoreAutoHiddenPanel();
                }
            }

            // Theme change: re-paint panel and inline bars immediately.
            // A custom-color edit (same Custom preference, different color) also counts.
            bool themeChanged = newThemePref != origThemePref
                || (newThemePref == ThemePreference.Custom && newCustomColorArgb != origCustomColorArgb);
            if (themeChanged)
            {
                UpdateTerminalTheme();
                UpdateInlineUsageBarColors();
            }

            if (!string.Equals(newDefaultNativeColor, origDefaultNativeColor, StringComparison.OrdinalIgnoreCase))
            {
                RefreshNativeSessionColors();
            }

            if (newShowSubagentCount != origShowSubagentCount)
            {
                RefreshSubagentCountMonitor();
            }

            if (chatTabCaptionsChanged)
            {
                RefreshAllChatTabCaptions();
            }

            // Usage settings change: refresh inline bars visibility and auto-refresh cadence
            if (newShowInlineBars != origShowInlineBars || newAutoRefresh != origAutoRefresh)
            {
                try
                {
                    UpdateInlineUsagePanelVisibility();
                    if (_usageToolWindow?.IsWindowVisible != true)
                        StartUsageBackgroundRefreshTimer();
                    _usageToolWindow?.UsageControl?.ApplyAutoRefreshSeconds(newAutoRefresh);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error applying usage settings change: {ex.Message}");
                }
            }

            SaveSettings();

            // If the agent is mid-turn, apply the just-saved On Agent Finish settings to the running
            // watch so they take effect when this turn finishes rather than only on the next prompt.
            if (agentFinishEditor != null) RefreshWatchedAgentFinishConfig();

            // A CLI path change alters detection results — drop the availability cache so the
            // next check (and menu state) reflects the override, and relaunch the active provider.
            if (cliPathsChanged)
            {
                ClearProviderCache();
            }

            // ---- Restart-requiring changes ----
            bool terminalTypeChanged = newTerminalType != origTerminalType;
            // A console font change takes effect only when the terminal next launches (conhost reads the
            // registry at creation; Windows Terminal is launched with the dedicated -p profile), so relaunch.
            bool consoleFontChanged = newConsoleFont != origConsoleFont || newConsoleFontSize != origConsoleFontSize;
            // Toggling native mode swaps the whole transport, so the agent has to be relaunched for the
            // panel to change from terminal to chat (or back).
            bool nativeModeChanged = _settings.UseNativeMode != origUseNativeMode;
            // The theme argument rides on the launch command, so toggling it only matters when the running
            // Claude Code terminal would get a different one.
            bool claudeThemeArgChanged = newMatchClaudeTheme != origMatchClaudeTheme
                && !_settings.UseNativeMode
                && (_settings.SelectedProvider == AiProvider.ClaudeCode || _settings.SelectedProvider == AiProvider.ClaudeCodeWSL)
                && GetClaudeThemeForTerminal(_settings.SelectedProvider == AiProvider.ClaudeCodeWSL) != null;
            bool needsRestart = terminalTypeChanged || activeCliPathChanged || consoleFontChanged || nativeModeChanged || activeLaunchArgsChanged
                || claudeThemeArgChanged;

            // For theme changes, ask the user (respecting the skip-prompt opt-out
            // and the same "agent color already matches" short-circuit used elsewhere)
            if (themeChanged && !needsRestart)
            {
                bool terminalRunning = terminalHandle != IntPtr.Zero && IsWindow(terminalHandle);
                bool colorAlreadyMatches = terminalPanel != null
                    && _terminalAgentColor != System.Drawing.Color.Empty
                    && terminalPanel.BackColor == _terminalAgentColor;

                if (terminalRunning && !colorAlreadyMatches && !newSkipThemePrompt)
                {
                    var result = MessageBox.Show(
                        L("Theme preference changed. Restart the AI code agent to apply the new terminal colors?"),
                        L("Theme Changed"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (result == MessageBoxResult.Yes)
                    {
                        needsRestart = true;
                    }
                }
            }

            if (needsRestart)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error restarting terminal after settings change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to restart terminal: {0}", ex.Message),
                        L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        #endregion

        #region Settings Dialog Helpers

        /// <summary>
        /// Stops a bring-into-view request from inside <paramref name="list"/> at the list itself. By then
        /// the list's own scroll viewer has already scrolled the item into view; letting the request go on
        /// would make the tab page's scroll viewer scroll the whole page to the list as well.
        /// </summary>
        private static void KeepScrollIntoViewInside(ListBox list)
        {
            list.RequestBringIntoView += (s, e) => e.Handled = true;
        }

        /// <summary>
        /// The banner on top of the Terminal and Native mode tabs: green with the switch button disabled
        /// while that mode is in use, amber with the button enabled while the other mode is.
        /// </summary>
        private sealed class ModeBanner
        {
            private static readonly Brush ActiveBorder = Frozen(Color.FromRgb(0x2E, 0xA0, 0x43));
            private static readonly Brush ActiveFill = Frozen(Color.FromArgb(0x33, 0x2E, 0xA0, 0x43));
            private static readonly Brush InactiveBorder = Frozen(Color.FromRgb(0xD2, 0x99, 0x22));
            private static readonly Brush InactiveFill = Frozen(Color.FromArgb(0x33, 0xD2, 0x99, 0x22));

            public Border Root { get; set; }
            public TextBlock Message { get; set; }
            public Button Switch { get; set; }

            /// <summary>Optional second button left of <see cref="Switch"/> (the Terminal tab's dock/undock); null when not requested.</summary>
            public Button Secondary { get; set; }

            public void Show(bool active, string activeText, string inactiveText)
            {
                Root.BorderBrush = active ? ActiveBorder : InactiveBorder;
                Root.Background = active ? ActiveFill : InactiveFill;
                Message.Text = (active ? "✓ " : "⚠ ") + (active ? activeText : inactiveText);
                Switch.IsEnabled = !active;
            }

            private static Brush Frozen(Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
        }

        /// <summary>
        /// The Terminal tab in its three situations (v292.0):
        /// <list type="bullet">
        /// <item>Terminal in use — green banner with the (disabled) *Use the terminal* button; everything live.</item>
        /// <item>Native mode, chat in its own tab — amber banner with *Attach chat to Panel* above *Use the
        /// terminal*; nothing on the tab applies, so everything is disabled and there is no notice.</item>
        /// <item>Native mode, chat docked in the panel — green banner: the panel layout settings (prompt
        /// panel position, toolbar alignment) apply to the docked chat and are live. The banner keeps only
        /// *Detach chat to Tab*: that state is reached on purpose (⧉) or from this very button, and the
        /// banner is the one place that always offers the way back out of it. *Use the terminal* moves to
        /// the amber notice below the layout settings, which fences off the prompt-box and terminal-type
        /// sections as terminal-only (disabled).</item>
        /// </list>
        /// The attach/detach button needs a live native chat; without one it is hidden.
        /// </summary>
        internal readonly struct TerminalTabState
        {
            public TerminalTabState(bool chatDocked, bool bannerActive, bool terminalSwitchVisible, bool toggleVisible,
                bool layoutEnabled, bool terminalOnlyEnabled, bool noticeVisible)
            {
                ChatDocked = chatDocked;
                BannerActive = bannerActive;
                TerminalSwitchVisible = terminalSwitchVisible;
                ToggleVisible = toggleVisible;
                LayoutEnabled = layoutEnabled;
                TerminalOnlyEnabled = terminalOnlyEnabled;
                NoticeVisible = noticeVisible;
            }

            public bool ChatDocked { get; }
            /// <summary>Green (what is on this tab is in use) rather than amber.</summary>
            public bool BannerActive { get; }
            /// <summary>*Use the terminal* in the top banner (it moves to the notice while the chat is docked).</summary>
            public bool TerminalSwitchVisible { get; }
            /// <summary>The attach/detach button in the top banner.</summary>
            public bool ToggleVisible { get; }
            public bool LayoutEnabled { get; }
            public bool TerminalOnlyEnabled { get; }
            public bool NoticeVisible { get; }
        }

        internal static TerminalTabState ResolveTerminalTabState(bool nativeMode, bool chatInOwnTab, bool chatRunning)
        {
            if (!nativeMode)
            {
                return new TerminalTabState(chatDocked: false, bannerActive: true, terminalSwitchVisible: true, toggleVisible: false,
                    layoutEnabled: true, terminalOnlyEnabled: true, noticeVisible: false);
            }

            bool docked = !chatInOwnTab;
            return new TerminalTabState(
                chatDocked: docked,
                bannerActive: docked,
                terminalSwitchVisible: !docked,
                toggleVisible: chatRunning,
                layoutEnabled: docked,
                terminalOnlyEnabled: false,
                noticeVisible: docked);
        }

        private ModeBanner MakeModeBanner(string switchCaption, string switchTooltip, Window dialog, Brush themeBg, Brush themeFg, string secondaryCaption = null)
        {
            var message = new TextBlock
            {
                Foreground = themeFg,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };

            var switchButton = new Button
            {
                Content = switchCaption,
                Height = 28,
                MinWidth = 150,
                Padding = new Thickness(12, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = switchTooltip == null ? null : MakeToolTip(switchTooltip)
            };
            ToolTipService.SetShowOnDisabled(switchButton, true);
            Style buttonStyle = GetDialogButtonStyle();
            if (buttonStyle != null) switchButton.Style = buttonStyle;
            else { switchButton.Background = themeBg; switchButton.Foreground = themeFg; switchButton.BorderBrush = themeFg; }

            var row = new DockPanel { LastChildFill = true };

            Button secondaryButton = null;
            if (secondaryCaption != null)
            {
                // Two buttons stack vertically (secondary on top) so the message keeps its width.
                secondaryButton = new Button
                {
                    Content = secondaryCaption,
                    Height = 28,
                    MinWidth = 150,
                    Padding = new Thickness(12, 0, 12, 0),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                if (buttonStyle != null) secondaryButton.Style = buttonStyle;
                else { secondaryButton.Background = themeBg; secondaryButton.Foreground = themeFg; secondaryButton.BorderBrush = themeFg; }

                var buttons = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
                buttons.Children.Add(secondaryButton);
                buttons.Children.Add(switchButton);
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
            }
            else
            {
                DockPanel.SetDock(switchButton, Dock.Right);
                row.Children.Add(switchButton);
            }

            row.Children.Add(message);

            var root = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = row
            };

            return new ModeBanner { Root = root, Message = message, Switch = switchButton, Secondary = secondaryButton };
        }

        /// <summary>
        /// A ListBox template that keeps the theme background while disabled. The stock template swaps
        /// it for the system's white control brush, so a disabled font picker (the Terminal or Native
        /// mode tab of the mode not in use) turned into a white box — jarring in the light theme and with
        /// the font names unreadable in the dark one. Disabled, the list is dimmed instead.
        /// </summary>
        private static Style BuildThemedListBoxStyle()
        {
            const string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListBox'>" +
                "  <Setter Property='Template'><Setter.Value>" +
                "    <ControlTemplate TargetType='ListBox'>" +
                "      <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'" +
                "              BorderThickness='{TemplateBinding BorderThickness}' Padding='1' SnapsToDevicePixels='True'>" +
                "        <ScrollViewer Focusable='False' Padding='{TemplateBinding Padding}'" +
                "                      HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto'>" +
                "          <ItemsPresenter/>" +
                "        </ScrollViewer>" +
                "      </Border>" +
                "    </ControlTemplate>" +
                "  </Setter.Value></Setter>" +
                "  <Style.Triggers>" +
                "    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>" +
                "  </Style.Triggers>" +
                "</Style>";
            return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private static TextBlock MakeSectionHeader(string text, Brush fg)
        {
            return new TextBlock
            {
                Text = text,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = fg,
                Margin = new Thickness(0, 12, 0, 6),
                // The Settings search keeps a header with the settings under it.
                Tag = UI.SettingsSearch.SectionHeaderTag
            };
        }

        /// <summary>Display label + tooltip for each configurable toolbar feature.</summary>
        internal static (string Label, string Tip) ToolbarFeatureMeta(ToolbarButton id)
        {
            switch (id)
            {
                case ToolbarButton.UpdateAgent: return (L("🔄️  Update Code Agent"), L("Update the active code agent's CLI to the latest version."));
                case ToolbarButton.DetachTerminal: return (L("⧉  Detach / Attach Terminal"), L("Move the terminal to a separate tab and back."));
                case ToolbarButton.RestartAgent: return (L("♻️  Restart Code Agent"), L("Restart the active code agent."));
                case ToolbarButton.ViewChanges: return (L("📄  View Code Changes"), L("Open the Changes (diff) view. Shown only inside a git repository."));
                case ToolbarButton.SessionHistory: return (L("🕘  Session History"), L("Resume a previous Claude Code or Codex session."));
                case ToolbarButton.ShowUsage: return (L("📊  Show Usage"), L("Toggle the usage window. Claude / Devin providers only."));
                case ToolbarButton.SetWorkingDirectory: return (L("📁  Set Working Directory"), L("Set a custom working directory for the agent."));
                case ToolbarButton.SendBuildErrors: return (L("🛠️  Send Build Errors to Agent"), L("Collect the current build errors and send them to the agent to fix, regardless of the auto-send setting."));
                case ToolbarButton.GenerateCommitMessage: return (L("📝  Generate Commit Message"), L("Ask the agent to write a commit message from the current git diff and fill it into the Git Changes window. Requires Native Mode."));
                case ToolbarButton.GenerateCommitMessageAndPush: return (L("🚀  Generate Commit Message, Commit and Push"), L("Same as Generate Commit Message, then stage, commit and push all changes immediately. Requires Native Mode."));
                case ToolbarButton.RecommendModel: return (L("💡  Recommend AI Model"), L("Ask Opus (Extra High) which Claude model and effort suit the prompt you typed, then confirm or adjust before it is applied. Claude Code only."));
                case ToolbarButton.GitHubIssues: return (L("🐞  GitHub Issues"), L("List the repository's GitHub issues and fix one in its own branch, worktree and chat tab, then commit, merge and reply on the issue. Requires Native Mode."));
                case ToolbarButton.ToolsMenu: return (L("☰  Tools menu"), L("The dropdown with every feature that is not a button. It hides by itself when it would be empty. Unchecked, it is never shown, and the unchecked features are not available anywhere."));
                case ToolbarButton.CustomCommands: return (L("⚡  Custom Commands"), L("Shown whenever at least one custom command exists; the checkbox only shows whether one does. Configure… adds, edits or removes them."));
                case ToolbarButton.Settings: return (L("⚙  Settings"), L("Always shown, so the settings stay reachable. Drag it to move it."));
                case ToolbarButton.AttachMenu: return (L("📎  Attach / Insert Content"), L("Attach a file or insert the editor selection into the panel's prompt box. Terminal only: in native mode the chat has its own 📎. The checkbox only shows whether it is shown right now. Drag it to move it."));
                case ToolbarButton.ModelMenu: return (L("🤖  Model"), L("Model, effort and permission menu of the embedded terminal. Terminal only: in native mode the chat's own selectors take its place. The checkbox only shows whether it is shown right now. Drag it to move it."));
                default: return (id.ToString(), string.Empty);
            }
        }

        /// <summary>
        /// Builds the "Toolbar" settings tab: a drag-and-drop reorderable list of the configurable
        /// features, each with a checkbox that promotes it to a one-click toolbar button. The row
        /// order drives both the toolbar button order and the order inside the ☰ Tools dropdown.
        /// Returns the rows panel (each row's Tag is its <see cref="ToolbarButton"/>) plus the
        /// checkboxes keyed by feature, for collection on OK. See RefreshToolbarLayout /
        /// ReorderToolbarControls.
        /// </summary>
        private (StackPanel RowsPanel, Dictionary<ToolbarButton, CheckBox> Checks) BuildToolbarButtonsTabContent(StackPanel stack, Brush themeFg, Window settingsDialog, CheckBox nativeModeCheck)
        {
            // 📎 and 🤖 (v291.0) are terminal-only, so their read-only checkboxes follow the dialog's own
            // mode switch rather than a saved setting.
            bool PanelOnlyControlShown() => nativeModeCheck.IsChecked != true;

            stack.Children.Add(MakeSectionHeader(L("One-click toolbar buttons"), themeFg));
            stack.Children.Add(new TextBlock
            {
                Text = L("Checked features appear as one-click buttons in the toolbar; unchecked features live in the " +
                       "☰ Tools dropdown (which hides when every feature is a button). Drag rows by the ⠿ handle to " +
                       "reorder them — the order applies to both the buttons and the dropdown. Some features only " +
                       "appear when they apply to the current agent or workspace."),
                FontSize = 11,
                Opacity = 0.7,
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 0, 6)
            });

            var current = _settings.VisibleToolbarButtons ?? new List<ToolbarButton>();
            // Transparent background so the whole panel (incl. gaps) is a hit-testable drop target.
            var rowsPanel = new StackPanel { Orientation = Orientation.Vertical, Background = Brushes.Transparent, AllowDrop = true };
            stack.Children.Add(rowsPanel);

            // Shared drag state across all rows.
            Border draggedRow = null;
            Point dragStart = default;
            RowDragAdorner adorner = null;
            AdornerLayer adornerLayer = null;
            var lineBrush = new SolidColorBrush(Color.FromRgb(0x3D, 0x7E, 0xFF));
            lineBrush.Freeze();

            // Computes the insertion index for a drop at point p (relative to rowsPanel) and the Y of
            // the insertion line (top of the row it would land before, or the bottom of the last row).
            double ComputeInsertion(Point p, out int index)
            {
                index = rowsPanel.Children.Count;
                double lineY = 0;
                for (int i = 0; i < rowsPanel.Children.Count; i++)
                {
                    if (!(rowsPanel.Children[i] is FrameworkElement el)) continue;
                    double top = el.TranslatePoint(new Point(0, 0), rowsPanel).Y;
                    double h = el.ActualHeight;
                    if (p.Y < top + h / 2) { index = i; return top; }
                    lineY = top + h;
                }
                return lineY;
            }

            rowsPanel.DragOver += (s, ea) =>
            {
                ea.Effects = DragDropEffects.Move;
                ea.Handled = true;
                if (adorner == null) return;
                Point p = ea.GetPosition(rowsPanel);
                double lineY = ComputeInsertion(p, out _);
                adorner.Update(p, lineY);
            };
            rowsPanel.Drop += (s, ea) =>
            {
                if (draggedRow == null) return;
                Point p = ea.GetPosition(rowsPanel);
                ComputeInsertion(p, out int index);
                UIElement target = index < rowsPanel.Children.Count ? rowsPanel.Children[index] : null;
                rowsPanel.Children.Remove(draggedRow);
                int insertAt = target != null ? rowsPanel.Children.IndexOf(target) : rowsPanel.Children.Count;
                if (insertAt < 0) insertAt = rowsPanel.Children.Count;
                rowsPanel.Children.Insert(insertAt, draggedRow);
                ea.Handled = true;
            };

            var checks = new Dictionary<ToolbarButton, CheckBox>();
            foreach (var id in GetEffectiveToolbarOrder())
            {
                var meta = ToolbarFeatureMeta(id);

                // Features: checked = a button, unchecked = a ☰ entry. The toolbar's own controls
                // (v280.0): ☰ checked = shown; ⚡ and ⚙ are read-only — ⚡ shows whether a custom command
                // exists, ⚙ is always there. All of them can be dragged.
                bool isChecked;
                switch (id)
                {
                    case ToolbarButton.ToolsMenu: isChecked = _settings.ShowToolsMenuButton; break;
                    case ToolbarButton.CustomCommands: isChecked = _settings.CustomCommands?.Count > 0; break;
                    case ToolbarButton.Settings: isChecked = true; break;
                    case ToolbarButton.AttachMenu:
                    case ToolbarButton.ModelMenu: isChecked = PanelOnlyControlShown(); break;
                    default: isChecked = current.Contains(id); break;
                }

                var cb = MakeCheckBox(meta.Label, meta.Tip, isChecked, themeFg);
                cb.VerticalAlignment = VerticalAlignment.Center;
                if (id == ToolbarButton.CustomCommands || id == ToolbarButton.Settings || IsPanelOnlyToolbarControl(id))
                {
                    cb.IsEnabled = false;
                    ToolTipService.SetShowOnDisabled(cb, true);
                }
                checks[id] = cb;

                if (IsPanelOnlyToolbarControl(id))
                {
                    CheckBox panelOnlyCheck = cb;
                    RoutedEventHandler syncPanelOnly = (s, ea) => panelOnlyCheck.IsChecked = PanelOnlyControlShown();
                    nativeModeCheck.Checked += syncPanelOnly;
                    nativeModeCheck.Unchecked += syncPanelOnly;
                }

                var grip = new TextBlock
                {
                    Text = "⠿",
                    FontSize = 14,
                    Opacity = 0.55,
                    Foreground = themeFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 8, 0),
                    Cursor = Cursors.SizeAll,
                    ToolTip = MakeToolTip(L("Drag to reorder"))
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(grip, 0);
                Grid.SetColumn(cb, 1);
                grid.Children.Add(grip);
                grid.Children.Add(cb);

                if (id == ToolbarButton.CustomCommands)
                {
                    // Same dialog as ⚙ → Configure Custom Commands...; the commands are saved when it
                    // closes, independently of this dialog's OK/Cancel, like from the menu.
                    var configureButton = new Button
                    {
                        Content = L("Configure…"),
                        Height = 24,
                        MinWidth = 100,
                        Padding = new Thickness(10, 0, 10, 0),
                        Margin = new Thickness(8, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Style configureStyle = GetDialogButtonStyle();
                    if (configureStyle != null) configureButton.Style = configureStyle;
                    CheckBox customCommandsCheck = cb;
                    configureButton.Click += (s, ea) =>
                    {
                        try
                        {
                            if (_settings.CustomCommands == null) _settings.CustomCommands = new List<CustomCommand>();
                            ShowCustomCommandsDialog(settingsDialog);
                            SaveSettings();
                            RefreshCustomCommandsButton();
                            customCommandsCheck.IsChecked = _settings.CustomCommands.Count > 0;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Error configuring custom commands: {ex.Message}");
                            MessageBox.Show(L("Error configuring custom commands: {0}", ex.Message),
                                L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    };
                    Grid.SetColumn(configureButton, 2);
                    grid.Children.Add(configureButton);
                }
                else if (IsPanelOnlyToolbarControl(id))
                {
                    // Says at a glance why the checkbox cannot be changed; the tooltip has the detail.
                    var modeNote = new TextBlock
                    {
                        Text = L("Terminal only"),
                        FontSize = 11,
                        Opacity = 0.6,
                        Foreground = themeFg,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 4, 0),
                        ToolTip = MakeToolTip(meta.Tip)
                    };
                    Grid.SetColumn(modeNote, 2);
                    grid.Children.Add(modeNote);
                }

                // Transparent background so the whole row is hit-testable; events bubble to the panel.
                // No SizeAll cursor here — only the ⠿ grip shows the move cursor and starts a drag, so
                // the checkbox/label use the regular pointer.
                var row = new Border
                {
                    Tag = id,
                    Child = grid,
                    Background = Brushes.Transparent,
                    Padding = new Thickness(2, 4, 2, 4),
                    Margin = new Thickness(0, 1, 0, 1)
                };

                // Detach/Attach has nothing to do in native mode — RefreshToolbarLayout already hides
                // its button and Tools-menu entry outright (Apply's constraintOk is !IsNativeModeActive),
                // so offering it here would toggle a preference that cannot take effect until native mode
                // is turned off. The row (and its checkbox/order position) stays in the data structures
                // below — only collapsed, not removed — so the user's saved preference survives switching
                // native mode off again instead of silently dropping out of VisibleToolbarButtons/
                // ToolbarButtonOrder on the next Settings save.
                if (id == ToolbarButton.DetachTerminal && IsNativeModeActive)
                {
                    row.Visibility = Visibility.Collapsed;
                }

                Border thisRow = row; // capture per-iteration

                // Drag starts on the grip only. Capture the mouse on press so we keep getting moves even
                // if the pointer slips off the grip before the drag threshold is reached.
                grip.PreviewMouseLeftButtonDown += (s, ea) =>
                {
                    dragStart = ea.GetPosition(rowsPanel);
                    grip.CaptureMouse();
                };
                grip.PreviewMouseLeftButtonUp += (s, ea) =>
                {
                    if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
                };
                grip.PreviewMouseMove += (s, ea) =>
                {
                    if (ea.LeftButton != MouseButtonState.Pressed || draggedRow != null || !grip.IsMouseCaptured) return;
                    Point pos = ea.GetPosition(rowsPanel);
                    if (Math.Abs(pos.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                        Math.Abs(pos.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                        return;

                    grip.ReleaseMouseCapture();
                    draggedRow = thisRow;

                    // Ghost = a static snapshot of the row taken before it is dimmed, so the floating
                    // image stays solid while the in-place row fades to show it's being moved.
                    Brush ghost = SnapshotBrush(thisRow);
                    adornerLayer = AdornerLayer.GetAdornerLayer(rowsPanel);
                    if (adornerLayer != null && ghost != null)
                    {
                        adorner = new RowDragAdorner(rowsPanel, ghost, thisRow.RenderSize, rowsPanel.ActualWidth, lineBrush);
                        adornerLayer.Add(adorner);
                    }
                    thisRow.Opacity = 0.4;

                    try { DragDrop.DoDragDrop(thisRow, thisRow, DragDropEffects.Move); }
                    finally
                    {
                        thisRow.Opacity = 1.0;
                        if (adorner != null && adornerLayer != null) adornerLayer.Remove(adorner);
                        adorner = null;
                        draggedRow = null;
                    }
                };

                rowsPanel.Children.Add(row);
            }

            // Hiding ☰ strands every feature that is not a button; say so while that is the case.
            var hiddenToolsWarning = new TextBlock
            {
                Text = L("⚠ The ☰ Tools menu is hidden, so the unchecked features above are not available anywhere."),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0x9B, 0x2B)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 6, 0, 0)
            };
            stack.Children.Add(hiddenToolsWarning);

            void SyncHiddenToolsWarning()
            {
                bool toolsHidden = checks.TryGetValue(ToolbarButton.ToolsMenu, out CheckBox toolsCheck) && toolsCheck.IsChecked != true;
                bool anyStranded = checks.Any(kv => IsToolbarFeature(kv.Key) && kv.Value.IsChecked != true &&
                    rowsPanel.Children.OfType<Border>().Any(r => Equals(r.Tag, kv.Key) && r.Visibility == Visibility.Visible));
                hiddenToolsWarning.Visibility = toolsHidden && anyStranded ? Visibility.Visible : Visibility.Collapsed;
            }
            foreach (CheckBox check in checks.Values)
            {
                check.Checked += (s, ea) => SyncHiddenToolsWarning();
                check.Unchecked += (s, ea) => SyncHiddenToolsWarning();
            }
            SyncHiddenToolsWarning();

            return (rowsPanel, checks);
        }

        /// <summary>Renders a UIElement to a static image brush (used as the drag ghost).</summary>
        private static Brush SnapshotBrush(FrameworkElement element)
        {
            int w = (int)Math.Ceiling(element.ActualWidth);
            int h = (int)Math.Ceiling(element.ActualHeight);
            if (w <= 0 || h <= 0) return null;
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(element);
            rtb.Freeze();
            var brush = new ImageBrush(rtb) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// Adorner drawn over the Toolbar tab's rows while a row is being dragged: a translucent ghost
        /// of the row following the cursor plus a blue insertion line showing where it will land.
        /// Hit-test-invisible so it never intercepts the drop.
        /// </summary>
        private sealed class RowDragAdorner : Adorner
        {
            private readonly Brush _ghost;
            private readonly Size _ghostSize;
            private readonly Pen _linePen;
            private readonly double _width;
            private Point _mouse;
            private double _insertionY = double.NaN;

            public RowDragAdorner(UIElement adorned, Brush ghost, Size ghostSize, double width, Brush lineBrush)
                : base(adorned)
            {
                IsHitTestVisible = false;
                _ghost = ghost;
                _ghostSize = ghostSize;
                _width = width > 0 ? width : ghostSize.Width;
                _linePen = new Pen(lineBrush, 2);
                _linePen.Freeze();
            }

            public void Update(Point mouse, double insertionY)
            {
                _mouse = mouse;
                _insertionY = insertionY;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                if (!double.IsNaN(_insertionY))
                {
                    dc.DrawLine(_linePen, new Point(0, _insertionY), new Point(_width, _insertionY));
                    dc.DrawEllipse(_linePen.Brush, null, new Point(3, _insertionY), 3, 3);
                }

                if (_ghost != null && _ghostSize.Width > 0 && _ghostSize.Height > 0)
                {
                    var rect = new Rect(new Point(_mouse.X + 12, _mouse.Y + 4), _ghostSize);
                    dc.PushOpacity(0.75);
                    dc.DrawRectangle(_ghost, null, rect);
                    dc.Pop();
                }
            }
        }

        /// <summary>Reads the current feature order from the Toolbar tab's rows (top to bottom).</summary>
        internal static List<ToolbarButton> ReadToolbarRowOrder(StackPanel rowsPanel)
        {
            return rowsPanel.Children.OfType<Border>()
                .Where(b => b.Tag is ToolbarButton)
                .Select(b => (ToolbarButton)b.Tag)
                .ToList();
        }

        /// <summary>
        /// Turns the Toolbar tab's rows and checkboxes into the settings saved on OK. Only features are
        /// "promoted"; ☰ ⚡ ⚙ have a position in the order but no promotion state, and ☰ stays shown
        /// unless its own checkbox is cleared.
        /// </summary>
        internal static (List<ToolbarButton> VisibleButtons, bool ShowToolsMenu) ResolveToolbarSelection(
            IEnumerable<ToolbarButton> rowOrder, IReadOnlyDictionary<ToolbarButton, bool> isChecked)
        {
            var visible = rowOrder
                .Where(b => IsToolbarFeature(b) && isChecked.TryGetValue(b, out bool c) && c)
                .ToList();
            bool showToolsMenu = !isChecked.TryGetValue(ToolbarButton.ToolsMenu, out bool tools) || tools;
            return (visible, showToolsMenu);
        }

        /// <summary>
        /// Maximum width of a wrapped tooltip, in device-independent pixels.
        /// </summary>
        private const double ToolTipMaxWidth = 420;

        /// <summary>
        /// Builds a tooltip that wraps instead of running off the screen.
        ///
        /// A plain string assigned to ToolTip is laid out on a single line, so everything past
        /// the screen edge is simply cut off. Most tooltips in this dialog are full sentences -
        /// the longest is around 500 characters - so the explanation is unreadable exactly where
        /// it matters. Hosting the text in a wrapping TextBlock with a bounded width keeps it on
        /// screen. Returns null for empty text so "no tooltip" still means no tooltip.
        /// </summary>
        private static ToolTip MakeToolTip(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            return new ToolTip
            {
                Content = new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = ToolTipMaxWidth
                }
            };
        }

        private static CheckBox MakeCheckBox(string label, string tooltip, bool isChecked, Brush fg)
        {
            return new CheckBox
            {
                Content = label,
                IsChecked = isChecked,
                Foreground = fg,
                Margin = new Thickness(4, 4, 0, 4),
                ToolTip = MakeToolTip(tooltip)
            };
        }

        private static RadioButton MakeRadioButton(string label, bool isChecked, Brush fg, string groupName)
        {
            return new RadioButton
            {
                Content = label,
                IsChecked = isChecked,
                GroupName = groupName,
                Foreground = fg,
                Margin = new Thickness(4, 3, 0, 3)
            };
        }

        /// <summary>
        /// Face name -> monospaced verdict, so the font picker measures each installed family's glyphs only
        /// once per VS session instead of on every Settings dialog open.
        /// </summary>
        private static readonly Dictionary<string, bool> _monospaceFontCache =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// True when the probe characters of <paramref name="face"/> all share the same advance width, i.e.
        /// the family is monospaced. Consoles place every glyph on a fixed cell grid, so a proportional face
        /// renders as jumbled text — gaps after narrow letters, overlap on wide ones (issue #105). Faces whose
        /// glyph metrics can't be read are reported as monospaced, so an unreadable font is never flagged
        /// wrongly; the worst case is that it stays listed as it was before the filter existed.
        /// </summary>
        private static bool IsMonospaceFont(string face)
        {
            if (string.IsNullOrWhiteSpace(face)) return true;
            if (_monospaceFontCache.TryGetValue(face, out bool cached)) return cached;

            bool isMono = true;
            try
            {
                var typeface = new Typeface(new FontFamily(face), FontStyles.Normal,
                                            FontWeights.Normal, FontStretches.Normal);
                if (typeface.TryGetGlyphTypeface(out GlyphTypeface glyphs))
                {
                    double reference = -1;
                    foreach (char probe in new[] { 'i', 'l', 'M', 'W', '0', 'x' })
                    {
                        if (!glyphs.CharacterToGlyphMap.TryGetValue(probe, out ushort glyphIndex)) continue;
                        if (!glyphs.AdvanceWidths.TryGetValue(glyphIndex, out double width) || width <= 0) continue;
                        if (reference < 0) { reference = width; continue; }
                        if (Math.Abs(width - reference) > 0.01) { isMono = false; break; }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"IsMonospaceFont({face}): {ex.Message}");
            }

            _monospaceFontCache[face] = isMono;
            return isMono;
        }

        /// <summary>
        /// Parses the custom flat ComboBox + ComboBoxItem templates with the VS theme colors
        /// injected, returning a dictionary with the "cb" (ComboBox) and "cbi" (ComboBoxItem)
        /// styles. A standalone dialog doesn't inherit VS's themed ComboBox styling and the
        /// default templates paint their own system selection/hover, so we replace the templates
        /// outright. The hover/selection background is derived from the theme background (via
        /// <see cref="ComputeAtHoverBrush"/>) so it stays readable in dark and light themes.
        /// </summary>
        private ResourceDictionary BuildThemedComboResources(Brush bg, Brush fg)
        {
            string bgHex = ((bg as SolidColorBrush)?.Color ?? Colors.Black).ToString();
            string fgHex = ((fg as SolidColorBrush)?.Color ?? Colors.White).ToString();
            string hoverHex = ((ComputeAtHoverBrush(bg) as SolidColorBrush)?.Color ?? Colors.Gray).ToString();

            string xaml = ComboBoxTemplateXaml
                .Replace("__BG__", bgHex)
                .Replace("__FG__", fgHex)
                .Replace("__HOVER__", hoverHex)
                .Replace("__BORDER__", hoverHex);

            return (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        // Flat ComboBox / ComboBoxItem templates. Single-quoted attributes so the whole thing can
        // live in a verbatim C# string without escaping. Color tokens are substituted at runtime.
        private const string ComboBoxTemplateXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='cbi' TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='__FG__'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Padding' Value='6,3'/>
    <Setter Property='HorizontalContentAlignment' Value='Left'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='bd' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='__HOVER__'/>
            </Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='__HOVER__'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='cb' TargetType='ComboBox'>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='ItemContainerStyle' Value='{StaticResource cbi}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton x:Name='ToggleButton' Focusable='False' ClickMode='Press'
                IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Border Background='__BG__' BorderBrush='__BORDER__' BorderThickness='1' SnapsToDevicePixels='True'>
                    <Grid>
                      <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='20'/>
                      </Grid.ColumnDefinitions>
                      <Path Grid.Column='1' HorizontalAlignment='Center' VerticalAlignment='Center'
                            Data='M0,0 L8,0 L4,5 Z' Fill='__FG__'/>
                    </Grid>
                  </Border>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False'
                Content='{TemplateBinding SelectionBoxItem}'
                ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                Margin='8,3,24,3' VerticalAlignment='Center' HorizontalAlignment='Left'
                TextElement.Foreground='__FG__'/>
            <Popup x:Name='PART_Popup' AllowsTransparency='True' Focusable='False'
                Placement='Bottom' PopupAnimation='Slide'
                IsOpen='{TemplateBinding IsDropDownOpen}'>
              <Border Background='__BG__' BorderBrush='__BORDER__' BorderThickness='1'
                  MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'
                  SnapsToDevicePixels='True'>
                <ScrollViewer MaxHeight='320'>
                  <ItemsPresenter/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

        /// <summary>
        /// Creates a ComboBox pre-wired with the flat themed templates from
        /// <see cref="BuildThemedComboResources"/>. Items still need the "cbi" style applied
        /// individually (the host code does this when adding ComboBoxItems).
        /// </summary>
        private ComboBox MakeThemedComboBox(ResourceDictionary comboRes, Brush fg)
        {
            var cb = new ComboBox { Foreground = fg, Height = 26 };
            if (comboRes?["cb"] is Style cbStyle) cb.Style = cbStyle;
            return cb;
        }

        /// <summary>
        /// Parses flat TabControl + TabItem templates with the VS theme colors injected,
        /// returning a dictionary with the "tabControl" and "tabItem" styles. A standalone
        /// dialog doesn't inherit VS's themed tab styling and the default templates paint
        /// their own system selection/hover, so we replace the templates outright. The selected
        /// tab blends into the content area (same background) while unselected tabs use a derived
        /// shade (via <see cref="ComputeAtHoverBrush"/>) so they stay readable in dark and light themes.
        /// </summary>
        private ResourceDictionary BuildThemedTabResources(Brush bg, Brush fg)
        {
            string bgHex = ((bg as SolidColorBrush)?.Color ?? Colors.Black).ToString();
            string fgHex = ((fg as SolidColorBrush)?.Color ?? Colors.White).ToString();
            string shadeHex = ((ComputeAtHoverBrush(bg) as SolidColorBrush)?.Color ?? Colors.Gray).ToString();

            string xaml = TabControlTemplateXaml
                .Replace("__BG__", bgHex)
                .Replace("__FG__", fgHex)
                .Replace("__SHADE__", shadeHex)
                .Replace("__BORDER__", shadeHex);

            return (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        // Flat TabControl / TabItem templates. Single-quoted attributes so the whole thing can
        // live in a verbatim C# string without escaping. Color tokens are substituted at runtime.
        private const string TabControlTemplateXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='tabItem' TargetType='TabItem'>
    <Setter Property='Foreground' Value='__FG__'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabItem'>
          <Border x:Name='bd' Background='__SHADE__' BorderBrush='__BORDER__'
                  BorderThickness='1,1,1,0' Margin='0,0,3,0' Padding='12,6' SnapsToDevicePixels='True'>
            <ContentPresenter ContentSource='Header' TextElement.Foreground='__FG__'
                              HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='__BG__'/>
            </Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='__BG__'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='tabControl' TargetType='TabControl'>
    <Setter Property='ItemContainerStyle' Value='{StaticResource tabItem}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabControl'>
          <Grid>
            <Grid.RowDefinitions>
              <RowDefinition Height='Auto'/>
              <RowDefinition Height='*'/>
            </Grid.RowDefinitions>
            <TabPanel Grid.Row='0' IsItemsHost='True' Panel.ZIndex='1' Margin='0,0,0,-1'/>
            <Border Grid.Row='1' Background='__BG__' BorderBrush='__BORDER__' BorderThickness='1' SnapsToDevicePixels='True'>
              <ContentPresenter ContentSource='SelectedContent'/>
            </Border>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

        #endregion
    }
}
