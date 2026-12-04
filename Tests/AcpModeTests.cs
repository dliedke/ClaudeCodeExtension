/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Unit tests for reading an ACP agent's session modes (OpenCode's primary agents) for the composer's Mode selector
 *
 * *******************************************************************************************************************/

using ClaudeCodeVS.Agents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace ClaudeCodeExtension.Tests
{
    /// <summary>
    /// The v2 frame is trimmed from what <c>opencode acp</c> 2.2.5 actually answered to
    /// <c>session/new</c> with two custom primary agents and <c>default_agent</c> set: modes only in
    /// <c>configOptions</c>, no v1 <c>modes</c> field.
    /// </summary>
    [TestClass]
    public class AcpModeTests
    {
        private const string OpenCodeSessionNew =
            "{\"sessionId\":\"ses_1\",\"configOptions\":[" +
            "{\"id\":\"model\",\"category\":\"model\",\"type\":\"select\",\"currentValue\":\"ollama/gemma4\"," +
            "\"options\":[{\"value\":\"ollama/gemma4\",\"name\":\"ollama/gemma4\"}]}," +
            "{\"id\":\"effort\",\"category\":\"thought_level\",\"type\":\"select\",\"currentValue\":\"default\"," +
            "\"options\":[{\"value\":\"default\",\"name\":\"Default\"}]}," +
            "{\"id\":\"mode\",\"name\":\"Session Mode\",\"category\":\"mode\",\"type\":\"select\",\"currentValue\":\"plan-llmax\"," +
            "\"options\":[" +
            "{\"value\":\"plan-llmax\",\"name\":\"plan-llmax\",\"description\":\"Planning agent\"}," +
            "{\"value\":\"build\",\"name\":\"Build\",\"description\":\"The default agent.\"}," +
            "{\"value\":\"build-llmax\",\"name\":\"build-llmax\",\"description\":\"Build agent\\n\"}]}]}";

        [TestMethod]
        public void OpenCodeConfigOptionModesAreRead()
        {
            AcpModeSet set = AcpSession.ReadModes(JObject.Parse(OpenCodeSessionNew));

            Assert.IsNotNull(set);
            Assert.AreEqual("mode", set.ConfigId);
            Assert.IsFalse(set.HasV1Modes);
            Assert.AreEqual("plan-llmax", set.CurrentModeId);
            Assert.AreEqual(3, set.Modes.Count);
            Assert.AreEqual("build", set.Modes[1].Id);
            Assert.AreEqual("Build", set.Modes[1].Name);
            Assert.AreEqual("Build agent", set.Modes[2].Description, "Descriptions are trimmed for the tooltip.");
        }

        [TestMethod]
        public void V1ModesAreReadWhenNoConfigOptionExists()
        {
            JObject payload = JObject.Parse(
                "{\"sessionId\":\"s\",\"modes\":{\"currentModeId\":\"ask\",\"availableModes\":[" +
                "{\"id\":\"ask\",\"name\":\"Ask\"},{\"id\":\"code\"}]}}");

            AcpModeSet set = AcpSession.ReadModes(payload);

            Assert.IsNotNull(set);
            Assert.IsNull(set.ConfigId, "v1 modes are switched with session/set_mode.");
            Assert.IsTrue(set.HasV1Modes);
            Assert.AreEqual("ask", set.CurrentModeId);
            Assert.AreEqual(2, set.Modes.Count);
            Assert.AreEqual("code", set.Modes[1].Name, "A mode without a name shows its id.");
        }

        [TestMethod]
        public void ConfigOptionWinsButV1PresenceIsRecorded()
        {
            JObject payload = JObject.Parse(
                "{\"modes\":{\"currentModeId\":\"a\",\"availableModes\":[{\"id\":\"a\"}]}," +
                "\"configOptions\":[{\"id\":\"agent_mode\",\"category\":\"mode\",\"currentValue\":\"b\"," +
                "\"options\":[{\"value\":\"a\",\"name\":\"A\"},{\"value\":\"b\",\"name\":\"B\"}]}]}");

            AcpModeSet set = AcpSession.ReadModes(payload);

            Assert.AreEqual("agent_mode", set.ConfigId);
            Assert.IsTrue(set.HasV1Modes);
            Assert.AreEqual("b", set.CurrentModeId);
            Assert.AreEqual(2, set.Modes.Count);
        }

        [TestMethod]
        public void GroupedModeOptionsAreFlattened()
        {
            JObject payload = JObject.Parse(
                "{\"configOptions\":[{\"id\":\"mode\",\"category\":\"mode\",\"currentValue\":\"x\",\"options\":[" +
                "{\"group\":\"g1\",\"name\":\"Built-in\",\"options\":[{\"value\":\"x\",\"name\":\"X\"}]}," +
                "{\"group\":\"g2\",\"name\":\"Custom\",\"options\":[{\"value\":\"y\",\"name\":\"Y\"}]}]}]}");

            AcpModeSet set = AcpSession.ReadModes(payload);

            Assert.AreEqual(2, set.Modes.Count);
            Assert.AreEqual("y", set.Modes[1].Id);
        }

        [TestMethod]
        public void PayloadWithoutModesLeavesTheListAlone()
        {
            Assert.IsNull(AcpSession.ReadModes(JObject.Parse(
                "{\"configOptions\":[{\"id\":\"model\",\"category\":\"model\",\"options\":[]}]}")));
            Assert.IsNull(AcpSession.ReadModes(null));
        }
    }
}
