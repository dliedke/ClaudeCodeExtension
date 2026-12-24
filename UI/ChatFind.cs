/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: "Find in chat": which text of the conversation is searched, and the matches in it (pure, unit-tested)
 * ***********************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeCodeVS.UI
{
    /// <summary>One searchable piece of a transcript row, in the order the row shows them.</summary>
    internal sealed class ChatFindSegment
    {
        private ChatFindSegment(string text, bool isLine, int position)
        {
            Text = text ?? string.Empty;
            IsLine = isLine;
            Position = position;
        }

        public string Text { get; }

        /// <summary>
        /// True for a caption drawn by a plain TextBlock (a tool's target, a diff line, a question): it is
        /// highlighted as a whole, so it counts as one match however often the text occurs in it. False for
        /// the document of a <see cref="MarkdownBlock"/>.
        /// </summary>
        public bool IsLine { get; }

        /// <summary>
        /// A document: its index among the row's visible documents. A line: its index among the row's
        /// lines with this very text (a diff repeats lines).
        /// </summary>
        public int Position { get; }

        public static ChatFindSegment Document(string text, int position) => new ChatFindSegment(text, false, position);

        public static ChatFindSegment Line(string text, int position) => new ChatFindSegment(text, true, position);
    }

    /// <summary>One match: the row, the segment in it, and which occurrence in that segment.</summary>
    internal sealed class ChatFindMatch
    {
        public ChatFindMatch(ChatMessageViewModel message, int row, int segmentIndex, ChatFindSegment segment, int ordinal)
        {
            Message = message;
            Row = row;
            SegmentIndex = segmentIndex;
            Segment = segment;
            Ordinal = ordinal;
        }

        public ChatMessageViewModel Message { get; }
        public int Row { get; }
        public int SegmentIndex { get; }
        public ChatFindSegment Segment { get; }
        public int Ordinal { get; }

        /// <summary>Reading order against a position; <paramref name="row"/> is where its message sits now.</summary>
        public int CompareTo(int row, int segmentIndex, int ordinal)
        {
            int result = Row.CompareTo(row);
            if (result == 0) result = SegmentIndex.CompareTo(segmentIndex);
            return result != 0 ? result : Ordinal.CompareTo(ordinal);
        }
    }

    /// <summary>
    /// Searches what the chat shows. A collapsed tool or thinking card is searched by its visible line only:
    /// its hidden content (whole files the agent read) would bury the conversation's own matches.
    /// </summary>
    internal sealed class ChatFind
    {
        /// <summary>Plain text of the markdown rows, kept until the text changes: a search runs per keystroke.</summary>
        private readonly Dictionary<ChatMessageViewModel, KeyValuePair<string, string>> _plainTexts =
            new Dictionary<ChatMessageViewModel, KeyValuePair<string, string>>();

        public void Reset() => _plainTexts.Clear();

        public List<ChatFindMatch> Search(IList<ChatMessageViewModel> messages, string query)
        {
            var matches = new List<ChatFindMatch>();
            if (string.IsNullOrEmpty(query))
            {
                return matches;
            }

            for (int row = 0; row < messages.Count; row++)
            {
                List<ChatFindSegment> segments = SegmentsOf(messages[row]);
                for (int s = 0; s < segments.Count; s++)
                {
                    int count = Occurrences(segments[s].Text, query).Count();
                    if (segments[s].IsLine)
                    {
                        count = Math.Min(count, 1);
                    }

                    for (int ordinal = 0; ordinal < count; ordinal++)
                    {
                        matches.Add(new ChatFindMatch(messages[row], row, s, segments[s], ordinal));
                    }
                }
            }

            return matches;
        }

        /// <summary>Start of every non-overlapping occurrence, case ignored.</summary>
        internal static IEnumerable<int> Occurrences(string text, string query)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query))
            {
                yield break;
            }

            int index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            while (index >= 0)
            {
                yield return index;
                index = text.IndexOf(query, index + query.Length, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>First match at or after a position; past the last one, the closest match before it. -1 without matches.</summary>
        internal static int IndexFrom(IList<ChatFindMatch> matches, int row, int segmentIndex, int ordinal)
        {
            for (int i = 0; i < matches.Count; i++)
            {
                if (matches[i].CompareTo(row, segmentIndex, ordinal) >= 0)
                {
                    return i;
                }
            }

            return matches.Count - 1;
        }

        /// <summary>The match after (or before) a position, wrapping around at the ends. -1 without matches.</summary>
        internal static int IndexBeside(IList<ChatFindMatch> matches, int row, int segmentIndex, int ordinal, bool forward)
        {
            if (matches.Count == 0)
            {
                return -1;
            }

            if (forward)
            {
                for (int i = 0; i < matches.Count; i++)
                {
                    if (matches[i].CompareTo(row, segmentIndex, ordinal) > 0) return i;
                }

                return 0;
            }

            for (int i = matches.Count - 1; i >= 0; i--)
            {
                if (matches[i].CompareTo(row, segmentIndex, ordinal) < 0) return i;
            }

            return matches.Count - 1;
        }

        /// <summary>The row's text as its template (ChatTranscriptView.xaml) shows it right now.</summary>
        internal List<ChatFindSegment> SegmentsOf(ChatMessageViewModel message)
        {
            var row = new RowBuilder();

            if (message is ChatInteractionViewModel card)
            {
                AddCard(row, card);
                return row.Segments;
            }

            switch (message.Kind)
            {
                case ChatMessageKind.User:
                    if (!string.IsNullOrEmpty(message.DisplayText)) row.Document(message.DisplayText);
                    break;

                case ChatMessageKind.Assistant:
                    row.Document(PlainTextOf(message, message.Text));
                    break;

                case ChatMessageKind.Thinking:
                    if (message.IsExpanded) row.Document(PlainTextOf(message, message.RenderedText));
                    break;

                case ChatMessageKind.ToolCall:
                    row.Line(message.ToolTarget);
                    if (message.IsExpanded)
                    {
                        AddToolInput(row, message);
                        if (!string.IsNullOrEmpty(message.ToolResult)) row.Document(message.ToolResult);
                    }
                    break;

                default:
                    row.Document(message.Text);
                    break;
            }

            return row.Segments;
        }

        private void AddCard(RowBuilder row, ChatInteractionViewModel card)
        {
            if (!card.IsPending)
            {
                if (!card.ShowAnswerSummary)
                {
                    row.Line(card.Outcome);
                    return;
                }

                foreach (ChatQuestionViewModel question in card.Questions)
                {
                    row.Line(question.Question);
                    row.Line(question.AnsweredChoice);
                    row.Line(question.AnsweredNote);
                }

                return;
            }

            if (card.IsQuestion)
            {
                foreach (ChatQuestionViewModel question in card.Questions)
                {
                    row.Line(question.Question);
                    foreach (ChatOptionViewModel option in question.Options)
                    {
                        row.Line(option.DisplayLabel);
                        row.Line(option.Description);
                    }
                }
            }
            else if (card.IsPlanReview)
            {
                row.Document(PlainTextOf(card, card.PlanText));
            }
            else if (card.IsToolApproval)
            {
                AddToolInput(row, card);
            }
        }

        private static void AddToolInput(RowBuilder row, ChatMessageViewModel message)
        {
            foreach (ChatDiffLine line in message.Diff)
            {
                row.Line(line.Text);
            }

            if (message.ShowRawInput)
            {
                row.Document(message.ToolInputJson);
            }
        }

        private string PlainTextOf(ChatMessageViewModel message, string markdown)
        {
            markdown = markdown ?? string.Empty;
            if (_plainTexts.TryGetValue(message, out KeyValuePair<string, string> cached) &&
                string.Equals(cached.Key, markdown, StringComparison.Ordinal))
            {
                return cached.Value;
            }

            string plain = PlainText(markdown);
            _plainTexts[message] = new KeyValuePair<string, string>(markdown, plain);
            return plain;
        }

        private sealed class RowBuilder
        {
            private readonly Dictionary<string, int> _lines = new Dictionary<string, int>(StringComparer.Ordinal);
            private int _documents;

            public List<ChatFindSegment> Segments { get; } = new List<ChatFindSegment>();

            public void Document(string text) => Segments.Add(ChatFindSegment.Document(text, _documents++));

            public void Line(string text)
            {
                if (string.IsNullOrEmpty(text))
                {
                    return;
                }

                _lines.TryGetValue(text, out int seen);
                _lines[text] = seen + 1;
                Segments.Add(ChatFindSegment.Line(text, seen));
            }
        }

        #region Markdown to the text it renders as

        /// <summary>A key cap is an embedded element, not text of the document; it separates its neighbours.</summary>
        internal const char EmbeddedElement = '\uFFFC';

        private static readonly Regex BlockPrefixPattern =
            new Regex(@"^(\s{0,3}>\s?)*\s*(#{1,6}\s+|[-*+]\s+(\[[ xX]\]\s+)?|\d{1,3}[.)]\s+(\[[ xX]\]\s+)?)?", RegexOptions.Compiled);

        private static readonly Regex KeyCapPattern = new Regex(@"<kbd>.*?</kbd>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex InlineTagPattern =
            new Regex(@"\G</?(u|sub|sup|b|strong|i|em|s|del|ins|mark|code)\s*>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex LineBreakTagPattern = new Regex(@"\G<br\s*/?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// The text <see cref="MarkdownFlowRenderer"/> shows for a markdown source, without building the
        /// document: only the rows near the viewport have one. Rare differences only shift which occurrence
        /// inside one reply is highlighted, never which reply is found.
        /// </summary>
        internal static string PlainText(string markdown)
        {
            var result = new StringBuilder(markdown.Length);
            var paragraph = new StringBuilder();
            string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            char fenceChar = '\0';
            int fenceLength = 0;

            // Emphasis and code spans may run over a line break, so a paragraph is read as a whole.
            Action flush = () =>
            {
                AppendInline(result, paragraph.ToString());
                paragraph.Clear();
            };

            foreach (string line in lines)
            {
                if (fenceLength > 0)
                {
                    if (MarkdownFlowRenderer.IsClosingFence(line, fenceChar, fenceLength))
                    {
                        fenceLength = 0;
                    }
                    else
                    {
                        result.Append(line).Append('\n');
                    }

                    continue;
                }

                if (MarkdownFlowRenderer.TryParseFenceOpening(line, out char openChar, out int openLength, out _))
                {
                    flush();
                    fenceChar = openChar;
                    fenceLength = openLength;
                    continue;
                }

                if (IsRule(line))
                {
                    continue;
                }

                string content = line;
                Match prefix = BlockPrefixPattern.Match(line);
                if (prefix.Success && prefix.Length > 0)
                {
                    content = line.Substring(prefix.Length);
                    if (prefix.Value.Trim().Length > 0) flush();
                }

                if (content.TrimStart().StartsWith("|", StringComparison.Ordinal))
                {
                    // A table row: every cell is a paragraph of its own.
                    flush();
                    foreach (string cell in MarkdownFlowRenderer.SplitTableRow(content))
                    {
                        AppendInline(result, cell + "\n");
                    }

                    continue;
                }

                paragraph.Append(content).Append('\n');
                if (string.IsNullOrWhiteSpace(content)) flush();
            }

            flush();
            return result.ToString();
        }

        /// <summary>A table's separator row or a horizontal rule: drawn, not text.</summary>
        private static bool IsRule(string line)
        {
            return line.IndexOf("--", StringComparison.Ordinal) >= 0 && line.All(c => char.IsWhiteSpace(c) || c == '-' || c == '|' || c == ':');
        }

        /// <summary>Same reading order and closing rules as <see cref="MarkdownFlowRenderer.AppendInlines"/>.</summary>
        private static void AppendInline(StringBuilder target, string text)
        {
            if (text.IndexOf('<') >= 0)
            {
                text = KeyCapPattern.Replace(text, EmbeddedElement.ToString());
            }

            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];

                if (c == '\\' && i + 1 < text.Length && MarkdownFlowRenderer.IsEscapable(text[i + 1]))
                {
                    target.Append(text[i + 1]);
                    i += 2;
                    continue;
                }

                if (c == '`')
                {
                    int end = MarkdownFlowRenderer.FindCodeSpanEnd(text, i, out string code, out int run);
                    target.Append(end > 0 ? code : new string('`', run));
                    i = end > 0 ? end : i + run;
                    continue;
                }

                if (c == '*' || c == '_' || (c == '~' && i + 1 < text.Length && text[i + 1] == '~'))
                {
                    int count = c == '~' ? 2 : Math.Min(MarkdownFlowRenderer.MarkerRunLength(text, i), 3);
                    int close = MarkdownFlowRenderer.FindEmphasisCloser(text, i + count, c, count);
                    if (close > i + count && !char.IsWhiteSpace(text[i + count]))
                    {
                        AppendInline(target, text.Substring(i + count, close - i - count));
                        i = close + count;
                        continue;
                    }
                }

                if (c == '<')
                {
                    Match lineBreak = LineBreakTagPattern.Match(text, i);
                    Match tag = lineBreak.Success ? lineBreak : InlineTagPattern.Match(text, i);
                    if (tag.Success)
                    {
                        if (lineBreak.Success) target.Append('\n');
                        i += tag.Length;
                        continue;
                    }
                }

                if (c == '[')
                {
                    int labelEnd = text.IndexOf(']', i + 1);
                    if (labelEnd > i && labelEnd + 1 < text.Length && text[labelEnd + 1] == '(')
                    {
                        int urlEnd = text.IndexOf(')', labelEnd + 2);
                        if (urlEnd > labelEnd)
                        {
                            string label = text.Substring(i + 1, labelEnd - i - 1);
                            target.Append(label.Length > 0 ? label : text.Substring(labelEnd + 2, urlEnd - labelEnd - 2).Trim());
                            i = urlEnd + 1;
                            continue;
                        }
                    }
                }

                target.Append(c);
                i++;
            }
        }

        #endregion
    }
}
