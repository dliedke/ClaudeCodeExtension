/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: How a past conversation reads in Session History and the welcome card's recent list: cleaned first-prompt preview, date group, git worktree mapping and label, session label filter and badge colors (pure)
 *
 * *******************************************************************************************************************/

using System;
using System.Text;

namespace ClaudeCodeVS.UI
{
    /// <summary>Date bands Session History groups its rows under when sorted by date.</summary>
    public enum SessionDateGroup
    {
        Today,
        Yesterday,
        Last7Days,
        Last30Days,
        Older
    }

    /// <summary>
    /// Pure helpers behind the session lists. Kept out of the dialog code so the rules can be unit
    /// tested (<c>Tests/SessionListPresentationTests.cs</c>).
    /// </summary>
    public static class SessionListPresentation
    {
        /// <summary>Longest preview shown for an untitled session.</summary>
        public const int PreviewMaxChars = 120;

        /// <summary>
        /// Opening words of the block "Pull before sending" puts in front of a prompt when the pull left
        /// conflicts (<c>BuildConflictPromptBlock</c>). The block ends with a <c>---</c> line when the
        /// user's own request follows it.
        /// </summary>
        internal const string AutoPullPreamble = "A `git pull` ran automatically before this message";

        /// <summary>
        /// Opening of the note "Track agent changes for review" puts in front of a prompt after an Undo
        /// (<c>PendingReviewMessages.BuildUndoneFilesNote</c>). It ends with <c>]</c> and a blank line.
        /// </summary>
        internal const string IdeNotePrefix = "[Note from the IDE:";

        /// <summary>
        /// What the user actually typed in a prompt the extension sent: the pull-conflict block, the
        /// review Undo note and the "Files attached:" list are dropped, whitespace is collapsed to single
        /// spaces and the result is cut at <see cref="PreviewMaxChars"/>. Empty when nothing typed is
        /// left (a prompt that was only attachments or only the conflict hand-off), so the caller can
        /// fall through to the next message.
        /// </summary>
        public static string CleanPromptPreview(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt))
            {
                return string.Empty;
            }

            string text = prompt.Replace("\r\n", "\n").TrimStart();

            if (text.StartsWith(AutoPullPreamble, StringComparison.Ordinal))
            {
                text = AfterSeparatorLine(text);
            }

            if (text.StartsWith(IdeNotePrefix, StringComparison.Ordinal))
            {
                int end = text.IndexOf("]\n", StringComparison.Ordinal);
                text = end >= 0 ? text.Substring(end + 2).TrimStart() : string.Empty;
            }

            text = PromptAttachments.Split(text).Body;

