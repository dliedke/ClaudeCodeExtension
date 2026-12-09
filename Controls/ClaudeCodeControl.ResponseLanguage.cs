/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Native mode "Response Language...": picks the language Claude Code answers in, passes it on every
 *          native Claude launch and applies it live to the chats already open
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClaudeCodeVS.Agents;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.Shell;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        /// <summary>
        /// Quick picks of the language dialog: the name shown (in the language itself, so it is never
        /// translated) and the value handed to the CLI's <c>language</c> setting. The set follows the
        /// extension's own UI languages; anything else can be typed.
        /// </summary>
        private static readonly string[][] ResponseLanguageChoices =
        {
            new[] { "English", "english" },
            new[] { "Português (Brasil)", "brazilian portuguese" },
            new[] { "Español", "spanish" },
            new[] { "Français", "french" },
            new[] { "Deutsch", "german" },
            new[] { "Italiano", "italian" },
            new[] { "Nederlands", "dutch" },
            new[] { "Polski", "polish" },
            new[] { "Русский", "russian" },
            new[] { "Українська", "ukrainian" },
            new[] { "Türkçe", "turkish" },
            new[] { "العربية", "arabic" },
            new[] { "हिन्दी", "hindi" },
            new[] { "Bahasa Indonesia", "indonesian" },
            new[] { "ไทย", "thai" },
            new[] { "Tiếng Việt", "vietnamese" },
            new[] { "日本語", "japanese" },
            new[] { "한국어", "korean" },
            new[] { "简体中文", "simplified chinese" },
            new[] { "繁體中文", "traditional chinese" }
        };

        /// <summary>
        /// ⚙ → "Response Language..." in native mode. The terminal's 🤖 → "Set Language" scripts the
        /// CLI's /config screen, which has no counterpart without a console; here the choice is the
        /// extension's own setting, sent as <c>--settings {"language":…}</c> on each native Claude launch
        /// and switched live (<c>apply_flag_settings</c>) on every Claude chat already running.
        /// </summary>
#pragma warning disable VSTHRD100 // Async void is required by the UI event signature
        private async void SetLanguageNativeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                if (_settings == null)
                {
                    return;
                }

                string current = _settings.ClaudeResponseLanguage ?? string.Empty;
                string chosen = ShowResponseLanguageDialog(current);
                if (chosen == null)
                {
                    return;
                }

                chosen = chosen.Trim();
                if (string.Equals(chosen, current, StringComparison.Ordinal))
                {
                    return;
                }

                _settings.ClaudeResponseLanguage = chosen;
                SaveSettings();

                // The side question (/btw) re-runs the panel conversation's options.
                if (_nativeClaudeOptions != null)
                {
                    _nativeClaudeOptions.Language = chosen;
                }

                await ApplyResponseLanguageToOpenChatsAsync(chosen);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Response language change failed: {ex.Message}");
                MessageBox.Show(L("Could not change the response language: {0}", ex.Message),
                    L("Response Language"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Sends the new language to the panel's Claude session and every parallel chat tab running
        /// Claude. A session that has not launched yet (a reopened tab waiting for its first prompt)
        /// just keeps it for its launch.
        /// </summary>
        private async Task ApplyResponseLanguageToOpenChatsAsync(string language)
        {
            var targets = new List<ClaudeStreamJsonSession>();

            if (_agentSession is ClaudeStreamJsonSession panelSession)
            {
                targets.Add(panelSession);
            }

            lock (_sessionLock)
            {
                foreach (var session in _nativeSessions.Values)
                {
                    if (session?.AgentSession is ClaudeStreamJsonSession claude && !targets.Contains(claude))
                    {
                        targets.Add(claude);
                    }
                }
            }

            foreach (var claude in targets)
            {
                try
                {
                    bool applied = await claude.SetLanguageAsync(language, CancellationToken.None);
                    Debug.WriteLine($"Response language '{language}' applied live: {applied}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Response language not applied to a live session: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// The language picker: a free-text box (any language the model knows) over a list of quick
        /// picks. Returns the text on OK — empty means "no preference" — or null when cancelled.
        /// </summary>
        private string ShowResponseLanguageDialog(string currentValue)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            GetThemeBrushes(out Brush themeBg, out Brush themeFg);

            var dialog = new Window
            {
                Title = L("Response Language"),
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = themeBg,
                Foreground = themeFg,
                ShowInTaskbar = false
            };
            try
            {
                dialog.Owner = Application.Current?.MainWindow;
            }
            catch
            {
                // Ignore if the owner cannot be set
            }
            ThemedDialog.PrepareResources(dialog);

            var stack = new StackPanel { Margin = new Thickness(16, 6, 16, 16) };

            stack.Children.Add(new TextBlock
            {
                Text = L("Language Claude Code answers in (any language name, e.g. japanese). Leave empty to use Claude Code's own setting."),
                Foreground = themeFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var languageBox = new TextBox
            {
                Text = currentValue ?? string.Empty,
                Style = ThemedDialog.GetStyle(dialog, "ThemedDialogTextBoxStyle"),
                Margin = new Thickness(0, 0, 0, 10)
            };
            stack.Children.Add(languageBox);

            var list = new ListBox
            {
                Height = 220,
                Background = Brushes.Transparent,
                Foreground = themeFg,
                BorderThickness = new Thickness(0)
            };
            foreach (string[] choice in ResponseLanguageChoices)
            {
                var item = new ListBoxItem { Content = choice[0], Tag = choice[1], Foreground = themeFg };
                list.Items.Add(item);
                if (string.Equals(choice[1], currentValue, StringComparison.OrdinalIgnoreCase))
                {
                    list.SelectedItem = item;
                }
            }
            list.SelectionChanged += (s, args) =>
            {
                if (list.SelectedItem is ListBoxItem picked)
                {
                    languageBox.Text = (string)picked.Tag;
                }
            };
            list.MouseDoubleClick += (s, args) =>
            {
                if (list.SelectedItem != null) dialog.DialogResult = true;
            };
            var frame = ThemedDialog.ListFrame(list);
            frame.Margin = new Thickness(0, 0, 0, 16);
            stack.Children.Add(frame);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var defaultButton = new Button
            {
                Content = L("Use Default"),
                Style = ThemedDialog.GetStyle(dialog, "ThemedDialogButtonStyle"),
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = L("Send no language, so Claude Code's own setting applies.")
            };
            var okButton = new Button
            {
                Content = L("OK"),
                Style = ThemedDialog.GetStyle(dialog, "ThemedDialogPrimaryButtonStyle"),
                IsDefault = true
            };
            var cancelButton = new Button
            {
                Content = L("Cancel"),
                Style = ThemedDialog.GetStyle(dialog, "ThemedDialogButtonStyle"),
                Margin = new Thickness(8, 0, 0, 0),
                IsCancel = true
            };
            buttonPanel.Children.Add(defaultButton);
            buttonPanel.Children.Add(okButton);
            buttonPanel.Children.Add(cancelButton);
            stack.Children.Add(buttonPanel);

            defaultButton.Click += (s, args) => { languageBox.Text = string.Empty; dialog.DialogResult = true; };
            okButton.Click += (s, args) => { dialog.DialogResult = true; };

            dialog.Content = stack;
            ThemedDialog.ApplyChrome(dialog);
            dialog.Loaded += (s, args) => { languageBox.SelectAll(); languageBox.Focus(); };

            return dialog.ShowDialog() == true ? (languageBox.Text ?? string.Empty) : null;
        }
    }
}
