/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Unit tests for native mode's live subagents: the CLI's task frames (shapes recorded from Claude Code
 *          2.1.358) turned into Subagent* events, and the list of running subagents built from them.
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Linq;
using ClaudeCodeVS.Agents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class SubagentRunTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 29, 13, 0, 0, DateTimeKind.Utc);

        internal static string Started(string taskId, string toolUseId, bool background = false, string extra = "", string taskType = "local_agent")
        {
            return "{\"type\":\"system\",\"subtype\":\"task_started\",\"task_id\":\"" + taskId + "\",\"tool_use_id\":\"" + toolUseId +
                   "\",\"description\":\"Read a.txt\",\"subagent_type\":\"Explore\",\"is_backgrounded\":" + (background ? "true" : "false") +
                   ",\"spawn_depth\":1," + extra + "\"task_type\":\"" + taskType + "\"}";
        }

        private static string Progress(string taskId, string activity, int toolUses)
        {
            return "{\"type\":\"system\",\"subtype\":\"task_progress\",\"task_id\":\"" + taskId + "\",\"tool_use_id\":\"toolu_1\",\"description\":\"" +
                   activity + "\",\"usage\":{\"total_tokens\":21836,\"tool_uses\":" + toolUses + ",\"duration_ms\":1490},\"last_tool_name\":\"Read\"}";
        }

        private static string Finished(string taskId, string status, string summary, string usage = "")
        {
            return "{\"type\":\"system\",\"subtype\":\"task_notification\",\"task_id\":\"" + taskId + "\",\"tool_use_id\":\"toolu_1\",\"status\":\"" +
                   status + "\"," + usage + "\"summary\":\"" + summary + "\"}";
        }

        private static SubagentRun Feed(ClaudeStreamParser parser, SubagentRunTracker tracker, DateTime now, string line)
        {
            SubagentRun run = null;
            foreach (AgentEvent agentEvent in parser.Parse(line))
            {
                run = tracker.Apply(agentEvent, now) ?? run;
            }

            return run;
        }

        [TestMethod]
        public void SubagentIsFollowedFromStartToReport()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);
            var tracker = new SubagentRunTracker();

            SubagentRun run = Feed(parser, tracker, Start, Started("a1", "toolu_1", background: true));
            Assert.AreSame(run, tracker.Running.Single());
            Assert.AreEqual("Explore", run.AgentType);
            Assert.AreEqual("Read a.txt", run.Description);
            Assert.AreEqual("toolu_1", run.ToolUseId);
            Assert.IsTrue(run.IsBackground);
            Assert.AreEqual(string.Empty, run.Activity);

            Feed(parser, tracker, Start, Progress("a1", "Reading a.txt", 1));
            Feed(parser, tracker, Start, Progress("a1", "Finding *", 2));
            Assert.AreEqual("Finding *", run.Activity);
            Assert.AreEqual(2, run.ToolUses);
            CollectionAssert.AreEqual(new[] { "Reading a.txt", "Finding *" }, run.Steps.ToArray());

            AgentEvent end = parser.Parse(Finished("a1", "completed", "The report.", "\"usage\":{\"tool_uses\":3},")).Single();
            Assert.AreEqual(AgentEventKind.SubagentCompleted, end.Kind);
            Assert.AreEqual(SubagentOutcome.Completed, end.Subagent.Outcome);
            Assert.AreEqual("The report.", end.Subagent.Report);

            Assert.AreSame(run, tracker.Apply(end, Start.AddSeconds(48)));
            Assert.AreEqual(0, tracker.Running.Count);
            Assert.AreEqual(3, run.ToolUses);
            Assert.AreEqual(TimeSpan.FromSeconds(48), run.Elapsed(Start.AddHours(1)), "The clock stops with the subagent.");
        }

        [TestMethod]
        public void ShellCommandsAndNestedSubagentsAreLeftOut()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            Assert.AreEqual(0, parser.Parse(Started("b1", "toolu_2", taskType: "local_bash")).Count);
            Assert.AreEqual(0, parser.Parse(Started("a2", "toolu_3", extra: "\"parent_task_id\":\"a1\",")).Count);
            Assert.AreEqual(0, parser.Parse(Progress("a2", "Reading a.txt", 1)).Count);
            Assert.AreEqual(0, parser.Parse(Finished("a2", "completed", "Nested report.")).Count);
        }

        [TestMethod]
        public void StoppedSubagentHasNoReportAndKeepsItsToolCount()
        {
            // Measured: the summary of a stopped one is only the task's description, with no usage.
            var parser = new ClaudeStreamParser(expectDeltas: true);
            var tracker = new SubagentRunTracker();
            SubagentRun run = Feed(parser, tracker, Start, Started("a1", "toolu_1"));
            Feed(parser, tracker, Start, Progress("a1", "Running sleep", 1));

            AgentEvent end = parser.Parse(Finished("a1", "stopped", "Read a.txt")).Single();
            tracker.Apply(end, Start);

            Assert.AreEqual(SubagentOutcome.Stopped, end.Subagent.Outcome);
            Assert.AreEqual(string.Empty, end.Subagent.Report);
            Assert.AreEqual(1, run.ToolUses);
        }

        private const string OwnWork = "{\"task_id\":\"b1\",\"task_type\":\"local_bash\",\"parent_task_id\":\"a1\"}";

        private static string Tasks(string tasks, string waiting = "")
        {
            return "{\"type\":\"system\",\"subtype\":\"background_tasks_changed\",\"tasks\":[" + tasks + "],\"waiting_task_ids\":[" + waiting + "]}";
        }

        private const string Killed = "{\"type\":\"system\",\"subtype\":\"task_updated\",\"task_id\":\"a1\",\"patch\":{\"status\":\"killed\"}}";

        /// <summary>Order recorded from CLI 2.1.358: the subagent started a command in the background and ended its turn.</summary>
        private static SubagentRun FeedWaiting(ClaudeStreamParser parser, SubagentRunTracker tracker, string said)
        {
            SubagentRun run = Feed(parser, tracker, Start, Started("a1", "toolu_1", background: true));
            Feed(parser, tracker, Start, Tasks("{\"task_id\":\"a1\"}," + OwnWork));
            Feed(parser, tracker, Start, Finished("a1", "completed", said));
            Feed(parser, tracker, Start, Tasks(OwnWork, "\"a1\""));
            Feed(parser, tracker, Start, "{\"type\":\"result\",\"subtype\":\"success\"}");
            return run;
        }

        [TestMethod]
        public void SubagentWaitingForItsOwnBackgroundWorkIsStillRunning()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);
            var tracker = new SubagentRunTracker();
            SubagentRun run = FeedWaiting(parser, tracker, "Started it.");

            Assert.AreSame(run, tracker.Running.Single());
            Assert.IsTrue(run.IsWaiting);
            Assert.AreEqual("Started it.", run.InterimReport);

            Feed(parser, tracker, Start, Tasks(string.Empty, "\"a1\""));
            Feed(parser, tracker, Start, Tasks("{\"task_id\":\"a1\"}"));
            Assert.AreSame(run, Feed(parser, tracker, Start, Started("a1", "toolu_1", background: true)));
            Assert.IsFalse(run.IsWaiting);

            AgentEvent end = parser.Parse(Finished("a1", "completed", "Done.")).Single();
            Assert.AreEqual(AgentEventKind.SubagentCompleted, end.Kind);
            Assert.AreEqual("Done.", end.Subagent.Report);
        }

        [TestMethod]
        public void StoppingAWaitingSubagentEndsIt()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);
            var tracker = new SubagentRunTracker();
            SubagentRun run = FeedWaiting(parser, tracker, "This agent has not reported yet: it is waiting on its own background work.");
            Assert.AreEqual(string.Empty, run.InterimReport);

            Feed(parser, tracker, Start, Tasks(OwnWork));
            AgentEvent end = parser.Parse(Killed).Single();
            Assert.AreEqual(SubagentOutcome.Stopped, end.Subagent.Outcome);
            tracker.Apply(end, Start);
            Assert.AreEqual(0, tracker.Running.Count);
            Assert.AreEqual(0, parser.Parse(Killed).Count);
        }

        [TestMethod]
        public void WaitingSubagentTheCliNoLongerListsHasEnded()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);
            var tracker = new SubagentRunTracker();
            FeedWaiting(parser, tracker, "Started it.");

            Assert.AreEqual(0, parser.Parse(Tasks(string.Empty)).Count);
            AgentEvent end = parser.Parse("{\"type\":\"keep_alive\"}").Single();
            Assert.AreEqual(AgentEventKind.SubagentCompleted, end.Kind);
            Assert.AreEqual(SubagentOutcome.Completed, end.Subagent.Outcome);
        }

        [TestMethod]
        public void ContinuedSubagentStartsAgainUnderTheSameId()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);
            var tracker = new SubagentRunTracker();
            SubagentRun first = Feed(parser, tracker, Start, Started("a1", "toolu_1"));
            Feed(parser, tracker, Start, Finished("a1", "completed", "First."));

            SubagentRun second = Feed(parser, tracker, Start, Started("a1", "toolu_send"));

            Assert.AreNotSame(first, second);
            Assert.AreEqual("toolu_send", tracker.Running.Single().ToolUseId);
        }

        [TestMethod]
        public void ReportHandedBackThroughTheToolIsUsed()
        {
            const string HandBack = "{\"type\":\"assistant\",\"parent_tool_use_id\":\"toolu_1\",\"agent_id\":\"%\",\"message\":{\"content\":[" +
                "{\"type\":\"tool_use\",\"id\":\"toolu_h\",\"name\":\"SubagentHandback\",\"input\":{\"message\":\"The real report.\"}}]}}";
            var parser = new ClaudeStreamParser(expectDeltas: true);
            parser.Parse(Started("a1", "toolu_1"));
            parser.Parse(Started("a2", "toolu_2"));

            Assert.AreEqual(0, parser.Parse(HandBack.Replace("%", "a1")).Count);

            Assert.AreEqual("The real report.", parser.Parse(Finished("a1", "completed", "Read a.txt")).Single().Subagent.Report);
            Assert.AreEqual("Other.", parser.Parse(Finished("a2", "completed", "Other.")).Single().Subagent.Report);
        }

        [TestMethod]
        public void ProcessExitStopsWhatIsStillRunning()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);
            parser.Parse(Started("a1", "toolu_1"));
            parser.Parse(Started("a2", "toolu_2"));
            parser.Parse(Finished("a1", "completed", "Done."));

            IReadOnlyList<AgentEvent> events = parser.StopRunningSubagents();

            Assert.AreEqual("a2", events.Single().Subagent.TaskId);
            Assert.AreEqual(SubagentOutcome.Stopped, events.Single().Subagent.Outcome);
            Assert.AreEqual(0, parser.StopRunningSubagents().Count);
        }

        [TestMethod]
        public void BackgroundLaunchIsToldApartFromAnAnswer()
        {
            const string Result = "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"tool_use_id\":\"toolu_1\"," +
                "\"type\":\"tool_result\",\"content\":\"text\"}]},\"tool_use_result\":";
            var parser = new ClaudeStreamParser(expectDeltas: true);

            Assert.IsTrue(parser.Parse(Result + "{\"isAsync\":true,\"status\":\"async_launched\"}}").Single().IsBackgroundLaunch);
            Assert.IsFalse(parser.Parse(Result + "{\"status\":\"completed\"}}").Single().IsBackgroundLaunch);
            Assert.IsFalse(parser.Parse(Result + "\"User rejected tool use\"}").Single().IsBackgroundLaunch);
        }

        [TestMethod]
        public void SubagentEventsDoNotCountAsTurnOutput()
        {
            // A background subagent works between turns; its events must not make the chat look busy.
            Assert.IsFalse(ClaudeStreamJsonSession.IsTurnOutput(AgentEventKind.SubagentStarted));
            Assert.IsFalse(ClaudeStreamJsonSession.IsTurnOutput(AgentEventKind.SubagentProgress));
            Assert.IsFalse(ClaudeStreamJsonSession.IsTurnOutput(AgentEventKind.SubagentCompleted));
        }
    }
}
