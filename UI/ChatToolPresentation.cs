/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Turns a native-mode tool call into what the transcript shows for it (title, target, diff)
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using Newtonsoft.Json.Linq;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS.UI
{
    /// <summary>
    /// Family a tool belongs to. Only drives the colour of the row's accent, so the transcript can be
    /// skimmed for "what did it change" without reading every header.
    /// </summary>
    public enum ChatToolCategory
    {
        Other,
        Read,
        Edit,
        Run,
        Search,
        Web,
        Todo,
        Agent
    }

    /// <summary>One rendered diff row inside a tool card.</summary>
    public enum ChatDiffKind
    {
        Context,
        Added,
        Removed,

        /// <summary>Gap marker between two hunks, or the title of one edit inside a MultiEdit.</summary>
        Separator
    }

    public class ChatDiffLine
    {
        public ChatDiffKind Kind { get; set; }

        /// <summary>Gutter character: <c>+</c>, <c>-</c> or a space. Part of the text the user copies.</summary>
        public string Marker { get; set; } = " ";

        public string Text { get; set; } = string.Empty;

        public bool IsAdded { get { return Kind == ChatDiffKind.Added; } }
        public bool IsRemoved { get { return Kind == ChatDiffKind.Removed; } }
        public bool IsSeparator { get { return Kind == ChatDiffKind.Separator; } }
    }

    /// <summary>
    /// Everything the transcript needs to draw a tool call. Built once when the call starts.
    /// </summary>
    public class ChatToolPresentation
    {
        public ChatToolCategory Category { get; set; } = ChatToolCategory.Other;

        /// <summary>Single glyph shown before the title. Text, not an icon font — the panel has no image assets.</summary>
        public string Icon { get; set; } = "•";

        /// <summary>The tool's own name, as the agent called it.</summary>
        public string Title { get; set; } = "Tool";

        /// <summary>What it acted on: a file, a command, a pattern. Empty when the tool has no obvious target.</summary>
        public string Subtitle { get; set; } = string.Empty;

        /// <summary>
        /// The tool call's own one-line explanation (its <c>description</c> argument), flattened. Empty
        /// when the call sent none. Set even for file-scoped tools, whose <see cref="Subtitle"/> keeps the path.
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// The unshortened path the tool reported, exactly as the CLI sent it — set only for the tools
        /// that act on a single file (<c>Read</c>, <c>Write</c>, <c>Edit</c>, <c>MultiEdit</c>,
        /// <c>NotebookEdit</c>). <see cref="Subtitle"/> is trimmed for display and is not enough to
        /// resolve the file on disk; this is what the transcript's "open file" icon opens.
        /// </summary>
        public string FilePath { get; set; } = string.Empty;

        /// <summary>Right-aligned summary, e.g. <c>+12 -3</c>. Empty when there is nothing to count.</summary>
        public string Badge { get; set; } = string.Empty;

        /// <summary>Rendered diff for the editing tools. Empty for everything else.</summary>
        public IReadOnlyList<ChatDiffLine> Diff { get; set; } = new List<ChatDiffLine>();

        public bool HasDiff { get { return Diff != null && Diff.Count > 0; } }

        /// <summary>
        /// True when the tool has a diff that was not computed because the caller asked for none
        /// (a replayed transcript builds hundreds of cards at once). <see cref="Badge"/>'s change
        /// count comes from the diff, so it is empty too until the diff is built.
        /// </summary>
        public bool DiffDeferred { get; set; }
    }

    /// <summary>
    /// Describes a tool call from its name and input payload.
    /// <para>
    /// Deliberately free of WPF and of the VS SDK so it can be unit-tested, and deliberately tolerant:
    /// an unknown tool, a malformed payload or a renamed argument must degrade to "name + raw JSON"
    /// rather than throw, because the tool inventory changes with every CLI release.
    /// </para>
    /// </summary>
    /// <summary>What an opened tool card shows as its input, and how that text is highlighted.</summary>
    public sealed class ChatToolInputDisplay
    {
        public string Text { get; set; } = string.Empty;

        /// <summary>Fence language name of the text ("bash", "powershell", "json"); null: stays plain.</summary>
        public string Language { get; set; }

        /// <summary>How much of <see cref="Text"/>, from its start, is in <see cref="Language"/>; negative: all of it.</summary>
        public int HighlightLength { get; set; } = -1;
    }

    public static class ChatToolPresenter
    {
        /// <summary>Diff rows kept per tool card. A whole-file rewrite would otherwise stall the layout.</summary>
        private const int MaxDiffLines = 400;

        /// <summary>Unchanged rows kept on each side of a change.</summary>
        private const int ContextLines = 2;

        /// <summary>Characters of a command or pattern shown in the collapsed header.</summary>
        private const int MaxSubtitleLength = 160;

        public static ChatToolPresentation Describe(string toolName, string inputJson)
        {
            return Describe(toolName, inputJson, true);
        }

        /// <summary>
        /// <paramref name="includeDiff"/> false skips building the editing tools' diff and only marks it
        /// as <see cref="ChatToolPresentation.DiffDeferred"/>; the diff is the expensive part of a card.
        /// </summary>
        public static ChatToolPresentation Describe(string toolName, string inputJson, bool includeDiff)
        {
            var result = new ChatToolPresentation
            {
                Title = string.IsNullOrWhiteSpace(toolName) ? "Tool" : NormalizeToolName(toolName)
            };

            JObject input = TryParse(inputJson);

            try
            {
                Populate(result, result.Title, input, includeDiff);
            }
            catch (Exception)
            {
                // A tool whose arguments changed shape must still render as a row.
            }

            ApplyDescription(result, input);

            if (string.IsNullOrEmpty(result.Icon) || result.Icon == "•")
            {
                result.Icon = IconFor(result.Category);
            }

            return result;
        }

        /// <summary>
        /// What an opened shell tool card shows as its input: the command as it was run, rather than the
        /// JSON payload, where every quote and backslash in it would be escaped. Arguments other than the
        /// command and its description (already the card's header) follow as <c>name: value</c> lines.
        /// Null when the call is not a shell command or carries no command, so the caller keeps the JSON.
        /// </summary>
        public static string FormatShellInput(string toolName, string inputJson)
        {
            return FormatShellInput(toolName, inputJson, out _, out _);
        }

        /// <summary>
        /// The input an opened tool card shows, with its language: a shell command as it was run, in
        /// bash or PowerShell when the tool says which (only the command, not the arguments listed under
        /// it); other JSON input indented, as JSON; anything else as it came, plain. A command whose
        /// shell is unknown (Cursor's "Shell", ACP's "execute") stays plain rather than guessed.
        /// </summary>
        public static ChatToolInputDisplay DescribeInput(string toolName, string inputJson)
        {
            string shell = FormatShellInput(toolName, inputJson, out int commandLength, out string shellLanguage);
            if (shell != null)
            {
                return new ChatToolInputDisplay
                {
                    Text = shell,
                    Language = shellLanguage,
                    HighlightLength = shellLanguage != null ? commandLength : -1
                };
            }

            if (string.IsNullOrWhiteSpace(inputJson))
            {
                return new ChatToolInputDisplay();
            }

            JToken parsed = TryParseToken(inputJson);
            if (parsed is JContainer)
            {
                return new ChatToolInputDisplay
                {
                    Text = Newtonsoft.Json.JsonConvert.SerializeObject(parsed, Newtonsoft.Json.Formatting.Indented),
                    Language = "json"
                };
            }

            // Codex reports a command as its bare command line, under a tool it names "Command".
            string language = string.Equals(NormalizeToolName(toolName ?? string.Empty), "Command", StringComparison.OrdinalIgnoreCase)
                ? ShellOfCommandLine(inputJson)
                : null;
            return new ChatToolInputDisplay { Text = inputJson, Language = language };
        }

        /// <summary>
        /// The shell a command line starts: "powershell" for powershell.exe/pwsh, "bash" for bash/sh/zsh
        /// (with or without a path or quotes), else null.
        /// </summary>
        internal static string ShellOfCommandLine(string commandLine)
        {
            string text = (commandLine ?? string.Empty).TrimStart();
            if (text.Length == 0)
            {
                return null;
            }

            string program;
            if (text[0] == '"' || text[0] == '\'')
            {
                int close = text.IndexOf(text[0], 1);
                program = close > 0 ? text.Substring(1, close - 1) : text.Substring(1);
            }
            else
            {
                int space = text.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
                program = space >= 0 ? text.Substring(0, space) : text;
            }

            program = program.Substring(Math.Max(program.LastIndexOf('/'), program.LastIndexOf('\\')) + 1).ToLowerInvariant();
            if (program.EndsWith(".exe", StringComparison.Ordinal))
            {
                program = program.Substring(0, program.Length - 4);
            }

            switch (program)
            {
                case "powershell":
                case "pwsh":
                    return "powershell";
                case "bash":
                case "sh":
                case "zsh":
                    return "bash";
                default:
                    return null;
            }
        }

        /// <summary>
        /// <see cref="FormatShellInput(string, string)"/>, with the length of the command at the start of
        /// the text and the command's language ("bash", "powershell"; null when the tool does not say, or
        /// the command is not a plain string).
        /// </summary>
        private static string FormatShellInput(string toolName, string inputJson, out int commandLength, out string language)
        {
            commandLength = 0;
            language = null;
            if (string.IsNullOrWhiteSpace(toolName))
            {
                return null;
            }

            string shellLanguage;
            switch (NormalizeToolName(toolName).ToLowerInvariant())
            {
                case "bash":
                    shellLanguage = "bash";
                    break;
                case "powershell":
                    shellLanguage = "powershell";
                    break;
                case "shell":
                case "run_command":
                case "execute":
                    shellLanguage = null;
                    break;
                default:
                    return null;
            }

            JObject input = TryParse(inputJson);
            string command = GetString(input, ShellCommandFields);
            if (string.IsNullOrEmpty(command))
            {
                return null;
            }

            // The field the command came from (GetString's first match): an array ("["bash","-lc",…]") is
            // shown as its JSON text, which is not shell code.
            JToken commandToken = ShellCommandFields
                .Select(name => input.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out JToken token) ? token : null)
                .FirstOrDefault(token => token != null && token.Type != JTokenType.Null);
            language = commandToken?.Type == JTokenType.String ? shellLanguage : null;
            commandLength = command.TrimEnd().Length;

            var text = new StringBuilder(command.TrimEnd());
            bool first = true;
            foreach (JProperty property in input.Properties())
            {
                if (ShellCommandFields.Contains(property.Name, StringComparer.OrdinalIgnoreCase) ||
                    string.Equals(property.Name, "description", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                text.Append(first ? "\n\n" : "\n");
                first = false;
                text.Append(property.Name).Append(": ").Append(property.Value.Type == JTokenType.String
                    ? (string)property.Value
                    : Newtonsoft.Json.JsonConvert.SerializeObject(property.Value));
            }

            return text.ToString();
        }

        /// <summary>Fields a shell tool carries its command in, by agent.</summary>
        private static readonly string[] ShellCommandFields = { "command", "cmd", "script" };

        /// <summary>
        /// Strips the MCP prefix (<c>mcp__server__tool</c>) and any namespace, so a server-provided tool
        /// reads as its own name instead of a wire identifier.
        /// </summary>
        public static string NormalizeToolName(string toolName)
        {
            string name = toolName.Trim();

            int marker = name.LastIndexOf("__", StringComparison.Ordinal);
            if (marker >= 0 && marker + 2 < name.Length)
            {
                name = name.Substring(marker + 2);
            }

            return name;
        }

        private static void Populate(ChatToolPresentation result, string name, JObject input, bool includeDiff)
        {
            switch (name.ToLowerInvariant())
            {
                case "read":
                case "notebookread":
                    result.Category = ChatToolCategory.Read;
                    result.FilePath = GetString(input, "file_path", "notebook_path", "path", "filePath");
                    result.Subtitle = ShortenPath(result.FilePath);
                    result.Badge = FormatReadRange(input);
                    return;

                case "write":
                    result.Category = ChatToolCategory.Edit;
                    result.FilePath = GetString(input, "file_path", "path", "filePath");
                    result.Subtitle = ShortenPath(result.FilePath);
                    ApplyDiff(result, string.Empty, GetString(input, "content", "contents", "text"), includeDiff);
                    return;

                case "edit":
                case "str_replace":
                case "str_replace_editor":
                    result.Category = ChatToolCategory.Edit;
                    result.FilePath = GetString(input, "file_path", "path", "filePath");
                    result.Subtitle = ShortenPath(result.FilePath);
                    ApplyDiff(result,
                        GetString(input, "old_string", "oldString", "old_str"),
                        GetString(input, "new_string", "newString", "new_str"),
                        includeDiff);
                    return;

                case "multiedit":
                    result.Category = ChatToolCategory.Edit;
                    result.FilePath = GetString(input, "file_path", "path", "filePath");
                    result.Subtitle = ShortenPath(result.FilePath);
                    ApplyMultiEditDiff(result, input, includeDiff);
                    return;

                case "notebookedit":
                    result.Category = ChatToolCategory.Edit;
                    result.FilePath = GetString(input, "notebook_path", "file_path", "path");
                    result.Subtitle = ShortenPath(result.FilePath);
                    ApplyDiff(result, string.Empty, GetString(input, "new_source", "source", "content"), includeDiff);
                    return;

                case "bash":
                case "bashoutput":
                case "shell":
                case "run_command":
                case "execute":
                    result.Category = ChatToolCategory.Run;
                    result.Subtitle = Flatten(GetString(input, "command", "cmd", "script", "bash_id"));
                    return;

                case "killshell":
                case "killbash":
                    result.Category = ChatToolCategory.Run;
                    result.Subtitle = GetString(input, "shell_id", "bash_id", "id");
                    return;

                case "glob":
                    result.Category = ChatToolCategory.Search;
                    result.Subtitle = JoinNonEmpty(" in ",
                        GetString(input, "pattern", "glob"),
                        ShortenPath(GetString(input, "path", "dir")));
                    return;

                case "grep":
                case "search":
                    result.Category = ChatToolCategory.Search;
                    result.Subtitle = JoinNonEmpty(" in ",
                        Flatten(GetString(input, "pattern", "query", "regex")),
                        ShortenPath(GetString(input, "path", "glob", "dir")));
                    return;

                case "webfetch":
                case "fetch":
                    result.Category = ChatToolCategory.Web;
                    result.Subtitle = Flatten(GetString(input, "url", "uri"));
                    return;

                case "websearch":
                    result.Category = ChatToolCategory.Web;
                    result.Subtitle = Flatten(GetString(input, "query", "q"));
                    return;

                case "todowrite":
                    result.Category = ChatToolCategory.Todo;
                    ApplyTodos(result, input);
                    return;

                case "task":
                case "agent":
                    result.Category = ChatToolCategory.Agent;
                    result.Subtitle = Flatten(GetString(input, "description", "prompt", "subagent_type"));
                    result.Badge = GetString(input, "subagent_type");
                    return;

                case "exitplanmode":
                    result.Category = ChatToolCategory.Agent;
                    result.Subtitle = L("Plan ready for review");
                    return;

                case "askuserquestion":
                    result.Category = ChatToolCategory.Agent;
                    result.Subtitle = L("Waiting for your answer");
                    return;

                default:
                    result.Category = ChatToolCategory.Other;
                    result.Subtitle = Flatten(GetString(input,
                        "file_path", "path", "command", "query", "pattern", "url", "description", "prompt"));

                    // A narrower key list than Subtitle's on purpose: an unrecognized tool name (a
                    // provider-specific label, an MCP tool) still deserves the "open file" icon when its
                    // JSON plainly names one, but not when the only match was "command" or "url" — those
                    // would make the icon try to open a shell command or a web address as a file.
                    result.FilePath = GetString(input, "file_path", "path", "filePath", "target_file", "notebook_path");
                    return;
            }
        }

        /// <summary>
        /// A tool call that explains itself (Claude's <c>Bash</c> sends <c>description</c> next to
        /// <c>command</c>) shows that sentence in the collapsed header instead of the raw target: "List
        /// changed files" says more at a glance than the first 160 characters of a piped command line.
        /// The command itself stays in the expanded card's input. File-scoped tools keep their path,
        /// which is what the row's "open file" icon acts on.
        /// </summary>
        private static void ApplyDescription(ChatToolPresentation result, JObject input)
        {
            JToken token;
            if (input == null ||
                !input.TryGetValue("description", StringComparison.OrdinalIgnoreCase, out token) ||
                token == null || token.Type != JTokenType.String)
            {
                return;
            }

            result.Description = Flatten(token.Value<string>());

            if (!string.IsNullOrEmpty(result.Description) && string.IsNullOrEmpty(result.FilePath))
            {
                result.Subtitle = result.Description;
            }
        }

        private static string IconFor(ChatToolCategory category)
        {
            switch (category)
            {
                case ChatToolCategory.Read: return "▤";
                case ChatToolCategory.Edit: return "✎";
                case ChatToolCategory.Run: return "▶";
                case ChatToolCategory.Search: return "⌕";
                case ChatToolCategory.Web: return "◍";
                case ChatToolCategory.Todo: return "☑";
                case ChatToolCategory.Agent: return "✦";
                default: return "◆";
            }
        }

        #region Diff

        private static void ApplyDiff(ChatToolPresentation result, string oldText, string newText, bool includeDiff)
        {
            if (string.IsNullOrEmpty(oldText) && string.IsNullOrEmpty(newText))
            {
                return;
            }

            if (!includeDiff)
            {
                result.DiffDeferred = true;
                return;
            }

            var lines = new List<ChatDiffLine>();
            int added, removed;
            AppendDiff(lines, oldText, newText, out added, out removed);

            result.Diff = lines;
            result.Badge = FormatChangeCount(added, removed);
        }

        /// <summary>
        /// One card for all the edits of a MultiEdit, each introduced by a separator row — the file is
        /// the same, so N collapsed cards would only make the same path harder to find N times.
        /// </summary>
        private static void ApplyMultiEditDiff(ChatToolPresentation result, JObject input, bool includeDiff)
        {
            JArray edits = input?["edits"] as JArray;
            if (edits == null || edits.Count == 0)
            {
                return;
            }

            if (!includeDiff)
            {
                result.DiffDeferred = true;
                return;
            }

            var lines = new List<ChatDiffLine>();
            int totalAdded = 0;
            int totalRemoved = 0;
            int index = 0;

            foreach (JToken token in edits)
            {
                var edit = token as JObject;
                if (edit == null) continue;

                index++;

                if (lines.Count > 0)
                {
                    lines.Add(new ChatDiffLine { Kind = ChatDiffKind.Separator, Marker = string.Empty, Text = string.Empty });
                }

                lines.Add(new ChatDiffLine
                {
                    Kind = ChatDiffKind.Separator,
                    Marker = string.Empty,
                    Text = L("Edit {0} of {1}", index, edits.Count)
                });

                int added, removed;
                AppendDiff(lines,
                    GetString(edit, "old_string", "oldString", "old_str"),
                    GetString(edit, "new_string", "newString", "new_str"),
                    out added, out removed);

                totalAdded += added;
                totalRemoved += removed;

                if (lines.Count >= MaxDiffLines) break;
            }

            result.Diff = lines;
            result.Badge = FormatChangeCount(totalAdded, totalRemoved);
        }

        /// <summary>
        /// Appends a unified diff of two fragments, keeping only changed rows plus a little context.
        /// No line numbers: the payload is a fragment of the file, so any number shown would be wrong.
        /// </summary>
        private static void AppendDiff(List<ChatDiffLine> target, string oldText, string newText, out int added, out int removed)
        {
            added = 0;
            removed = 0;

            var model = new InlineDiffBuilder(new Differ())
                .BuildDiffModel(oldText ?? string.Empty, newText ?? string.Empty);

            List<DiffPiece> pieces = model.Lines;

            // Rows worth showing: every change, plus ContextLines unchanged rows around it.
            var keep = new bool[pieces.Count];
            for (int i = 0; i < pieces.Count; i++)
            {
                if (pieces[i].Type == ChangeType.Inserted || pieces[i].Type == ChangeType.Deleted ||
                    pieces[i].Type == ChangeType.Modified)
                {
                    for (int j = Math.Max(0, i - ContextLines); j <= Math.Min(pieces.Count - 1, i + ContextLines); j++)
                    {
                        keep[j] = true;
                    }
                }
            }

            bool anyChange = keep.Any(k => k);
            if (!anyChange)
            {
                return;
            }

            bool gap = false;

            for (int i = 0; i < pieces.Count; i++)
            {
                if (!keep[i])
                {
                    gap = true;
                    continue;
                }

                if (gap && target.Count > 0)
                {
                    target.Add(new ChatDiffLine { Kind = ChatDiffKind.Separator, Marker = string.Empty, Text = "⋯" });
                }
                gap = false;

                if (target.Count >= MaxDiffLines)
                {
                    target.Add(new ChatDiffLine
                    {
                        Kind = ChatDiffKind.Separator,
                        Marker = string.Empty,
                        Text = L("⋯ diff truncated")
                    });
                    break;
                }

                DiffPiece piece = pieces[i];
                string text = piece.Text ?? string.Empty;

                switch (piece.Type)
                {
                    case ChangeType.Inserted:
                        added++;
                        target.Add(new ChatDiffLine { Kind = ChatDiffKind.Added, Marker = "+", Text = text });
                        break;

                    case ChangeType.Deleted:
                        removed++;
                        target.Add(new ChatDiffLine { Kind = ChatDiffKind.Removed, Marker = "-", Text = text });
                        break;

                    case ChangeType.Modified:
                        added++;
                        removed++;
                        target.Add(new ChatDiffLine { Kind = ChatDiffKind.Removed, Marker = "-", Text = text });
                        target.Add(new ChatDiffLine { Kind = ChatDiffKind.Added, Marker = "+", Text = text });
                        break;

                    default:
                        target.Add(new ChatDiffLine { Kind = ChatDiffKind.Context, Marker = " ", Text = text });
                        break;
                }
            }
        }

        private static string FormatChangeCount(int added, int removed)
        {
            if (added == 0 && removed == 0)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (added > 0) parts.Add("+" + added);
            if (removed > 0) parts.Add("-" + removed);

            return string.Join(" ", parts);
        }

        #endregion

        #region Payload helpers

        private static void ApplyTodos(ChatToolPresentation result, JObject input)
        {
            JArray todos = input?["todos"] as JArray;
            if (todos == null || todos.Count == 0)
            {
                result.Subtitle = L("Task list updated");
                return;
            }

            int done = 0;
            string active = string.Empty;

            foreach (JToken token in todos)
            {
                var todo = token as JObject;
                if (todo == null) continue;

                string status = GetString(todo, "status");
                if (string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase))
                {
                    done++;
                }
                else if (string.IsNullOrEmpty(active) &&
                         string.Equals(status, "in_progress", StringComparison.OrdinalIgnoreCase))
                {
                    active = GetString(todo, "activeForm", "content");
                }
            }

            result.Subtitle = string.IsNullOrEmpty(active) ? L("Task list updated") : Flatten(active);
            result.Badge = done + "/" + todos.Count;
        }

        /// <summary>Read's optional window, so a partial read does not look like a whole-file read.</summary>
        private static string FormatReadRange(JObject input)
        {
            string offset = GetString(input, "offset");
            string limit = GetString(input, "limit");

            if (string.IsNullOrEmpty(offset) && string.IsNullOrEmpty(limit))
            {
                return string.Empty;
            }

            int start;
            int count;
            if (!int.TryParse(offset, out start)) start = 1;
            if (!int.TryParse(limit, out count) || count <= 0) return L("from {0}", start);

            return L("lines {0}-{1}", start, start + count - 1);
        }

        private static JToken TryParseToken(string json)
        {
            try
            {
                return JToken.Parse(json);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static JObject TryParse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JObject.Parse(json);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string GetString(JObject input, params string[] names)
        {
            if (input == null)
            {
                return string.Empty;
            }

            foreach (string name in names)
            {
                JToken token;
                if (input.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out token) &&
                    token != null && token.Type != JTokenType.Null)
                {
                    return token.Type == JTokenType.String ? token.Value<string>() ?? string.Empty : token.ToString();
                }
            }

            return string.Empty;
        }

        private static string JoinNonEmpty(string separator, string first, string second)
        {
            if (string.IsNullOrEmpty(first)) return second ?? string.Empty;
            if (string.IsNullOrEmpty(second)) return first;

            return first + separator + second;
        }

        /// <summary>
        /// Collapses a multi-line value onto the single line the collapsed header has room for.
        /// </summary>
        public static string Flatten(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            bool lastWasSpace = false;

            foreach (char c in value)
            {
                bool isSpace = char.IsWhiteSpace(c);
                if (isSpace)
                {
                    if (!lastWasSpace && builder.Length > 0) builder.Append(' ');
                }
                else
                {
                    builder.Append(c);
                }
                lastWasSpace = isSpace;
            }

            string flat = builder.ToString().Trim();

            return flat.Length <= MaxSubtitleLength ? flat : flat.Substring(0, MaxSubtitleLength - 1) + "…";
        }

        /// <summary>
        /// Keeps the last few path segments. A full absolute path pushes the interesting end of the
        /// name off the row, and the workspace prefix is the same on every card anyway.
        /// </summary>
        public static string ShortenPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string trimmed = path.Trim().Replace('/', '\\');
            string[] parts = trimmed.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length <= 3)
            {
                return trimmed;
            }

            return "…\\" + string.Join("\\", parts.Skip(parts.Length - 3));
        }

        #endregion
    }
}
