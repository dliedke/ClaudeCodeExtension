/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: A ```diff block's coloured rows span the whole code block, at any width, without a scrollbar
 * ***********************/

using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class DiffBlockWidthTests
    {
        [TestMethod]
        public void ShortDiffRowsSpanTheBlockAndFollowItsWidth()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var reply = new MarkdownBlock { Markdown = "Text\n\n```diff\n-old\n+new\n context\n```\n" };
                var window = new Window
                {
                    Width = 800, Height = 600, Left = -20000, Top = -20000,
                    ShowActivated = false, ShowInTaskbar = false, Content = reply
                };
                try
                {
                    window.Show();
                    Settle(window);
                    ScrollViewer scroll = ScrollOf(CodeViewerOf(reply));
                    Assert.IsTrue(scroll.ViewportWidth > 700);
                    Assert.AreEqual(scroll.ViewportWidth, scroll.ExtentWidth, 1.5, "the rows reach the block's right edge (the viewer ignores MinPageWidth)");

                    window.Width = 400;
                    Settle(window);
                    Assert.AreEqual(scroll.ViewportWidth, scroll.ExtentWidth, 1.5, "a narrower block narrows the rows");
                    Assert.AreEqual(Visibility.Collapsed, scroll.ComputedHorizontalScrollBarVisibility, "no scrollbar for a diff that fits");
                }
                finally
                {
                    window.Close();
                }
            });
        }

        private static void Settle(Window window)
        {
            for (int i = 0; i < 3; i++)
            {
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                window.UpdateLayout();
            }
        }

        private static MarkdownBlock CodeViewerOf(MarkdownBlock reply)
        {
            return reply.Document.Blocks.OfType<Section>()
                .SelectMany(s => s.Blocks.OfType<BlockUIContainer>())
                .Select(MarkdownFlowRenderer.CodeViewerOf)
                .Single(v => v != null);
        }

        private static ScrollViewer ScrollOf(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer scroll) return scroll;
                ScrollViewer found = ScrollOf(child);
                if (found != null) return found;
            }

            return null;
        }
    }
}
