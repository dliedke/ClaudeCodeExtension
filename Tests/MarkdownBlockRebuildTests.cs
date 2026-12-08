/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Covers when a MarkdownBlock builds its document again: a real change of a style input does, the same
 *          values re-resolved (a chat tab's transcript re-parented) do not.
 *
 * *******************************************************************************************************************/

using System.Windows.Documents;
using System.Windows.Media;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class MarkdownBlockRebuildTests
    {
        private static MarkdownBlock NewBlock()
        {
            return new MarkdownBlock
            {
                DeferRenderingUntilLoaded = false,
                Foreground = new SolidColorBrush(Colors.White),
                Markdown = "Some **reply** text."
            };
        }

        [TestMethod]
        public void TheSameColourAgainKeepsTheDocument()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                MarkdownBlock block = NewBlock();
                FlowDocument built = block.Document;

                // What re-parenting does: the dynamic resource resolves again, to an equal brush.
                block.Foreground = new SolidColorBrush(Colors.White);

                Assert.AreSame(built, block.Document);
            });
        }

        [TestMethod]
        public void ARealChangeBuildsTheDocumentAgain()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                MarkdownBlock block = NewBlock();
                FlowDocument built = block.Document;

                block.Foreground = new SolidColorBrush(Colors.Black);
                Assert.AreNotSame(built, block.Document, "a new colour");

                built = block.Document;
                block.FontSize = 20;
                Assert.AreNotSame(built, block.Document, "a new size");
            });
        }

        [TestMethod]
        public void SolidBrushesCompareByColourAndOpacity()
        {
            Assert.IsTrue(MarkdownBlock.SameInput(new SolidColorBrush(Colors.Red), new SolidColorBrush(Colors.Red)));
            Assert.IsFalse(MarkdownBlock.SameInput(new SolidColorBrush(Colors.Red), new SolidColorBrush(Colors.Red) { Opacity = 0.5 }));
            Assert.IsFalse(MarkdownBlock.SameInput(new SolidColorBrush(Colors.Red), new SolidColorBrush(Colors.Blue)));
            Assert.IsTrue(MarkdownBlock.SameInput(12.0, 12.0));
            Assert.IsTrue(MarkdownBlock.SameInput("text", "te" + "xt"));
        }
    }
}
