/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: User input handling - keyboard events, send button, and prompt submission
 *
 * *******************************************************************************************************************/

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using ClaudeCodeVS.UI;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        #region Prompt History Fields

        /// <summary>
        /// Current index in the prompt history (-1 means not navigating history)
        /// </summary>
        private int _historyIndex = -1;

        /// <summary>
        /// Temporary storage for current text when navigating history
        /// </summary>
        private string _tempCurrentText = string.Empty;

        /// <summary>Last prompt sent from this panel, shown dimmed in the empty prompt box when
        /// "Keep last prompt visible" is on (issue #201). In memory only, so a new VS session starts blank.</summary>
        private string _lastSentPrompt = string.Empty;

        /// <summary>
        /// Temporary storage for current attached file paths when navigating history
        /// </summary>
        private List<string> _tempCurrentFiles = new List<string>();

        /// <summary>
        /// The chat tab whose composer Ctrl+Up/Down is currently walking. Null means the panel — its
        /// prompt box, or the default transcript hosted in the first chat tab. Extra chat tabs each
        /// own a transcript of their own, so without this the recalled prompt landed in the panel's
        /// prompt box instead of the tab the user was typing in.
        /// </summary>
        private NativeChatSessionState _historyTargetSession;

        /// <summary>
        /// Maximum number of prompts to keep in history
        /// </summary>
        private const int MaxHistorySize = 50;

        /// <summary>
        /// Re-entrancy guard for prompt submission. A single send takes ~2 seconds (focus +
        /// paste delays) and the prompt/attachments aren't cleared until it finishes, so a second
        /// click or Enter during that window would re-send the same prompt (and re-attach the same
        /// files). Set synchronously at the very top of SendButton_Click before any await and reset
        /// in finally, so a concurrent UI-thread invocation is rejected. See issue #63.
        /// </summary>
        private bool _isSendingPrompt;

        #endregion

        #region Send Button and Prompt Submission

        /// <summary>True for the providers that run inside WSL and therefore need /mnt/ paths.</summary>
        private static bool IsWslProvider(AiProvider? provider)
        {
            return provider == AiProvider.Codex
                || provider == AiProvider.ClaudeCodeWSL
                || provider == AiProvider.CursorAgent
                || provider == AiProvider.Devin;
        }

        /// <summary>
        /// Renders the "Files attached:" header the agent sees, copying each attachment into a
        /// per-prompt temp folder first so editing or deleting the original afterwards can't change
        /// what the agent reads. A file that fails to copy is still listed at its original path —
        /// dropping it silently would be worse than pointing at a volatile file.
        /// <para>
        /// Shared by the panel's send path and the per-session chat tabs, which stage their own
        /// attachment lists.
        /// </para>
        /// </summary>
        private string BuildAttachmentPromptBlock(IEnumerable<string> files, bool isWslProvider)
        {
            var block = new StringBuilder();

            // Create a unique directory under ClaudeCodeVS_Session for this prompt with files
            string promptDirectory = null;
            try
            {
                promptDirectory = Path.Combine(Path.GetTempPath(), "ClaudeCodeVS_Session", Guid.NewGuid().ToString());
                Directory.CreateDirectory(promptDirectory);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error creating temp directory: {ex.Message}");
                promptDirectory = null;
            }

            block.AppendLine("Files attached:");
            foreach (string filePath in files)
            {
                try
                {
                    string displayPath;

                    // Try to copy file to temp directory for persistence
                    if (promptDirectory != null && File.Exists(filePath))
                    {
                        string fileName = Path.GetFileName(filePath);
                        string tempPath = GetUniquePromptAttachmentPath(promptDirectory, fileName);
                        File.Copy(filePath, tempPath, false);
                        displayPath = isWslProvider ? ConvertToWslPath(tempPath) : tempPath;
                    }
                    else
                    {
                        // Use original path if copy fails or file doesn't exist
                        displayPath = isWslProvider ? ConvertToWslPath(filePath) : filePath;
                    }

                    block.AppendLine($"  - {displayPath}");
                    Debug.WriteLine($"File attached to prompt: {filePath}");
                }
                catch (Exception ex)
                {
                    // Always include the file path even if copy fails
                    Debug.WriteLine($"Error processing file {filePath}: {ex.Message}");
                    try
                    {
                        string displayPath = isWslProvider ? ConvertToWslPath(filePath) : filePath;
                        block.AppendLine($"  - {displayPath}");
                    }
                    catch
                    {
                        // Last resort: use the raw path
                        block.AppendLine($"  - {filePath}");
                    }
                }
            }
            block.AppendLine();

            return block.ToString();
        }

        /// <summary>
        /// Handles send button click - sends the prompt to the terminal
        /// </summary>
        /// <summary>
        /// The ▶ Send button is for "Button only" mode alone (issue #186): neither Enter nor Ctrl+Enter
        /// sends then, so it is the only way to submit.
        /// </summary>
        private bool ShouldShowSendButton =>
            _settings != null && !_settings.SendWithEnter && !_settings.SendWithCtrlEnter;

        /// <summary>
        /// Puts the panel's ▶ Send button where Settings → Prompt says: the bottom-right corner of the
        /// prompt box (default since v227.0) or the toolbar strip just left of 📎 (where it was before).
        /// One button is moved rather than two kept in sync, so every IsEnabled/Visibility write keeps
        /// working wherever it sits. Idempotent; must run after ReorderToolbarControls, whose ordering
        /// would otherwise leave the button (not part of the toolbar order) at the tail of the strip.
        /// </summary>
        private void ApplySendButtonPlacement()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (SendPromptButton == null || PromptBoxGrid == null || RightButtonsPanel == null)
                return;

            bool inToolbar = _settings?.SendButtonInToolbar == true;
            var currentParent = SendPromptButton.Parent as System.Windows.Controls.Panel;

            try
            {
                currentParent?.Children.Remove(SendPromptButton);

                if (inToolbar)
                {
                    int attachIndex = AttachDropdownButton != null ? RightButtonsPanel.Children.IndexOf(AttachDropdownButton) : -1;
                    if (attachIndex >= 0)
                        RightButtonsPanel.Children.Insert(attachIndex, SendPromptButton);
                    else
                        RightButtonsPanel.Children.Add(SendPromptButton);

                    System.Windows.Controls.Grid.SetColumn(SendPromptButton, 0);
                    SendPromptButton.VerticalAlignment = VerticalAlignment.Top;
                    SendPromptButton.Margin = new Thickness(0, 0, 6, 0);
                }
                else
                {
                    PromptBoxGrid.Children.Add(SendPromptButton);
                    System.Windows.Controls.Grid.SetColumn(SendPromptButton, 1);
                    SendPromptButton.VerticalAlignment = VerticalAlignment.Bottom;
                    SendPromptButton.Margin = new Thickness(4, 0, 0, 0);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ApplySendButtonPlacement failed: {ex.Message}");
            }
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void SendButton_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            // Reached only from the send button and the prompt box's key handlers, so this already runs
            // on the UI thread and the switch completes synchronously — it does not yield, which is what
            // keeps the re-entrancy guard below synchronous with the caller. Asserting instead would be
            // the wrong tool in an async method (VSTHRD109); this states the requirement to VSTHRD010
            // for every control member touched from here on.
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string queuedPrompt = PromptTextBox.Text.Trim();
            bool queuedPromptHasFiles = attachedImagePaths.Any();

            // A running native turn accepts a plain follow-up — queued behind it (Codex) or injected
            // into it (Devin). Taken before the generic submission guard: this is what keeps Enter/Send
            // responsive while the previous answer is still being produced.
            if (TryAcceptActiveNativeFollowUp(queuedPrompt, queuedPromptHasFiles))
            {
                AddToPromptHistory(queuedPrompt, attachedImagePaths.ToList());
                FinishPromptSubmission();
                return;
            }

            // Re-entrancy guard: reject a second click/Enter while a send is already in flight.
            // Checked and set synchronously before any await (UI thread), so a concurrent
            // invocation can't re-send the same prompt and re-attach the same files. See issue #63.
            if (_isSendingPrompt)
            {
                return;
            }

            try
            {
                string prompt = PromptTextBox.Text.Trim();
                bool hasFiles = attachedImagePaths.Any();

                // Allow sending if there's text OR attached files
                if (string.IsNullOrEmpty(prompt) && !hasFiles)
                {
                    MessageBox.Show(L("Please enter a prompt."), L("No Prompt"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // Native mode's typed selector commands (/plan, /model, /effort) drive the extension's
                // own pickers and are never sent on. Handled here, before the prompt is assembled, so
                // both input boxes get them — the chat composer routes its text through this same path.
                // Attachments mean the user meant to send something, so the command is left alone.
                if (IsNativeModeActive && !hasFiles && TryHandleNativeSelectorCommand(prompt))
                {
                    PromptTextBox.Clear();
                    return;
                }

                _isSendingPrompt = true;
                if (SendPromptButton != null) SendPromptButton.IsEnabled = false;

                // Bring the repository up to date before the agent starts editing anything, so it
                // never rewrites a file a teammate already changed upstream. Only user-initiated
                // sends pull — the automatic ones (build errors, runtime errors, agent-finish
                // follow-ups) go through SendTextToAgentAsync without calling this first. Custom
                // commands are user-initiated too and call TryAutoPullBeforePromptAsync themselves
                // from CustomCommandMenuItem_Click before reaching SendTextToAgentAsync.
                GitPullOutcome pullOutcome = await TryAutoPullBeforePromptAsync();

                // The pull ran on a background thread; everything below touches the control again.
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                ReportAutoPullOutcome(pullOutcome);

                StringBuilder fullPrompt = new StringBuilder();

                // A conflicted pull is not rolled back: the conflicts are left in the working tree and
                // resolving them becomes the first part of this turn, ahead of the user's own request.
                if (pullOutcome != null && pullOutcome.Kind == GitPullOutcomeKind.Conflicts)
                {
                    fullPrompt.Append(BuildConflictPromptBlock(pullOutcome,
                        hasUserRequest: !string.IsNullOrEmpty(prompt) || hasFiles));
                }

                // "Track agent changes for review": tell the agent which of its edits the user undid, so it
                // doesn't take them for an accident and reapply them.
                fullPrompt.Append(TakePendingReviewUndoNote(prompt));

                // Check if CURRENTLY RUNNING provider is WSL-based (not CodexNative, CursorAgentNative).
                // Hoisted out of the hasFiles branch so the large-prompt-as-file path can use it too.
                bool isWSLProvider = IsWslProvider(_currentRunningProvider);

                // If files are attached, include their paths in the prompt
                if (hasFiles)
                {
                    fullPrompt.Append(BuildAttachmentPromptBlock(attachedImagePaths, isWSLProvider));
                }

                // Add user's prompt text (if any)
                if (!string.IsNullOrEmpty(prompt))
                {
                    fullPrompt.AppendLine(prompt);
                }

                // Add to prompt history (before clearing) - only if there's text
                if (!string.IsNullOrEmpty(prompt))
                {
                    AddToPromptHistory(prompt, attachedImagePaths.ToList());
                }

                // Ensure tracking is active and reset baseline before sending prompt
                await EnsureDiffTrackingStartedAsync(false);

                // Everything from here on touches the control and the agent session, and the await
                // above is not guaranteed to have resumed on the UI thread. A no-op when it did.
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // Auto-open changes view if enabled and project is in git
                if (_settings != null && _settings.AutoOpenChangesOnPrompt && !string.IsNullOrEmpty(_gitRepositoryRoot))
                {
                    await AutoOpenChangesViewAsync();
                }

                // Send to terminal
                string finalPrompt = fullPrompt.ToString();
                string textToSend = finalPrompt;

                // Native mode delivers the prompt over the agent's structured channel. None of the
                // clipboard / keystroke / large-prompt-as-file handling below applies there — all of
                // it exists only because a console window is a lossy input device.
                if (IsNativeModeActive)
                {
                    // Clear the panel's prompt and attachments immediately: the native turn may take a
                    // long time and the user should not see the sent prompt stuck in the input box.
                    FinishPromptSubmission();

                    // Sent from the panel's prompt box while the chat tab is closed: reopen it so the
                    // answer has somewhere to be read.
                    ReopenClosedChatTab();

                    // Both Windows and WSL Codex accept follow-ups in native chat while their current
                    // one-shot process is running, and Devin accepts them mid-turn as steering. Do not
                    // keep the prompt-submission guard held for the duration of that turn: the native
                    // send path owns serialization from here.
                    if (AcceptsNativeFollowUpsWhileBusy(_currentRunningProvider))
                    {
#pragma warning disable VSSDK007 // Deliberately detached: the native send owns the long-running turn
                        ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
                        {
                            await SendPromptToNativeAgentAsync(finalPrompt);
                        }).FileAndForget("claudecode/codexnative/send");
#pragma warning restore VSSDK007
                        return;
                    }

                    await SendPromptToNativeAgentAsync(finalPrompt);
                    return;
                }

                // "Track agent changes for review": snapshot before the prompt reaches the terminal
                await BeginPendingReviewTurnAsync(PendingReviewTerminalTurnKey);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // "Disable clipboard" mode (issue #61): never touch the clipboard. Always write the
                // prompt to a temp file and inject only a short reference via simulated keystrokes, so
                // an app holding the clipboard can't break the send. Only available with conhost
                // (Command Prompt) — Windows Terminal (_wtTabBarHeight > 0) doesn't accept the posted
                // WM_CHAR keystrokes, so fall back to the normal clipboard paste path there.
                // PI is excluded: its TUI reacts to per-character WM_CHAR by flooding the input with
                // cursor-position responses and crashing (issue #82), so it must use the clipboard
                // paste path regardless — the prompt is still written to a file so the pasted
                // reference stays short.
                bool disableClipboardRequested = _settings != null
                    && _settings.DisableClipboardSend
                    && _wtTabBarHeight == 0;
                bool isPiProvider = _currentRunningProvider == AiProvider.Pi;
                // Reasonix is a TUI like PI — per-character keystrokes flood it, so keep it on the
                // clipboard/WM_COMMAND paste path even when "Disable clipboard" is on.
                bool isReasonix = _currentRunningProvider == AiProvider.Reasonix;
                // Devin (native) is the same `devin` TUI as Devin — keep it on the clipboard
                // paste path too so per-character keystrokes don't flood it.
                bool isDevinNative = _currentRunningProvider == AiProvider.DevinNative;
                // Windows 10's console host has no bracketed-paste support, so a TUI receives the
                // delivered text as ordinary keystrokes. Under that host the per-character WM_CHAR
                // path floods the agent's input the same way it did before the issue #83 fix — the
                // reporter saw the flood persist with "Disable clipboard" enabled. Keep Windows 10
                // on the handle-targeted conhost paste (one WM_COMMAND, no synthetic keystrokes),
                // and send the prompt as a short file reference so the burst stays minimal.
                bool legacyWin10Conhost = _wtTabBarHeight == 0 && IsLegacyWindows10Console();
                bool clipboardFree = disableClipboardRequested && !isPiProvider && !isReasonix
                                     && !isDevinNative && !legacyWin10Conhost;

                // Save the prompt to a temp file and send only a short reference when either:
                //   • "Disable clipboard" is on (always, so the keystroke/paste payload stays short), or
                //   • "Send large prompts as file" is on and the prompt exceeds the ~1 KB conhost
                //     paste-buffer threshold (avoids front-truncation of large pastes, see issue #48), or
                //   • the prompt is over that same threshold and the legacy Windows 10 console host
                //     is in use — there a paste reaches the agent as plain keystrokes, and a long
                //     one is what the CLI turns into a runaway series of pasted-text blocks
                //     (issue #83), so the file reference is forced regardless of the setting.
                // In all cases the "Files attached:" list is preserved by living inside the file.
                const int LargePromptThresholdChars = 1024;
                bool writeToFile = !string.IsNullOrEmpty(finalPrompt)
                    && (disableClipboardRequested
                        || (legacyWin10Conhost && finalPrompt.Length > LargePromptThresholdChars)
                        || (_settings != null
                            && _settings.SendLargePromptsAsFile
                            && finalPrompt.Length > LargePromptThresholdChars));

                if (writeToFile)
                {
                    try
                    {
                        string sessionDir = Path.Combine(Path.GetTempPath(), "ClaudeCodeVS_Session", Guid.NewGuid().ToString());
                        Directory.CreateDirectory(sessionDir);
                        string promptFile = Path.Combine(sessionDir, $"prompt-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                        File.WriteAllText(promptFile, finalPrompt, new UTF8Encoding(false));

                        string displayPath = isWSLProvider ? ConvertToWslPath(promptFile) : promptFile;
                        textToSend = $"Read and follow: {displayPath}";
                        Debug.WriteLine($"Prompt ({finalPrompt.Length} chars) saved to: {promptFile}");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Failed to save prompt to file, falling back to inline send: {ex.Message}");
                        // Fall back to inline send (keystrokes or paste, depending on mode)
                        textToSend = finalPrompt;
                    }
                }

                Debug.WriteLine($"Sending prompt to terminal ({textToSend.Length} chars): {textToSend.Substring(0, Math.Min(200, textToSend.Length))}...");
                if (clipboardFree)
                {
                    await SendTextViaKeystrokesAsync(textToSend);
                }
                else
                {
                    await SendTextToTerminalAsync(textToSend);
                }

                FinishPromptSubmission();
            }
            catch (Exception ex)
            {
                MessageBox.Show(L("Error sending prompt: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                // Always release the re-entrancy guard and re-enable the button, even on error.
                _isSendingPrompt = false;
                if (SendPromptButton != null) SendPromptButton.IsEnabled = true;
            }
        }

        /// <summary>
        /// Post-send housekeeping shared by the terminal and native-mode paths: clears the prompt box
        /// and attachments, resets history navigation and refreshes the usage bars.
        /// </summary>
        private void FinishPromptSubmission()
        {
            // Clear prompt and images
            PromptTextBox.Clear();
            ClearAttachedImages();

            // Reset image counter after sending prompt
            imageCounter = 1;

            // Reset history navigation
            _historyIndex = -1;
            _tempCurrentText = string.Empty;

            // Refresh inline usage bars (throttled internally)
            _ = RefreshInlineUsageAsync();

            // Arm the "On Agent Finish" watcher (Claude Code only; no-op when disabled).
            // Skipped in native mode: there the turn ends on an explicit protocol event, so the whole
            // AttachConsole/idle-heuristic machinery would only produce false positives.
            if (!IsNativeModeActive)
            {
                _ = ArmAgentCompletionWatcherAsync();
            }
        }

        #endregion

        #region Mouse Pointer Visibility

        /// <summary>
        /// Forces the mouse pointer visible again after Windows' "Hide pointer while typing"
        /// (<c>SPI_SETMOUSEVANISH</c>, on by default) has hidden it with <c>SetCursor(NULL)</c>.
        ///
        /// <para>
        /// Windows normally restores the pointer on the next mouse move, when the window under it
        /// handles <c>WM_SETCURSOR</c>. That fails here for two compounding reasons (issue #122):
        /// <c>SetParent</c> permanently joins the embedded terminal's input queue with the VS UI
        /// thread (see issue #65), so both share one pointer-visibility state; and while an agent
        /// streams output the terminal thread can stop pumping messages long enough that the
        /// <c>WM_SETCURSOR</c> which would restore the pointer is never processed. The pointer then
        /// stays invisible until the user happens to move over a VS window that is still pumping.
        /// Codex shows it most because its TUI repaints continuously, saturating the terminal thread
        /// for the whole reply.
        /// </para>
        ///
        /// <para>
        /// Calling <c>SetCursor</c> directly sidesteps <c>WM_SETCURSOR</c> entirely. The shape is
        /// chosen from what sits under the pointer so the correction is invisible to the user; any
        /// real mouse move afterwards re-asserts the proper cursor through the normal path anyway.
        /// </para>
        /// </summary>
        private void RestoreMousePointer()
        {
            try
            {
                IntPtr cursor = LoadCursor(IntPtr.Zero, new IntPtr(IsPointerOverTerminal() ? IDC_ARROW : IDC_IBEAM));
                if (cursor != IntPtr.Zero)
                {
                    SetCursor(cursor);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error restoring mouse pointer: {ex.Message}");
            }
        }

        /// <summary>
        /// True when the pointer sits over the embedded terminal, which wants the arrow rather than
        /// the prompt box's I-beam. Win32-only (no WPF hit test) so it is safe to call from the send
        /// path regardless of thread.
        /// </summary>
        private bool IsPointerOverTerminal()
        {
            if (terminalHandle == IntPtr.Zero || !IsWindow(terminalHandle))
            {
                return false;
            }

            if (!GetCursorPos(out POINT point))
            {
                return false;
            }

            return GetWindowRect(terminalHandle, out RECT rect)
                   && point.x >= rect.Left && point.x < rect.Right
                   && point.y >= rect.Top && point.y < rect.Bottom;
        }

        #endregion

        #region Keyboard Input Handling

        /// <summary>
        /// Handles KeyDown event for the prompt textbox.
        /// When Send-with-Enter is enabled, Enter sends the prompt;
        /// Shift+Enter or Ctrl+Enter inserts a newline.
        /// When disabled, Enter inserts a newline (default TextBox behavior).
        /// </summary>
        private void PromptTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (e.Key == Key.Enter && _settings?.SendWithEnter != false)
            {
                // Plain Enter sends the prompt (modifier cases handled in PreviewKeyDown)
                e.Handled = true;
                SendButton_Click(sender, null);
            }
        }

        /// <summary>
        /// Handles PreviewKeyDown event for the prompt textbox
        /// Catches Enter before TextBox processes it, and handles Ctrl+V for image paste, Ctrl+Up/Down for history
        /// </summary>
        private void PromptTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            RestoreMousePointer();

            // Note prompt typing so the "On Agent Finish" watcher pauses its console read (its
            // AttachConsole can bounce focus out of the prompt mid-keystroke), and keep the WPF
            // focus guard alive so the cross-process terminal can't steal focus while the user
            // types the next prompt during active generation.
            _lastPromptKeyUtc = DateTime.UtcNow;
            EnsureWpfPromptFocusGuardRunning();

            // When the "@" file/folder picker is open, let it consume navigation/commit keys
            // (Up/Down/Enter/Tab/Esc) before history navigation or send-on-Enter runs.
            if (HandleAtMentionKey(GetAtMentionPanelTarget(), e)) return;

            if (ChatTranscriptView.AcceptsSuggestion(e.Key, Keyboard.Modifiers, PromptTextBox.Text, PanelPromptSuggestion))
            {
                PromptTextBox.Text = PanelPromptSuggestion;
                PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
                e.Handled = true;
                return;
            }

            // Handle Ctrl+Up/Down for prompt history navigation
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.Up)
                {
                    SetHistoryNavigationTarget(null);
                    NavigateHistoryUp();
                    e.Handled = true;
                    return;
                }
                else if (e.Key == Key.Down)
                {
                    SetHistoryNavigationTarget(null);
                    NavigateHistoryDown();
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.Enter)
            {
                bool sendWithEnter = _settings?.SendWithEnter != false;
                bool sendWithCtrlEnter = _settings?.SendWithCtrlEnter == true;
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

                if (sendWithEnter)
                {
                    if (shift || ctrl)
                    {
                        // Shift+Enter or Ctrl+Enter: insert newline at caret
                        // The caret goes after whatever the insert left selected: the "\n", or nothing
                        // when the bullet-list rules (issue #269) already continued/ended the list and
                        // placed the caret themselves.
                        PromptTextBox.SelectedText = "\n";
                        if (PromptTextBox.SelectionLength > 0)
                        {
                            PromptTextBox.CaretIndex = PromptTextBox.SelectionStart + PromptTextBox.SelectionLength;
                        }
                        e.Handled = true;
                        return;
                    }

                    // Plain Enter: send prompt
                    e.Handled = true;
                    SendButton_Click(sender, null);
                    return;
                }

                if (sendWithCtrlEnter && ctrl)
                {
                    // Ctrl+Enter sends; plain/Shift+Enter fall through to the default newline.
                    // Guards against accidentally sending an incomplete prompt with a stray Enter.
                    e.Handled = true;
                    SendButton_Click(sender, null);
                    return;
                }

                // Plain Enter (and Shift+Enter): let TextBox insert a newline by default.
            }

            // Preserve paste-image shortcut even with new behavior
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (TryPasteImage())
                {
                    e.Handled = true;
                }
            }
        }

        #endregion

        #region Prompt Font Zoom

        /// <summary>
        /// Handles Ctrl+Scroll on the prompt textbox to increase/decrease font size
        /// </summary>
        private void PromptTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                double newSize = PromptTextBox.FontSize + (e.Delta > 0 ? 1 : -1);
                newSize = Math.Max(8, Math.Min(24, newSize));
                PromptTextBox.FontSize = newSize;
                if (_settings != null)
                {
                    _settings.PromptFontSize = newSize;
                    SaveSettings();
                }
                e.Handled = true;
            }
        }

        #endregion

        #region Prompt History Navigation

        /// <summary>
        /// Adds a prompt to the history and saves settings
        /// </summary>
        /// <param name="prompt">The prompt text to add</param>
        /// <param name="filePaths">The file paths attached to this prompt</param>
        /// <param name="session">The parallel chat tab it was sent from; null for the panel and its own chat</param>
        private void AddToPromptHistory(string prompt, List<string> filePaths, NativeChatSessionState session = null)
        {
            if (string.IsNullOrWhiteSpace(prompt))
                return;

            // Ensure settings and history are initialized
            if (_settings == null)
                _settings = new ClaudeCodeSettings();
            if (_settings.PromptHistory == null)
                _settings.PromptHistory = new System.Collections.Generic.List<PromptHistoryEntry>();

            // Every prompt the user sends comes through here, so this is also where the "Keep last
            // prompt visible" hint learns what to show — in the chat the prompt was sent from only.
            if (session != null)
            {
                session.ChatTranscript.LastSentPrompt = prompt;
            }
            else
            {
                _lastSentPrompt = prompt;
                UpdateLastPromptHint();
                if (ChatTranscript != null) ChatTranscript.LastSentPrompt = prompt;
            }

            // Remove duplicate if it exists (same text)
            _settings.PromptHistory.RemoveAll(e => e.Text == prompt);

            // Add to end (most recent)
            _settings.PromptHistory.Add(new PromptHistoryEntry
            {
                Text = prompt,
                FilePaths = filePaths != null ? new List<string>(filePaths) : new List<string>()
            });

            // Keep only the last MaxHistorySize items
            if (_settings.PromptHistory.Count > MaxHistorySize)
            {
                _settings.PromptHistory.RemoveAt(0);
            }

            // Save to settings file
            SaveSettings();
        }

        /// <summary>
        /// Points history navigation at the chat tab the keystroke came from, so the recalled prompt
        /// appears in the box the user is typing in. Switching boxes restarts the walk from the newest
        /// entry — carrying the previous box's position over would recall a prompt from nowhere.
        /// </summary>
        private void SetHistoryNavigationTarget(NativeChatSessionState session)
        {
            if (ReferenceEquals(_historyTargetSession, session))
            {
                return;
            }

            _historyTargetSession = session;
            _historyIndex = -1;
            _tempCurrentText = string.Empty;
            _tempCurrentFiles = new List<string>();
        }

        /// <summary>
        /// The composer history navigation writes to: the chat tab the keystroke came from, the
        /// default transcript while the user is typing there, and null for the panel's prompt box.
        /// Without this the ↑ key in a chat tab would silently rewrite the hidden panel prompt.
        /// </summary>
        private ChatTranscriptView HistoryTargetTranscript
        {
            get
            {
                if (_historyTargetSession?.ChatTranscript != null)
                {
                    return _historyTargetSession.ChatTranscript;
                }

                return ChatTranscript != null && ChatTranscript.ComposerHasFocus ? ChatTranscript : null;
            }
        }

        private string GetHistoryPromptText()
        {
            ChatTranscriptView target = HistoryTargetTranscript;
            return target != null ? target.ComposerText : PromptTextBox.Text;
        }

        /// <summary>
        /// Shows a recalled prompt with the caret on a fresh blank line after it, so the user can
        /// immediately keep typing without disturbing the recalled text, or backspace once to get to
        /// its end and trim the last few words (issue #152). The blank line is only added for actual
        /// history entries — restoring the user's own in-progress draft (<paramref name="isHistoryEntry"/>
        /// false) must not silently append a newline to text they never typed.
        /// </summary>
        private void SetHistoryPromptText(string text, bool isHistoryEntry)
        {
            string value = text ?? string.Empty;
            if (isHistoryEntry && value.Length > 0)
            {
                value += Environment.NewLine;
            }

            ChatTranscriptView target = HistoryTargetTranscript;
            if (target != null)
            {
                target.SetComposerText(value);
                return;
            }

            PromptTextBox.Text = value;
            PromptTextBox.SelectionStart = value.Length;
        }

        /// <summary>
        /// Restores a history entry's attachments into whichever list feeds the prompt box being
        /// navigated — the chat tab's own staged files, or the panel's.
        /// </summary>
        private void RestoreHistoryAttachments(List<string> filePaths)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_historyTargetSession != null)
            {
                _historyTargetSession.AttachedFiles.Clear();
                AddSessionAttachments(_historyTargetSession, filePaths ?? new List<string>());
                UpdateSessionAttachmentChips(_historyTargetSession);
                return;
            }

            RestoreFilesFromHistory(filePaths);
        }

        /// <summary>
        /// Navigates up in the prompt history (to older prompts)
        /// </summary>
        private void NavigateHistoryUp()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings?.PromptHistory == null || _settings.PromptHistory.Count == 0)
                return;

            // First time navigating? Save current text and files
            if (_historyIndex == -1)
            {
                _tempCurrentText = GetHistoryPromptText();
                _tempCurrentFiles = attachedImagePaths.ToList();
                _historyIndex = _settings.PromptHistory.Count;
            }

            // Move to previous item (if possible)
            if (_historyIndex > 0)
            {
                _historyIndex--;
                var entry = _settings.PromptHistory[_historyIndex];
                SetHistoryPromptText(entry.Text, isHistoryEntry: true);
                RestoreHistoryAttachments(entry.FilePaths);
            }
        }

        /// <summary>
        /// Navigates down in the prompt history (to newer prompts)
        /// </summary>
        private void NavigateHistoryDown()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings?.PromptHistory == null || _historyIndex == -1)
                return;

            // Move to next item
            _historyIndex++;

            // If we've gone past the end, restore the temp text and files
            if (_historyIndex >= _settings.PromptHistory.Count)
            {
                SetHistoryPromptText(_tempCurrentText, isHistoryEntry: false);
                RestoreHistoryAttachments(_tempCurrentFiles);
                _historyIndex = -1;
                _tempCurrentText = string.Empty;
                _tempCurrentFiles = new List<string>();
            }
            else
            {
                var entry = _settings.PromptHistory[_historyIndex];
                SetHistoryPromptText(entry.Text, isHistoryEntry: true);
                RestoreHistoryAttachments(entry.FilePaths);
            }
        }

        private static string GetUniquePromptAttachmentPath(string promptDirectory, string fileName)
        {
            string safeFileName = string.IsNullOrWhiteSpace(fileName) ? "attachment" : fileName;
            string candidate = Path.Combine(promptDirectory, safeFileName);
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            string nameWithoutExtension = Path.GetFileNameWithoutExtension(safeFileName);
            string extension = Path.GetExtension(safeFileName);
            for (int index = 2; ; index++)
            {
                candidate = Path.Combine(promptDirectory, $"{nameWithoutExtension}_{index}{extension}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        /// <summary>
        /// Clears the prompt history
        /// </summary>
        private void ClearPromptHistory()
        {
            if (_settings == null)
                _settings = new ClaudeCodeSettings();

            _settings.PromptHistory?.Clear();
            _historyIndex = -1;
            _tempCurrentText = string.Empty;
            _tempCurrentFiles = new List<string>();
            RefreshLastPromptHints(forget: true);

            SaveSettings();

            MessageBox.Show(L("Prompt history cleared."), L("History Cleared"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows the last prompt sent, dimmed, over the prompt box while the box is empty and
        /// "Keep last prompt visible" is on (issue #201); hides it otherwise. Called whenever the box's
        /// text, the last prompt or the setting changes. Only the box's own text decides — a prompt
        /// recalled with Ctrl+Up or anything typed replaces the hint, so it can never be sent by mistake.
        /// </summary>
        private void UpdateLastPromptHint()
        {
            if (LastPromptHint == null || PromptTextBox == null)
                return;

            // The agent's suggestion for the next prompt comes first: Tab takes it.
            string suggestion = PanelPromptSuggestion;
            if (suggestion.Length > 0 && string.IsNullOrEmpty(PromptTextBox.Text))
            {
                UI.LastPromptHint.ShowSuggestion(LastPromptHint, suggestion);
                LastPromptHint.Visibility = Visibility.Visible;
                return;
            }

            bool show = _settings?.KeepLastPromptVisible == true
                        && !string.IsNullOrEmpty(_lastSentPrompt)
                        && string.IsNullOrEmpty(PromptTextBox.Text);

            if (!show)
            {
                LastPromptHint.Visibility = Visibility.Collapsed;
                return;
            }

            UI.LastPromptHint.Show(LastPromptHint, _lastSentPrompt);
            LastPromptHint.Visibility = Visibility.Visible;
        }

        /// <summary>The suggestion the panel's own chat offers for the next prompt; empty when there is none.</summary>
        private string PanelPromptSuggestion
        {
            get { return IsNativeModeActive && ChatTranscript != null ? ChatTranscript.PromptSuggestion : string.Empty; }
        }

        /// <summary>
        /// Applies "Keep last prompt visible" and "Suggest the next prompt" to the panel's prompt box and to every open chat after the
        /// setting changed. Each chat keeps its own last prompt; <paramref name="forget"/> drops them all.
        /// </summary>
        private void RefreshLastPromptHints(bool forget = false)
        {
            ChatTranscriptView.KeepLastPromptVisible = _settings?.KeepLastPromptVisible == true;
            ChatTranscriptView.ShowPromptSuggestions = _settings?.PromptSuggestionsEnabled != false;
            if (forget) _lastSentPrompt = string.Empty;
            UpdateLastPromptHint();

            var transcripts = new List<ChatTranscriptView> { ChatTranscript };
            lock (_sessionLock)
            {
                transcripts.AddRange(_nativeSessions.Values.Select(s => s.ChatTranscript));
            }

            foreach (ChatTranscriptView transcript in transcripts)
            {
                if (transcript == null) continue;

                if (forget) transcript.LastSentPrompt = string.Empty;
                else transcript.UpdateComposerPlaceholder();
            }
        }

        /// <summary>
        /// Handles context menu click to clear prompt history
        /// </summary>
        private void ClearPromptHistoryMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ClearPromptHistory();
        }

        #endregion

        #region Editor Selection Integration

        /// <summary>
        /// Language identifier mapping from file extensions to markdown code fence language IDs
        /// </summary>
        private static readonly Dictionary<string, string> _languageMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".cs", "csharp" }, { ".vb", "vb" }, { ".fs", "fsharp" },
            { ".py", "python" }, { ".js", "javascript" }, { ".ts", "typescript" },
            { ".jsx", "jsx" }, { ".tsx", "tsx" },
            { ".java", "java" }, { ".kt", "kotlin" }, { ".scala", "scala" },
            { ".cpp", "cpp" }, { ".cc", "cpp" }, { ".cxx", "cpp" },
            { ".c", "c" }, { ".h", "c" }, { ".hpp", "cpp" },
            { ".go", "go" }, { ".rs", "rust" }, { ".swift", "swift" },
            { ".rb", "ruby" }, { ".php", "php" }, { ".lua", "lua" },
            { ".r", "r" }, { ".m", "objectivec" }, { ".mm", "objectivec" },
            { ".html", "html" }, { ".htm", "html" }, { ".css", "css" },
            { ".scss", "scss" }, { ".less", "less" }, { ".sass", "sass" },
            { ".xml", "xml" }, { ".xaml", "xml" }, { ".json", "json" },
            { ".yaml", "yaml" }, { ".yml", "yaml" }, { ".toml", "toml" },
            { ".sql", "sql" }, { ".sh", "bash" }, { ".bash", "bash" },
            { ".ps1", "powershell" }, { ".psm1", "powershell" },
            { ".bat", "batch" }, { ".cmd", "batch" },
            { ".md", "markdown" }, { ".rst", "rst" },
            { ".dart", "dart" }, { ".ex", "elixir" }, { ".exs", "elixir" },
            { ".zig", "zig" }, { ".nim", "nim" }, { ".v", "v" },
        };

        /// <summary>
        /// Gets the markdown language identifier for a file extension
        /// </summary>
        private static string GetLanguageIdFromExtension(string extension)
        {
            if (string.IsNullOrEmpty(extension))
                return string.Empty;

            return _languageMap.TryGetValue(extension, out string langId) ? langId : string.Empty;
        }

        private static bool TryGetRelativePathUnderDirectory(string fullPath, string directory, out string relativePath)
        {
            relativePath = null;
            if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(directory))
            {
                return false;
            }

            try
            {
                string normalizedFullPath = Path.GetFullPath(fullPath);
                string normalizedDirectory = Path.GetFullPath(directory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                    Path.DirectorySeparatorChar;

                if (!normalizedFullPath.StartsWith(normalizedDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                relativePath = normalizedFullPath.Substring(normalizedDirectory.Length);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Handles the grab selection toolbar button click.
        /// Gets the current editor selection and inserts it into the prompt.
        /// </summary>
        private void GrabSelectionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                if (!TryGetActiveEditorSelection(out string code, out string filePath, out int startLine, out int endLine))
                {
                    return;
                }

                InsertCodeSnippetIntoPrompt(code, filePath, startLine, endLine);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error grabbing editor selection: {ex.Message}");
            }
        }

        /// <summary>
        /// Reads the selection in the active editor document. Shows the "no document" / "no
        /// selection" message and returns false when there is nothing to insert. Shared by the
        /// panel's 📎 menu and the native chat composer's 📎 menu.
        /// </summary>
        private bool TryGetActiveEditorSelection(out string code, out string filePath, out int startLine, out int endLine)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            code = null;
            filePath = null;
            startLine = 0;
            endLine = 0;

            var dte = Package.GetGlobalService(typeof(EnvDTE.DTE)) as EnvDTE.DTE;
            if (dte?.ActiveDocument == null)
            {
                MessageBox.Show(L("No active document open in the editor."),
                    L("No Document"), MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            var selection = dte.ActiveDocument.Selection as EnvDTE.TextSelection;
            if (selection == null || string.IsNullOrEmpty(selection.Text))
            {
                MessageBox.Show(L("No text selected in the active editor.\nPlease select some code first."),
                    L("No Selection"), MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            code = selection.Text;
            filePath = dte.ActiveDocument.FullName;
            startLine = selection.TopLine;
            endLine = selection.BottomLine;
            return true;
        }

        /// <summary>
        /// Builds the "@relative/path " reference to the file open in the active editor tab, or
        /// shows the "no document" message and returns null. Shared by the panel's 📎 menu and the
        /// native chat composer's 📎 menu.
        /// </summary>
        private string BuildActiveFilePathReference()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var dte = Package.GetGlobalService(typeof(EnvDTE.DTE)) as EnvDTE.DTE;
            if (dte?.ActiveDocument == null)
            {
                MessageBox.Show(L("No active document open in the editor."),
                    L("No Document"), MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }

            string filePath = dte.ActiveDocument.FullName;
            string displayPath = filePath;
            if (TryGetRelativePathUnderDirectory(filePath, _lastWorkspaceDirectory, out string relativePath))
            {
                displayPath = relativePath;
            }

            return "@" + displayPath.Replace('\\', '/') + " ";
        }

        /// <summary>
        /// Handles the "Insert Active File Path" menu item. Drops an "@relative/path" reference to
        /// the file open in the active editor tab into the prompt, without any code or selection —
        /// the "Active Document" equivalent from other AI chat extensions (issue #127). Uses the same
        /// "@" token the file/folder picker in <see cref="ClaudeCodeControl.AtMention"/> writes, so the
        /// agent resolves it as a normal file reference.
        /// </summary>
        private void InsertActiveFilePathMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                string insert = BuildActiveFilePathReference();
                if (insert == null)
                {
                    return;
                }

                string currentText = PromptTextBox.Text;

                int caretIndex = PromptTextBox.CaretIndex;
                if (caretIndex >= 0 && caretIndex <= currentText.Length)
                {
                    PromptTextBox.Text = currentText.Insert(caretIndex, insert);
                    PromptTextBox.CaretIndex = caretIndex + insert.Length;
                }
                else
                {
                    PromptTextBox.Text = currentText + insert;
                    PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
                }

                PromptTextBox.Focus();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error inserting active file path: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds the markdown-formatted code snippet ("File: ..." header plus fenced code, unless
        /// reference-only mode is on) shared by every "insert without sending" destination —
        /// currently the panel prompt box and, when the chat is in its own tab, the native chat
        /// composer. Does not include the leading separator; callers add that based on their own
        /// target's existing text via <see cref="PrependSeparatorIfNeeded"/>.
        /// </summary>
        private string BuildCodeSnippetText(string code, string filePath, int startLine, int endLine)
        {
            string displayPath = filePath;
            if (TryGetRelativePathUnderDirectory(filePath, _lastWorkspaceDirectory, out string relativePath))
            {
                displayPath = relativePath;
            }

            string extension = Path.GetExtension(filePath);
            string langId = GetLanguageIdFromExtension(extension);

            var snippet = new StringBuilder();

            if (startLine == endLine)
            {
                snippet.AppendLine($"File: {displayPath} (line {startLine})");
            }
            else
            {
                snippet.AppendLine($"File: {displayPath} (lines {startLine}-{endLine})");
            }

            if (_settings?.SendSelectionReferenceOnly != true)
            {
                snippet.AppendLine($"```{langId}");
                snippet.AppendLine(code.TrimEnd('\r', '\n'));
                snippet.AppendLine("```");
                snippet.AppendLine();
            }

            return snippet.ToString();
        }

        /// <summary>Prepends a blank-line separator when <paramref name="existingText"/> doesn't already end one.</summary>
        private static string PrependSeparatorIfNeeded(string snippetBody, string existingText)
        {
            if (!string.IsNullOrEmpty(existingText) && !existingText.EndsWith("\n") && !existingText.EndsWith("\r"))
            {
                return Environment.NewLine + snippetBody;
            }

            return snippetBody;
        }

        /// <summary>
        /// Inserts a formatted code snippet without sending it, so the user can add context before
        /// sending themselves. Called from the toolbar button and the editor context menu command
        /// ("Send Selection to Claude Code").
        /// <para>
        /// In terminal mode, and in Native mode while the chat is still docked in the panel, the
        /// panel's own prompt box is the live input, so the snippet goes there as before. Once
        /// Native mode's chat has detached to its own tab the panel's prompt box is collapsed (only
        /// the "Show Chat" button remains) — the snippet would land somewhere invisible, so it is
        /// routed to that tab's own composer instead.
        /// </para>
        /// </summary>
        public void InsertCodeSnippetIntoPrompt(string code, string filePath, int startLine, int endLine)
        {
            try
            {
                string snippetBody = BuildCodeSnippetText(code, filePath, startLine, endLine);

                if (IsChatDetachedToOwnTab)
                {
#pragma warning disable VSSDK007, VSTHRD110
                    _ = ThreadHelper.JoinableTaskFactory.RunAsync(() => InsertCodeSnippetIntoNativeChatAsync(snippetBody));
#pragma warning restore VSSDK007, VSTHRD110
                    return;
                }

                string currentText = PromptTextBox.Text;
                string snippet = PrependSeparatorIfNeeded(snippetBody, currentText);

                // Insert at current cursor position or append
                int caretIndex = PromptTextBox.CaretIndex;
                if (caretIndex >= 0 && caretIndex < currentText.Length && !string.IsNullOrEmpty(currentText))
                {
                    PromptTextBox.Text = currentText.Insert(caretIndex, snippet);
                    PromptTextBox.CaretIndex = caretIndex + snippet.Length;
                }
                else
                {
                    PromptTextBox.Text = currentText + snippet;
                    PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
                }

                // Focus the prompt for the user to type their question
                PromptTextBox.Focus();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error inserting code snippet: {ex.Message}");
            }
        }

        /// <summary>
        /// Maintainer toggle for the optional "📥 Paste from Clipboard" entry in the attach
        /// dropdown menu. When false (default) the entry is hidden in <see cref="ClaudeCodeControl"/>'s
        /// constructor. Flip this to true to expose the feature to users.
        ///
        /// The entry pastes short clipboard text inline into the prompt, but for clipboard
        /// content above the conhost truncation threshold it saves the text to a temp file
        /// and attaches it instead — a workaround for the conhost INPUT_RECORD buffer
        /// overflow that drops the front of large pastes (see issue #48).
        /// </summary>
        private const bool EnablePasteFromClipboardMenu = false;

        /// <summary>
        /// Handles the "Paste from Clipboard" menu item.
        /// Short clipboard text is inserted into the prompt textbox at the caret;
        /// large text is written to a temp file and attached (same path as the
        /// regular Attach File flow), avoiding conhost paste-buffer truncation.
        /// </summary>
        private void PasteFromClipboardMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                // 1) File-drop list: clipboard holds a list of file paths (e.g. files copied
                //    from Explorer). Attach them directly without copying.
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    int added = 0;
                    foreach (string path in files)
                    {
                        if (!string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path)))
                        {
                            attachedImagePaths.Add(path);
                            added++;
                        }
                    }
                    if (added > 0)
                    {
                        UpdateImageDropDisplay();
                        PromptTextBox.Focus();
                        Debug.WriteLine($"Attached {added} file(s) from clipboard file drop list");
                        return;
                    }
                }

                // 2) Image content: reuse the existing image-paste pipeline which saves the
                //    bitmap as PNG into the temp image directory and attaches it.
                //    TryPasteImage() intentionally skips when text is also present (Excel etc.),
                //    so falls through to the text branch below in that case.
                if (TryPasteImage())
                {
                    PromptTextBox.Focus();
                    return;
                }

                // 3) Text content: small text goes inline at the caret, large text is saved
                //    to a temp file and attached (avoids conhost paste-buffer truncation).
                if (Clipboard.ContainsText())
                {
                    string clipboardText;
                    try
                    {
                        clipboardText = Clipboard.GetText();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(L("Could not read clipboard: {0}", ex.Message),
                            L("Clipboard Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    if (string.IsNullOrEmpty(clipboardText))
                    {
                        MessageBox.Show(L("Clipboard text is empty."),
                            L("Nothing to Paste"), MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    // Same threshold as SendButton_Click — below it inline pastes are safe,
                    // above it conhost would truncate the front.
                    const int LargePasteThresholdChars = 1024;

                    if (clipboardText.Length <= LargePasteThresholdChars)
                    {
                        // Short paste: insert at caret position.
                        string currentText = PromptTextBox.Text ?? string.Empty;
                        int caretIndex = PromptTextBox.CaretIndex;
                        if (caretIndex >= 0 && caretIndex < currentText.Length && !string.IsNullOrEmpty(currentText))
                        {
                            PromptTextBox.Text = currentText.Insert(caretIndex, clipboardText);
                            PromptTextBox.CaretIndex = caretIndex + clipboardText.Length;
                        }
                        else
                        {
                            PromptTextBox.Text = currentText + clipboardText;
                            PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
                        }
                        PromptTextBox.Focus();
                        return;
                    }

                    // Large paste: write to a session temp file and attach it.
                    try
                    {
                        string sessionDir = Path.Combine(Path.GetTempPath(), "ClaudeCodeVS_Session", Guid.NewGuid().ToString());
                        Directory.CreateDirectory(sessionDir);
                        string pasteFile = Path.Combine(sessionDir, $"paste-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
                        File.WriteAllText(pasteFile, clipboardText, new UTF8Encoding(false));

                        attachedImagePaths.Add(pasteFile);
                        UpdateImageDropDisplay();
                        PromptTextBox.Focus();
                        Debug.WriteLine($"Pasted clipboard ({clipboardText.Length} chars) attached as file: {pasteFile}");
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(L("Could not save clipboard to file: {0}", ex.Message),
                            L("Paste Failed"), MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    return;
                }

                // 4) Nothing usable.
                MessageBox.Show(L("Clipboard does not contain text, an image, or a file list."),
                    L("Nothing to Paste"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error in PasteFromClipboardMenuItem_Click: {ex.Message}");
            }
        }

        #endregion
    }
}
