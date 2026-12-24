/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: Visual Studio's Edit > Find commands (Ctrl+F, F3, Shift+F3) in the windows that show a native-mode chat
 * ***********************/

using System;
using System.ComponentModel.Design;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;

namespace ClaudeCodeVS
{
    /// <summary>
    /// Visual Studio turns Ctrl+F into its Edit.Find command before the chat sees the key, and asks the
    /// active window first. Each window that can show a chat answers it with the chat's own find bar; a
    /// command is reported as unsupported while there is no chat to search (terminal mode), which leaves it
    /// to Visual Studio as before.
    /// </summary>
    internal static class ChatFindCommand
    {
        /// <summary>Called on the UI thread, from the window's <c>OnToolWindowCreated</c>.</summary>
        /// <param name="window">The window, as the provider of its own command service.</param>
        /// <param name="visibleChat">The chat the window shows right now, or null.</param>
        internal static void Register(IServiceProvider window, Func<ChatTranscriptView> visibleChat)
        {
            if (!(window.GetService(typeof(IMenuCommandService)) is IMenuCommandService commands))
            {
                return;
            }

            Add(commands, VSConstants.VSStd97CmdID.Find, visibleChat, chat => chat.OpenFind());
            Add(commands, VSConstants.VSStd97CmdID.FindNext, () => WithOpenFind(visibleChat()), chat => chat.FindNext());
            Add(commands, VSConstants.VSStd97CmdID.FindPrev, () => WithOpenFind(visibleChat()), chat => chat.FindPrevious());
        }

        private static ChatTranscriptView WithOpenFind(ChatTranscriptView chat) => chat?.IsFindOpen == true ? chat : null;

        private static void Add(IMenuCommandService commands, VSConstants.VSStd97CmdID id,
            Func<ChatTranscriptView> target, Action<ChatTranscriptView> action)
        {
            var command = new OleMenuCommand(
                (s, e) =>
                {
                    ChatTranscriptView chat = target();
                    if (chat != null) action(chat);
                },
                new CommandID(VSConstants.GUID_VSStandardCommandSet97, (int)id));
            command.BeforeQueryStatus += (s, e) => command.Supported = command.Enabled = target() != null;
            commands.AddCommand(command);
        }
    }
}
