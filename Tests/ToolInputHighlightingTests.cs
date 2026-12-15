/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: An opened tool card's input: shell commands in bash/PowerShell, other JSON as JSON, the rest plain
 * ***********************/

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
    public class ToolInputHighlightingTests
    {
        [TestMethod]
        public void BashAndPowerShellCommandsAreHighlightedUpToTheirArguments()
        {
            ChatToolInputDisplay bash = ChatToolPresenter.DescribeInput("Bash",
                "{\"command\":\"npm test  \",\"timeout\":120000,\"description\":\"Run tests\"}");
            Assert.AreEqual("npm test\n\ntimeout: 120000", bash.Text);
            Assert.AreEqual("bash", bash.Language);
            Assert.AreEqual("npm test".Length, bash.HighlightLength, "the arguments under the command are not shell code");

            ChatToolInputDisplay powerShell = ChatToolPresenter.DescribeInput("PowerShell", "{\"command\":\"Get-ChildItem\"}");
            Assert.AreEqual("Get-ChildItem", powerShell.Text);
            Assert.AreEqual("powershell", powerShell.Language);

            Assert.AreEqual("bash", ChatToolPresenter.DescribeInput("mcp__x__bash", "{\"command\":\"ls\"}").Language, "PI's bash, MCP prefixes");
        }

        [TestMethod]
        public void ACommandOfAnUnknownShellStaysPlain()
        {
            ChatToolInputDisplay shell = ChatToolPresenter.DescribeInput("Shell", "{\"command\":\"dir\"}");
            Assert.AreEqual("dir", shell.Text, "still shown as the command");
            Assert.IsNull(shell.Language);
            Assert.AreEqual(-1, shell.HighlightLength);

            Assert.IsNull(ChatToolPresenter.DescribeInput("Bash", "{\"command\":[\"bash\",\"-lc\",\"ls\"]}").Language,
                "an argument array is shown as JSON text, not shell code");
        }

        [TestMethod]
        public void OtherJsonInputIsIndentedAndHighlightedAsJson()
        {
            ChatToolInputDisplay read = ChatToolPresenter.DescribeInput("Read", "{\"file_path\":\"C:\\\\a.cs\",\"limit\":5}");
            Assert.AreEqual("json", read.Language);
            Assert.AreEqual(-1, read.HighlightLength);
            StringAssert.Contains(read.Text, "\n  \"limit\": 5");

            Assert.AreEqual("json", ChatToolPresenter.DescribeInput("Bash", "{\"description\":\"no command\"}").Language);
            Assert.AreEqual("json", ChatToolPresenter.DescribeInput("x", "[1, 2]").Language);
        }

        [TestMethod]
        public void InputThatIsNotJsonStaysPlain()
        {
            ChatToolInputDisplay text = ChatToolPresenter.DescribeInput("Web search", "weather in Prague");
            Assert.AreEqual("weather in Prague", text.Text);
            Assert.IsNull(text.Language);

            Assert.IsNull(ChatToolPresenter.DescribeInput("x", "42").Language, "a bare JSON value is not worth colouring");
            Assert.AreEqual(string.Empty, ChatToolPresenter.DescribeInput("x", " ").Text);
        }

        [TestMethod]
        public void CodexCommandLinesAreHighlightedInTheShellTheyStart()
        {
            Assert.AreEqual("powershell", ChatToolPresenter.DescribeInput("Command",
                "\"C:\\WINDOWS\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -Command 'Get-ChildItem'").Language);
            Assert.AreEqual("bash", ChatToolPresenter.DescribeInput("Command", "/bin/bash -lc 'ls -la'").Language);
            Assert.IsNull(ChatToolPresenter.DescribeInput("Command", "git status").Language, "no shell named, no guess");
            Assert.IsNull(ChatToolPresenter.DescribeInput("Web search", "bash -lc ls").Language, "only Codex's command cards");
        }

        [TestMethod]
        public void TheShellOfACommandLine()
        {
            Assert.AreEqual("powershell", ChatToolPresenter.ShellOfCommandLine("pwsh -NoProfile -c x"));
            Assert.AreEqual("powershell", ChatToolPresenter.ShellOfCommandLine("PowerShell.EXE -c x"));
            Assert.AreEqual("bash", ChatToolPresenter.ShellOfCommandLine("  sh -c 'x'"));
            Assert.AreEqual("bash", ChatToolPresenter.ShellOfCommandLine("'/usr/bin/zsh' -c x"));
            Assert.IsNull(ChatToolPresenter.ShellOfCommandLine("bashful"));
            Assert.IsNull(ChatToolPresenter.ShellOfCommandLine(""));
        }

        private sealed class AnsweringHighlighter : ICodeHighlighter
        {
            public readonly List<string> Codes = new List<string>();

            public event EventHandler ColorsChanged { add { } remove { } }

            public Task<IReadOnlyList<CodeHighlightSpan>> HighlightAsync(string code, string language, CancellationToken cancellationToken)
            {
                Codes.Add(code);
                IReadOnlyList<CodeHighlightSpan> spans = new[] { new CodeHighlightSpan(0, code.Length, Brushes.Blue, "all") };
                return Task.FromResult(spans);
            }
        }

        [TestMethod]
        public void ABlockColoursOnlyItsHighlightedPart()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var highlighter = new AnsweringHighlighter();
                CodeHighlighting.Install(highlighter);
                try
                {
                    string text = "npm test\r\n\r\ntimeout: 1";
                    _ = CodeHighlighting.Current.HighlightAsync("npm test", "bash"); // answered: the block colours at once

                    var block = new MarkdownBlock
                    {
                        DeferRenderingUntilLoaded = false,
                        IsPlainText = true,
                        IsNoWrap = true,
                        CodeLanguage = "bash",
                        CodeHighlightLength = "npm test".Length,
                        Markdown = text
                    };

                    CollectionAssert.AreEqual(new[] { "npm test" }, highlighter.Codes, "only the command reaches the highlighter");
                    List<Run> runs = ((Paragraph)block.Document.Blocks.Single()).Inlines.OfType<Run>().ToList();
                    Assert.AreEqual("npm test", runs[0].Text);
                    Assert.AreSame(Brushes.Blue, runs[0].Foreground);
                    Assert.IsTrue(runs.Skip(1).All(r => !(r.ReadLocalValue(TextElement.ForegroundProperty) is Brush)),
                        "the arguments keep the block's colour");
                    Assert.AreEqual("timeout: 1", runs.Last().Text);
                }
                finally
                {
                    CodeHighlighting.Uninstall();
                }
            });
        }
    }
}
