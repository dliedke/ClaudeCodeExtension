/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Covers which presses in a reply count as a press on an embedded element (a code block's header or
 *          viewer), during which the reply must not scroll the transcript.
 *
 * *******************************************************************************************************************/

using System.Linq;
using System.Windows.Documents;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class EmbeddedElementClickTests
    {
        [TestMethod]
        public void ACodeBlocksHeaderAndViewerAreEmbeddedTheReplysTextIsNot()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var reply = new MarkdownBlock { DeferRenderingUntilLoaded = false, Markdown = "Text before.\n\n```python\nprint(1)\n```\n" };

                Run text = reply.Document.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().First();
                Section code = reply.Document.Blocks.OfType<Section>().Single();
                var containers = code.Blocks.OfType<BlockUIContainer>().ToList();

                Assert.IsFalse(reply.IsInEmbeddedElement(text), "a press on the reply's own text places its caret normally");
                Assert.IsTrue(reply.IsInEmbeddedElement(containers[0].Child), "the header row with the language and copy button");
                Assert.IsTrue(reply.IsInEmbeddedElement(containers[1].Child), "the code viewer and the margin around it");
                Assert.IsFalse(reply.IsInEmbeddedElement(null));
            });
        }
    }
}
