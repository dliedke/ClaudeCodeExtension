/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: "Find in chat" bar of the transcript: keys, moving between matches, scrolling to one and highlighting it
 * ***********************/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS.UI
{
    public partial class ChatTranscriptView
    {
        /// <summary>Opens the find bar of the chat the command is raised in (a message's context menu).</summary>
        internal static readonly RoutedCommand FindCommand = new RoutedCommand("FindInChat", typeof(ChatTranscriptView));

        /// <summary>
        /// Passes a jump may take. The list is virtualized: the row has to be created, its document is built
        /// once it is loaded, and scrolling to it replaces estimated row heights by real ones.
        /// </summary>
        private const int MaxFindPasses = 8;

        private readonly ChatFind _find = new ChatFind();
        private List<ChatFindMatch> _findMatches = new List<ChatFindMatch>();
        private int _findIndex = -1;

        /// <summary>Counts jumps: the queued passes of an older one stop.</summary>
        private int _findJump;

        private ChatFindHighlight _findHighlight;
        private IInputElement _focusBeforeFind;

        internal bool IsFindOpen => FindBar.Visibility == Visibility.Visible;

        /// <summary>Shows the find bar, or goes back to it with its text selected.</summary>
        public void OpenFind()
        {
            if (!FindBar.IsKeyboardFocusWithin)
            {
                _focusBeforeFind = Keyboard.FocusedElement;
            }

            bool wasOpen = IsFindOpen;
            FindBar.Visibility = Visibility.Visible;
            FindInput.Focus();
            FindInput.SelectAll();

            if (!wasOpen)
            {
                RunFind();
            }
        }

        public void FindNext() => MoveFind(forward: true);

        public void FindPrevious() => MoveFind(forward: false);

        private void CloseFind()
        {
            bool hadFocus = FindBar.IsKeyboardFocusWithin;
            _findJump++;
            ClearFindHighlight();
            FindBar.Visibility = Visibility.Collapsed;
            _find.Reset();
            _findMatches.Clear();
            _findIndex = -1;

            IInputElement previous = _focusBeforeFind;
            _focusBeforeFind = null;
            if (!hadFocus)
            {
                return;
            }

            if (!(previous is UIElement element && element.IsVisible && element.Focus()))
            {
                FocusComposer();
            }
        }

        /// <summary>The conversation was cleared: nothing found in it exists any more.</summary>
        private void ResetFind()
        {
            _findJump++;
            _find.Reset();
            _findMatches.Clear();
            _findIndex = -1;
            ClearFindHighlight();
            ShowFindCount();
        }

        private bool HandleFindKey(KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                // Also keeps the document viewer of a focused message from opening its own find toolbar.
                OpenFind();
                return true;
            }

            if (e.Key == Key.F3 && IsFindOpen && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None)
            {
                MoveFind(forward: Keyboard.Modifiers != ModifierKeys.Shift);
                return true;
            }

            return false;
        }

        private void FindInput_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                MoveFind(forward: (Keyboard.Modifiers & ModifierKeys.Shift) == 0);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CloseFind();
                e.Handled = true;
            }
        }

        private void FindInput_TextChanged(object sender, TextChangedEventArgs e) => RunFind();

        private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();

        private void FindPrevious_Click(object sender, RoutedEventArgs e) => FindPrevious();

        private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind();

        /// <summary>Searches for the typed text, staying at the current match while it still fits.</summary>
        private void RunFind()
        {
            if (!IsFindOpen)
            {
                return;
            }

            FindPosition(out int row, out int segment, out int ordinal);
            _findMatches = _find.Search(Messages, FindInput.Text);
            GoToFind(ChatFind.IndexFrom(_findMatches, row, segment, ordinal));
        }

        /// <summary>
        /// Searches again before moving: the conversation goes on while the bar is open, and cards are opened and closed.
        /// </summary>
        private void MoveFind(bool forward)
        {
            if (!IsFindOpen)
            {
                return;
            }

            bool hadMatch = _findIndex >= 0;
            FindPosition(out int row, out int segment, out int ordinal);
            _findMatches = _find.Search(Messages, FindInput.Text);
            GoToFind(hadMatch
                ? ChatFind.IndexBeside(_findMatches, row, segment, ordinal, forward)
                : ChatFind.IndexFrom(_findMatches, row, segment, ordinal));
        }

        /// <summary>Where the search stands: the current match, or the first row in view.</summary>
        private void FindPosition(out int row, out int segment, out int ordinal)
        {
            if (_findIndex >= 0 && _findIndex < _findMatches.Count)
            {
                ChatFindMatch current = _findMatches[_findIndex];
                int now = Messages.IndexOf(current.Message);
                row = now >= 0 ? now : current.Row;
                segment = current.SegmentIndex;
                ordinal = current.Ordinal;
                return;
            }

            row = FirstVisibleRow();
            segment = 0;
            ordinal = 0;
        }

        private int FirstVisibleRow()
        {
            ScrollViewer viewer = TranscriptScroll;
            VirtualizingStackPanel panel = viewer == null ? null : FindVisualChild<VirtualizingStackPanel>(viewer);
            if (panel == null)
            {
                return 0;
            }

            foreach (UIElement row in panel.Children)
            {
                if (row.TransformToAncestor(viewer).TransformBounds(new Rect(row.RenderSize)).Bottom > 0)
                {
                    return Math.Max(0, MessagesList.ItemContainerGenerator.IndexFromContainer(row));
                }
            }

            return 0;
        }

        private void GoToFind(int index)
        {
            _findIndex = index;
            ClearFindHighlight();
            ShowFindCount();

            int jump = ++_findJump;
            if (index >= 0)
            {
                ShowFindMatch(_findMatches[index], jump, 0);
            }
        }

        private void ShowFindCount()
        {
            FindCountText.Text = !IsFindOpen || FindInput.Text.Length == 0
                ? string.Empty
                : _findIndex < 0
                    ? L("No results")
                    : string.Format(CultureInfo.CurrentCulture, L("{0} of {1}"), _findIndex + 1, _findMatches.Count);
        }

        private void ShowFindMatch(ChatFindMatch match, int jump, int pass)
        {
            if (jump != _findJump || !IsFindOpen)
            {
                return;
            }

            int row = Messages.IndexOf(match.Message);
            if (row < 0)
            {
                return;
            }

            // The jump is the reader's own move: no scroll-to-end pass may pull the view away from it.
            _scrollToEndActive = false;
            _forceScrollToEnd = false;
            _scrollToEndAttempts = 0;
            NoteReaderScrolled();

            bool shown = false;
            try
            {
                var container = MessagesList.ItemContainerGenerator.ContainerFromIndex(row) as FrameworkElement;
                if (container == null || !container.IsLoaded)
                {
                    VirtualizingStackPanel panel = TranscriptScroll == null ? null : FindVisualChild<VirtualizingStackPanel>(TranscriptScroll);
                    panel?.BringIndexIntoViewPublic(row);
                }
                else
                {
                    shown = HighlightFind(container, match, pass == MaxFindPasses);
                }
            }
            catch (InvalidOperationException ex)
            {
                // A row that left the tree or a document without a layout yet: the next pass finds it again.
                Debug.WriteLine($"Showing a chat find match failed: {ex.Message}");
            }

            if (!shown && pass < MaxFindPasses)
            {
#pragma warning disable VSTHRD001, VSTHRD110
                Dispatcher.BeginInvoke(new Action(() => ShowFindMatch(match, jump, pass + 1)),
                    System.Windows.Threading.DispatcherPriority.Background);
#pragma warning restore VSTHRD001, VSTHRD110
            }
        }

        /// <summary>Highlights the match in its row and scrolls to it. False while another pass is needed.</summary>
        private bool HighlightFind(FrameworkElement container, ChatFindMatch match, bool lastPass)
        {
            FrameworkElement target;
            Func<Rect> bounds;

            if (match.Segment.IsLine)
            {
                TextBlock line = VisibleChildren<TextBlock>(container)
                    .Where(t => string.Equals(t.Text, match.Segment.Text, StringComparison.Ordinal))
                    .ElementAtOrDefault(match.Segment.Position);
                target = line;
                bounds = () => new Rect(line.RenderSize);
                if (line != null) ShowFindHighlight(line, null, () => new[] { new Rect(line.RenderSize) });
            }
            else
            {
                MarkdownBlock block = VisibleChildren<MarkdownBlock>(container).ElementAtOrDefault(match.Segment.Position);
                List<ChatFindHit> hits = block?.Document == null
                    ? null
                    : ChatFindHit.In(block, FindInput.Text);
                ChatFindHit hit = hits == null || hits.Count == 0 ? null : hits[Math.Min(match.Ordinal, hits.Count - 1)];
                target = hit?.TextArea;
                bounds = () => hit.Bounds;
                if (target != null) ShowFindHighlight(target, hit.Scroller, () => hit.Rects);
            }

            if (target == null)
            {
                // Not built yet. If it never appears, showing the start of the row is the best there is.
                if (lastPass) BringFindIntoView(container, () => new Rect(0, 0, container.ActualWidth, 20));
                return false;
            }

            return !BringFindIntoView(target, bounds);
        }

        private void ShowFindHighlight(UIElement element, ScrollViewer scroller, Func<IEnumerable<Rect>> rects)
        {
            ClearFindHighlight();
            AdornerLayer layer = AdornerLayer.GetAdornerLayer(element);
            if (layer != null)
            {
                _findHighlight = new ChatFindHighlight(element, scroller, TryFindResource("ChatSelectionBrush") as Brush, rects);
                layer.Add(_findHighlight);
            }
        }

        private void ClearFindHighlight()
        {
            _findHighlight?.Remove();
            _findHighlight = null;
        }

        /// <summary>
        /// Scrolls every scroller around the match (a wide code block, a tall diff, the transcript) just far
        /// enough; the transcript puts a match that was out of view a third down, with its context above.
        /// Returns whether anything had to scroll.
        /// </summary>
        private bool BringFindIntoView(FrameworkElement target, Func<Rect> bounds)
        {
            bool scrolled = false;
            DependencyObject current = target;
            while (current != null)
            {
                if (current is ScrollViewer viewer)
                {
                    bool isTranscript = ReferenceEquals(viewer, TranscriptScroll);
                    Rect rect = target.TransformToAncestor(viewer).TransformBounds(bounds());

                    if (viewer.ScrollableWidth > 0.5 && (rect.Left < 0 || rect.Right > viewer.ViewportWidth))
                    {
                        double offset = Math.Max(0, Math.Min(viewer.ScrollableWidth,
                            viewer.HorizontalOffset + rect.Left - viewer.ViewportWidth / 3));
                        if (Math.Abs(offset - viewer.HorizontalOffset) > 0.5)
                        {
                            viewer.ScrollToHorizontalOffset(offset);
                            viewer.UpdateLayout();
                            scrolled = true;
                        }
                    }

                    if (viewer.ScrollableHeight > 0.5 && (rect.Top < 0 || rect.Bottom > viewer.ViewportHeight))
                    {
                        double offset = Math.Max(0, Math.Min(viewer.ScrollableHeight,
                            viewer.VerticalOffset + rect.Top - viewer.ViewportHeight / 3));
                        if (Math.Abs(offset - viewer.VerticalOffset) > 0.5)
                        {
                            viewer.ScrollToVerticalOffset(offset);
                            viewer.UpdateLayout();
                            scrolled = true;
                        }
                    }

                    if (isTranscript)
                    {
                        break;
                    }
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return scrolled;
        }

        /// <summary>Visible elements of a type, in visual order, without looking inside a match or a document.</summary>
        private static IEnumerable<T> VisibleChildren<T>(DependencyObject parent) where T : UIElement
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is UIElement element && !element.IsVisible)
                {
                    continue;
                }

                if (child is T match)
                {
                    yield return match;
                }
                else if (!(child is MarkdownBlock))
                {
                    foreach (T nested in VisibleChildren<T>(child))
                    {
                        yield return nested;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Marks the current match. Not the viewer's own selection: that one is only drawn once the viewer has
    /// had the keyboard focus, which stays in the find bar, and it would replace what the reader selected.
    /// </summary>
    internal sealed class ChatFindHighlight : Adorner
    {
        private readonly ScrollViewer _scroller;
        private readonly Brush _brush;
        private readonly Func<IEnumerable<Rect>> _rects;

        /// <param name="scroller">Scroller whose element draws its own scrolled content (a document viewer), or null.</param>
        public ChatFindHighlight(UIElement element, ScrollViewer scroller, Brush brush, Func<IEnumerable<Rect>> rects) : base(element)
        {
            _scroller = scroller;
            _brush = brush ?? SystemColors.HighlightBrush;
            _rects = rects;
            IsHitTestVisible = false;

            // Scrolling a code block sideways, or a new line wrapping, moves the text but not the element.
            if (_scroller != null) _scroller.ScrollChanged += Scroller_ScrollChanged;
        }

        /// <summary>The marked areas, relative to the element.</summary>
        internal List<Rect> Rects => _rects().Where(r => !r.IsEmpty).ToList();

        public void Remove()
        {
            if (_scroller != null) _scroller.ScrollChanged -= Scroller_ScrollChanged;
            (VisualTreeHelper.GetParent(this) as AdornerLayer)?.Remove(this);
        }

        private void Scroller_ScrollChanged(object sender, ScrollChangedEventArgs e) => InvalidateVisual();

        protected override void OnRender(DrawingContext drawingContext)
        {
            try
            {
                foreach (Rect rect in Rects)
                {
                    drawingContext.DrawRoundedRectangle(_brush, null, rect, 2, 2);
                }
            }
            catch (InvalidOperationException ex)
            {
                // The document has no layout at this moment; the mark is drawn again when it has.
                Debug.WriteLine($"Drawing the chat find mark failed: {ex.Message}");
            }
        }
    }

    /// <summary>An occurrence of the searched text in a rendered document.</summary>
    internal sealed class ChatFindHit
    {
        private ChatFindHit(MarkdownBlock viewer, TextPointer start, TextPointer end)
        {
            Viewer = viewer;
            Start = start;
            End = end;
        }

        /// <summary>The viewer the text belongs to: the message's, or a code block's own inside it.</summary>
        public MarkdownBlock Viewer { get; }
        public TextPointer Start { get; }
        public TextPointer End { get; }

        public ScrollViewer Scroller => Viewer.Template?.FindName("PART_ContentHost", Viewer) as ScrollViewer;

        /// <summary>The element <see cref="Rects"/> are relative to; null until the viewer's template exists.</summary>
        public FrameworkElement TextArea => Scroller?.Content as FrameworkElement;

        /// <summary>One area per line the match is on. None once the viewer shows a rebuilt document.</summary>
        public List<Rect> Rects
        {
            get
            {
                var rects = new List<Rect>();
                if (Viewer.Document == null || !Start.IsInSameDocument(Viewer.Document.ContentStart))
                {
                    return rects;
                }

                TextPointer position = Start;
                while (position != null && position.CompareTo(End) < 0)
                {
                    TextPointer next = position.GetNextInsertionPosition(LogicalDirection.Forward);
                    Rect left = position.GetCharacterRect(LogicalDirection.Forward);
                    Rect right = next == null ? Rect.Empty : next.GetCharacterRect(LogicalDirection.Backward);
                    if (!left.IsEmpty && !right.IsEmpty && Math.Abs(left.Top - right.Top) < left.Height)
                    {
                        Rect character = Rect.Union(left, right);
                        int last = rects.Count - 1;
                        if (last >= 0 && Math.Abs(rects[last].Bottom - character.Bottom) < character.Height / 2)
                        {
                            rects[last] = Rect.Union(rects[last], character);
                        }
                        else
                        {
                            rects.Add(character);
                        }
                    }

                    position = next;
                }

                return rects;
            }
        }

        /// <summary>What has to be in view: the match's first line.</summary>
        public Rect Bounds => Rects.FirstOrDefault();

        /// <summary>Every occurrence in the block's document and the code blocks inside it, in reading order.</summary>
        public static List<ChatFindHit> In(MarkdownBlock viewer, string query)
        {
            var hits = new List<ChatFindHit>();
            Collect(viewer, viewer.Document.Blocks, query, hits);
            return hits;
        }

        private static void Collect(MarkdownBlock viewer, IEnumerable<Block> blocks, string query, List<ChatFindHit> hits)
        {
            foreach (Block block in blocks)
            {
                switch (block)
                {
                    case Paragraph paragraph:
                        CollectParagraph(viewer, paragraph, query, hits);
                        break;

                    case Section section:
                        Collect(viewer, section.Blocks, query, hits);
                        break;

                    case List list:
                        foreach (ListItem item in list.ListItems) Collect(viewer, item.Blocks, query, hits);
                        break;

                    case Table table:
                        foreach (TableCell cell in table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells))
                        {
                            Collect(viewer, cell.Blocks, query, hits);
                        }
                        break;

                    case BlockUIContainer container:
                        MarkdownBlock code = MarkdownFlowRenderer.CodeViewerOf(container);
                        if (code?.Document != null) Collect(code, code.Document.Blocks, query, hits);
                        break;
                }
            }
        }

        private static void CollectParagraph(MarkdownBlock viewer, Paragraph paragraph, string query, List<ChatFindHit> hits)
        {
            // The text of the paragraph's runs, and where each run starts in it: a match may span several
            // (bold, a link, highlighted code).
            var text = new StringBuilder();
            var runs = new List<KeyValuePair<int, Run>>();
            AddInlines(paragraph.Inlines, text, runs);

            foreach (int index in ChatFind.Occurrences(text.ToString(), query))
            {
                TextPointer start = PointerAt(runs, index, false);
                TextPointer end = PointerAt(runs, index + query.Length, true);
                if (start != null && end != null)
                {
                    hits.Add(new ChatFindHit(viewer, start, end));
                }
            }
        }

        private static void AddInlines(InlineCollection inlines, StringBuilder text, List<KeyValuePair<int, Run>> runs)
        {
            foreach (Inline inline in inlines)
            {
                switch (inline)
                {
                    case Run run:
                        runs.Add(new KeyValuePair<int, Run>(text.Length, run));
                        text.Append(run.Text);
                        break;

                    case Span span:
                        AddInlines(span.Inlines, text, runs);
                        break;

                    case LineBreak _:
                        text.Append('\n');
                        break;

                    default:
                        text.Append(ChatFind.EmbeddedElement);
                        break;
                }
            }
        }

        /// <summary>A match's end belongs to the run its last character is in, not to the one after it.</summary>
        private static TextPointer PointerAt(List<KeyValuePair<int, Run>> runs, int index, bool isEnd)
        {
            int character = isEnd ? index - 1 : index;
            foreach (KeyValuePair<int, Run> run in runs)
            {
                if (character >= run.Key && character < run.Key + run.Value.Text.Length)
                {
                    return run.Value.ContentStart.GetPositionAtOffset(index - run.Key);
                }
            }

            return null;
        }
    }
}
