/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: "Find in chat" (#287): what is searched, moving between matches, and the jump to one in the real view
 * ***********************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class ChatFindTests
    {
        [TestMethod]
        [DataRow("a **bold** and *it*", "a bold and it\n")]
        [DataRow("## Title\ntext", "Title\ntext\n")]
        [DataRow("- one\n- two", "one\ntwo\n")]
        [DataRow("> quoted", "quoted\n")]
        [DataRow("use `a_b_c` here", "use a_b_c here\n")]
        [DataRow("see [the docs](https://example.com/x)", "see the docs\n")]
        [DataRow("snake_case stays", "snake_case stays\n")]
        [DataRow("2 \\* 3", "2 * 3\n")]
        [DataRow("```csharp\nvar **x** = 1;\n```\nafter", "var **x** = 1;\nafter\n")]
        [DataRow("---\nafter", "after\n")]
        [DataRow("a<br>b", "a\nb\n")]
        public void PlainText_IsWhatTheReplyShows(string markdown, string expected)
        {
            Assert.AreEqual(expected, ChatFind.PlainText(markdown));
        }

        [TestMethod]
        public void PlainText_KeepsTableCellsApart()
        {
            string text = ChatFind.PlainText("| Name | Size |\n|------|-----:|\n| foo | 12 |");
            CollectionAssert.AreEqual(new[] { "Name", "Size", "foo", "12" },
                text.Split('\n').Select(t => t.Trim()).Where(t => t.Length > 0).ToArray());
        }

        /// <summary>
        /// The occurrence number found in the plain text selects the occurrence in the rendered document,
        /// so both must count the same.
        /// </summary>
        [TestMethod]
        [DataRow("the **t**he `the` [the](http://the.the) \\*the")]
        [DataRow("# the\n\n1. the the\n2. x\n   - the\n\n> the\n> the")]
        [DataRow("the\n\n```csharp\nthe // the\n```\n\n| the | b |\n|---|---|\n| c | **the** |\n\nthe")]
        [DataRow("- [ ] the\n- [x] *the*\n\n***the***\n\n~~the~~ <b>the</b> <kbd>the</kbd> the")]
        public void PlainText_HasAsManyOccurrencesAsTheRenderedDocument(string markdown)
        {
            MarkdownFormattingTests.RunOnSta(() => InWindow(new MarkdownBlock { Markdown = markdown }, (window, block) =>
            {
                int expected = ChatFind.Occurrences(ChatFind.PlainText(markdown), "the").Count();
                List<ChatFindHit> hits = ChatFindHit.In(block, "the");
                Assert.IsTrue(expected > 2);
                Assert.AreEqual(expected, hits.Count);
                foreach (ChatFindHit hit in hits)
                {
                    // A range at the start of a numbered item reports the number too.
                    StringAssert.EndsWith(new System.Windows.Documents.TextRange(hit.Start, hit.End).Text, "the");
                    Assert.IsNotNull(hit.TextArea);
                }
            }));
        }

        [TestMethod]
        public void Search_CoversBothSidesAndIgnoresCase()
        {
            List<ChatFindMatch> matches = new ChatFind().Search(new[]
            {
                Message(ChatMessageKind.User, "Fix the Parser, the parser is broken"),
                Message(ChatMessageKind.Assistant, "The **PAR**SER works now."),
                Message(ChatMessageKind.Notice, "nothing here")
            }, "parser");

            CollectionAssert.AreEqual(new[] { 0, 0, 1 }, matches.Select(m => m.Row).ToArray());
            CollectionAssert.AreEqual(new[] { 0, 1, 0 }, matches.Select(m => m.Ordinal).ToArray());
        }

        [TestMethod]
        public void Search_FindsHiddenCardContentOnlyOnceTheCardIsOpen()
        {
            var tool = new ChatMessageViewModel(ChatMessageKind.ToolCall) { ToolTarget = "src/needle.cs", ToolResult = "needle needle" };
            var thinking = Message(ChatMessageKind.Thinking, "a needle");
            var find = new ChatFind();

            Assert.AreEqual(1, find.Search(new[] { tool, thinking }, "needle").Count, "only the card's visible line");

            tool.IsExpanded = true;
            thinking.IsExpanded = true;
            thinking.Complete();
            Assert.AreEqual(4, find.Search(new[] { tool, thinking }, "needle").Count);
        }

        [TestMethod]
        public void Search_FollowsAReplyThatIsStillGrowing()
        {
            ChatMessageViewModel reply = Message(ChatMessageKind.Assistant, "one");
            var find = new ChatFind();
            Assert.AreEqual(1, find.Search(new[] { reply }, "one").Count);

            reply.Text = "one and one";
            Assert.AreEqual(2, find.Search(new[] { reply }, "one").Count);
            Assert.AreEqual(0, find.Search(new[] { reply }, "").Count);
        }

        [TestMethod]
        public void Moving_WrapsAroundAndStaysInPlaceWhileTyping()
        {
            List<ChatFindMatch> matches = new ChatFind().Search(new[]
            {
                Message(ChatMessageKind.User, "x"), Message(ChatMessageKind.User, "a"), Message(ChatMessageKind.User, "x x")
            }, "x");

            Assert.AreEqual(1, ChatFind.IndexFrom(matches, 1, 0, 0), "the next row that has it");
            Assert.AreEqual(2, ChatFind.IndexFrom(matches, 3, 0, 0), "nothing below: the closest one above");
            Assert.AreEqual(1, ChatFind.IndexBeside(matches, 0, 0, 0, true));
            Assert.AreEqual(0, ChatFind.IndexBeside(matches, 2, 0, 1, true), "past the last: the first");
            Assert.AreEqual(2, ChatFind.IndexBeside(matches, 0, 0, 0, false), "before the first: the last");
            Assert.AreEqual(-1, ChatFind.IndexBeside(new List<ChatFindMatch>(), 0, 0, 0, true));
        }

        /// <summary>
        /// The list only creates the rows near the viewport: a match far away has to be scrolled to, its
        /// document built, and then marked and in view.
        /// </summary>
        [TestMethod]
        public void Jumping_ScrollsToAMatchFarAwayAndMarksIt()
        {
            MarkdownFormattingTests.RunOnSta(() => InWindow(new ChatTranscriptView(), (window, view) =>
            {
                for (int i = 0; i < 120; i++)
                {
                    string text = "Reply " + i + "\n\n" + string.Join("\n\n", Enumerable.Repeat("Some more text.", i % 7 + 1));
                    if (i == 10) text += "\n\n```csharp\nvar wide = \"" + new string('x', 400) + "\"; // Needle\n```";
                    if (i == 100) text += "\n\nA **nee**dle in bold.";
                    view.Messages.Add(Message(i % 2 == 0 ? ChatMessageKind.Assistant : ChatMessageKind.User, text));
                }
                Settle(window);

                view.OpenFind();
                var input = (TextBox)view.FindName("FindInput");
                var count = (TextBlock)view.FindName("FindCountText");
                input.Text = "needle";
                Settle(window, 12);
                // The chat stands at its end, so the search starts with the closest match above.
                AssertMarkedInView(view, "needle", count.Text);
                string last = count.Text;

                view.FindNext();
                Settle(window, 12);
                AssertMarkedInView(view, "Needle", count.Text);
                Assert.AreNotEqual(last, count.Text);

                view.FindPrevious();
                Settle(window, 12);
                AssertMarkedInView(view, "needle", count.Text);
                Assert.AreEqual(last, count.Text);

                input.Text = "not in this chat";
                Settle(window);
                Assert.AreEqual(0, Descendants<ChatFindHighlight>(view).Count(), "the old match is no longer marked");
                Assert.AreEqual(Loc.L("No results"), count.Text);
            }));
        }

        /// <summary>A tool's target and diff lines are plain captions: marked by an overlay that goes with the bar.</summary>
        [TestMethod]
        public void Jumping_MarksAMatchingToolLine()
        {
            MarkdownFormattingTests.RunOnSta(() => InWindow(new ChatTranscriptView(), (window, view) =>
            {
                for (int i = 0; i < 60; i++)
                {
                    view.Messages.Add(i == 5
                        ? new ChatMessageViewModel(ChatMessageKind.ToolCall) { Header = "Read", ToolTarget = "src/needle.cs" }
                        : Message(ChatMessageKind.Assistant, "Reply " + i));
                }
                Settle(window);

                view.OpenFind();
                ((TextBox)view.FindName("FindInput")).Text = "needle";
                Settle(window, 12);

                TextBlock line = Descendants<TextBlock>(view).Single(t => t.Text == "src/needle.cs");
                System.Windows.Documents.AdornerLayer layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(line);
                Assert.AreEqual(1, layer.GetAdorners(line)?.Length ?? 0);

                ((TextBox)view.FindName("FindInput")).Text = "";
                Settle(window);
                Assert.AreEqual(0, layer.GetAdorners(line)?.Length ?? 0);
            }));
        }

        /// <summary>
        /// Visual Studio asks the active window first: with a chat its Find opens the chat's bar, without one
        /// (terminal mode) the window must not claim the command.
        /// </summary>
        [TestMethod]
        public void VisualStudioFindCommand_OpensTheBarOfTheVisibleChatOnly()
        {
            MarkdownFormattingTests.RunOnSta(() => InWindow(new ChatTranscriptView(), (window, view) =>
            {
                ChatTranscriptView visible = null;
                using (var pane = new ProbePane())
                {
                    ClaudeCodeVS.ChatFindCommand.Register(pane, () => visible);

                    Assert.IsFalse(IsOffered(pane, VSConstants.VSStd97CmdID.Find), "no chat: left to Visual Studio");

                    visible = view;
                    Assert.IsTrue(IsOffered(pane, VSConstants.VSStd97CmdID.Find));
                    Assert.IsFalse(IsOffered(pane, VSConstants.VSStd97CmdID.FindNext), "F3 only once the bar is open");

                    Guid group = VSConstants.GUID_VSStandardCommandSet97;
                    Assert.AreEqual(0, ((IOleCommandTarget)pane).Exec(ref group, (uint)VSConstants.VSStd97CmdID.Find, 0, IntPtr.Zero, IntPtr.Zero));
                    Assert.IsTrue(view.IsFindOpen);
                    Assert.IsTrue(IsOffered(pane, VSConstants.VSStd97CmdID.FindNext));
                    Assert.IsTrue(IsOffered(pane, VSConstants.VSStd97CmdID.FindPrev));
                }
            }));
        }

        private sealed class ProbePane : Microsoft.VisualStudio.Shell.ToolWindowPane
        {
        }

        private static bool IsOffered(IOleCommandTarget pane, VSConstants.VSStd97CmdID id)
        {
            Guid group = VSConstants.GUID_VSStandardCommandSet97;
            var command = new[] { new OLECMD { cmdID = (uint)id } };
            int result = pane.QueryStatus(ref group, 1, command, IntPtr.Zero);
            const uint offered = (uint)(OLECMDF.OLECMDF_SUPPORTED | OLECMDF.OLECMDF_ENABLED);
            return result == 0 && (command[0].cmdf & offered) == offered;
        }

        private static void AssertMarkedInView(ChatTranscriptView view, string text, string state)
        {
            ChatFindHighlight highlight = Descendants<ChatFindHighlight>(view).SingleOrDefault();
            Assert.IsNotNull(highlight, "nothing marked at " + state);

            Rect rect = highlight.AdornedElement.TransformToAncestor(view).TransformBounds(highlight.Rects.Single());
            Assert.IsTrue(rect.Top >= 0 && rect.Bottom <= view.ActualHeight && rect.Left >= 0 && rect.Right <= view.ActualWidth,
                "out of view at " + state + ": " + rect);

            // The marked area is where the text is, in the document it is in.
            Assert.IsTrue(Blocks(view).Any(b => ChatFindHit.In(b, text).Any(h => ReferenceEquals(h.TextArea, highlight.AdornedElement) &&
                h.Bounds == highlight.Rects.Single() &&
                new System.Windows.Documents.TextRange(h.Start, h.End).Text == text)), "the wrong text is marked at " + state);
        }

        private static ChatMessageViewModel Message(ChatMessageKind kind, string text)
        {
            return new ChatMessageViewModel(kind) { Text = text };
        }

        private static IEnumerable<MarkdownBlock> Blocks(DependencyObject root) => Descendants<MarkdownBlock>(root);

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (T nested in Descendants<T>(child)) yield return nested;
            }
        }

        private static void InWindow<T>(T content, Action<Window, T> action) where T : FrameworkElement
        {
            var window = new Window
            {
                Width = 700, Height = 500, Left = -20000, Top = -20000,
                ShowActivated = false, ShowInTaskbar = false, Content = content
            };
            try
            {
                window.Show();
                Settle(window);
                action(window, content);
            }
            finally
            {
                window.Close();
                // The find box had the focus: its text services must go before the thread does.
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }

        private static void Settle(Window window, int passes = 3)
        {
            for (int i = 0; i < passes; i++)
            {
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                window.UpdateLayout();
            }
        }
    }
}
