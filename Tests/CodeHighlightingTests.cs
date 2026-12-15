/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Covers syntax highlighting of chat code blocks without Visual Studio: fence language names, diff
 *          colouring, the shared result cache and the coloured code document.
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Documents;
using System.Windows.Media;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class CodeHighlightingTests
    {
        [TestMethod]
        public void HighlightingIsOnForAFreshInstall()
        {
            Assert.IsTrue(new ClaudeCodeVS.ClaudeCodeSettings().HighlightChatCodeBlocks);
        }

        #region Fence language names

        [TestMethod]
        public void LanguageNameIsTheFirstWordInLowerCase()
        {
            Assert.AreEqual("python", CodeLanguages.Normalize("Python title=app.py"));
            Assert.AreEqual("cs", CodeLanguages.Normalize("{.cs}"));
            Assert.AreEqual("ts", CodeLanguages.Normalize("  TS  "));
            Assert.AreEqual(string.Empty, CodeLanguages.Normalize(null));
        }

        [TestMethod]
        public void KnownLanguagesMapToTheirFile()
        {
            Assert.AreEqual(".cs", CodeLanguages.FileFor("C#"));
            Assert.AreEqual(".ps1", CodeLanguages.FileFor("pwsh"));
            Assert.AreEqual("Dockerfile", CodeLanguages.FileFor("dockerfile"));
            Assert.IsNull(CodeLanguages.FileFor("b"), "a fence name still being typed is not a language");
        }

        [TestMethod]
        public void OnlyCSharpAndVisualBasicGoToRoslyn()
        {
            Assert.AreEqual("C#", CodeLanguages.RoslynLanguageFor("csharp"));
            Assert.AreEqual("Visual Basic", CodeLanguages.RoslynLanguageFor("VB"));
            Assert.IsNull(CodeLanguages.RoslynLanguageFor("fsharp"));
            Assert.IsTrue(CodeLanguages.IsDiff("patch"));
            Assert.IsFalse(CodeLanguages.IsDiff("diffx"));
        }

        #endregion

        #region Diff

        [TestMethod]
        public void DiffColoursAddedRemovedAndHunkLinesButNotFileHeaders()
        {
            string text = "--- a/x.txt\n+++ b/x.txt\n@@ -1,2 +1,2 @@\n context\n-old\n+new\n";

            List<(int Start, int Length, DiffLineKind Kind)> lines = DiffHighlighting.Classify(text);

            CollectionAssert.AreEqual(new[] { DiffLineKind.Hunk, DiffLineKind.Removed, DiffLineKind.Added }, lines.Select(l => l.Kind).ToArray());
            Assert.AreEqual("@@ -1,2 +1,2 @@", text.Substring(lines[0].Start, lines[0].Length));
            Assert.AreEqual("-old", text.Substring(lines[1].Start, lines[1].Length));
            Assert.AreEqual("+new", text.Substring(lines[2].Start, lines[2].Length));
        }

        [TestMethod]
        public void DiffDocumentColoursTheRowsLikeTheToolCards()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var options = new MarkdownStyleOptions
                {
                    DiffAddedBrush = Brushes.Green, DiffRemovedBrush = Brushes.Red, AccentBrush = Brushes.Blue,
                    DiffAddedBackground = Brushes.LightGreen, DiffRemovedBackground = Brushes.Pink
                };

                List<Paragraph> rows = MarkdownFlowRenderer.BuildDiff("@@ x\r\n context\n+added\n-removed\n", options)
                    .Blocks.Cast<Paragraph>().ToList();

                CollectionAssert.AreEqual(new[] { "@@ x", " context", "+added", "-removed", "" },
                    rows.Select(r => MarkdownFormattingTests.TextOf(r.Inlines)).ToArray(), "one row per line");
                CollectionAssert.AreEqual(new Brush[] { null, null, Brushes.LightGreen, Brushes.Pink, null },
                    rows.Select(r => r.Background).ToArray(), "only added and removed rows get a background");

                List<Run> added = rows[2].Inlines.OfType<Run>().ToList();
                Assert.AreEqual("+", added[0].Text);
                Assert.AreSame(Brushes.Green, added[0].Foreground, "the marker takes the line's colour");
                Assert.IsFalse(added[1].ReadLocalValue(TextElement.ForegroundProperty) is Brush, "the code keeps the block's colour");
                Assert.AreSame(Brushes.Red, rows[3].Inlines.OfType<Run>().First().Foreground);
                Assert.AreSame(Brushes.Blue, rows[0].Inlines.OfType<Run>().Single().Foreground);
            });
        }

        #endregion

        #region Cache

        private sealed class FakeHighlighter : ICodeHighlighter
        {
            public readonly List<(string Code, string Language)> Calls = new List<(string, string)>();
            public readonly Dictionary<string, TaskCompletionSource<IReadOnlyList<CodeHighlightSpan>>> Pending =
                new Dictionary<string, TaskCompletionSource<IReadOnlyList<CodeHighlightSpan>>>();
            public Exception Failure;

            public event EventHandler ColorsChanged;

            public Task<IReadOnlyList<CodeHighlightSpan>> HighlightAsync(string code, string language, CancellationToken cancellationToken)
            {
                Calls.Add((code, language));
                if (Failure != null) throw Failure;
                var source = new TaskCompletionSource<IReadOnlyList<CodeHighlightSpan>>();
                Pending[code] = source;
                return source.Task;
            }

            public void RaiseColorsChanged() => ColorsChanged?.Invoke(this, EventArgs.Empty);
        }

        private static IReadOnlyList<CodeHighlightSpan> OneSpan() =>
            new[] { new CodeHighlightSpan(0, 3, Brushes.Blue, "keyword") };

        [TestMethod]
        public async Task TheSameCodeIsClassifiedOnceEvenWhileTheFirstRequestRunsAsync()
        {
            var inner = new FakeHighlighter();
            var cache = new CachingCodeHighlighter(inner);

            Task<IReadOnlyList<CodeHighlightSpan>> first = cache.HighlightAsync("int x;", "csharp");
            Task<IReadOnlyList<CodeHighlightSpan>> second = cache.HighlightAsync("int x;", "CSharp ");
            Assert.IsFalse(cache.TryGet("int x;", "csharp", out _), "nothing to show before the answer");

            inner.Pending["int x;"].SetResult(OneSpan());

            Assert.AreSame(await first, await second);
            Assert.AreEqual(1, inner.Calls.Count);
            Assert.AreEqual("csharp", inner.Calls[0].Language, "the language reaches the highlighter normalized");
            Assert.IsTrue(cache.TryGet("int x;", "csharp", out IReadOnlyList<CodeHighlightSpan> spans));
            Assert.AreEqual(1, spans.Count);
        }

        [TestMethod]
        public async Task AFailureCountsAsNotSupportedAndIsNotRetriedForTheSameCodeAsync()
        {
            var inner = new FakeHighlighter { Failure = new InvalidOperationException("boom") };
            var cache = new CachingCodeHighlighter(inner);

            Assert.IsNull(await cache.HighlightAsync("x", "python"));
            Assert.IsTrue(cache.TryGet("x", "python", out IReadOnlyList<CodeHighlightSpan> spans));
            Assert.IsNull(spans);
            Assert.IsNull(await cache.HighlightAsync("x", "python"));
            Assert.AreEqual(1, inner.Calls.Count);
        }

        [TestMethod]
        public async Task NoLanguageOrNoCodeNeverReachesTheHighlighterAsync()
        {
            var inner = new FakeHighlighter();
            var cache = new CachingCodeHighlighter(inner);

            Assert.IsNull(await cache.HighlightAsync("code", " "));
            Assert.IsNull(await cache.HighlightAsync("  \n", "python"));
            Assert.AreEqual(0, inner.Calls.Count);
        }

        [TestMethod]
        public void ChangedColoursEmptyTheCacheAndAreAnnounced()
        {
            var inner = new FakeHighlighter();
            var cache = new CachingCodeHighlighter(inner);
            int cleared = 0;
            cache.Cleared += (s, e) => cleared++;
            _ = cache.HighlightAsync("a", "python");
            inner.Pending["a"].SetResult(OneSpan());

            inner.RaiseColorsChanged();

            Assert.AreEqual(1, cleared);
            Assert.AreEqual(0, cache.Count);
            Assert.IsFalse(cache.TryGet("a", "python", out _));
        }

        [TestMethod]
        public void TheOldestEntriesGoBeyondTheLimit()
        {
            var inner = new FakeHighlighter();
            var cache = new CachingCodeHighlighter(inner);

            for (int i = 0; i <= CachingCodeHighlighter.MaxEntries; i++)
            {
                _ = cache.HighlightAsync("code " + i, "python");
                inner.Pending["code " + i].SetResult(OneSpan());
            }

            Assert.AreEqual(CachingCodeHighlighter.MaxEntries, cache.Count);
            Assert.IsFalse(cache.TryGet("code 0", "python", out _));
            Assert.IsTrue(cache.TryGet("code " + CachingCodeHighlighter.MaxEntries, "python", out _));
        }

        #endregion

        [TestMethod]
        public void LargeBlocksWaitLongerBeforeTheyAreClassified()
        {
            Assert.AreEqual(MarkdownBlock.HighlightDelayMs, MarkdownBlock.HighlightDelayFor(new string('x', MarkdownBlock.LargeCodeBlockChars - 1)));
            Assert.AreEqual(MarkdownBlock.LargeCodeBlockHighlightDelayMs, MarkdownBlock.HighlightDelayFor(new string('x', MarkdownBlock.LargeCodeBlockChars)));
            Assert.AreEqual(MarkdownBlock.HighlightDelayMs, MarkdownBlock.HighlightDelayFor(null));
        }

        [TestMethod]
        public void BlocksOverTheLimitStayPlain()
        {
            Assert.IsFalse(MarkdownBlock.IsTooLargeToHighlight(new string('x', MarkdownBlock.MaxHighlightedCodeChars)));
            Assert.IsTrue(MarkdownBlock.IsTooLargeToHighlight(new string('x', MarkdownBlock.MaxHighlightedCodeChars + 1)));
            Assert.IsFalse(MarkdownBlock.IsTooLargeToHighlight(null));
        }

        #region Coloured document

        [TestMethod]
        public void ColouredDocumentKeepsTheTextAndColoursTheSpans()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var spans = new[]
                {
                    new CodeHighlightSpan(0, 3, Brushes.Blue, "keyword"),
                    new CodeHighlightSpan(1, 1, Brushes.Red, "overlapping, loses"),
                    new CodeHighlightSpan(7, 100, Brushes.Green, "past the end, clipped")
                };

                Paragraph paragraph = (Paragraph)MarkdownFlowRenderer.BuildHighlighted("int x;\r\n// c", spans, null).Blocks.Single();
                List<Run> runs = paragraph.Inlines.OfType<Run>().ToList();

                Assert.AreEqual("int x;\n// c", MarkdownFormattingTests.TextOf(paragraph.Inlines));
                Assert.AreEqual("int ", runs[0].Text, "the blank after a token takes its colour");
                Assert.AreSame(Brushes.Blue, runs[0].Foreground);
                Assert.AreEqual("x;", runs[1].Text);
                Assert.IsFalse(runs[1].ReadLocalValue(TextElement.ForegroundProperty) is Brush, "plain text keeps the block's colour");
                Assert.AreEqual("// c", runs[2].Text);
                Assert.AreSame(Brushes.Green, runs[2].Foreground);
            });
        }

        [TestMethod]
        public void SameColouredTokensAndTheBlanksBetweenThemBecomeOneRun()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                // "public" and "void" come from different classifications with brushes of the same colour.
                var keyword = new SolidColorBrush(Colors.Blue);
                var control = new SolidColorBrush(Colors.Blue);
                var spans = new[]
                {
                    new CodeHighlightSpan(4, 6, keyword, "keyword"),
                    new CodeHighlightSpan(11, 4, control, "keyword - control"),
                    new CodeHighlightSpan(16, 3, Brushes.Green, "method name")
                };

                Paragraph paragraph = (Paragraph)MarkdownFlowRenderer.BuildHighlighted("    public void Run()", spans, null).Blocks.Single();
                List<Run> runs = paragraph.Inlines.OfType<Run>().ToList();

                CollectionAssert.AreEqual(new[] { "    public void ", "Run", "()" }, runs.Select(r => r.Text).ToArray(),
                    "indentation joins the first token, the blank between same-coloured tokens joins them");
                Assert.AreSame(keyword, runs[0].Foreground);
            });
        }

        [TestMethod]
        public void BlankLinesAndTrailingBlanksStayPlain()
        {
            Brush[] colors = MarkdownFlowRenderer.ColorsPerCharacter("a  \n   \nb", new[] { new CodeHighlightSpan(0, 1, Brushes.Red, "x") });

            Assert.AreSame(Brushes.Red, colors[1], "a blank after a token takes its colour");
            Assert.IsNull(colors[4], "a line of blanks has no text to take a colour from");
            Assert.IsNull(colors[8]);
        }

        [TestMethod]
        public void ColouredDocumentKeepsUrlsAsLinks()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                string code = "// see https://example.com/x.";
                var spans = new[] { new CodeHighlightSpan(0, code.Length, Brushes.Green, "comment") };

                Paragraph paragraph = (Paragraph)MarkdownFlowRenderer.BuildHighlighted(code, spans, null).Blocks.Single();
                Hyperlink link = paragraph.Inlines.OfType<Hyperlink>().Single();

                Assert.AreEqual("https://example.com/x", link.Tag);
                Assert.AreEqual(code, MarkdownFormattingTests.TextOf(paragraph.Inlines));
            });
        }

        #endregion
    }
}
