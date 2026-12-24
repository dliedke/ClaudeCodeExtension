/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Tool window class for the Claude Code extension for VS.NET
 *
 * *******************************************************************************************************************/

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Runtime.InteropServices;

namespace ClaudeCodeVS
{
    [Guid("87654321-4321-4321-4321-987654321cba")]
    public class ClaudeCodeToolWindow : ToolWindowPane, IVsWindowFrameNotify
    {
        private ClaudeCodeControl claudeCodeControl;
        private uint _notifyCookie;

        /// <summary>
        /// Fired when the tool window's show state changes (tab activated, shown, hidden, etc.)
        /// The int parameter is the raw __FRAMESHOW value.
        /// </summary>
        public event EventHandler<int> FrameShow;

        public ClaudeCodeToolWindow() : base(null)
        {
            this.Caption = "Claude Code";
            this.BitmapImageMoniker = KnownMonikers.Console;
            claudeCodeControl = new ClaudeCodeControl();
            this.Content = claudeCodeControl;

            // Set up the reference so the control can update the title
            claudeCodeControl.SetToolWindow(this);
        }

        public override void OnToolWindowCreated()
        {
            base.OnToolWindowCreated();
            ThreadHelper.ThrowIfNotOnUIThread();
            ChatFindCommand.Register(this, () => claudeCodeControl?.ChatShownInPanel);

            if (Frame is IVsWindowFrame2 windowFrame2)
            {
                windowFrame2.Advise(this, out _notifyCookie);
            }
        }

        protected override void OnClose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_notifyCookie != 0 && Frame is IVsWindowFrame2 windowFrame2)
            {
                windowFrame2.Unadvise(_notifyCookie);
                _notifyCookie = 0;
            }

            base.OnClose();
        }

        public void UpdateTitle(string providerName)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            this.Caption = $"{providerName}";
            if (Frame is IVsWindowFrame windowFrame)
            {
                ErrorHandler.ThrowOnFailure(
                    windowFrame.SetProperty((int)__VSFPROPID.VSFPROPID_Caption, providerName));
            }
        }

        public void InsertCodeSnippet(string code, string filePath, int startLine, int endLine)
        {
            claudeCodeControl?.InsertCodeSnippetIntoPrompt(code, filePath, startLine, endLine);
        }

        /// <summary>
        /// True once the panel's content has loaded and run its startup (agent launch, chat tab).
        /// Visual Studio does not load it while the panel sits behind another tab (issue #204).
        /// </summary>
        public bool HasInitialized => claudeCodeControl?.HasInitialized == true;

        /// <summary>True while native mode's chat is in its own tab rather than in this panel.</summary>
        public bool IsChatDetachedToOwnTab => claudeCodeControl?.IsChatDetachedToOwnTab == true;

        /// <summary>True while the native chat's own tab is open (issue #209).</summary>
        public bool IsChatTabOpen
        {
            get
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return claudeCodeControl?.IsChatTabOpen == true;
            }
        }

        /// <summary>The native chat tab's frame, or null when it is not open.</summary>
        public IVsWindowFrame ChatTabFrame
        {
            get
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return claudeCodeControl?.ChatTabFrame;
            }
        }

        /// <summary>Saves whether VS is closing with the chat tab open and the panel closed (issue #209).</summary>
        public void RecordChatLayoutForRestart()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            claudeCodeControl?.RecordChatLayoutForRestart();
        }

        /// <summary>View &gt; Other Windows &gt; Claude Code Chat: brings the chat back wherever it went (issue #168).</summary>
        public void ShowChat()
        {
            if (claudeCodeControl == null)
            {
                return;
            }

#pragma warning disable VSSDK007, VSTHRD110
            _ = ThreadHelper.JoinableTaskFactory.RunAsync(claudeCodeControl.ShowNativeChatAsync);
#pragma warning restore VSSDK007, VSTHRD110
        }

        #region IVsWindowFrameNotify Implementation

        public int OnShow(int fShow)
        {
            FrameShow?.Invoke(this, fShow);
            return VSConstants.S_OK;
        }

        public int OnMove()
        {
            return VSConstants.S_OK;
        }

        public int OnSize()
        {
            return VSConstants.S_OK;
        }

        public int OnDockableChange(int fDockable)
        {
            return VSConstants.S_OK;
        }

        #endregion
    }
}
