/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Native mode's live view of Claude Code subagents: the payload of the Subagent* agent events and the list
 *          of running subagents they add up to. No UI here, so the rules are unit-tested. The terminal has no such
 *          events; there SubagentActivityTracker reads the session transcripts instead.
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace ClaudeCodeVS.Agents
{
    /// <summary>How a subagent ended.</summary>
    public enum SubagentOutcome
    {
        Completed,
        Failed,

        /// <summary>The user stopped the turn, or the CLI process ended under it.</summary>
        Stopped
    }

    /// <summary>What one Subagent* event says. Fields an event does not carry keep their defaults.</summary>
    public sealed class SubagentUpdate
    {
        /// <summary>The subagent's own id; stays the same when a finished subagent is continued.</summary>
        public string TaskId { get; set; } = string.Empty;

        /// <summary>The Agent (or, for a continued subagent, SendMessage) call that started it.</summary>
        public string ToolUseId { get; set; } = string.Empty;

        /// <summary>"Explore", "general-purpose", ...; may be empty.</summary>
        public string AgentType { get; set; } = string.Empty;

        /// <summary>The short description the model gave the task.</summary>
        public string Description { get; set; } = string.Empty;

        public bool IsBackground { get; set; }

        /// <summary>What it is doing now, as the CLI words it ("Reading a.txt").</summary>
        public string Activity { get; set; } = string.Empty;

        /// <summary>Tool calls made so far.</summary>
        public int ToolUses { get; set; }

        /// <summary>It ended its turn, but background work of its own will wake it up again.</summary>
        public bool IsWaiting { get; set; }

        public SubagentOutcome Outcome { get; set; }

        /// <summary>The final report, or what a waiting subagent said so far; empty for a stopped one.</summary>
        public string Report { get; set; } = string.Empty;
    }

    /// <summary>One subagent, from its start to its end.</summary>
    public sealed class SubagentRun
    {
        private readonly List<string> _steps = new List<string>();

        public SubagentRun(SubagentUpdate started, DateTime startedUtc)
        {
            TaskId = started.TaskId;
            ToolUseId = started.ToolUseId;
            AgentType = started.AgentType;
            Description = started.Description;
            IsBackground = started.IsBackground;
            StartedUtc = startedUtc;
        }

        public string TaskId { get; }
        public string ToolUseId { get; }
        public string AgentType { get; }
        public string Description { get; }
        public bool IsBackground { get; }
        public DateTime StartedUtc { get; }

        /// <summary>Null while it is running.</summary>
        public DateTime? EndedUtc { get; internal set; }

        public int ToolUses { get; internal set; }

        /// <summary>Between two turns of its own: some background work it started is still running.</summary>
        public bool IsWaiting { get; internal set; }

        /// <summary>What it said when it began to wait; empty when it said nothing yet.</summary>
        public string InterimReport { get; internal set; } = string.Empty;

        /// <summary>Everything it did, oldest first.</summary>
        public IReadOnlyList<string> Steps => _steps;

        /// <summary>The latest step; empty until the first one.</summary>
        public string Activity => _steps.Count > 0 ? _steps[_steps.Count - 1] : string.Empty;

        public TimeSpan Elapsed(DateTime nowUtc) => (EndedUtc ?? nowUtc) - StartedUtc;

        internal void AddStep(string activity)
        {
            if (!string.IsNullOrWhiteSpace(activity))
            {
                _steps.Add(activity);
            }
        }
    }

    /// <summary>
    /// The <c>&lt;task-notification&gt;</c> text a transcript stores when a background task ends. The live
    /// stream says the same in a structured frame; this is what a resumed conversation has to go by.
    /// </summary>
    public sealed class TaskNotificationText
    {
        private const string Tag = "<task-notification>";

        public string ToolUseId { get; private set; }
        public string Status { get; private set; }

        /// <summary>The task's report, unescaped; empty when it was stopped.</summary>
        public string Result { get; private set; }

        public static bool IsNotification(string text)
        {
            return text != null && text.TrimStart().StartsWith(Tag, StringComparison.Ordinal);
        }

        /// <summary>
        /// The CLI's stand-in for the report of a subagent that waits for its own background work and
        /// will only deliver its report later.
        /// </summary>
        public static bool IsNotReportedYet(string report)
        {
            return report != null && report.TrimStart().StartsWith("This agent has not reported yet:", StringComparison.Ordinal);
        }

        /// <summary>Null when the text is not a notification.</summary>
        public static TaskNotificationText Parse(string text)
        {
            if (!IsNotification(text))
            {
                return null;
            }

            return new TaskNotificationText
            {
                ToolUseId = Element(text, "tool-use-id").Trim(),
                Status = Element(text, "status").Trim(),
                Result = WebUtility.HtmlDecode(Element(text, "result")).Trim()
            };
        }

        private static string Element(string text, string name)
        {
            string open = "<" + name + ">";
            int start = text.IndexOf(open, StringComparison.Ordinal);
            if (start < 0) return string.Empty;

            start += open.Length;
            int end = text.IndexOf("</" + name + ">", start, StringComparison.Ordinal);
            return end < 0 ? string.Empty : text.Substring(start, end - start);
        }
    }

    /// <summary>
    /// Reports a transcript stores as a message to the main agent (<c>&lt;agent-message from="id"&gt;</c>)
    /// because the subagent delivered them with its <c>SubagentHandback</c> tool. The Agent call's own
    /// result then only points to that message.
    /// </summary>
    public sealed class HandedBackReports
    {
        private static readonly Regex Message = new Regex(
            "^\\s*<agent-message from=\"([^\"]+)\">\\s*\\[Subagent hand-back\\].*?The report follows:\\r?\\n(.*)</agent-message>\\s*$",
            RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex Pointer = new Regex(
            "^\\s*This agent's report was delivered to you as a message from \"([^\"]+)\" \\(its SubagentHandback call\\)",
            RegexOptions.Compiled);

        private readonly Dictionary<string, string> _reports = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Keeps the report when the text is such a message.</summary>
        public void Read(string text)
        {
            if (text == null || text.IndexOf("<agent-message", StringComparison.Ordinal) < 0) return;

            Match match = Message.Match(text);
            if (match.Success)
            {
                // The CLI indents every line of the report by two spaces.
                _reports[match.Groups[1].Value] = Regex.Replace(match.Groups[2].Value, "^  ", string.Empty, RegexOptions.Multiline).Trim();
            }
        }

        /// <summary>The report a result points to, or the result itself.</summary>
        public string Resolve(string result)
        {
            Match match = Pointer.Match(result ?? string.Empty);
            return match.Success && _reports.TryGetValue(match.Groups[1].Value, out string report) ? report : result;
        }
    }

    /// <summary>
    /// The subagents of one chat that are running now, in the order they started. Fed with the chat's
    /// events; not thread-safe.
    /// </summary>
    public sealed class SubagentRunTracker
    {
        private readonly List<SubagentRun> _running = new List<SubagentRun>();

        public IReadOnlyList<SubagentRun> Running => _running;

        /// <summary>
        /// Applies one event and returns the subagent it is about, or null when it is not a subagent
        /// event or names one that is not running.
        /// </summary>
        public SubagentRun Apply(AgentEvent agentEvent, DateTime nowUtc)
        {
            SubagentUpdate update = agentEvent?.Subagent;
            if (update == null)
            {
                return null;
            }

            SubagentRun run = _running.FirstOrDefault(r => string.Equals(r.TaskId, update.TaskId, StringComparison.Ordinal));

            if (agentEvent.Kind == AgentEventKind.SubagentStarted)
            {
                if (run == null)
                {
                    run = new SubagentRun(update, nowUtc);
                    _running.Add(run);
                }

                run.IsWaiting = false;

                return run;
            }

            if (run == null)
            {
                return null;
            }

            // The end of a stopped subagent carries no figures.
            run.ToolUses = Math.Max(run.ToolUses, update.ToolUses);

            if (agentEvent.Kind == AgentEventKind.SubagentCompleted)
            {
                run.EndedUtc = nowUtc;
                _running.Remove(run);
            }
            else
            {
                run.IsWaiting = update.IsWaiting;
                if (update.Report.Length > 0) run.InterimReport = update.Report;
                run.AddStep(update.Activity);
            }

            return run;
        }

        /// <summary>Forgets every running subagent (the agent process was replaced).</summary>
        public void Clear() => _running.Clear();
    }
}
