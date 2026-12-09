/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Covers native mode's stream parsers — JSON transcript lines in, normalized AgentEvents out.
 *
 * *******************************************************************************************************************/

using System.Collections.Generic;
using System.Linq;
using ClaudeCodeVS.Agents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace ClaudeCodeExtension.Tests
{
    /// <summary>
    /// The parsers are the one part of native mode that can be tested without a process, a shell or a
    /// running Visual Studio — which is why they were split out of the sessions in the first place.
    /// The JSON here mirrors lines captured from the real CLIs.
    /// </summary>
    [TestClass]
    public class AgentStreamParsingTests
    {
        #region Claude Code (stream-json)

        private static List<AgentEvent> ParseAll(ClaudeStreamParser parser, params string[] lines)
        {
            var events = new List<AgentEvent>();
            foreach (string line in lines)
            {
                events.AddRange(parser.Parse(line));
            }
            return events;
        }

        [TestMethod]
        public void ClaudeParser_InitLineStartsTheSessionAndExposesIdAndModel()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"abc-123\",\"model\":\"claude-opus-5\"," +
                "\"tools\":[\"Read\",\"Edit\"],\"slash_commands\":[\"/model\"]}");

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(AgentEventKind.SessionStarted, events[0].Kind);
            Assert.AreEqual("abc-123", events[0].SessionId);
            Assert.AreEqual("claude-opus-5", events[0].Model);
            Assert.AreEqual("abc-123", parser.SessionId);
            Assert.AreEqual("claude-opus-5", parser.Model);
        }

        [TestMethod]
        public void ClaudeParser_ManualCompactShowsSummaryAndDropsTheReplayedAnswer()
        {
            var parser = new ClaudeStreamParser(expectDeltas: false);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"system\",\"subtype\":\"compact_boundary\",\"compact_metadata\":" +
                "{\"trigger\":\"manual\",\"pre_tokens\":20583,\"post_tokens\":2588}}",
                "{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":" +
                "[{\"type\":\"text\",\"text\":\"Session color set to: green\"}]}}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"result\":\"\"}");

            Assert.AreEqual(2, events.Count);
            Assert.AreEqual(AgentEventKind.AssistantText, events[0].Kind);
            StringAssert.Contains(events[0].Text, "compacted");
            StringAssert.Contains(events[0].Text, "2,588");
            Assert.AreEqual(AgentEventKind.TurnCompleted, events[1].Kind);
        }

        [TestMethod]
        public void ClaudeParser_AutoCompactKeepsTheAssistantMessageThatFollows()
        {
            var parser = new ClaudeStreamParser(expectDeltas: false);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"system\",\"subtype\":\"compact_boundary\",\"compact_metadata\":{\"trigger\":\"auto\"}}",
                "{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":" +
                "[{\"type\":\"text\",\"text\":\"Continuing the work\"}]}}");

            Assert.IsTrue(events.Any(e => e.Kind == AgentEventKind.AssistantText && e.Text == "Continuing the work"));
        }

        [TestMethod]
        public void ClaudeParser_NonInitSystemLinesAreIgnored()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            Assert.AreEqual(0, parser.Parse("{\"type\":\"system\",\"subtype\":\"status\"}").Count);
        }

        [TestMethod]
        public void ClaudeParser_TextAndThinkingArriveAsSeparateStreamingChunks()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"weighing it\"}}}",
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"PO\"}}}",
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"NG\"}}}");

            Assert.AreEqual(3, events.Count);
            Assert.AreEqual(AgentEventKind.Thinking, events[0].Kind);
            Assert.AreEqual("weighing it", events[0].Text);
            Assert.AreEqual("PONG", string.Concat(events.Skip(1).Select(e => e.Text)));
            Assert.IsTrue(events.Skip(1).All(e => e.Kind == AgentEventKind.AssistantText));
        }

        [TestMethod]
        public void ClaudeParser_SignatureAndInputJsonDeltasProduceNothing()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"signature_delta\",\"signature\":\"abcdef\"}}}",
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"pa\"}}}",
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_start\"}}");

            Assert.AreEqual(0, events.Count);
        }

        [TestMethod]
        public void ClaudeParser_CompleteAssistantMessageDoesNotRepeatAlreadyStreamedText()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"PONG\"}}}",
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"PONG\"}]}}");

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual("PONG", events[0].Text);
        }

        [TestMethod]
        public void ClaudeParser_FallsBackToTheCompleteMessageWhenNoDeltaEverArrives()
        {
            // An older CLI can ignore --include-partial-messages. Skipping the complete message on the
            // strength of the request alone would leave the panel blank.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"PONG\"}]}}");

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(AgentEventKind.AssistantText, events[0].Kind);
            Assert.AreEqual("PONG", events[0].Text);
        }

        [TestMethod]
        public void ClaudeParser_ASyntheticErrorMessageAfterAStreamedOneIsStillShown()
        {
            // Measured shape: an API error arrives as a complete assistant message with its own id and
            // no stream_event of its own. An earlier streamed message must not cause it to be skipped.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"message_start\",\"message\":{\"id\":\"msg_1\"}}}",
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"reading\"}}}",
                "{\"type\":\"assistant\",\"message\":{\"id\":\"msg_1\",\"content\":[{\"type\":\"text\",\"text\":\"reading\"}]}}",
                "{\"type\":\"assistant\",\"message\":{\"id\":\"0cd8dfed\",\"model\":\"<synthetic>\"," +
                "\"content\":[{\"type\":\"text\",\"text\":\"API Error: overloaded\"}]}}");

            List<string> texts = events.Where(e => e.Kind == AgentEventKind.AssistantText).Select(e => e.Text).ToList();
            CollectionAssert.AreEqual(new[] { "reading", "API Error: overloaded" }, texts);
        }

        [TestMethod]
        public void ClaudeParser_StreamedTextInAnEarlierTurnDoesNotHideTheNextTurnsCompleteMessage()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"first\"}}}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"result\":\"first\",\"usage\":{}}");

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"You've hit your limit\"}]}}");

            Assert.AreEqual("You've hit your limit", events.Single(e => e.Kind == AgentEventKind.AssistantText).Text);
        }

        [TestMethod]
        public void ClaudeParser_ResultTextFillsInWhenTheTurnShowedNoAnswer()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"result\",\"subtype\":\"success\",\"result\":\"PONG\",\"usage\":{}}");

            Assert.AreEqual(2, events.Count);
            Assert.AreEqual(AgentEventKind.AssistantText, events[0].Kind);
            Assert.AreEqual("PONG", events[0].Text);
            Assert.AreEqual(AgentEventKind.TurnCompleted, events[1].Kind);
        }

        [TestMethod]
        public void ClaudeParser_ResultTextIsNotRepeatedWhenTheAnswerAlreadyStreamed()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"PONG\"}}}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"result\":\"PONG\",\"usage\":{}}");

            Assert.AreEqual(1, events.Count(e => e.Kind == AgentEventKind.AssistantText));
        }

        [TestMethod]
        public void ClaudeParser_AnErrorResultWithNothingShownBecomesASessionError()
        {
            // Measured: "Not logged in" ends as subtype success with is_error true.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true," +
                "\"terminal_reason\":\"api_error\",\"result\":\"Not logged in · Please run /login\",\"usage\":{}}");

            Assert.AreEqual(AgentEventKind.SessionError, events[0].Kind);
            Assert.AreEqual("Not logged in · Please run /login", events[0].Text);
            Assert.AreEqual(AgentEventKind.TurnCompleted, events[1].Kind);
        }

        [TestMethod]
        public void ClaudeParser_NotLoggedInBecomesOneErrorWithTheSignInHint()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"assistant\",\"message\":{\"id\":\"msg_x\",\"model\":\"<synthetic>\",\"content\":[" +
                "{\"type\":\"text\",\"text\":\"Not logged in · Please run /login\"}]}," +
                "\"error\":\"authentication_failed\",\"is_api_error_message\":true}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true," +
                "\"terminal_reason\":\"api_error\",\"result\":\"Not logged in · Please run /login\",\"usage\":{}}");

            Assert.AreEqual(1, events.Count(e => e.Kind == AgentEventKind.SessionError));
            Assert.AreEqual(0, events.Count(e => e.Kind == AgentEventKind.AssistantText));
            Assert.AreEqual("Not logged in · Please run /login" + ClaudeStreamParser.AuthenticationHint, events[0].Text);
        }

        [TestMethod]
        public void ClaudeStreamJsonSession_ExitCode127IsReportedAsCliNotFound()
        {
            Assert.AreEqual(ClaudeStreamJsonSession.WslCliNotFoundMessage,
                ClaudeStreamJsonSession.DescribeUnexpectedExit(127, "bash: line 1: claude: command not found", isWsl: true));
            StringAssert.Contains(ClaudeStreamJsonSession.DescribeUnexpectedExit(1, "boom", isWsl: false), "(code 1): boom");
        }

        [TestMethod]
        public void ClaudeParser_ToolUseAlwaysComesFromTheCompleteMessage()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"reading\"}}}",
                "{\"type\":\"assistant\",\"message\":{\"content\":[" +
                "{\"type\":\"text\",\"text\":\"reading\"}," +
                "{\"type\":\"tool_use\",\"id\":\"toolu_1\",\"name\":\"Read\",\"input\":{\"file_path\":\"App.cs\"}}]}}");

            AgentEvent toolCall = events.Single(e => e.Kind == AgentEventKind.ToolCallStarted);
            Assert.AreEqual("toolu_1", toolCall.ToolCallId);
            Assert.AreEqual("Read", toolCall.ToolName);
            StringAssert.Contains(toolCall.ToolInputJson, "App.cs");
        }

        [TestMethod]
        public void ClaudeParser_ToolResultCarriesItsErrorFlag()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\"," +
                "\"tool_use_id\":\"toolu_1\",\"is_error\":true," +
                "\"content\":[{\"type\":\"text\",\"text\":\"permission not granted\"}]}]}}");

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(AgentEventKind.ToolCallCompleted, events[0].Kind);
            Assert.AreEqual("toolu_1", events[0].ToolCallId);
            Assert.IsTrue(events[0].IsError);
            StringAssert.Contains(events[0].ToolResult, "permission not granted");
        }

        [TestMethod]
        public void ClaudeParser_ResultEndsTheTurnWithUsageAndCost()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"result\",\"subtype\":\"success\",\"duration_ms\":4200,\"total_cost_usd\":0.0123," +
                "\"usage\":{\"input_tokens\":11,\"output_tokens\":22,\"cache_read_input_tokens\":33," +
                "\"cache_creation_input_tokens\":44}}");

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(AgentEventKind.TurnCompleted, events[0].Kind);
            Assert.IsFalse(events[0].WasInterrupted);
            Assert.AreEqual(11, events[0].Usage.InputTokens);
            Assert.AreEqual(22, events[0].Usage.OutputTokens);
            Assert.AreEqual(33, events[0].Usage.CacheReadTokens);
            Assert.AreEqual(44, events[0].Usage.CacheCreationTokens);
            Assert.AreEqual(4200, events[0].Usage.DurationMs);
            Assert.AreEqual(0.0123d, events[0].Usage.CostUsd, 0.00001d);
        }

        [TestMethod]
        public void ClaudeParser_StatusLineInputFollowsInitRateLimitsAndTheLastRequest()
        {
            // Figures recorded from real CLI 2.1.294 output (issue #188): the top-level usage sums both
            // requests of the turn (36,849 cache reads), the last iteration is the conversation as it
            // now stands; utilization arrives as a fraction; the subagent's model must not decide
            // which context window applies.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"system\",\"subtype\":\"init\",\"cwd\":\"C:\\\\Repo\",\"session_id\":\"s1\"," +
                "\"model\":\"claude-opus-5-5\",\"claude_code_version\":\"2.1.294\",\"output_style\":\"default\",\"fast_mode_state\":\"off\"}",
                "{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"status\":\"allowed\",\"unifiedWindows\":" +
                "{\"five_hour\":{\"utilization\":0.13,\"resetsAt\":1791472200},\"seven_day\":{\"utilization\":0.02,\"resetsAt\":1791932400}}}}",
                "{\"type\":\"assistant\",\"parent_tool_use_id\":null,\"message\":{\"id\":\"m1\",\"model\":\"claude-opus-5-5\",\"content\":[]}}",
                "{\"type\":\"assistant\",\"parent_tool_use_id\":\"toolu_1\",\"message\":{\"id\":\"m2\",\"model\":\"claude-haiku-5-5\",\"content\":[]}}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"total_cost_usd\":0.25,\"duration_ms\":1000,\"duration_api_ms\":900," +
                "\"usage\":{\"input_tokens\":4,\"cache_read_input_tokens\":36849,\"cache_creation_input_tokens\":8505," +
                "\"iterations\":[{\"input_tokens\":2,\"output_tokens\":10,\"cache_read_input_tokens\":22623,\"cache_creation_input_tokens\":108}]}," +
                "\"modelUsage\":{\"claude-haiku-5-5\":{\"contextWindow\":200000},\"claude-opus-5-5\":{\"contextWindow\":1000000}}}");

            ClaudeStatusLineInput input = events[events.Count - 1].StatusLine;
            Assert.IsNotNull(input);

            JObject json = JObject.Parse(input.Build("xhigh", @"C:\Users\me\.claude"));
            Assert.AreEqual(@"C:\Repo", (string)json["workspace"]["current_dir"]);
            Assert.AreEqual("Opus 5.5", (string)json["model"]["display_name"]);
            Assert.AreEqual("2.1.294", (string)json["version"]);
            Assert.AreEqual("xhigh", (string)json["effort"]["level"]);
            Assert.AreEqual(@"C:\Users\me\.claude\projects\C--Repo\s1.jsonl", (string)json["transcript_path"]);
            Assert.AreEqual(22733, (int)json["context_window"]["total_input_tokens"]);
            Assert.AreEqual(1000000, (int)json["context_window"]["context_window_size"]);
            Assert.AreEqual(2, (int)json["context_window"]["used_percentage"]);
            Assert.AreEqual(13.0, (double)json["rate_limits"]["five_hour"]["used_percentage"], 0.001);
            Assert.AreEqual(1791932400L, (long)json["rate_limits"]["seven_day"]["resets_at"]);
            Assert.AreEqual(0.25, (double)json["cost"]["total_cost_usd"], 0.0001);
        }

        [TestMethod]
        public void ClaudeParser_KeepsSubagentMessagesOutOfTheTranscript()
        {
            // Shapes recorded from CLI 2.1.328 with two background Explore agents: their tool calls,
            // thinking and reports arrive complete, tagged with the Agent call's id. Shown, they piled
            // up below a pending question or plan card and pushed it out of view.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"assistant\",\"parent_tool_use_id\":\"toolu_agent\",\"message\":{\"id\":\"s1\",\"model\":\"claude-haiku-5-5\"," +
                "\"content\":[{\"type\":\"thinking\",\"thinking\":\"look\"},{\"type\":\"tool_use\",\"id\":\"toolu_read\",\"name\":\"Read\",\"input\":{\"file_path\":\"a.js\"}}]," +
                "\"usage\":{\"input_tokens\":5,\"output_tokens\":7}}}",
                "{\"type\":\"user\",\"parent_tool_use_id\":\"toolu_agent\",\"message\":{\"role\":\"user\"," +
                "\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"toolu_read\",\"content\":\"code\"}]}}",
                "{\"type\":\"assistant\",\"parent_tool_use_id\":\"toolu_agent\",\"message\":{\"id\":\"s2\",\"model\":\"claude-haiku-5-5\"," +
                "\"content\":[{\"type\":\"text\",\"text\":\"A very long research report.\"}]}}",
                "{\"type\":\"stream_event\",\"parent_tool_use_id\":\"toolu_agent\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"streamed by a subagent\"}}}",
                "{\"type\":\"assistant\",\"parent_tool_use_id\":null,\"message\":{\"id\":\"m1\",\"model\":\"claude-opus-5-5\"," +
                "\"content\":[{\"type\":\"tool_use\",\"id\":\"toolu_q\",\"name\":\"AskUserQuestion\",\"input\":{}}]}}");

            // Only the subagent's usage and the main agent's own tool call come through.
            Assert.AreEqual(1, events.Count(e => e.Kind == AgentEventKind.UsageUpdated));
            Assert.IsFalse(events.Any(e => e.Kind == AgentEventKind.AssistantText ||
                                           e.Kind == AgentEventKind.Thinking ||
                                           e.Kind == AgentEventKind.ToolCallCompleted));
            AgentEvent toolCall = events.Single(e => e.Kind == AgentEventKind.ToolCallStarted);
            Assert.AreEqual("toolu_q", toolCall.ToolCallId);
        }

        [TestMethod]
        public void ClaudeParser_StatusLineUsesTheLastMainAssistantUsageWhenIterationsAreEmpty()
        {
            // Anthropic-compatible gateways can leave usage.iterations empty (measured against a
            // DeepSeek endpoint on CLI 2.1.302). The last main assistant message still carries the
            // request that produced the current context; the subagent's usage must not replace it.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s1\",\"model\":\"deepseek-flash\"}",
                "{\"type\":\"assistant\",\"parent_tool_use_id\":null,\"message\":{\"id\":\"m1\",\"model\":\"deepseek-flash\",\"content\":[]," +
                "\"usage\":{\"input_tokens\":211,\"output_tokens\":1093,\"cache_read_input_tokens\":198144,\"cache_creation_input_tokens\":0}}}",
                "{\"type\":\"assistant\",\"parent_tool_use_id\":\"toolu_1\",\"message\":{\"id\":\"m2\",\"model\":\"deepseek-flash\",\"content\":[]," +
                "\"usage\":{\"input_tokens\":1,\"output_tokens\":2,\"cache_read_input_tokens\":3,\"cache_creation_input_tokens\":4}}}",
                "{\"type\":\"result\",\"subtype\":\"success\"," +
                "\"usage\":{\"input_tokens\":211,\"output_tokens\":1093,\"cache_read_input_tokens\":198144,\"cache_creation_input_tokens\":0,\"iterations\":[]}," +
                "\"modelUsage\":{\"deepseek-flash\":{\"contextWindow\":1000000}}}");

            ClaudeStatusLineInput input = events[events.Count - 1].StatusLine;
            Assert.IsTrue(input.HasCurrentUsage);
            Assert.AreEqual(211, input.InputTokens);
            Assert.AreEqual(1093, input.OutputTokens);
            Assert.AreEqual(198144, input.CacheReadTokens);
            Assert.AreEqual(0, input.CacheCreationTokens);
            Assert.AreEqual(1000000, input.ContextWindowSize);

            JObject json = JObject.Parse(input.Build(string.Empty, null));
            Assert.AreEqual(198355, (int)json["context_window"]["total_input_tokens"]);
            Assert.AreEqual(20, (int)json["context_window"]["used_percentage"]);
        }

        [TestMethod]
        public void ClaudeParser_StatusLineForgetsTheAssistantUsageAtACompactBoundary()
        {
            // A compacted conversation's last pre-compact request no longer describes its context.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"assistant\",\"parent_tool_use_id\":null,\"message\":{\"id\":\"m1\",\"model\":\"deepseek-flash\",\"content\":[]," +
                "\"usage\":{\"input_tokens\":211,\"output_tokens\":1093,\"cache_read_input_tokens\":198144,\"cache_creation_input_tokens\":0}}}",
                "{\"type\":\"system\",\"subtype\":\"compact_boundary\",\"compact_metadata\":{\"trigger\":\"auto\"}}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"usage\":{\"iterations\":[]}," +
                "\"modelUsage\":{\"deepseek-flash\":{\"contextWindow\":1000000}}}");

            ClaudeStatusLineInput input = events[events.Count - 1].StatusLine;
            Assert.IsFalse(input.HasCurrentUsage);
        }

        [TestMethod]
        public void ClaudeParser_StatusLineInputLeavesOutWhatTheStreamHasNotReported()
        {
            // Before any rate_limit_event (API-key users never get one) and after /compact, the CLI
            // omits rate_limits and nulls the current usage; scripts rely on that to print "n/a".
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"system\",\"subtype\":\"compact_boundary\",\"compact_metadata\":{\"trigger\":\"auto\"}}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"usage\":{}}");

            JObject json = JObject.Parse(events[events.Count - 1].StatusLine.Build(string.Empty, null));
            Assert.IsNull(json["rate_limits"]);
            Assert.IsNull(json["effort"]);
            Assert.AreEqual(JTokenType.Null, json["context_window"]["used_percentage"].Type);
            Assert.AreEqual(JTokenType.Null, json["context_window"]["current_usage"].Type);

            // No match for the main model: the largest window, never a too-small one.
            Assert.AreEqual(1000000, ClaudeStreamParser.ReadContextWindow(
                JObject.Parse("{\"a\":{\"contextWindow\":200000},\"b\":{\"contextWindow\":1000000}}"), "unknown"));
            Assert.AreEqual(0, ClaudeStreamParser.ReadContextWindow(null, "claude-opus-5-5"));
        }

        [TestMethod]
        public void ClaudeParser_ContextWindowOverrideWinsOverTheCliReport()
        {
            // DeepSeek is not a model the CLI recognizes; without an override it reports its 200k
            // fallback and the usage ring is wrong even though the session's real window is 1M.
            var parser = new ClaudeStreamParser(expectDeltas: true, contextWindowOverride: 1000000);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s1\",\"model\":\"deepseek-flash\",\"claude_code_version\":\"2.1.294\"}",
                "{\"type\":\"assistant\",\"parent_tool_use_id\":null,\"message\":{\"id\":\"m1\",\"model\":\"deepseek-flash\",\"content\":[]}}",
                "{\"type\":\"result\",\"subtype\":\"success\",\"usage\":{\"input_tokens\":10,\"output_tokens\":5,\"cache_read_input_tokens\":0,\"cache_creation_input_tokens\":0,\"iterations\":[{\"input_tokens\":10,\"output_tokens\":5,\"cache_read_input_tokens\":0,\"cache_creation_input_tokens\":0}]},\"modelUsage\":{\"deepseek-flash\":{\"contextWindow\":200000}}}");

            ClaudeStatusLineInput input = events[events.Count - 1].StatusLine;
            JObject json = JObject.Parse(input.Build(string.Empty, null));

            Assert.AreEqual(1000000, (int)json["context_window"]["context_window_size"]);
        }

        [TestMethod]
        public void ClaudeParser_AnAbortedTurnIsInterruptedRatherThanFailed()
        {
            // Clicking stop must not paint a red error banner in the transcript.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"result\",\"subtype\":\"error_during_execution\"," +
                "\"terminal_reason\":\"aborted_streaming\",\"usage\":{}}");

            Assert.AreEqual(AgentEventKind.TurnCompleted, events[0].Kind);
            Assert.IsTrue(events[0].WasInterrupted);
        }

        [TestMethod]
        public void ClaudeParser_PermissionDenialsSurviveOnTheFinalResult()
        {
            // stream-json auto-denies without asking, so this is the only place a blocked tool is
            // reported — losing it makes the agent look like it ignored the request.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"result\",\"subtype\":\"success\",\"usage\":{}," +
                "\"permission_denials\":[{\"tool_name\":\"Write\",\"tool_input\":{\"file_path\":\"App.cs\"}}]}");

            Assert.AreEqual(1, events[0].PermissionDenials.Count);
            Assert.AreEqual("Write", events[0].PermissionDenials[0].ToolName);
        }

        [TestMethod]
        public void ClaudeParser_RateLimitEventIsNormalized()
        {
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"status\":\"allowed_warning\"," +
                "\"rateLimitType\":\"five_hour\",\"resetsAt\":1750000000,\"isUsingOverage\":true}}");

            Assert.AreEqual(AgentEventKind.RateLimitUpdated, events[0].Kind);
            Assert.AreEqual("allowed_warning", events[0].RateLimit.Status);
            Assert.AreEqual("five_hour", events[0].RateLimit.LimitType);
            Assert.AreEqual(1750000000L, events[0].RateLimit.ResetsAtUnix);
            Assert.IsTrue(events[0].RateLimit.IsUsingOverage);
        }

        [TestMethod]
        public void ClaudeParser_MalformedAndUnknownLinesAreSurvivable()
        {
            // A CLI occasionally interleaves a plain-text warning on stdout. One bad line must not tear
            // down a working session, so the parser has to keep going afterwards.
            var parser = new ClaudeStreamParser(expectDeltas: true);

            List<AgentEvent> events = ParseAll(parser,
                "npm warn deprecated something@1.0.0",
                "{\"type\":\"control_response\",\"response\":{\"subtype\":\"success\"}}",
                "{ this is not json",
                string.Empty,
                "   ",
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"still alive\"}}}");

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual("still alive", events[0].Text);
        }

        [TestMethod]
        public void ClaudeParser_HandlesAVeryLargeLine()
        {
            // Thinking blocks with their signature routinely pass 100 KB; nothing may assume a bounded
            // line length.
            var parser = new ClaudeStreamParser(expectDeltas: true);
            string huge = new string('x', 400000);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"," +
                "\"delta\":{\"type\":\"text_delta\",\"text\":\"" + huge + "\"}}}");

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(huge.Length, events[0].Text.Length);
        }

        #endregion

        #region Claude Code (interactive control channel)

        /// <summary>
        /// Wires a parser to a responder that records the payloads it is asked to send back, which is
        /// the only observable side of the control channel without a live process.
        /// </summary>
        private static ClaudeStreamParser NewParserWithResponder(out List<KeyValuePair<string, object>> sent)
        {
            var captured = new List<KeyValuePair<string, object>>();
            sent = captured;

            return new ClaudeStreamParser(expectDeltas: true)
            {
                ControlResponder = (requestId, payload) =>
                    captured.Add(new KeyValuePair<string, object>(requestId, payload))
            };
        }

        private const string AskQuestionRequest =
            "{\"type\":\"control_request\",\"request_id\":\"req-1\",\"request\":{\"subtype\":\"can_use_tool\"," +
            "\"tool_name\":\"AskUserQuestion\",\"tool_use_id\":\"tu-9\",\"input\":{\"questions\":[{" +
            "\"header\":\"Flavor\",\"question\":\"Which flavor?\",\"multiSelect\":false,\"options\":[" +
            "{\"label\":\"Chocolate\",\"description\":\"Classic\"},{\"label\":\"Vanilla\"}]}]}}}";

        [TestMethod]
        public void ClaudeParser_AskUserQuestionBecomesAQuestionInteraction()
        {
            List<KeyValuePair<string, object>> sent;
            ClaudeStreamParser parser = NewParserWithResponder(out sent);

            List<AgentEvent> events = ParseAll(parser, AskQuestionRequest);

            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(AgentEventKind.InteractionRequested, events[0].Kind);

            AgentInteractionRequest interaction = events[0].Interaction;
            Assert.IsNotNull(interaction);
            Assert.AreEqual(AgentInteractionKind.Question, interaction.Kind);
            Assert.AreEqual("tu-9", interaction.ToolUseId);
            Assert.AreEqual(1, interaction.Questions.Count);
            Assert.AreEqual("Flavor", interaction.Questions[0].Header);
            Assert.AreEqual("Which flavor?", interaction.Questions[0].Question);
            Assert.IsFalse(interaction.Questions[0].MultiSelect);
            Assert.AreEqual(2, interaction.Questions[0].Options.Count);
            Assert.AreEqual("Chocolate", interaction.Questions[0].Options[0].Label);
            Assert.AreEqual("Classic", interaction.Questions[0].Options[0].Description);
        }

        [TestMethod]
        public void ClaudeParser_AnsweringAQuestionSendsTheAnswersInsideUpdatedInput()
        {
            // Measured against the real CLI: allowing without an "answers" map makes it report that the
            // user answered nothing, so the map is the whole point of the round trip.
            List<KeyValuePair<string, object>> sent;
            ClaudeStreamParser parser = NewParserWithResponder(out sent);

            AgentInteractionRequest interaction = ParseAll(parser, AskQuestionRequest)[0].Interaction;
            interaction.Allow(new Dictionary<string, string> { { "Which flavor?", "Chocolate" } });

            Assert.AreEqual(1, sent.Count);
            Assert.AreEqual("req-1", sent[0].Key);

            string json = Newtonsoft.Json.JsonConvert.SerializeObject(sent[0].Value);
            StringAssert.Contains(json, "\"behavior\":\"allow\"");
            StringAssert.Contains(json, "\"Which flavor?\":\"Chocolate\"");

            // One-shot: a second answer must not reach the CLI, which is no longer waiting for one.
            Assert.IsTrue(interaction.IsAnswered);
            interaction.Deny("late");
            Assert.AreEqual(1, sent.Count);
        }

        [TestMethod]
        public void ClaudeParser_DenyingAnInteractionSendsTheReason()
        {
            List<KeyValuePair<string, object>> sent;
            ClaudeStreamParser parser = NewParserWithResponder(out sent);

            ParseAll(parser, AskQuestionRequest)[0].Interaction.Deny("Not now.");

            string json = Newtonsoft.Json.JsonConvert.SerializeObject(sent[0].Value);
            StringAssert.Contains(json, "\"behavior\":\"deny\"");
            StringAssert.Contains(json, "Not now.");
        }

        [TestMethod]
        public void ClaudeParser_ExitPlanModeBecomesAPlanReviewCarryingThePlan()
        {
            List<KeyValuePair<string, object>> sent;
            ClaudeStreamParser parser = NewParserWithResponder(out sent);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"control_request\",\"request_id\":\"req-2\",\"request\":{\"subtype\":\"can_use_tool\"," +
                "\"tool_name\":\"ExitPlanMode\",\"input\":{\"plan\":\"1. Read the file\\n2. Fix it\"}}}");

            Assert.AreEqual(1, events.Count);
            AgentInteractionRequest interaction = events[0].Interaction;
            Assert.AreEqual(AgentInteractionKind.PlanReview, interaction.Kind);
            StringAssert.Contains(interaction.PlanText, "2. Fix it");
        }

        [TestMethod]
        public void ClaudeParser_AnyOtherToolBecomesAPlainApproval()
        {
            List<KeyValuePair<string, object>> sent;
            ClaudeStreamParser parser = NewParserWithResponder(out sent);

            List<AgentEvent> events = ParseAll(parser,
                "{\"type\":\"control_request\",\"request_id\":\"req-3\",\"request\":{\"subtype\":\"can_use_tool\"," +
                "\"tool_name\":\"Bash\",\"input\":{\"command\":\"git status\"}}}");

            Assert.AreEqual(AgentInteractionKind.ToolApproval, events[0].Interaction.Kind);
            Assert.AreEqual("Bash", events[0].Interaction.ToolName);
        }

        [TestMethod]
        public void ClaudeCommandBuilder_InteractivePermissionsAddTheStdioPromptTool()
        {
            // The flag is undocumented in --help but is what makes the CLI offer AskUserQuestion and
            // ExitPlanMode at all; losing it silently disables both features.
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                PermissionMode = "plan",
                InteractivePermissions = true
            });

            StringAssert.Contains(args, "--permission-mode \"plan\"");
            StringAssert.Contains(args, "--permission-prompt-tool stdio");
        }

        [TestMethod]
        public void ClaudeCommandBuilder_ResponseLanguageIsPassedAsSettings()
        {
            // Measured on CLI 2.1.339: --settings {"language":…} makes the headless CLI answer in it.
            string windows = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions { Language = "brazilian portuguese" });
            StringAssert.Contains(windows, "--settings \"{\\\"language\\\":\\\"brazilian portuguese\\\"}\"");

            string wsl = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                UseWsl = true,
                WslWorkingDirectory = "/mnt/c/repo",
                Language = "japanese"
            });
            // Single-quoted for bash, then the whole bash command double-quoted for wsl.exe.
            StringAssert.Contains(wsl, "--settings '{\\\"language\\\":\\\"japanese\\\"}'");

            // The /btw side question answers in the same language.
            string side = ClaudeCommandBuilder.GetSideQuestionArguments(new ClaudeSessionOptions { Language = "german" }, "abc");
            StringAssert.Contains(side, "--settings \"{\\\"language\\\":\\\"german\\\"}\"");
        }

        [TestMethod]
        public void ClaudeCommandBuilder_ResponseLanguageIsOmittedWhenEmptyOrTheUserPassesSettings()
        {
            Assert.IsFalse(ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions { Language = "  " }).Contains("--settings"));

            // The CLI keeps only one --settings; the user's own extra arguments win.
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                Language = "french",
                ExtraArguments = "--settings C:\\mine.json"
            });
            Assert.IsFalse(args.Contains("language"));
            StringAssert.Contains(args, "--settings C:\\mine.json");
        }

        [TestMethod]
        public void ClaudeCommandBuilder_AutoModeIsPassedToTheCli()
        {
            // The composer's "Auto mode" entry (v188.0, renamed v189.0) is nothing but this flag value —
            // verified against CLI 2.1.278, whose --permission-mode choices are acceptEdits, auto,
            // bypassPermissions, manual, dontAsk and plan.
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                PermissionMode = "auto",
                InteractivePermissions = true
            });

            StringAssert.Contains(args, "--permission-mode \"auto\"");
            StringAssert.Contains(args, "--permission-prompt-tool stdio");

            // Auto still gates tools, so it is a non-skip launch: bypass stays available for a plan
            // card's "Approve and skip permissions" without being on (issue #163).
            StringAssert.Contains(args, "--allow-dangerously-skip-permissions");
            Assert.IsFalse(args.Contains(" --dangerously-skip-permissions"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_ManualModeIsPassedToTheCli()
        {
            // The composer's "Manual mode" entry (v189.0) launches --permission-mode manual — the
            // CLI's real "ask before every tool call", with no standing allow even for file edits
            // (verified against CLI 2.1.278; there is no "default" value in its --permission-mode list).
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                PermissionMode = "manual",
                InteractivePermissions = true
            });

            StringAssert.Contains(args, "--permission-mode \"manual\"");
            StringAssert.Contains(args, "--permission-prompt-tool stdio");

            // Manual still gates tools, so it is a non-skip launch: bypass stays available for a plan
            // card's "Approve and skip permissions" without being on (issue #163).
            StringAssert.Contains(args, "--allow-dangerously-skip-permissions");
            Assert.IsFalse(args.Contains(" --dangerously-skip-permissions"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_PermissionChoiceResolvesOneStatePerFlagCombination()
        {
            // Plan wins over everything (it is the CLI asking before it acts, which the others
            // bypass), then skip, then auto, then manual. Every surface reads this instead of ordering
            // the flags itself, so the caption and the menu cannot name a mode the session is not
            // running in.
            Assert.AreEqual(ClaudePermissionChoice.AcceptEdits,
                ClaudeCommandBuilder.ResolvePermissionChoice(false, false, false, false));
            Assert.AreEqual(ClaudePermissionChoice.Auto,
                ClaudeCommandBuilder.ResolvePermissionChoice(false, false, true, false));
            Assert.AreEqual(ClaudePermissionChoice.SkipPermissions,
                ClaudeCommandBuilder.ResolvePermissionChoice(false, true, false, false));
            Assert.AreEqual(ClaudePermissionChoice.PlanMode,
                ClaudeCommandBuilder.ResolvePermissionChoice(true, false, false, false));
            Assert.AreEqual(ClaudePermissionChoice.ManualMode,
                ClaudeCommandBuilder.ResolvePermissionChoice(false, false, false, true));

            // Contradictory combinations: the riskier/higher-precedence mode is what actually launches,
            // so it is also what the UI has to name. Auto reading over a skip-permissions launch was
            // the v188.0 bug.
            Assert.AreEqual(ClaudePermissionChoice.SkipPermissions,
                ClaudeCommandBuilder.ResolvePermissionChoice(false, true, true, false));
            Assert.AreEqual(ClaudePermissionChoice.PlanMode,
                ClaudeCommandBuilder.ResolvePermissionChoice(true, false, true, false));
            Assert.AreEqual(ClaudePermissionChoice.PlanMode,
                ClaudeCommandBuilder.ResolvePermissionChoice(true, true, true, true));
            Assert.AreEqual(ClaudePermissionChoice.Auto,
                ClaudeCommandBuilder.ResolvePermissionChoice(false, false, true, true));
            Assert.AreEqual(ClaudePermissionChoice.SkipPermissions,
                ClaudeCommandBuilder.ResolvePermissionChoice(false, true, false, true));
            Assert.AreEqual(ClaudePermissionChoice.PlanMode,
                ClaudeCommandBuilder.ResolvePermissionChoice(true, false, false, true));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_PermissionChoiceMapsToTheLaunchFlags()
        {
            Assert.AreEqual("plan", ClaudeCommandBuilder.ToPermissionMode(ClaudePermissionChoice.PlanMode));
            Assert.AreEqual("auto", ClaudeCommandBuilder.ToPermissionMode(ClaudePermissionChoice.Auto));
            Assert.AreEqual("acceptEdits", ClaudeCommandBuilder.ToPermissionMode(ClaudePermissionChoice.AcceptEdits));
            Assert.AreEqual("manual", ClaudeCommandBuilder.ToPermissionMode(ClaudePermissionChoice.ManualMode));

            // Skipping has no --permission-mode of its own: it launches with
            // --dangerously-skip-permissions, which drops the mode flag entirely.
            Assert.AreEqual("acceptEdits", ClaudeCommandBuilder.ToPermissionMode(ClaudePermissionChoice.SkipPermissions));

            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                DangerouslySkipPermissions = true,
                PermissionMode = ClaudeCommandBuilder.ToPermissionMode(ClaudePermissionChoice.SkipPermissions)
            });

            Assert.IsFalse(args.Contains("--permission-mode"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_PermissionChoiceMapsToTheLiveSwitchModes()
        {
            // Issue #193: the composer switches a running session over set_permission_mode, where
            // skipping is the bypassPermissions mode rather than a separate launch flag.
            Assert.AreEqual("bypassPermissions", ClaudeCommandBuilder.ToLivePermissionMode(ClaudePermissionChoice.SkipPermissions));
            Assert.AreEqual("plan", ClaudeCommandBuilder.ToLivePermissionMode(ClaudePermissionChoice.PlanMode));
            Assert.AreEqual("auto", ClaudeCommandBuilder.ToLivePermissionMode(ClaudePermissionChoice.Auto));
            Assert.AreEqual("acceptEdits", ClaudeCommandBuilder.ToLivePermissionMode(ClaudePermissionChoice.AcceptEdits));
            Assert.AreEqual("manual", ClaudeCommandBuilder.ToLivePermissionMode(ClaudePermissionChoice.ManualMode));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_AskingForPermissionsMakesBypassAvailableWithoutEnablingIt()
        {
            // "Approve and skip permissions" on a plan card switches the live session with a
            // setMode update, which the CLI only honours when it was launched with this flag (issue #163).
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                PermissionMode = "acceptEdits",
                InteractivePermissions = true
            });

            StringAssert.Contains(args, "--allow-dangerously-skip-permissions");
            Assert.IsFalse(args.Contains(" --dangerously-skip-permissions"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_SkippingPermissionsDropsTheModeButKeepsThePromptTool()
        {
            // Measured: the two flags coexist. Bypassing every check silences the tool approvals, but
            // the prompt tool is still what puts AskUserQuestion and ExitPlanMode in the inventory, so
            // dropping it here is what made the CLI answer "No such tool available: AskUserQuestion".
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                DangerouslySkipPermissions = true,
                PermissionMode = "plan",
                InteractivePermissions = true
            });

            StringAssert.Contains(args, "--dangerously-skip-permissions");
            StringAssert.Contains(args, "--permission-prompt-tool stdio");
            Assert.IsFalse(args.Contains("--permission-mode"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_InteractivePermissionsOffDropsThePromptToolWhenSkipping()
        {
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                DangerouslySkipPermissions = true,
                InteractivePermissions = false
            });

            StringAssert.Contains(args, "--dangerously-skip-permissions");
            Assert.IsFalse(args.Contains("--permission-prompt-tool"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_SideQuestionForksTheResumedSession()
        {
            // --fork-session is what makes "/btw" safe: the question reads the whole conversation for
            // context but writes to a new session id, so the live session's transcript is untouched.
            // Resuming without forking would put a second writer on the file the running turn owns.
            string args = ClaudeCommandBuilder.GetSideQuestionArguments(
                new ClaudeSessionOptions { Model = "opus" }, "abc-123");

            StringAssert.Contains(args, "--print");
            StringAssert.Contains(args, "--resume \"abc-123\"");
            StringAssert.Contains(args, "--fork-session");
            StringAssert.Contains(args, "--model \"opus\"");

            // The answer is plain text on stdout; asking for the event stream would mean parsing it.
            Assert.IsFalse(args.Contains("--output-format"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_SideQuestionWithoutASessionDoesNotFork()
        {
            // --fork-session is only valid with --resume. Before the first turn there is no transcript
            // to resume, so the question is asked without context rather than failing the launch.
            string args = ClaudeCommandBuilder.GetSideQuestionArguments(new ClaudeSessionOptions(), null);

            StringAssert.Contains(args, "--print");
            Assert.IsFalse(args.Contains("--resume"));
            Assert.IsFalse(args.Contains("--fork-session"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_SideQuestionUnderWslRunsInTheWorkspace()
        {
            string args = ClaudeCommandBuilder.GetSideQuestionArguments(new ClaudeSessionOptions
            {
                UseWsl = true,
                WslWorkingDirectory = "/mnt/c/work"
            }, "abc-123");

            StringAssert.Contains(args, "bash -lic");
            StringAssert.Contains(args, "cd '/mnt/c/work' && claude --print");
            StringAssert.Contains(args, "--resume 'abc-123' --fork-session");
        }

        [TestMethod]
        public void ClaudeCommandBuilder_EffortIsALaunchFlag()
        {
            // Effort used to be sent as the "/effort" command, which the CLI applies "for this session
            // only" — so every relaunch silently dropped it while the composer still showed the level.
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                Effort = "xhigh"
            });

            StringAssert.Contains(args, "--effort \"xhigh\"");
        }

        [TestMethod]
        public void ClaudeCommandBuilder_NoEffortMeansNoFlag()
        {
            // "Auto" is the extension's own "say nothing" and is the one value the CLI rejects, so it
            // has to arrive here as an empty string and produce no flag at all.
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions());

            Assert.IsFalse(args.Contains("--effort"));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_EffortIsBashQuotedUnderWsl()
        {
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                UseWsl = true,
                WslWorkingDirectory = "/mnt/c/repo",
                Effort = "ultracode"
            });

            StringAssert.Contains(args, "--effort 'ultracode'");
        }

        [TestMethod]
        public void ClaudeCommandBuilder_ExtraArgumentsAreAppendedVerbatim()
        {
            // The per-provider "Extra launch arguments" box (issue #143): the text is passed through
            // unquoted so a user can opt into a CLI flag the extension does not model, e.g. --chrome.
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                ExtraArguments = "--chrome --add-dir \"C:\\repo\""
            });

            StringAssert.EndsWith(args, "--chrome --add-dir \"C:\\repo\"");
            // Appended after the flags the extension builds, not in the middle of them.
            Assert.IsTrue(args.IndexOf("--permission-prompt-tool stdio", System.StringComparison.Ordinal)
                          < args.IndexOf("--chrome", System.StringComparison.Ordinal));
        }

        [TestMethod]
        public void ClaudeCommandBuilder_NoExtraArgumentsMeansNoTrailingSpace()
        {
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions());

            Assert.AreEqual(args, args.Trim());
        }

        [TestMethod]
        public void ClaudeCommandBuilder_ExtraArgumentsRideInsideTheWslBashString()
        {
            string args = ClaudeCommandBuilder.GetArguments(new ClaudeSessionOptions
            {
                UseWsl = true,
                WslWorkingDirectory = "/mnt/c/repo",
                ExtraArguments = "--chrome"
            });

            // Part of the command that runs inside the login shell, not a Windows-side wsl.exe arg.
            StringAssert.StartsWith(args, "bash -lic ");
            StringAssert.Contains(args, "claude --print");
            StringAssert.Contains(args, "stdio --chrome");
        }

        [TestMethod]
        public void ClaudeSession_AFreshSessionHasNothingToResumeUntilATurnRuns()
        {
            // The CLI creates the transcript only when the first turn runs, so the seeded id names
            // nothing yet. A relaunch that resumed it would fail with "No conversation found".
            using (var session = new ClaudeStreamJsonSession(new ClaudeSessionOptions()))
            {
                Assert.AreNotEqual(string.Empty, session.SessionId, "the seed still has to be sent as --session-id");
                Assert.AreEqual(string.Empty, session.ResumableSessionId);
            }
        }

        [TestMethod]
        public void ClaudeSession_ARelaunchKeepsResumingTheIdItWasHandedOver()
        {
            // Two composer changes in a row: the second relaunch must resume the same real transcript
            // as the first, not the throwaway seed the first relaunch was created with.
            using (var session = new ClaudeStreamJsonSession(new ClaudeSessionOptions
            {
                ResumeSessionId = "11111111-2222-3333-4444-555555555555"
            }))
            {
                Assert.AreNotEqual("11111111-2222-3333-4444-555555555555", session.SessionId);
                Assert.AreEqual("11111111-2222-3333-4444-555555555555", session.ResumableSessionId);
            }
        }

        #endregion

        #region Cursor Agent (one-shot + resume)

        /// <summary>Builds a sink that records everything the protocol emits, in order.</summary>
        private static OneShotTurnSink NewSink(out List<AgentEvent> events)
        {
            var captured = new List<AgentEvent>();
            events = captured;
            return new OneShotTurnSink(captured.Add);
        }

        [TestMethod]
        public void CursorProtocol_FirstTurnHasNoResumeFlagAndTheSecondCarriesTheChatId()
        {
            var protocol = new CursorAgentProtocol();
            var options = new OneShotSessionOptions { Model = "auto", SkipApprovals = true };

            string first = protocol.BuildArguments(options, string.Empty);
            string second = protocol.BuildArguments(options, "chat-77");

            StringAssert.Contains(first, "--print --output-format stream-json --stream-partial-output");
            StringAssert.Contains(first, "--trust");
            StringAssert.Contains(first, "--force");
            StringAssert.Contains(first, "--model auto");
            Assert.IsFalse(first.Contains("--resume"));
            StringAssert.Contains(second, "--resume chat-77");
        }

        [TestMethod]
        public void CursorProtocol_ApprovalsFlagIsOmittedWhenNotSkipping()
        {
            var protocol = new CursorAgentProtocol();

            string args = protocol.BuildArguments(new OneShotSessionOptions(), string.Empty);

            Assert.IsFalse(args.Contains("--force"));
        }

        [TestMethod]
        public void CursorProtocol_InitRecordsTheChatIdTheNextTurnResumesFrom()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CursorAgentProtocol();

            protocol.HandleLine("{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"chat-77\"," +
                                "\"model\":\"auto\"}", sink);

            Assert.AreEqual("chat-77", sink.SessionId);
            Assert.AreEqual("auto", sink.Model);
            Assert.AreEqual(AgentEventKind.SessionStarted, events.Single().Kind);
        }

        [TestMethod]
        public void CursorProtocol_TheWholeAnswerRecapIsDroppedWhenChunksAlreadyArrived()
        {
            // With --stream-partial-output the CLI sends the answer twice: chunks carrying timestamp_ms,
            // then the whole thing without it. Keeping both prints every answer twice.
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CursorAgentProtocol();

            protocol.HandleLine("{\"type\":\"assistant\",\"timestamp_ms\":1,\"message\":{\"content\":" +
                                "[{\"type\":\"text\",\"text\":\"PO\"}]}}", sink);
            protocol.HandleLine("{\"type\":\"assistant\",\"timestamp_ms\":2,\"message\":{\"content\":" +
                                "[{\"type\":\"text\",\"text\":\"NG\"}]}}", sink);
            protocol.HandleLine("{\"type\":\"assistant\",\"message\":{\"content\":" +
                                "[{\"type\":\"text\",\"text\":\"PONG\"}]}}", sink);

            Assert.AreEqual(2, events.Count);
            Assert.AreEqual("PONG", string.Concat(events.Select(e => e.Text)));
        }

        [TestMethod]
        public void CursorProtocol_TheRecapIsKeptWhenItIsTheOnlyCopyOfTheAnswer()
        {
            // Resumed turns arrive without chunks; dropping the recap there would show nothing at all.
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CursorAgentProtocol();

            protocol.HandleLine("{\"type\":\"assistant\",\"message\":{\"content\":" +
                                "[{\"type\":\"text\",\"text\":\"PONG\"}]}}", sink);

            Assert.AreEqual("PONG", events.Single().Text);
        }

        [TestMethod]
        public void CursorProtocol_ToolCallsAreNamedFromTheirPayloadProperty()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CursorAgentProtocol();

            protocol.HandleLine("{\"type\":\"tool_call\",\"subtype\":\"started\",\"call_id\":\"c1\"," +
                                "\"tool_call\":{\"readToolCall\":{\"args\":{\"path\":\"App.cs\"}}}}", sink);
            protocol.HandleLine("{\"type\":\"tool_call\",\"subtype\":\"completed\",\"call_id\":\"c1\"," +
                                "\"tool_call\":{\"readToolCall\":{\"result\":{\"error\":\"not found\"}}}}", sink);

            Assert.AreEqual("Read", events[0].ToolName);
            Assert.AreEqual("c1", events[0].ToolCallId);
            StringAssert.Contains(events[0].ToolInputJson, "App.cs");
            Assert.AreEqual(AgentEventKind.ToolCallCompleted, events[1].Kind);
            Assert.IsTrue(events[1].IsError);
        }

        [TestMethod]
        public void CursorProtocol_ResultEndsTheTurnAndAFailureIsReported()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CursorAgentProtocol();

            protocol.HandleLine("{\"type\":\"result\",\"is_error\":true,\"result\":\"model unavailable\"," +
                                "\"duration_ms\":900,\"usage\":{\"inputTokens\":5,\"outputTokens\":6}}", sink);

            Assert.IsTrue(sink.TurnEnded);
            Assert.AreEqual(5, sink.Usage.InputTokens);
            Assert.AreEqual(6, sink.Usage.OutputTokens);
            Assert.AreEqual(900, sink.Usage.DurationMs);
            Assert.AreEqual(AgentEventKind.SessionError, events.Single().Kind);
            StringAssert.Contains(events.Single().Text, "model unavailable");
        }

        #endregion

        #region Codex (one-shot + resume)

        [TestMethod]
        public void CodexProtocol_ResumeSwitchesTheSubcommandAndAppendsTheThreadId()
        {
            var protocol = new CodexExecProtocol();
            var options = new OneShotSessionOptions();

            string first = protocol.BuildArguments(options, string.Empty);
            string second = protocol.BuildArguments(options, "thread-9");

            StringAssert.StartsWith(first, "exec --json");
            StringAssert.StartsWith(second, "exec resume --json");
            StringAssert.Contains(second, "thread-9");

            // "-" (prompt from stdin) has to stay last on both, or the thread id is read as the prompt.
            StringAssert.EndsWith(first.Trim(), "-");
            StringAssert.EndsWith(second.Trim(), "-");
        }

        [TestMethod]
        public void CodexProtocol_SandboxIsSetThroughConfigBecauseResumeHasNoSandboxFlag()
        {
            var protocol = new CodexExecProtocol();

            string guarded = protocol.BuildArguments(new OneShotSessionOptions(), "thread-9");
            string skipping = protocol.BuildArguments(new OneShotSessionOptions { SkipApprovals = true }, "thread-9");

            StringAssert.Contains(guarded, "sandbox_mode='workspace-write'");
            StringAssert.Contains(skipping, "--dangerously-bypass-approvals-and-sandbox");
            Assert.IsFalse(skipping.Contains("sandbox_mode"));
        }

        [TestMethod]
        public void CodexProtocol_ReasoningEffortIsPassedAsAConfigOverride()
        {
            var protocol = new CodexExecProtocol();
            var options = new OneShotSessionOptions { ReasoningEffort = "xhigh" };

            string arguments = protocol.BuildArguments(options, "thread-9");

            StringAssert.Contains(arguments, "model_reasoning_effort='xhigh'");
            StringAssert.EndsWith(arguments.Trim(), "-");
        }

        [TestMethod]
        public void CodexProtocol_ThreadStartedRecordsTheIdResumeNeeds()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CodexExecProtocol();

            protocol.HandleLine("{\"type\":\"thread.started\",\"thread_id\":\"thread-9\"}", sink);

            Assert.AreEqual("thread-9", sink.SessionId);
            Assert.AreEqual(AgentEventKind.SessionStarted, events.Single().Kind);
        }

        [TestMethod]
        public void CodexProtocol_OnlyCompletedItemsProduceText()
        {
            // item.updated carries the same message mid-flight; rendering it too duplicates every answer.
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CodexExecProtocol();

            protocol.HandleLine("{\"type\":\"item.started\",\"item\":{\"id\":\"i1\",\"type\":\"agent_message\"," +
                                "\"text\":\"PON\"}}", sink);
            protocol.HandleLine("{\"type\":\"item.updated\",\"item\":{\"id\":\"i1\",\"type\":\"agent_message\"," +
                                "\"text\":\"PONG\"}}", sink);
            protocol.HandleLine("{\"type\":\"item.completed\",\"item\":{\"id\":\"i1\",\"type\":\"agent_message\"," +
                                "\"text\":\"PONG\"}}", sink);

            Assert.AreEqual("PONG", events.Single().Text);
        }

        [TestMethod]
        public void CodexProtocol_CommandExecutionOpensAndClosesOneToolCard()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CodexExecProtocol();

            protocol.HandleLine("{\"type\":\"item.started\",\"item\":{\"id\":\"i2\",\"type\":\"command_execution\"," +
                                "\"command\":\"git status\"}}", sink);
            protocol.HandleLine("{\"type\":\"item.completed\",\"item\":{\"id\":\"i2\",\"type\":\"command_execution\"," +
                                "\"command\":\"git status\",\"aggregated_output\":\"clean\",\"exit_code\":0}}", sink);

            Assert.AreEqual(AgentEventKind.ToolCallStarted, events[0].Kind);
            Assert.AreEqual("i2", events[0].ToolCallId);
            Assert.AreEqual(AgentEventKind.ToolCallCompleted, events[1].Kind);
            Assert.IsFalse(events[1].IsError);
            StringAssert.Contains(events[1].ToolResult, "clean");
        }

        /// <summary>
        /// The transcript's "open file" icon needs an authoritative path for Codex's "File change"
        /// cards — <c>changes</c> is a JSON array, which the generic tool-card presenter cannot pull a
        /// "file_path"-shaped field out of, so Codex has to name the file itself.
        /// </summary>
        [TestMethod]
        public void CodexProtocol_FileChangeReportsThePathFromTheChangesArray()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CodexExecProtocol();

            protocol.HandleLine("{\"type\":\"item.started\",\"item\":{\"id\":\"i3\",\"type\":\"file_change\"," +
                                "\"changes\":[{\"path\":\"C:\\\\repo\\\\a.cs\",\"kind\":\"update\"}]}}", sink);

            Assert.AreEqual(AgentEventKind.ToolCallStarted, events[0].Kind);
            Assert.AreEqual("C:\\repo\\a.cs", events[0].ToolFilePath);
        }

        [TestMethod]
        public void CodexProtocol_CommandExecutionReportsNoFilePath()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CodexExecProtocol();

            protocol.HandleLine("{\"type\":\"item.started\",\"item\":{\"id\":\"i4\",\"type\":\"command_execution\"," +
                                "\"command\":\"git status\"}}", sink);

            Assert.AreEqual(string.Empty, events[0].ToolFilePath);
        }

        [TestMethod]
        public void CodexProtocol_TurnCompletedCarriesUsageAndTurnFailedReportsTheReason()
        {
            List<AgentEvent> completedEvents;
            OneShotTurnSink completed = NewSink(out completedEvents);
            var protocol = new CodexExecProtocol();

            protocol.HandleLine("{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":7,\"output_tokens\":8," +
                                "\"cached_input_tokens\":9}}", completed);

            Assert.IsTrue(completed.TurnEnded);
            Assert.AreEqual(7, completed.Usage.InputTokens);
            Assert.AreEqual(8, completed.Usage.OutputTokens);
            Assert.AreEqual(9, completed.Usage.CacheReadTokens);
            Assert.AreEqual(0, completedEvents.Count);

            List<AgentEvent> failedEvents;
            OneShotTurnSink failed = NewSink(out failedEvents);

            protocol.HandleLine("{\"type\":\"turn.failed\",\"error\":{\"message\":\"token expired\"}}", failed);

            Assert.IsTrue(failed.TurnEnded);
            Assert.AreEqual(AgentEventKind.SessionError, failedEvents.Single().Kind);
            StringAssert.Contains(failedEvents.Single().Text, "token expired");
        }

        [TestMethod]
        public void CodexProtocol_UnknownAndMalformedLinesAreIgnoredWithoutEndingTheTurn()
        {
            List<AgentEvent> events;
            OneShotTurnSink sink = NewSink(out events);
            var protocol = new CodexExecProtocol();

            protocol.HandleLine("not json at all", sink);
            protocol.HandleLine("{\"type\":\"item.completed\",\"item\":{\"id\":\"i3\",\"type\":\"todo_list\"}}", sink);
            protocol.HandleLine("{\"type\":\"turn.started\"}", sink);

            Assert.AreEqual(0, events.Count);
            Assert.IsFalse(sink.TurnEnded);
        }

        #endregion

        #region ACP (model picker)

        /// <summary>
        /// Trimmed copy of the <c>configOptions</c> block <c>devin acp</c> answers <c>session/new</c>
        /// with — the only place the model is selectable, since the CLI takes no --model in ACP mode.
        /// </summary>
        private static JToken DevinConfigOptions()
        {
            return JToken.Parse(@"[
                {""id"":""mode"",""name"":""Session Mode"",""category"":""mode"",""type"":""select"",
                 ""currentValue"":""accept-edits"",
                 ""options"":[{""value"":""accept-edits"",""name"":""Code""},{""value"":""bypass"",""name"":""Bypass Permissions""}]},
                {""id"":""model"",""name"":""Model"",""category"":""model"",""type"":""select"",
                 ""currentValue"":""swe-1-7-medium"",
                 ""options"":[{""value"":""claude-opus-4-8-high"",""name"":""Claude Opus 4.8 High""},
                              {""value"":""claude-sonnet-5-max"",""name"":""Claude Sonnet 5 Max""},
                              {""value"":""swe-1-7-lightning"",""name"":""SWE-1.7 Lightning""}]}
            ]");
        }

        [TestMethod]
        public void AcpSession_ModelPickerIsFoundAmongTheOtherConfigOptions()
        {
            JToken option = AcpSession.FindModelOption(DevinConfigOptions());

            Assert.IsNotNull(option);
            Assert.AreEqual("model", option["id"].ToString());
        }

        [TestMethod]
        public void AcpSession_AgentsWithoutAModelPickerReturnNothing()
        {
            Assert.IsNull(AcpSession.FindModelOption(null));
            Assert.IsNull(AcpSession.FindModelOption(JToken.Parse("[]")));
            Assert.IsNull(AcpSession.FindModelOption(JToken.Parse(@"[{""id"":""mode"",""category"":""mode""}]")));
        }

        [TestMethod]
        public void AcpSession_DisplayNameFromTheModelMenuResolvesToTheProtocolValue()
        {
            JToken option = AcpSession.FindModelOption(DevinConfigOptions());

            // What the model menu stores is the name the CLI shows, not the id the protocol wants.
            Assert.AreEqual("claude-opus-4-8-high", AcpSession.ResolveModelValue(option, "Claude Opus 4.8 High"));
            Assert.AreEqual("swe-1-7-lightning", AcpSession.ResolveModelValue(option, "SWE-1.7 Lightning"));
        }

        [TestMethod]
        public void AcpSession_ProtocolValueAndLooseSpellingsAlsoResolve()
        {
            JToken option = AcpSession.FindModelOption(DevinConfigOptions());

            Assert.AreEqual("claude-opus-4-8-high", AcpSession.ResolveModelValue(option, "claude-opus-4-8-high"));
            Assert.AreEqual("claude-opus-4-8-high", AcpSession.ResolveModelValue(option, "claude opus 4.8 high"));
            Assert.AreEqual("claude-sonnet-5-max", AcpSession.ResolveModelValue(option, "CLAUDE-SONNET-5-MAX"));
        }

        [TestMethod]
        public void AcpSession_ModelTheAgentDoesNotOfferResolvesToNothing()
        {
            JToken option = AcpSession.FindModelOption(DevinConfigOptions());

            // A stale entry in the user's model list must not silently pick a different model.
            Assert.AreEqual(string.Empty, AcpSession.ResolveModelValue(option, "SWE-1.6"));
            Assert.AreEqual(string.Empty, AcpSession.ResolveModelValue(option, string.Empty));
            Assert.AreEqual(string.Empty, AcpSession.ResolveModelValue(null, "Claude Opus 4.8 High"));
        }

        #endregion
    }
}
