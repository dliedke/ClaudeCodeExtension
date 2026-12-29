/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Unit tests for the native chat's running-subagents strip: when an Agent card leaves the transcript, where
 *          it comes back with its report, and what a replayed transcript shows of background subagents.
 *
 * *******************************************************************************************************************/

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using ClaudeCodeVS;
using ClaudeCodeVS.Agents;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class RunningAgentRowsTests
    {
        /// <summary>One chat, wired the way the control wires it.</summary>
        private sealed class Chat
        {
            public readonly ObservableCollection<ChatMessageViewModel> Messages = new ObservableCollection<ChatMessageViewModel>();
            public readonly ObservableCollection<ChatMessageViewModel> Strip = new ObservableCollection<ChatMessageViewModel>();
            public readonly Dictionary<string, ChatMessageViewModel> Pending = new Dictionary<string, ChatMessageViewModel>();
            public readonly ClaudeCodeControl.RunningAgentRows Agents = new ClaudeCodeControl.RunningAgentRows();
            public bool Show = true;

            public ChatMessageViewModel Call(string id, string tool = "Agent")
            {
                var row = new ChatMessageViewModel(ChatMessageKind.ToolCall)
                {
                    ToolCallId = id, ToolName = tool, Header = tool, IsRunning = true
                };
                if (!Agents.TryHold(row, Strip)) Messages.Add(row);
                Pending[id] = row;
                return row;
            }

            public void Result(string id, string text, bool background = false)
            {
                if (!Pending.TryGetValue(id, out ChatMessageViewModel row)) return;
                Pending.Remove(id);
                AgentEvent result = AgentEvent.ToolCallCompleted(id, text, false);
                result.IsBackgroundLaunch = background;
                if (Agents.KeepsWaiting(row, result, Messages, Strip)) return;
                row.ToolResult = text;
                row.IsRunning = false;
            }

            public void Raise(AgentEventKind kind, SubagentUpdate update)
            {
                Agents.Apply(AgentEvent.SubagentChanged(kind, update), Messages, Strip, Pending, Show, true);
            }

            public void Start(string task, string call, bool background = false)
            {
                Raise(AgentEventKind.SubagentStarted, new SubagentUpdate
                {
                    TaskId = task, ToolUseId = call, AgentType = "Explore", Description = "Look around", IsBackground = background
                });
            }

            public void Finish(string task, string report, SubagentOutcome outcome = SubagentOutcome.Completed)
            {
                Raise(AgentEventKind.SubagentCompleted, new SubagentUpdate { TaskId = task, Report = report, Outcome = outcome, ToolUses = 2 });
            }
        }

        [TestMethod]
        public void ForegroundSubagentWaitsInTheStripAndReturnsWithItsReport()
        {
            var chat = new Chat();
            ChatMessageViewModel row = chat.Call("t1");
            chat.Start("a1", "t1");

            Assert.AreEqual(0, chat.Messages.Count);
            Assert.AreSame(row, chat.Strip.Single());
            Assert.AreEqual("Explore", row.SubagentTitle);

            chat.Raise(AgentEventKind.SubagentProgress, new SubagentUpdate { TaskId = "a1", Activity = "Reading a.txt", ToolUses = 1 });
            Assert.AreEqual("Reading a.txt", row.SubagentActivity);

            chat.Finish("a1", "The report.");
            chat.Result("t1", "[Subagent hand-back] wrapped report");

            Assert.AreEqual(0, chat.Strip.Count);
            Assert.AreSame(row, chat.Messages.Single());
            Assert.AreEqual("The report.", row.ToolResult);
            Assert.IsFalse(row.IsRunning);
            Assert.IsFalse(row.IsError);
            StringAssert.StartsWith(row.ToolBadge, "Explore · ");
        }

        [TestMethod]
        public void BackgroundLaunchIsNotTheAnswer()
        {
            var chat = new Chat();
            ChatMessageViewModel row = chat.Call("t1");
            chat.Start("a1", "t1", background: true);
            chat.Result("t1", "Async agent launched successfully.", background: true);

            Assert.IsTrue(row.IsRunning);
            Assert.AreSame(row, chat.Strip.Single());

            chat.Messages.Add(new ChatMessageViewModel(ChatMessageKind.Assistant) { Text = "Still running." });
            chat.Finish("a1", "The report.");

            Assert.AreSame(row, chat.Messages.Last());
            Assert.AreEqual("The report.", row.ToolResult);
        }

        [TestMethod]
        public void ReportGoesAboveAReplyStillStreaming()
        {
            var chat = new Chat();
            ChatMessageViewModel row = chat.Call("t1");
            chat.Start("a1", "t1", background: true);
            var streaming = new ChatMessageViewModel(ChatMessageKind.Assistant) { IsStreaming = true };
            chat.Messages.Add(streaming);

            chat.Finish("a1", "The report.");

            CollectionAssert.AreEqual(new[] { row, streaming }, chat.Messages);
        }

        [TestMethod]
        public void StartReportedBeforeTheToolCallStillEndsUpAsOneCard()
        {
            var chat = new Chat();
            chat.Start("a1", "t1");
            ChatMessageViewModel row = chat.Call("t1");

            Assert.AreSame(row, chat.Strip.Single());
            chat.Finish("a1", "The report.");
            Assert.AreSame(row, chat.Messages.Single());
        }

        [TestMethod]
        public void ContinuedSubagentGetsItsOwnCardNextToSendMessage()
        {
            var chat = new Chat();
            ChatMessageViewModel send = chat.Call("t2", "SendMessage");
            chat.Start("a1", "t2", background: true);
            chat.Result("t2", "Resuming agent");

            Assert.AreSame(send, chat.Messages.Single());
            Assert.AreEqual("Resuming agent", send.ToolResult);

            chat.Finish("a1", "Second report.");
            Assert.AreEqual(2, chat.Messages.Count);
            Assert.AreEqual("Second report.", chat.Messages[1].ToolResult);
        }

        [TestMethod]
        public void WaitingSubagentStaysInTheStripAndKeepsWhatItSaid()
        {
            var chat = new Chat();
            ChatMessageViewModel row = chat.Call("t1");
            chat.Start("a1", "t1", background: true);
            chat.Raise(AgentEventKind.SubagentProgress, new SubagentUpdate { TaskId = "a1", IsWaiting = true, Report = "Server is up." });

            Assert.AreSame(row, chat.Strip.Single());
            Assert.IsTrue(chat.Agents.HasRunning);
            Assert.AreEqual(Loc.L("Waiting for its background work…"), row.SubagentActivity);

            chat.Start("a1", "t1", background: true);
            Assert.AreSame(row, chat.Strip.Single());
            Assert.AreEqual(Loc.L("Working…"), row.SubagentActivity);

            chat.Finish("a1", string.Empty, SubagentOutcome.Stopped);
            Assert.AreEqual(Loc.L("Stopped before it finished.") + "\n\nServer is up.", chat.Messages.Single().ToolResult);
        }

        [TestMethod]
        public void StoppedSubagentSaysSo()
        {
            var chat = new Chat();
            ChatMessageViewModel row = chat.Call("t1");
            chat.Start("a1", "t1", background: true);
            chat.Finish("a1", string.Empty, SubagentOutcome.Stopped);

            Assert.IsTrue(row.IsError);
            Assert.IsFalse(row.IsRunning);
            Assert.AreEqual(Loc.L("Stopped before it finished."), row.ToolResult);
        }

        [TestMethod]
        public void RelaunchKeepsTheCardsAndANewChatDropsThem()
        {
            var relaunched = new Chat();
            relaunched.Call("t1");
            relaunched.Start("a1", "t1");
            relaunched.Agents.StopAll(relaunched.Messages, relaunched.Strip);
            Assert.AreEqual(0, relaunched.Strip.Count);
            Assert.IsTrue(relaunched.Messages.Single().IsError);

            var cleared = new Chat();
            cleared.Call("t1");
            cleared.Start("a1", "t1");
            cleared.Agents.Reset(cleared.Strip);
            Assert.AreEqual(0, cleared.Strip.Count);
            Assert.AreEqual(0, cleared.Messages.Count);
        }

        [TestMethod]
        public void TurnedOffTheCardStaysWhereItWasCalled()
        {
            var chat = new Chat { Show = false };
            ChatMessageViewModel row = chat.Call("t1");
            chat.Start("a1", "t1");
            chat.Finish("a1", "The report.");
            chat.Result("t1", "result");

            Assert.AreEqual(0, chat.Strip.Count);
            Assert.AreSame(row, chat.Messages.Single());
            Assert.AreEqual("result", row.ToolResult);
        }

        [TestMethod]
        public void StripShowsAFewRowsAndSumsUpTheRest()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var view = new ChatTranscriptView();
                var bar = (System.Windows.FrameworkElement)view.FindName("RunningAgentsBar");
                var list = (System.Windows.Controls.ItemsControl)view.FindName("RunningAgentsList");
                var more = (System.Windows.FrameworkElement)view.FindName("RunningAgentsMore");
                Assert.AreEqual(System.Windows.Visibility.Collapsed, bar.Visibility);

                for (int i = 0; i < ChatTranscriptView.MaxRunningAgentRows + 2; i++)
                {
                    var row = new ChatMessageViewModel(ChatMessageKind.ToolCall) { ToolName = "Agent", Header = "Agent", IsRunning = true };
                    row.SetSubagent(new SubagentRun(new SubagentUpdate { TaskId = "a" + i, AgentType = "Explore" }, System.DateTime.UtcNow));
                    view.RunningAgents.Add(row);
                }

                // Lays the template out for real: a broken binding path or ring animation throws here.
                view.Measure(new System.Windows.Size(600, 500));
                view.Arrange(new System.Windows.Rect(0, 0, 600, 500));
                view.UpdateLayout();

                Assert.AreEqual(System.Windows.Visibility.Visible, bar.Visibility);
                Assert.IsTrue(bar.ActualHeight > 0);
                Assert.AreEqual(ChatTranscriptView.MaxRunningAgentRows, list.Items.Count);
                Assert.AreEqual(System.Windows.Visibility.Visible, more.Visibility);

                view.Clear();
                Assert.AreEqual(System.Windows.Visibility.Collapsed, bar.Visibility);
            });
        }

        [TestMethod]
        public void RunningSubagentsAreKnownEvenWithTheStripTurnedOff()
        {
            var chat = new Chat { Show = false };
            chat.Call("t1");
            chat.Call("t2");
            chat.Start("a1", "t1", background: true);
            chat.Start("a2", "t2", background: true);
            chat.Finish("a1", string.Empty, SubagentOutcome.Stopped);
            Assert.IsTrue(chat.Agents.HasRunning);

            chat.Finish("a2", "The report.");
            Assert.IsFalse(chat.Agents.HasRunning);

            chat.Start("a3", "t3", background: true);
            chat.Agents.StopAll(chat.Messages, chat.Strip);
            Assert.IsFalse(chat.Agents.HasRunning);
        }

        [TestMethod]
        public void StopStaysAvailableWhileATurnOrASubagentRuns()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var view = new ChatTranscriptView();
                var stop = (System.Windows.FrameworkElement)view.FindName("StopButton");
                var bar = (System.Windows.FrameworkElement)view.FindName("StatusBar");
                const System.Windows.Visibility Shown = System.Windows.Visibility.Visible;
                const System.Windows.Visibility Hidden = System.Windows.Visibility.Collapsed;

                view.SetBusy(true);
                view.SetSubagentsRunning(true);
                Assert.AreEqual(Loc.L("Stop the turn in progress (Esc)"), stop.ToolTip);

                view.SetBusy(false);
                view.SetStatus(string.Empty);
                Assert.AreEqual(Shown, stop.Visibility);
                Assert.AreEqual(Shown, bar.Visibility, "the button sits in the status line, which must not hide it");
                Assert.AreEqual(Loc.L("Stop the running subagents"), stop.ToolTip);

                view.SetSubagentsRunning(false);
                Assert.AreEqual(Hidden, stop.Visibility);
                Assert.AreEqual(Hidden, bar.Visibility);

                view.SetStatus("Done");
                view.SetSubagentsRunning(true);
                view.SetSubagentsRunning(false);
                Assert.AreEqual(Shown, bar.Visibility, "the turn's summary stays");

                view.SetSubagentsRunning(true);
                view.Clear();
                Assert.AreEqual(Hidden, stop.Visibility);
            });
        }

        [TestMethod]
        public void StopButtonOfARowNamesItsSubagent()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var view = new ChatTranscriptView();
                var row = new ChatMessageViewModel(ChatMessageKind.ToolCall) { ToolName = "Agent", Header = "Agent", IsRunning = true };
                row.SetSubagent(new SubagentRun(new SubagentUpdate { TaskId = "a1", AgentType = "Explore" }, System.DateTime.UtcNow));
                view.RunningAgents.Add(row);
                view.Measure(new System.Windows.Size(600, 500));
                view.Arrange(new System.Windows.Rect(0, 0, 600, 500));
                view.UpdateLayout();

                ChatMessageViewModel stopped = null;
                view.StopSubagentRequested += (sender, requested) => stopped = requested;

                var list = (System.Windows.DependencyObject)view.FindName("RunningAgentsList");
                System.Windows.Controls.Button button = FindButton(list);
                Assert.IsTrue(button.ActualWidth > 0);
                button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                Assert.AreSame(row, stopped);
            });
        }

        private static System.Windows.Controls.Button FindButton(System.Windows.DependencyObject parent)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                System.Windows.DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                System.Windows.Controls.Button found = child as System.Windows.Controls.Button ?? FindButton(child);
                if (found != null) return found;
            }

            return null;
        }

        [TestMethod]
        public void ReplayShowsABackgroundReportInItsCardAndNotAsAPrompt()
        {
            const string Call = @"{""type"":""assistant"",""message"":{""content"":[{""type"":""tool_use"",""id"":""t1"",""name"":""Agent"",""input"":{""description"":""Look""}}]}}";
            const string Launched = @"{""type"":""user"",""message"":{""content"":[{""type"":""tool_result"",""tool_use_id"":""t1"",""content"":""Async agent launched""}]},""toolUseResult"":{""status"":""async_launched""}}";
            const string Note = @"<task-notification>\n<task-id>a1</task-id>\n<tool-use-id>t1</tool-use-id>\n<status>completed</status>\n<result>a &lt; b</result>\n</task-notification>";

            var finished = Replay(Call, Launched,
                @"{""type"":""user"",""isMeta"":true,""message"":{""content"":""<system-reminder>Read</system-reminder>""}}",
                @"{""type"":""queue-operation"",""operation"":""enqueue"",""content"":""" + Note + @"""}",
                @"{""type"":""user"",""message"":{""content"":""" + Note + @"""}}");
            Assert.AreEqual(1, finished.Rows.Count);
            Assert.AreEqual("a < b", finished.Rows[0].ToolResult);
            Assert.IsFalse(finished.Rows[0].IsError);

            var waiting = Replay(Call, Launched,
                @"{""type"":""queue-operation"",""operation"":""enqueue"",""content"":""" +
                Note.Replace("a &lt; b", "This agent has not reported yet: it is waiting.") + @"""}");
            Assert.AreEqual(Loc.L("Stopped before it finished."), waiting.Rows[0].ToolResult);

            var unfinished = Replay(Call, Launched);
            Assert.AreEqual(Loc.L("Stopped before it finished."), unfinished.Rows[0].ToolResult);
            Assert.IsTrue(unfinished.Rows[0].IsError);
        }

        [TestMethod]
        public void ReplayFollowsAResultThatPointsToAHandedBackReport()
        {
            const string Pointer = @"  This agent's report was delivered to you as a message from \""a1\"" (its SubagentHandback call). Read it there; it is not repeated here.";
            var replay = Replay(
                @"{""type"":""assistant"",""message"":{""content"":[{""type"":""tool_use"",""id"":""t1"",""name"":""Agent"",""input"":{}},{""type"":""tool_use"",""id"":""t2"",""name"":""Agent"",""input"":{}}]}}",
                @"{""type"":""queue-operation"",""operation"":""enqueue"",""content"":""<agent-message from=\""a1\"">\n[Subagent hand-back] Model output. The report follows:\n  First\n    - nested\n</agent-message>""}",
                @"{""type"":""user"",""message"":{""content"":[{""type"":""tool_result"",""tool_use_id"":""t1"",""content"":""" + Pointer + @"""}]}}",
                @"{""type"":""user"",""message"":{""content"":[{""type"":""tool_result"",""tool_use_id"":""t2"",""content"":""" + Pointer.Replace("a1", "zz") + @"""}]}}");

            Assert.AreEqual("First\n  - nested", replay.Rows[0].ToolResult);
            StringAssert.Contains(replay.Rows[1].ToolResult, "delivered to you as a message", "An unknown report keeps the CLI's text.");
        }

        [TestMethod]
        public void ReplayShowsSlashCommandsWithoutTheirTags()
        {
            const string Line = @"{""type"":""user"",""message"":{""content"":""%""}}";
            var replay = Replay(
                Line.Replace("%", @"<command-name>/model</command-name>\n   <command-message>model</command-message>\n   <command-args>sonnet</command-args>"),
                Line.Replace("%", @"<local-command-stdout>Set model to \u001b[1msonnet\u001b[22m</local-command-stdout>"),
                Line.Replace("%", @"<command-name>/review</command-name>\n<command-args>the diff</command-args>"),
                Line.Replace("%", @"<local-command-stdout></local-command-stdout>"),
                @"{""type"":""assistant"",""message"":{""model"":""<synthetic>"",""content"":[{""type"":""text"",""text"":""No response requested.""}]}}",
                Line.Replace("%", "Why is <command-name> in my log?"));

            CollectionAssert.AreEqual(
                new[] { "Notice: Set model to sonnet", "User: /review the diff", "User: Why is <command-name> in my log?" },
                replay.Rows.Select(r => r.Kind + ": " + r.Text).ToArray());
        }

        private static ClaudeCodeControl.ResumedTranscript Replay(params string[] lines)
        {
            using (var reader = new StringReader(string.Join("\n", lines)))
            {
                return ClaudeCodeControl.ReadResumedTranscript(reader, 100, 100, 10);
            }
        }
    }
}