            return Truncate(CollapseWhitespace(text), PreviewMaxChars);
        }

        /// <summary>
        /// Band of <paramref name="lastModified"/> seen from <paramref name="now"/>, by calendar day:
        /// today, yesterday, then the rest of the last 7 and 30 days. A time in the future (clock skew)
        /// counts as today.
        /// </summary>
        public static SessionDateGroup GetDateGroup(DateTime lastModified, DateTime now)
        {
            int days = (int)(now.Date - lastModified.Date).TotalDays;

            if (days <= 0) return SessionDateGroup.Today;
            if (days == 1) return SessionDateGroup.Yesterday;
            if (days < 7) return SessionDateGroup.Last7Days;
            if (days < 30) return SessionDateGroup.Last30Days;
            return SessionDateGroup.Older;
        }

        /// <summary>Everything after the first line that is exactly <c>---</c>, or empty when there is none.</summary>
        private static string AfterSeparatorLine(string text)
        {
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---")
                {
                    return string.Join("\n", lines, i + 1, lines.Length - i - 1).TrimStart();
                }
            }

            return string.Empty;
        }

        private static string CollapseWhitespace(string text)
        {
            var sb = new StringBuilder(text.Length);
            bool pendingSpace = false;

            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }

                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        private static string Truncate(string text, int maxChars)
        {
            return text.Length > maxChars ? text.Substring(0, maxChars).TrimEnd() + "…" : text;
        }

        /// <summary>
        /// Where the same workspace sits inside another worktree of its repository (issue #276): the
        /// workspace's path below its own worktree root, appended to <paramref name="otherWorktreeRoot"/>.
        /// A workspace at the root maps to the other root itself. Null when the workspace is not under
        /// <paramref name="ownWorktreeRoot"/>.
        /// </summary>
        public static string MapToWorktree(string workspaceDir, string ownWorktreeRoot, string otherWorktreeRoot)
        {
            if (string.IsNullOrWhiteSpace(workspaceDir) || string.IsNullOrWhiteSpace(ownWorktreeRoot) ||
                string.IsNullOrWhiteSpace(otherWorktreeRoot))
            {
                return null;
            }

            string workspace = TrimDirectory(workspaceDir);
            string own = TrimDirectory(ownWorktreeRoot);
            string other = TrimDirectory(otherWorktreeRoot);

            if (string.Equals(workspace, own, StringComparison.OrdinalIgnoreCase))
            {
                return other;
            }

            if (!workspace.StartsWith(own + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return other + workspace.Substring(own.Length);
        }

        /// <summary>
        /// Short name of the worktree a listed session belongs to: its folder name, or
        /// <c>parentolder</c> when that name is the same as the open workspace's (a worktree often
        /// keeps the repository's folder name under another parent).
        /// </summary>
        public static string WorktreeLabel(string sessionWorktreeDir, string workspaceDir)
        {
            if (string.IsNullOrWhiteSpace(sessionWorktreeDir))
            {
                return string.Empty;
            }

            string dir = TrimDirectory(sessionWorktreeDir);
            string name = LastSegment(dir);
            string own = string.IsNullOrWhiteSpace(workspaceDir) ? string.Empty : LastSegment(TrimDirectory(workspaceDir));
            if (name.Length == 0 || !string.Equals(name, own, StringComparison.OrdinalIgnoreCase))
            {
                return name.Length > 0 ? name : dir;
            }

            string parent = LastSegment(dir.Substring(0, Math.Max(0, dir.Length - name.Length)).TrimEnd('\\'));
            return parent.Length > 0 ? parent + "\\" + name : name;
        }

        /// <summary>Label filter value (issue #278) that lists every session except those whose label is hidden.</summary>
        public const string LabelFilterAll = "";

        /// <summary>Label filter value that lists only the sessions without a label.</summary>
        public const string LabelFilterNone = "none";

        /// <summary>
        /// Whether a session passes the Session History label filter. <paramref name="labelId"/> is the
        /// id of the session's label (null or empty when it has none, or its label was deleted);
        /// <paramref name="labelHidden"/> says that label is left out of "All labels" (e.g. "Done").
        /// </summary>
        public static bool PassesLabelFilter(string filter, string labelId, bool labelHidden)
        {
            bool hasLabel = !string.IsNullOrEmpty(labelId);
            if (string.IsNullOrEmpty(filter))
            {
                return !hasLabel || !labelHidden;
            }
            if (string.Equals(filter, LabelFilterNone, StringComparison.Ordinal))
            {
                return !hasLabel;
            }
            return hasLabel && string.Equals(filter, labelId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>"#RRGGBB" (upper case) when the text is a six-digit hex color, with or without '#'; else null.</summary>
        public static string NormalizeHexColor(string text)
        {
            string hex = (text ?? string.Empty).Trim().TrimStart('#');
            if (hex.Length != 6)
            {
                return null;
            }
            foreach (char c in hex)
            {
                if (!Uri.IsHexDigit(c))
                {
                    return null;
                }
            }
            return "#" + hex.ToUpperInvariant();
        }

        /// <summary>
        /// True when dark text reads better than white on a badge of this color (perceived brightness
        /// above the middle), so a label stays legible whatever color the user picks.
        /// </summary>
        public static bool PrefersDarkText(byte r, byte g, byte b)
        {
            return (r * 299 + g * 587 + b * 114) / 1000 > 150;
        }

        private static string TrimDirectory(string path)
        {
            string normalized = path.Trim().Replace('/', '\\');
            string trimmed = normalized.TrimEnd('\\');
            // Keep "C:\" a root instead of turning it into the drive-relative "C:".
            return trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + "\\" : trimmed;
        }

        private static string LastSegment(string path)
        {
            int slash = path.LastIndexOf('\\');
            return slash >= 0 ? path.Substring(slash + 1) : path;
        }
    }
}
