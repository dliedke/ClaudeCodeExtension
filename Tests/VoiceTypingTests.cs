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
