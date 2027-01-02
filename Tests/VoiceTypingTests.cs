/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Unit tests for the native chat composer's voice typing button (Windows Win+H).
 *
 * *******************************************************************************************************************/

using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeCodeVS;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class VoiceTypingTests
    {
        [TestMethod]
        public void DefaultSetting_IsOn()
        {
            Assert.IsTrue(new ClaudeCodeSettings().ShowVoiceTypingButton);
        }

        [TestMethod]
        public void SettingsFromBeforeTheNewDefault_TurnOnOnce()
        {
            var settings = new ClaudeCodeSettings { ShowVoiceTypingButton = false };
            ClaudeCodeControl.MigrateVoiceTypingDefaultOn(settings, "{\"ShowVoiceTypingButton\": false}");
            Assert.IsTrue(settings.ShowVoiceTypingButton);
            Assert.IsTrue(settings.VoiceTypingDefaultOnMigrated);

            // Turned off afterwards: the saved marker keeps the user's choice.
            settings.ShowVoiceTypingButton = false;
            ClaudeCodeControl.MigrateVoiceTypingDefaultOn(settings, Newtonsoft.Json.JsonConvert.SerializeObject(settings));
            Assert.IsFalse(settings.ShowVoiceTypingButton);
        }

        [TestMethod]
        public void WinHSequence_HoldsWinAroundH()
        {
            var sequence = VoiceTyping.WinHSequence();

            Assert.AreEqual(4, sequence.Length);
            Assert.AreEqual((VoiceTyping.VK_LWIN, false), sequence[0]);
            Assert.AreEqual((VoiceTyping.VK_H, false), sequence[1]);
            Assert.AreEqual((VoiceTyping.VK_H, true), sequence[2]);
            Assert.AreEqual((VoiceTyping.VK_LWIN, true), sequence[3]);
        }

        [TestMethod]
        public void ComposerVoiceButton_StartsCollapsed_AndFollowsTheSetting()
        {
            string root = RepositoryLayout.Root;
            string xaml = File.ReadAllText(Path.Combine(root, "UI", "ChatTranscriptView.xaml"));
            string cs = File.ReadAllText(Path.Combine(root, "UI", "ChatTranscriptView.xaml.cs"));

            int button = xaml.IndexOf("x:Name=\"ComposerVoiceButton\"", System.StringComparison.Ordinal);
            Assert.IsTrue(button > 0, "The composer must declare the voice typing button.");
            int end = xaml.IndexOf("/>", button, System.StringComparison.Ordinal);
            StringAssert.Contains(xaml.Substring(button, end - button), "Visibility=\"Collapsed\"",
                "The voice button must be hidden until the opt-in setting turns it on.");
            StringAssert.Contains(cs, "ComposerVoiceButton.Visibility = ShowVoiceTypingButton ? Visibility.Visible : Visibility.Collapsed;");
        }

        [TestMethod]
        public void IsListeningSession_NeedsARunningSessionOfTheVoiceTypingHost()
        {
            const string host = @"{0.0.1.00000000}.{6d549094-eef2-41ff-95d2-0877508903e6}|\Device\HarddiskVolume6\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\TextInputHost.exe%b{00000000-0000-0000-0000-000000000000}";
            const string other = @"{0.0.1.00000000}.{6d549094-eef2-41ff-95d2-0877508903e6}|\Device\HarddiskVolume6\Program Files (x86)\Steam\steam.exe%b{00000000-0000-0000-0000-000000000000}";

            Assert.IsTrue(VoiceTyping.IsListeningSession(1, host));
            Assert.IsFalse(VoiceTyping.IsListeningSession(0, host), "The session stays listed, inactive, after voice typing stops.");
            Assert.IsFalse(VoiceTyping.IsListeningSession(2, host));
            Assert.IsFalse(VoiceTyping.IsListeningSession(1, other), "Another program recording is not voice typing.");
            Assert.IsFalse(VoiceTyping.IsListeningSession(1, null));
        }

        [TestMethod]
        public void VoiceButton_IsMarkedOnlyWhileListeningToThisPromptBox()
        {
            string cs = File.ReadAllText(Path.Combine(RepositoryLayout.Root, "UI", "ChatTranscriptView.xaml.cs"));

            StringAssert.Contains(cs, "SetVoiceListening(listening && ShowVoiceTypingButton && ComposerInput.IsKeyboardFocused);");
            StringAssert.Contains(cs, "ComposerInput.LostKeyboardFocus += (s, e) => SetVoiceListening(false);");
        }

        /// <summary>
        /// The chat tab applies the session colour to the shared accent brush while it opens and on every
        /// caption update. A style setter given that brush freezes it, and then the tab never appears.
        /// </summary>
        [TestMethod]
        public void VoiceButtonMark_LeavesTheAccentColourChangeable_AndFollowsIt()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var view = new ChatTranscriptView();
                var unmarked = view.ComposerVoiceButton.BorderBrush;
                view.SetSessionTitleColor("#FFFF00");

                view.SetVoiceListening(true);
                Assert.AreEqual(Color.FromRgb(0xFF, 0xFF, 0x00), ((SolidColorBrush)view.ComposerVoiceButton.BorderBrush).Color);

                view.SetSessionTitleColor(null);
                Assert.AreEqual(Color.FromRgb(0x1C, 0x8A, 0xE0), ((SolidColorBrush)view.ComposerVoiceButton.BorderBrush).Color);

                view.SetVoiceListening(false);
                Assert.AreSame(unmarked, view.ComposerVoiceButton.BorderBrush);
                view.SetSessionTitleColor("#FFFF00");
            });
        }

        [TestMethod]
        public void EveryComposerSend_StopsVoiceTyping()
        {
            string cs = File.ReadAllText(Path.Combine(RepositoryLayout.Root, "UI", "ChatTranscriptView.xaml.cs"));

            Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Matches(cs, @"SendRequested\?\.Invoke").Count,
                "Enter, Insert and ▶ must all send through RequestSend, which stops voice typing.");
            Assert.AreEqual(3, System.Text.RegularExpressions.Regex.Matches(cs, @"(?<!void )RequestSend\(\);").Count);
            StringAssert.Contains(cs, "if (hasPrompt) StopVoiceTypingAfterSend();");
        }

        [TestMethod]
        public void Insert_SendsOnlyWhilePlainAndVoiceTypingIsOn()
        {
            Assert.IsTrue(ChatTranscriptView.IsVoiceSendKey(Key.Insert, ModifierKeys.None, true));
            Assert.IsFalse(ChatTranscriptView.IsVoiceSendKey(Key.Insert, ModifierKeys.None, false));
            Assert.IsFalse(ChatTranscriptView.IsVoiceSendKey(Key.Insert, ModifierKeys.Shift, true));
            Assert.IsFalse(ChatTranscriptView.IsVoiceSendKey(Key.Insert, ModifierKeys.Control, true));
            Assert.IsFalse(ChatTranscriptView.IsVoiceSendKey(Key.Enter, ModifierKeys.None, true));
        }

        [TestMethod]
        public void LoadSettings_RefreshesTheVoiceButtonOfTheChatBuiltBeforeIt()
        {
            string cs = File.ReadAllText(Path.Combine(RepositoryLayout.Root, "Controls", "ClaudeCodeControl.Settings.cs"));

            int load = cs.IndexOf("private void LoadSettings()", System.StringComparison.Ordinal);
            int applied = cs.IndexOf("ChatTranscriptView.ShowVoiceTypingButton = _settings.ShowVoiceTypingButton;", load, System.StringComparison.Ordinal);
            int refreshed = cs.IndexOf("RefreshVoiceTypingButtons();", load, System.StringComparison.Ordinal);
            Assert.IsTrue(load > 0 && applied > load && refreshed > applied,
                "The main chat exists before the settings load, so loading them must refresh its voice button.");
        }
    }
}
