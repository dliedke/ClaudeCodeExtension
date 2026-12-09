/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Syntax highlighting of chat code blocks, the part without Visual Studio: the highlighter contract,
 *          fence language names, diff colouring and the shared result cache (pure, unit-tested)
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace ClaudeCodeVS.UI
{
    /// <summary>One coloured stretch of a code block's text (offsets into the text with "\n" line ends).</summary>
    public sealed class CodeHighlightSpan
    {
        public CodeHighlightSpan(int start, int length, Brush foreground, string classification)
        {
            Start = start;
            Length = length;
            Foreground = foreground;
            Classification = classification;
        }

        public int Start { get; }
        public int Length { get; }
        public Brush Foreground { get; }

        /// <summary>The classification the colour came from ("keyword", "string", ...): diagnostics and tests.</summary>
        public string Classification { get; }
    }

    /// <summary>Colours the code of a fenced block.</summary>
    public interface ICodeHighlighter
    {
        /// <summary>The spans to colour; null or empty when the language is not supported (the block stays plain).</summary>
        Task<IReadOnlyList<CodeHighlightSpan>> HighlightAsync(string code, string language, CancellationToken cancellationToken);

        /// <summary>The colours behind earlier results changed (theme, Fonts and Colors): they are stale now.</summary>
        event EventHandler ColorsChanged;
    }

    /// <summary>
    /// The highlighter the chat's code blocks use. Null (unit tests, before the package loads) keeps every block
    /// plain; diff blocks are coloured either way, by <see cref="DiffHighlighting"/>.
    /// </summary>
    public static class CodeHighlighting
    {
        private static bool _enabled = true;

        public static CachingCodeHighlighter Current { get; private set; }

        /// <summary>Raised (UI thread) once the colours changed, after the cache was emptied: open blocks colour again.</summary>
        public static event EventHandler ColorsChanged;

        /// <summary>Raised (UI thread) when <see cref="Enabled"/> changes: open blocks are built again.</summary>
        public static event EventHandler EnabledChanged;

        /// <summary>The "Syntax highlighting in code blocks" setting (Settings > Native mode). Off: every block plain, diff too.</summary>
        public static bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                EnabledChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        public static void Install(ICodeHighlighter highlighter)
        {
            var cache = new CachingCodeHighlighter(highlighter);
            cache.Cleared += (s, e) => ColorsChanged?.Invoke(null, EventArgs.Empty);
            Current = cache;
        }

        internal static void Uninstall()
        {
            Current = null;
        }
    }

    /// <summary>
    /// Shares results between the code blocks: one answer per (language, code). A reply is rendered again and
    /// again (streaming updates, theme or font changes rebuild every block), and each rendering creates its
    /// code blocks anew; without it a theme switch classified every block about 20 times over (measured, see
    /// docs/PERFORMANCE.md). Requests for the same code while one is still running get that same task.
    /// UI thread only, like the blocks that call it.
    /// </summary>
    public sealed class CachingCodeHighlighter
    {
        /// <summary>
        /// Entries kept before the oldest go. A code block's spans are a few hundred small objects; 256 covers
        /// every block of a long conversation with room to spare (docs/PERFORMANCE.md, section 3).
        /// </summary>
        internal const int MaxEntries = 256;

        private readonly ICodeHighlighter _inner;
        private readonly Dictionary<string, Task<IReadOnlyList<CodeHighlightSpan>>> _entries =
            new Dictionary<string, Task<IReadOnlyList<CodeHighlightSpan>>>(StringComparer.Ordinal);
        private readonly Queue<string> _order = new Queue<string>();

        public CachingCodeHighlighter(ICodeHighlighter inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _inner.ColorsChanged += (s, e) => Clear();
        }

        /// <summary>Raised after <see cref="Clear"/>.</summary>
        public event EventHandler Cleared;

        internal int Count => _entries.Count;

        /// <summary>The finished result for this code, without waiting: lets a block be built coloured at once.</summary>
        public bool TryGet(string code, string language, out IReadOnlyList<CodeHighlightSpan> spans)
        {
            spans = null;
            string key = Key(code, language);
            if (key == null || !_entries.TryGetValue(key, out Task<IReadOnlyList<CodeHighlightSpan>> task) ||
                task.Status != TaskStatus.RanToCompletion)
            {
                return false;
            }

            // The status check above guarantees the task already finished, so this read cannot block.
#pragma warning disable VSTHRD002
            spans = task.Result;
#pragma warning restore VSTHRD002
            return true;
        }

        /// <summary>The spans for this code (null: not supported). Never throws; a failure counts as "not supported".</summary>
        public Task<IReadOnlyList<CodeHighlightSpan>> HighlightAsync(string code, string language)
        {
            string key = Key(code, language);
            if (key == null)
            {
                return Task.FromResult<IReadOnlyList<CodeHighlightSpan>>(null);
            }

            if (_entries.TryGetValue(key, out Task<IReadOnlyList<CodeHighlightSpan>> running))
            {
                return running;
            }

            Task<IReadOnlyList<CodeHighlightSpan>> task = RunAsync(code, CodeLanguages.Normalize(language));
            _entries[key] = task;
            _order.Enqueue(key);
            while (_order.Count > MaxEntries)
            {
                _entries.Remove(_order.Dequeue());
            }

            return task;
        }

        /// <summary>Forgets every result (their colours are stale) and raises <see cref="Cleared"/>.</summary>
        public void Clear()
        {
            _entries.Clear();
            _order.Clear();
            Cleared?.Invoke(this, EventArgs.Empty);
        }

        private async Task<IReadOnlyList<CodeHighlightSpan>> RunAsync(string code, string language)
        {
            try
            {
                return await _inner.HighlightAsync(code, language, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Code highlighting failed for '{language}': {ex.Message}");
                return null;
            }
        }

        /// <summary>Null when there is nothing to highlight (no language or no code).</summary>
        internal static string Key(string code, string language)
        {
            string normalized = CodeLanguages.Normalize(language);
            if (normalized.Length == 0 || string.IsNullOrWhiteSpace(code))
            {
                return null;
            }

            return normalized + "\n" + code;
        }
    }

    /// <summary>Fence language names: normalization and the file a language's code would live in.</summary>
    public static class CodeLanguages
    {
        /// <summary>
        /// Fence name to a file extension (with the dot) or, without a leading dot, a whole file name: the
        /// editor picks content types and TextMate grammars by file name, so this is how a fence name reaches them.
        /// </summary>
        private static readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "csharp", ".cs" }, { "cs", ".cs" }, { "c#", ".cs" },
            { "vb", ".vb" }, { "vbnet", ".vb" }, { "vb.net", ".vb" },
            { "fsharp", ".fs" }, { "fs", ".fs" }, { "f#", ".fs" },
            { "cpp", ".cpp" }, { "c++", ".cpp" }, { "cxx", ".cpp" }, { "hpp", ".hpp" }, { "c", ".c" }, { "h", ".h" },
            { "python", ".py" }, { "py", ".py" },
            { "javascript", ".js" }, { "js", ".js" }, { "jsx", ".jsx" }, { "mjs", ".mjs" },
            { "typescript", ".ts" }, { "ts", ".ts" }, { "tsx", ".tsx" },
            { "json", ".json" }, { "jsonc", ".json" },
            { "xml", ".xml" }, { "xaml", ".xaml" }, { "csproj", ".csproj" }, { "msbuild", ".targets" },
            { "html", ".html" }, { "htm", ".html" }, { "razor", ".razor" }, { "cshtml", ".cshtml" },
            { "css", ".css" }, { "scss", ".scss" }, { "less", ".less" },
            { "sql", ".sql" }, { "tsql", ".sql" },
            { "powershell", ".ps1" }, { "ps1", ".ps1" }, { "pwsh", ".ps1" }, { "ps", ".ps1" },
            { "bash", ".sh" }, { "sh", ".sh" }, { "shell", ".sh" }, { "zsh", ".sh" },
            { "bat", ".bat" }, { "cmd", ".cmd" }, { "batch", ".bat" },
            { "yaml", ".yaml" }, { "yml", ".yml" },
            { "ini", ".ini" },
            { "markdown", ".md" }, { "md", ".md" },
            { "rust", ".rs" }, { "rs", ".rs" },
            { "go", ".go" }, { "golang", ".go" },
            { "java", ".java" },
            { "ruby", ".rb" }, { "rb", ".rb" }, { "php", ".php" }, { "lua", ".lua" },
            { "swift", ".swift" }, { "r", ".r" }, { "perl", ".pl" },
            { "dockerfile", "Dockerfile" }, { "docker", "Dockerfile" },
            { "makefile", "Makefile" }, { "make", "Makefile" },
            { "groovy", ".groovy" }, { "cmake", ".cmake" }, { "hlsl", ".hlsl" },
        };

        /// <summary>
        /// The fence's language name in lower case: the first word of the info string ("python title=x" →
        /// "python"), without the braces and dot some writers add ("{.python}").
        /// </summary>
        public static string Normalize(string language)
        {
            string text = (language ?? string.Empty).Trim();
            int space = text.IndexOfAny(new[] { ' ', '\t', ',' });
            if (space >= 0) text = text.Substring(0, space);
            return text.Trim('{', '}', '.').ToLowerInvariant();
        }

        /// <summary>The file extension (".py") or file name ("Dockerfile") for a known language, else null.</summary>
        public static string FileFor(string language)
        {
            return Files.TryGetValue(Normalize(language), out string file) ? file : null;
        }

        /// <summary>Roslyn's language name ("C#", "Visual Basic") for the languages Roslyn colours, else null.</summary>
        public static string RoslynLanguageFor(string language)
        {
            switch (Normalize(language))
            {
                case "csharp": case "cs": case "c#": return "C#";
                case "vb": case "vbnet": case "vb.net": return "Visual Basic";
                default: return null;
            }
        }

        public static bool IsDiff(string language)
        {
            string normalized = Normalize(language);
            return normalized == "diff" || normalized == "patch";
        }
    }

    public enum DiffLineKind
    {
        Added,
        Removed,
        Hunk
    }

    /// <summary>
    /// Colours a ```diff block line by line, like the diffs in the chat's tool cards: added lines green, removed
    /// lines red, hunk headers ("@@ ... @@") in the accent colour. File headers ("--- a/x", "+++ b/x") and
    /// context lines stay plain.
    /// </summary>
    public static class DiffHighlighting
    {
        /// <summary>Each coloured line as (start, length, kind), over text with "\n" line ends.</summary>
        public static List<(int Start, int Length, DiffLineKind Kind)> Classify(string text)
        {
            var lines = new List<(int, int, DiffLineKind)>();
            text = text ?? string.Empty;
            int lineStart = 0;
            while (lineStart <= text.Length)
            {
                int newline = text.IndexOf('\n', lineStart);
                int lineEnd = newline < 0 ? text.Length : newline;
                int length = lineEnd - lineStart;
                if (length > 0)
                {
                    DiffLineKind? kind = KindOf(text, lineStart, length);
                    if (kind.HasValue) lines.Add((lineStart, length, kind.Value));
                }

                if (newline < 0) break;
                lineStart = newline + 1;
            }

            return lines;
        }

        private static DiffLineKind? KindOf(string text, int start, int length)
        {
            if (StartsWith(text, start, length, "+++") || StartsWith(text, start, length, "---")) return null;
            if (StartsWith(text, start, length, "@@")) return DiffLineKind.Hunk;
            if (text[start] == '+') return DiffLineKind.Added;
            if (text[start] == '-') return DiffLineKind.Removed;
            return null;
        }

        private static bool StartsWith(string text, int start, int length, string prefix)
        {
            return length >= prefix.Length && string.CompareOrdinal(text, start, prefix, 0, prefix.Length) == 0;
        }

        /// <summary>The spans of <see cref="Classify"/> with the given colours.</summary>
        public static List<CodeHighlightSpan> Highlight(string text, Brush added, Brush removed, Brush hunk)
        {
            var spans = new List<CodeHighlightSpan>();
            foreach ((int start, int length, DiffLineKind kind) in Classify(text))
            {
                Brush brush = kind == DiffLineKind.Added ? added : kind == DiffLineKind.Removed ? removed : hunk;
                spans.Add(new CodeHighlightSpan(start, length, brush, kind.ToString()));
            }

            return spans;
        }
    }
}
