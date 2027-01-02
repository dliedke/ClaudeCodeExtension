/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: Settings dialog recent searches: list rules (pure, unit-tested) and the small list shown under the empty search box
 * ***********************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS.UI
{
    /// <summary>What is kept as a recent search, and in which order.</summary>
    internal static class SettingsSearchRecents
    {
        public const int MaxCount = 5;

        /// <summary>A single letter is the start of a word, not a search worth keeping.</summary>
        public const int MinLength = 2;

        /// <summary>
        /// The list with <paramref name="query"/> first. The same search typed with other case, accents or
        /// spacing replaces the older entry. A query too short to keep leaves the list as it was.
        /// </summary>
        public static List<string> Add(IEnumerable<string> recents, string query)
        {
            var result = new List<string>();

            void Append(string text)
            {
                string normalized = SettingsSearch.Normalize(text);
                if (result.Count < MaxCount
                    && normalized.Length >= MinLength
                    && !result.Any(kept => SettingsSearch.Normalize(kept) == normalized))
                {
                    result.Add(text.Trim());
                }
            }

            Append(query);
            foreach (string recent in recents ?? Enumerable.Empty<string>())
            {
                Append(recent);
            }

            return result;
        }
    }

    /// <summary>
    /// Keeps searches while they are typed. A pause in the middle of a word ("tool") is recorded, and the
    /// rest of it ("toolbar") then replaces that entry instead of adding another one.
    /// </summary>
    internal sealed class SettingsSearchTyping
    {
        private IReadOnlyList<string> _before;
        private string _last;

        /// <summary>The recent searches once <paramref name="query"/> is recorded.</summary>
        public IReadOnlyList<string> Record(IReadOnlyList<string> recents, string query)
        {
            string typed = SettingsSearch.Normalize(query);

            // Deleting letters of a recorded search is on the way to another one, not a search itself.
            if (typed.Length < SettingsSearchRecents.MinLength
                || (_last != null && _last.StartsWith(typed, StringComparison.Ordinal)))
            {
                return recents;
            }

            if (_last == null || !typed.StartsWith(_last, StringComparison.Ordinal))
            {
                _before = recents;
            }

            _last = typed;
            return SettingsSearchRecents.Add(_before, query);
        }

        /// <summary>The box was emptied: whatever is typed next is a new search.</summary>
        public void Reset()
        {
            _before = null;
            _last = null;
        }
    }

    /// <summary>
    /// The list of recent searches under the Settings search box. It shows while the box is focused and
    /// empty; a click, or the arrow keys and Enter, repeats a search. Nothing in it takes the keyboard
    /// focus, so the box stays ready for typing. The captions are read each time it opens, in the
    /// language shown then.
    /// </summary>
    internal sealed class SettingsSearchRecentsPopup
    {
        private readonly TextBox _box;
        private readonly Func<IReadOnlyList<string>> _recents;
        private readonly Action _clear;
        private readonly Brush _foreground;
        private readonly Brush _hover;
        private readonly Popup _popup;
        private readonly StackPanel _rows;
        private readonly List<Border> _items = new List<Border>();
        private int _selected = -1;

        /// <param name="host">Panel of the dialog that owns the popup, so its mouse events do not reach the text box.</param>
        public SettingsSearchRecentsPopup(
            Panel host, TextBox box, Brush background, Brush foreground, Brush hover,
            Func<IReadOnlyList<string>> recents, Action clear)
        {
            _box = box;
            _recents = recents;
            _clear = clear;
            _foreground = foreground;
            _hover = hover;
            _rows = new StackPanel { Margin = new Thickness(4) };

            var frame = new Border
            {
                Child = _rows,
                Background = background,
                BorderBrush = hover,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                MinWidth = 260,
                MaxWidth = 420
            };
            frame.MouseDown += (s, e) => e.Handled = true;

            _popup = new Popup
            {
                Child = frame,
                StaysOpen = true,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.None,
                Placement = PlacementMode.Bottom,
                PlacementTarget = box,
                VerticalOffset = 2
            };
            host.Children.Add(_popup);

            box.GotKeyboardFocus += (s, e) => ShowIfEmpty();
            box.LostKeyboardFocus += (s, e) => Hide();
            box.PreviewMouseLeftButtonUp += (s, e) => ShowIfEmpty();
            box.TextChanged += (s, e) =>
            {
                if (box.Text.Length > 0) Hide();
                else if (box.IsKeyboardFocused) ShowIfEmpty();
            };
        }

        public bool IsMouseOver => _popup.IsOpen && _popup.Child.IsMouseOver;

        public void ShowIfEmpty()
        {
            IReadOnlyList<string> recents = _recents();
            if (_popup.IsOpen || _box.Text.Length > 0 || recents == null || recents.Count == 0)
            {
                return;
            }

            Build(recents);
            // The box's tooltip would cover the list.
            ToolTipService.SetIsEnabled(_box, false);
            _popup.IsOpen = true;
        }

        public void Hide()
        {
            _popup.IsOpen = false;
            ToolTipService.SetIsEnabled(_box, true);
        }

        /// <summary>Arrow keys, Enter and Esc for the list; true when the key was used.</summary>
        public bool HandleKey(Key key)
        {
            if (!_popup.IsOpen)
            {
                if (key != Key.Down) return false;
                ShowIfEmpty();
                return _popup.IsOpen;
            }

            switch (key)
            {
                case Key.Down:
                    Select((_selected + 1) % _items.Count);
                    return true;
                case Key.Up:
                    Select(_selected <= 0 ? _items.Count - 1 : _selected - 1);
                    return true;
                case Key.Enter when _selected >= 0:
                    Use((string)_items[_selected].Tag);
                    return true;
                case Key.Escape:
                    Hide();
                    return true;
                default:
                    return false;
            }
        }

        private void Build(IReadOnlyList<string> recents)
        {
            _rows.Children.Clear();
            _items.Clear();
            _selected = -1;

            _rows.Children.Add(BuildHeader());

            foreach (string recent in recents)
            {
                int index = _items.Count;
                var row = new Border
                {
                    Tag = recent,
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(6, 4, 6, 4),
                    Child = new TextBlock
                    {
                        Text = recent,
                        Foreground = _foreground,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                };
                row.MouseEnter += (s, e) => Select(index);
                row.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    Use(recent);
                };
                _items.Add(row);
                _rows.Children.Add(row);
            }
        }

        /// <summary>One dim line: the list's name, and "Clear" at the far end, underlined only under the mouse.</summary>
        private UIElement BuildHeader()
        {
            var clear = new TextBlock
            {
                Text = L("Clear"),
                Foreground = _foreground,
                Background = Brushes.Transparent,
                FontSize = 11,
                Opacity = 0.5,
                Cursor = Cursors.Hand,
                Padding = new Thickness(12, 0, 0, 0)
            };
            clear.MouseEnter += (s, e) =>
            {
                clear.Opacity = 1;
                clear.TextDecorations = TextDecorations.Underline;
            };
            clear.MouseLeave += (s, e) =>
            {
                clear.Opacity = 0.5;
                clear.TextDecorations = null;
            };
            clear.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                Hide();
                _clear();
            };
            DockPanel.SetDock(clear, Dock.Right);

            var header = new DockPanel { Margin = new Thickness(6, 2, 6, 4) };
            header.Children.Add(clear);
            header.Children.Add(new TextBlock
            {
                Text = L("Recent searches"),
                Foreground = _foreground,
                FontSize = 11,
                Opacity = 0.5
            });
            return header;
        }

        private void Select(int index)
        {
            _selected = index;
            for (int i = 0; i < _items.Count; i++)
            {
                _items[i].Background = i == index ? _hover : Brushes.Transparent;
            }
        }

        private void Use(string query)
        {
            Hide();
            _box.Text = query;
            _box.CaretIndex = query.Length;
        }
    }
}
