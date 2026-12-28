/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Prompt suggestions over ACP (Qwen Code notification, Grok request), against a fake agent
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClaudeCodeVS.Agents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace ClaudeCodeExtension.Tests
{
    /// <summary>
    /// Neither CLI was available when this was written, so the fake agent below speaks the shapes read
    /// from their public sources. It proves our half of the exchange, not theirs.
    /// </summary>
    [TestClass]
    public class AcpPromptSuggestionTests
    {
        private const string QwenNotification =
            "{\"jsonrpc\":\"2.0\",\"method\":\"qwen/notify/session/prompt-suggestion\",\"params\":" +
            "{\"v\":1,\"sessionId\":\"SESSION\",\"suggestion\":\"run the tests\",\"suggestions\":[],\"promptId\":\"p\"}}";

        [TestMethod]
        public async Task Qwen_NotificationAfterTheTurn_BecomesASuggestionAsync()
        {
            AgentEvent[] events = await RunTurnAsync(null, QwenNotification.Replace("SESSION", "s-1"));
            Assert.AreEqual("run the tests", events.Single(e => e.Kind == AgentEventKind.PromptSuggested).Text);
        }

        [TestMethod]
        public async Task Qwen_NotificationForAnotherSession_IsIgnoredAsync()
        {
            AgentEvent[] events = await RunTurnAsync(null, QwenNotification.Replace("SESSION", "s-2"), expectSuggestion: false);
            Assert.IsFalse(events.Any(e => e.Kind == AgentEventKind.PromptSuggested));
        }

        [TestMethod]
        public async Task Grok_IsAskedAfterTheTurn_AndItsAnswerBecomesASuggestionAsync()
        {
            AgentEvent[] events = await RunTurnAsync(() => true,
                "{\"jsonrpc\":\"2.0\",\"id\":4,\"result\":{\"suggestion\":\"commit this\",\"generation\":1}}");
            Assert.AreEqual("commit this", events.Single(e => e.Kind == AgentEventKind.PromptSuggested).Text);
        }

        [TestMethod]
        public async Task Grok_AgentRejectsTheRequest_LeavesTheChatUntouchedAsync()
        {
            AgentEvent[] events = await RunTurnAsync(() => true,
                "{\"jsonrpc\":\"2.0\",\"id\":4,\"error\":{\"code\":-32601,\"message\":\"Method not found\"}}", expectSuggestion: false);
            Assert.IsFalse(events.Any(e => e.Kind == AgentEventKind.PromptSuggested || e.Kind == AgentEventKind.SessionError));
            Assert.AreEqual(1, events.Count(e => e.Kind == AgentEventKind.TurnCompleted));
        }

        [TestMethod]
        public void ReadSuggestion_TakesTheTextOrTheFirstOfTheList()
        {
            Assert.AreEqual("a", AcpSession.ReadSuggestion(JObject.Parse("{\"suggestion\":\" a \"}")));
            Assert.AreEqual("b", AcpSession.ReadSuggestion(JObject.Parse("{\"suggestion\":\"\",\"suggestions\":[\"b\",\"c\"]}")));
            Assert.AreEqual("", AcpSession.ReadSuggestion(JObject.Parse("{\"suggestion\":null,\"suggestions\":[]}")));
            Assert.AreEqual("", AcpSession.ReadSuggestion(null));
        }

        /// <summary>
        /// One prompt against a fake agent. With <paramref name="request"/> set the agent waits for the
        /// suggestion request (and exits when it is anything else) before writing <paramref name="afterTurn"/>.
        /// See <see cref="AcpModelSelectionTests"/> for why the agent is PowerShell behind a .cmd.
        /// </summary>
        private static async Task<AgentEvent[]> RunTurnAsync(Func<bool> request, string afterTurn, bool expectSuggestion = true)
        {
            string stem = Path.Combine(Path.GetTempPath(), "acp_suggest_" + Guid.NewGuid().ToString("N"));
            string agentPath = stem + ".ps1";
            string launcherPath = stem + ".cmd";

            File.WriteAllText(agentPath, string.Join(Environment.NewLine,
                "$null = [Console]::In.ReadLine()",
                "[Console]::Out.WriteLine('{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":1}}')",
                "$null = [Console]::In.ReadLine()",
                "[Console]::Out.WriteLine('{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"sessionId\":\"s-1\"}}')",
                "$null = [Console]::In.ReadLine()",
                "[Console]::Out.WriteLine('{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":{\"stopReason\":\"end_turn\"}}')",
                request == null
                    ? "Start-Sleep -Milliseconds 300"
                    : "if (-not [Console]::In.ReadLine().Contains('\"_x.ai/suggestPrompt\"')) { exit 1 }",
                "[Console]::Out.WriteLine('" + afterTurn + "')",
                "$null = [Console]::In.ReadLine()"));
            File.WriteAllText(launcherPath, "@echo off" + Environment.NewLine +
                "powershell -NoProfile -ExecutionPolicy Bypass -File \"" + agentPath + "\"" + Environment.NewLine);

            try
            {
                var events = new ConcurrentQueue<AgentEvent>();
                var suggested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                using (var session = new AcpSession(new AcpSessionOptions
                {
                    ExecutablePath = launcherPath,
                    DisplayName = "TestAgent",
                    RequestPromptSuggestion = request
                }))
                {
                    session.Received += (s, e) =>
                    {
                        events.Enqueue(e);
                        if (e.Kind == AgentEventKind.PromptSuggested) suggested.TrySetResult(true);
                    };

                    await session.StartAsync(Path.GetTempPath(), CancellationToken.None);
                    await session.SendAsync("hello", CancellationToken.None);
                    await Task.WhenAny(suggested.Task, Task.Delay(expectSuggestion ? 10000 : 1500));
                }

                return events.ToArray();
            }
            finally
            {
                foreach (string path in new[] { agentPath, launcherPath })
                {
                    try { File.Delete(path); } catch (IOException) { /* the OS still has it open; harmless */ }
                }
            }
        }
    }
}
