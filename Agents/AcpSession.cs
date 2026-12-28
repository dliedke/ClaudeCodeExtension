/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Agent session over ACP (Agent Client Protocol) — covers OpenCode, Devin and Reasonix
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClaudeCodeVS.Agents
{
    /// <summary>
    /// Drives an ACP agent: JSON-RPC 2.0 messages, one per line, over the child process's stdio.
    /// <para>
    /// One adapter serves every ACP CLI — <c>opencode acp</c>, <c>devin acp</c>, <c>reasonix acp</c>
    /// all speak the same protocol, verified live against each of them.
    /// </para>
    /// <para>
    /// Shapes confirmed on the wire (Devin 0.0.0-dev, Reasonix 0.53.2, OpenCode 1.17.18):
    /// <list type="bullet">
    /// <item><c>initialize</c> → <c>{protocolVersion, agentCapabilities, agentInfo, authMethods}</c></item>
    /// <item><c>session/new</c> → <c>{sessionId, modes?, configOptions?}</c></item>
    /// <item><c>session/prompt</c> → notifications, then a <b>response</b> carrying
    /// <c>{stopReason, usage?}</c>. The response — not any notification — is what ends a turn.</item>
    /// <item><c>session/update</c> notifications discriminated by <c>update.sessionUpdate</c>:
    /// <c>agent_message_chunk</c>, <c>agent_thought_chunk</c>, <c>tool_call</c>,
    /// <c>tool_call_update</c>, <c>usage_update</c>, plus inventory chatter this adapter ignores.</item>
    /// </list>
    /// </para>
    /// </summary>
    public class AcpSession : IAgentSession
    {
        private readonly AcpSessionOptions _options;
        private readonly ConcurrentDictionary<long, TaskCompletionSource<JToken>> _pending
            = new ConcurrentDictionary<long, TaskCompletionSource<JToken>>();
        private readonly ConcurrentDictionary<string, AgentPermissionRequest> _openPermissions
            = new ConcurrentDictionary<string, AgentPermissionRequest>();
        private readonly ConcurrentDictionary<string, string> _toolNames
            = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        private JsonLineProcessHost _host;

        /// <summary>
        /// Last few stderr lines from the running agent. These CLIs explain themselves there — an
        /// expired login, a bad flag, a crash — and the raw "closed its input pipe" IOException the
        /// write throws says nothing about why the process went away. Same trick, and the same caps,
        /// as <c>OneShotResumeSession</c>.
        /// </summary>
        private readonly Queue<string> _stderrTail = new Queue<string>();
        private const int StderrTailLines = 8;
        private const int StderrExcerptLength = 800;

        /// <summary>The agent's model picker from <c>session/new</c>, kept so the model can also be
        /// switched later without restarting the agent.</summary>
        private JToken _modelOption;

        /// <summary>
        /// Devin's reasoning-effort picker from <c>session/new</c> (id/category <c>thought_level</c>),
        /// kept alongside <see cref="_modelOption"/> for the same reason — see
        /// <see cref="TrySplitModelAndEffort"/> for why it exists at all.
        /// </summary>
        private JToken _thoughtLevelOption;

        /// <summary>
        /// The session modes the agent offers (OpenCode lists its primary agents here), the one in
        /// use, and whether they came from the v1 <c>modes</c> field (switched with
        /// <c>session/set_mode</c>) or from a v2 <c>configOptions</c> entry (switched with
        /// <c>session/set_config_option</c>, id in <see cref="_modeConfigId"/>). Replaced as a whole
        /// under <see cref="_modeLock"/>: the reader thread updates them from notifications while the
        /// UI thread reads them.
        /// </summary>
        private readonly object _modeLock = new object();
        private IReadOnlyList<AcpModeOption> _modes = new AcpModeOption[0];
        private string _currentModeId = string.Empty;
        private string _modeConfigId;
        private bool _hasV1Modes;

        private long _nextRequestId;

        /// <summary>
        /// How many <c>session/prompt</c> requests are outstanding, not a plain on/off flag: this agent
        /// accepts a second prompt while the first turn is still running and treats it as steering for
        /// the work in flight. See <see cref="SendAsync"/>.
        /// </summary>
        private int _inFlightPrompts;

        /// <summary>Prompts sent so far; a suggestion that arrives after a newer prompt is dropped.</summary>
        private long _promptGeneration;
        private volatile bool _disposed;

        /// <summary>Qwen Code's own notification carrying a suggestion for the next prompt.</summary>
        internal const string QwenSuggestionMethod = "qwen/notify/session/prompt-suggestion";

        /// <summary>Grok's request for one. ACP puts "_" in front of extension methods on the wire.</summary>
        internal const string GrokSuggestionMethod = "_x.ai/suggestPrompt";

        /// <summary>Grok itself gives up after 45 s.</summary>
        private static readonly TimeSpan SuggestionTimeout = TimeSpan.FromSeconds(50);

        public AcpSession(AcpSessionOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public string SessionId { get; private set; } = string.Empty;

        /// <summary>Only ever set from what the agent reported, so it is confirmed by construction.</summary>
        public string ResumableSessionId { get { return SessionId; } }

        public string Model { get; private set; } = string.Empty;

        public bool SupportsInterrupt
        {
            get { return true; }
        }

        public bool SupportsStreaming
        {
            get { return true; }
        }

        public bool IsBusy
        {
            get { return Volatile.Read(ref _inFlightPrompts) > 0; }
        }

        public event EventHandler<AgentEvent> Received;

        #region Lifecycle

        /// <summary>
        /// Answers a CLI's first-ever-run console prompt before the real handshake starts.
        /// <para>
        /// Launches a disposable copy of the same command, writes "n\n" to its stdin the instant it is
        /// up, then kills it after a short grace period. When the prompt exists this answers it and the
        /// CLI persists the choice to its own config, so the real session started right after never
        /// sees it again; when the prompt does not exist (already answered on a prior run) the extra
        /// "n\n" lands on an already-running ACP server's stdin as one malformed JSON-RPC line, which
        /// every one of these CLIs already tolerates — this adapter does the same for lines it cannot
        /// parse (see <see cref="OnLineReceived"/>). The grace period is spent either way: an
        /// already-answered CLI just becomes a live ACP server we throw away instead of exiting on its
        /// own, since <c>acp</c> mode never exits by itself.
        /// </para>
        /// </summary>
        private static async Task PrimeFirstRunPromptAsync(JsonLineProcessOptions hostOptions,
            Action<string> log, CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = hostOptions.FileName,
                Arguments = hostOptions.Arguments,
                WorkingDirectory = hostOptions.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };

            foreach (KeyValuePair<string, string> pair in hostOptions.EnvironmentOverrides)
            {
                startInfo.EnvironmentVariables[pair.Key] = pair.Value;
            }

            Process process = null;
            try
            {
                process = Process.Start(startInfo);
                if (process == null)
                {
                    log?.Invoke("priming: Process.Start returned null");
                    return;
                }

                // Drained so the child never blocks on a full pipe buffer while it is alive. stderr is
                // kept rather than discarded: if the primer cannot even launch (a broken shim, a bad
                // PATH), its complaint here is the same one the real session is about to hit.
                process.StandardOutput.BaseStream.CopyToAsync(Stream.Null).Forget();
                Task<string> primerStderr = process.StandardError.ReadToEndAsync();

                using (var stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)))
                {
                    await stdin.WriteAsync("n\n").ConfigureAwait(false);
                    await stdin.FlushAsync().ConfigureAwait(false);
                }

                await Task.WhenAny(
                    WaitForExitAsync(process),
                    Task.Delay(1500, cancellationToken)).ConfigureAwait(false);

                if (process.HasExited && log != null)
                {
                    // The primer answering and leaving is the normal path once the prompt has been
                    // answered before; a *non-zero* code here means the command itself is broken, which
                    // is the same wall the real session is about to hit. The read is already finished
                    // (the pipe closed with the process), but it is awaited with a cap rather than
                    // blocked on, so a stuck grandchild holding the handle cannot hang the launch.
                    string stderr = string.Empty;
                    if (await Task.WhenAny(primerStderr, Task.Delay(250)).ConfigureAwait(false) == primerStderr)
                    {
                        stderr = await primerStderr.ConfigureAwait(false);
                    }

                    log($"priming: exited on its own, code={process.ExitCode}" +
                        (string.IsNullOrWhiteSpace(stderr) ? "" : ", stderr=" + Truncate(stderr.Trim(), 400)));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ACP: first-run prompt priming failed: {ex.Message}");
                log?.Invoke($"priming: failed: {ex.Message}");
            }
            finally
            {
                if (process != null)
                {
                    try
                    {
                        if (!process.HasExited)
                        {
                            // Still up after the grace period: the prompt was not there to answer, so
                            // this is a live ACP server we never wanted. Expected on most launches.
                            ProcessTree.Kill(process.Id);

                            // Kill() only requests termination — the OS can take a moment to actually
                            // tear the process down and release whatever it was holding. Wait for the
                            // primer to actually be gone before handing back.
                            bool gone = await Task.WhenAny(WaitForExitAsync(process), Task.Delay(2000))
                                .ConfigureAwait(false) != null && process.HasExited;

                            log?.Invoke($"priming: killed after the grace period, confirmedGone={gone}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"ACP: could not kill priming process: {ex.Message}");
                    }

                    process.Dispose();
                }

                // A short unconditional grace period before the real session starts. Note the Kill()
                // wait above only runs when the primer had to be killed, and once the first-run prompt
                // has already been answered the primer instead exits on its own in ~170ms — so without
                // this there is no wait at all on the common path.
                // Honest scope: this was added on the theory that the real session was racing the
                // primer's teardown for a workspace-scoped lock, and **that theory was refuted** —
                // driving this exact adapter outside Visual Studio starts Reasonix reliably with no
                // delay whatsoever, with the primer, and even with a second Reasonix already running on
                // the same workspace. It is kept only as cheap insurance for the OS-teardown window,
                // not as the fix for anything measured.
                try
                {
                    await Task.Delay(400, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The caller gave up on the whole native-mode launch — nothing left to wait for.
                }
            }
        }

        private static Task WaitForExitAsync(Process process)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.EnableRaisingEvents = true;
            process.Exited += (s, e) => tcs.TrySetResult(true);
            if (process.HasExited) tcs.TrySetResult(true);
            return tcs.Task;
        }

        public async Task StartAsync(string workingDirectory, CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AcpSession));

            var hostOptions = new JsonLineProcessOptions
            {
                FileName = AcpCommandBuilder.GetFileName(_options),
                Arguments = AcpCommandBuilder.GetArguments(_options),
                WorkingDirectory = workingDirectory ?? string.Empty
            };

            foreach (KeyValuePair<string, string> pair in _options.EnvironmentOverrides)
            {
                hostOptions.EnvironmentOverrides[pair.Key] = pair.Value;
            }

            Log($"launching: file='{hostOptions.FileName}' args='{hostOptions.Arguments}' " +
                $"cwd='{hostOptions.WorkingDirectory}' priming={_options.AnswerFirstRunPromptWithNo}");

            if (_options.AnswerFirstRunPromptWithNo)
            {
                await PrimeFirstRunPromptAsync(hostOptions, _options.DiagnosticLog == null
                    ? (Action<string>)null
                    : Log, cancellationToken);
            }

            _host = new JsonLineProcessHost(hostOptions);
            _host.LineReceived += OnLineReceived;
            _host.ErrorLineReceived += OnErrorLineReceived;
            _host.Exited += OnHostExited;

            await _host.StartAsync(cancellationToken);
            Log($"process started: pid={_host.ProcessId}");

            JToken init;
            try
            {
                init = await RequestAsync("initialize", new JObject
                {
                    ["protocolVersion"] = 1,
                    ["clientCapabilities"] = new JObject
                    {
                        // Declared false on purpose: the agent then reads and writes files itself instead
                        // of asking us to, which keeps this adapter free of file-system duties.
                        ["fs"] = new JObject { ["readTextFile"] = false, ["writeTextFile"] = false }
                    }
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                // The handshake is where a CLI that cannot run at all shows up, and the IOException the
                // write throws ("closed its input pipe") names none of the reasons why. Give the stderr
                // tail and the exit code, which is what actually identifies the failure. The drain wait
                // matters: the write fails the instant the pipe breaks, which is *before* the stderr
                // pump has surfaced the dying process's last words.
                await _host.WaitForOutputDrainAsync(1000);

                throw new InvalidOperationException(DescribeStartFailure(ex), ex);
            }

            string agentName = init?["agentInfo"]?["title"]?.ToString();
            if (string.IsNullOrEmpty(agentName))
            {
                agentName = init?["agentInfo"]?["name"]?.ToString() ?? _options.DisplayName;
            }
            string agentVersion = init?["agentInfo"]?["version"]?.ToString() ?? string.Empty;
            Model = string.IsNullOrEmpty(agentVersion) ? agentName : agentName + " " + agentVersion;

            var sessionParams = new JObject
            {
                ["cwd"] = workingDirectory ?? string.Empty,
                ["mcpServers"] = new JArray()
            };

            JToken session = null;
            if (!string.IsNullOrEmpty(_options.ResumeSessionId))
            {
                var loadParams = (JObject)sessionParams.DeepClone();
                loadParams["sessionId"] = _options.ResumeSessionId;

                try
                {
                    // The agent streams the entire prior conversation back as ordinary session/update
                    // notifications while this request is outstanding — the same live event pipeline a
                    // running turn uses — so a caller that already wired up Received before StartAsync
                    // sees the replay land in the chat with no separate transcript-reading step needed.
                    session = await RequestAsync("session/load", loadParams, cancellationToken);
                    SessionId = _options.ResumeSessionId;
                    WasResumedFromLoad = true;
                }
                catch (Exception ex)
                {
                    // Older agent build, or the stored session is gone: fall back to a fresh session
                    // rather than failing the whole launch over a resume that can't be honored.
                    Log($"session/load failed, starting a new session instead: {ex.Message}");
                    session = null;
                }
            }

            if (session == null)
            {
                session = await RequestAsync("session/new", sessionParams, cancellationToken);
                SessionId = session?["sessionId"]?.ToString() ?? string.Empty;

                if (string.IsNullOrEmpty(SessionId))
                {
                    throw new InvalidOperationException($"{_options.DisplayName} did not return a session id.");
                }
            }

            await TrySetModeAsync(session, cancellationToken);
            await TrySetModelAsync(session, cancellationToken);

            Raise(AgentEvent.SessionStarted(SessionId, Model, ReadCommandNames(session), null));
        }

        /// <summary>
        /// True once <see cref="StartAsync"/> resumed via <c>session/load</c> rather than starting a
        /// fresh session — the caller uses this to know the conversation was already replayed through
        /// the live event pipeline and must not also render a separately-read transcript on top of it.
        /// </summary>
        public bool WasResumedFromLoad { get; private set; }

        /// <summary>
        /// Selects the configured session mode, when the agent offers one by that id.
        /// <para>
        /// Modes — not the permission channel — are how these agents actually gate edits: Devin
        /// defaults to <c>accept-edits</c> and in <c>ask</c> mode simply refuses to write rather than
        /// asking. A failure here is never fatal; the agent keeps its own default.
        /// </para>
        /// </summary>
        private async Task TrySetModeAsync(JToken session, CancellationToken cancellationToken)
        {
            UpdateModes(session);

            if (string.IsNullOrWhiteSpace(_options.ModeId))
            {
                return;
            }

            IReadOnlyList<AcpModeOption> modes = AvailableModes;
            if (modes.Count > 0 && !modes.Any(m => string.Equals(m.Id, _options.ModeId, StringComparison.OrdinalIgnoreCase)))
            {
                Debug.WriteLine($"ACP: {_options.DisplayName} does not offer mode '{_options.ModeId}'; keeping its default.");
                return;
            }

            await ApplyModeAsync(_options.ModeId, cancellationToken);
        }

        /// <summary>The session modes the agent offers — OpenCode's primary agents — or an empty list.</summary>
        public IReadOnlyList<AcpModeOption> AvailableModes
        {
            get { lock (_modeLock) { return _modes; } }
        }

        /// <summary>Id of the session mode in use, or empty when the agent reports none.</summary>
        public string CurrentModeId
        {
            get { lock (_modeLock) { return _currentModeId; } }
        }

        /// <summary>
        /// Switches the running session to another of <see cref="AvailableModes"/>. Returns false when
        /// the agent does not offer that mode or refuses the switch.
        /// </summary>
        public async Task<bool> SetModeAsync(string modeId, CancellationToken cancellationToken)
        {
            if (_disposed || _host == null || string.IsNullOrEmpty(SessionId) || string.IsNullOrWhiteSpace(modeId))
            {
                return false;
            }

            if (!AvailableModes.Any(m => string.Equals(m.Id, modeId, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            return await ApplyModeAsync(modeId, cancellationToken);
        }

        /// <summary>
        /// Sends the mode switch the way the agent published its modes: <c>session/set_mode</c> whenever
        /// it sent the v1 <c>modes</c> field (keeps Devin and Qwen Code on the call they always got),
        /// otherwise the v2 <c>session/set_config_option</c> on its mode option. OpenCode 2.2.5 only
        /// publishes the latter, although it still answers <c>set_mode</c> too (measured).
        /// </summary>
        private async Task<bool> ApplyModeAsync(string modeId, CancellationToken cancellationToken)
        {
            string configId;
            bool hasV1Modes;
            lock (_modeLock)
            {
                configId = _modeConfigId;
                hasV1Modes = _hasV1Modes;
            }

            try
            {
                if (configId != null && !hasV1Modes)
                {
                    JToken result = await RequestAsync("session/set_config_option", new JObject
                    {
                        ["sessionId"] = SessionId,
                        ["configId"] = configId,
                        ["value"] = modeId
                    }, cancellationToken);

                    // The answer carries the whole updated option list; when it does not, the switch
                    // was accepted all the same.
                    if (result?["configOptions"] is JArray)
                    {
                        UpdateModes(result);
                    }
                    else
                    {
                        lock (_modeLock) { _currentModeId = modeId; }
                    }
                }
                else
                {
                    await RequestAsync("session/set_mode", new JObject
                    {
                        ["sessionId"] = SessionId,
                        ["modeId"] = modeId
                    }, cancellationToken);

                    lock (_modeLock) { _currentModeId = modeId; }
                }

                Log($"mode set to '{modeId}'");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ACP: could not set mode '{modeId}': {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Refreshes the mode list from a <c>session/new</c> / <c>session/load</c> result or a
        /// <c>config_option_update</c> notification. A payload that carries no modes leaves the current
        /// list alone, since notifications about other options must not wipe it.
        /// </summary>
        private void UpdateModes(JToken payload)
        {
            AcpModeSet set = ReadModes(payload);
            if (set == null) return;

            lock (_modeLock)
            {
                _modes = set.Modes;
                _currentModeId = set.CurrentModeId;
                _modeConfigId = set.ConfigId;

                // Sticky: a later config_option_update never repeats the v1 field, and the agent that
                // published it still expects set_mode.
                _hasV1Modes |= set.HasV1Modes;
            }
        }

        /// <summary>
        /// Reads the session modes out of a payload carrying <c>configOptions</c> and/or <c>modes</c>.
        /// The v2 mode option (id or category <c>mode</c>) wins when both are present, as the ACP spec
        /// asks of clients; the v1 <c>modes.availableModes</c> list is the fallback. Grouped option
        /// lists are flattened. Returns null when the payload has no modes at all.
        /// </summary>
        internal static AcpModeSet ReadModes(JToken payload)
        {
            if (payload == null || payload.Type != JTokenType.Object) return null;

            JToken v1 = payload["modes"];
            bool hasV1 = v1 is JObject;

            JToken option = FindConfigOption(payload["configOptions"], "mode");
            if (option != null)
            {
                var modes = new List<AcpModeOption>();
                CollectModeOptions(option["options"] as JArray, modes);

                return new AcpModeSet
                {
                    Modes = modes,
                    CurrentModeId = option["currentValue"]?.ToString() ?? string.Empty,
                    ConfigId = option["id"]?.ToString() ?? "mode",
                    HasV1Modes = hasV1
                };
            }

            if (hasV1)
            {
                var modes = new List<AcpModeOption>();
                var available = v1["availableModes"] as JArray;
                if (available != null)
                {
                    foreach (JToken mode in available)
                    {
                        string id = mode?["id"]?.ToString();
                        if (string.IsNullOrEmpty(id)) continue;
                        modes.Add(new AcpModeOption(id, mode["name"]?.ToString(), mode["description"]?.ToString()));
                    }
                }

                return new AcpModeSet
                {
                    Modes = modes,
                    CurrentModeId = v1["currentModeId"]?.ToString() ?? string.Empty,
                    ConfigId = null,
                    HasV1Modes = true
                };
            }

            return null;
        }

        private static void CollectModeOptions(JArray options, List<AcpModeOption> into)
        {
            if (options == null) return;

            foreach (JToken entry in options)
            {
                // A group ({group, name, options: [...]}) rather than a value.
                if (entry?["options"] is JArray nested)
                {
                    CollectModeOptions(nested, into);
                    continue;
                }

                string value = entry?["value"]?.ToString();
                if (string.IsNullOrEmpty(value)) continue;

                into.Add(new AcpModeOption(value, entry["name"]?.ToString(), entry["description"]?.ToString()));
            }
        }

        /// <summary>
        /// Applies the configured model to the fresh session.
        /// <para>
        /// The model is not a launch flag here: the agent publishes a <c>model</c> entry in the
        /// <c>configOptions</c> of <c>session/new</c> that is changed with
        /// <c>session/set_config_option</c>. Without this the picked model was only ever a caption —
        /// every native Devin turn ran on the CLI's default. (<c>devin acp</c> has since grown a
        /// <c>--model</c> flag, but the config option is what also switches a running session.)
        /// </para>
        /// </summary>
        private async Task TrySetModelAsync(JToken session, CancellationToken cancellationToken)
        {
            _modelOption = FindModelOption(session?["configOptions"]);
            _thoughtLevelOption = FindConfigOption(session?["configOptions"], "thought_level");

            if (string.IsNullOrWhiteSpace(_options.ModelName))
            {
                return;
            }

            if (_modelOption == null)
            {
                // Nothing failed to load here — the agent simply has no model concept over ACP, so
                // there is no picked model to honor and no reason to refuse the launch.
                Debug.WriteLine($"ACP: {_options.DisplayName} offers no model picker; keeping its default.");
                return;
            }

            if (!await ApplyModelAsync(_options.ModelName, cancellationToken))
            {
                // Fatal on purpose (issue #151 round 11). This used to print a notice into the chat and
                // carry on, which meant the composer kept showing the model the user picked while every
                // answer came from the agent's default one — a silent, invisible substitution. The
                // caller turns this into a rollback to the embedded terminal, where the model menu is
                // reachable and the CLI prints its own list of what it does accept.
                throw new AgentModelUnavailableException(_options.DisplayName, _options.ModelName,
                    $"{_options.DisplayName} does not offer the model \"{_options.ModelName}\".");
            }
        }

        /// <summary>
        /// Switches the model of the running session. Returns false when the agent has no model picker
        /// or does not list this model, so the caller can fall back to restarting the agent.
        /// </summary>
        public async Task<bool> SetModelAsync(string model, CancellationToken cancellationToken)
        {
            if (_disposed || _host == null || string.IsNullOrEmpty(SessionId) || _modelOption == null)
            {
                return false;
            }

            return await ApplyModelAsync(model, cancellationToken);
        }

        private async Task<bool> ApplyModelAsync(string model, CancellationToken cancellationToken)
        {
            string value = ResolveModelValue(_modelOption, model);
            string effortValue = string.Empty;

            if (string.IsNullOrEmpty(value))
            {
                // Devin's model catalog (`devin models list`) enumerates one model_uid per
                // family+effort combination ("claude-sonnet-5-high"), but the ACP model picker
                // publishes only one representative id per family ("claude-sonnet-5-medium") and
                // exposes the effort as the separate "thought_level" config option instead — despite
                // both being described as the same list. A pick with a recognized effort suffix is
                // split into its family and effort and each half is resolved against its own picker
                // (the family still matches by name: "claude-sonnet-5" normalizes the same whether it
                // comes from the slug or from the picker's "Claude Sonnet 5" display name).
                string family, effort;
                if (TrySplitModelAndEffort(model, out family, out effort))
                {
                    value = ResolveModelValue(_modelOption, family);
                    if (!string.IsNullOrEmpty(value) && _thoughtLevelOption != null)
                    {
                        effortValue = ResolveModelValue(_thoughtLevelOption, effort);
                    }
                }
            }

            if (string.IsNullOrEmpty(value))
            {
                Debug.WriteLine($"ACP: {_options.DisplayName} does not offer model '{model}'.");
                return false;
            }

            try
            {
                await RequestAsync("session/set_config_option", new JObject
                {
                    ["sessionId"] = SessionId,
                    ["configId"] = _modelOption["id"]?.ToString() ?? "model",
                    ["value"] = value
                }, cancellationToken);

                if (!string.IsNullOrEmpty(effortValue))
                {
                    await RequestAsync("session/set_config_option", new JObject
                    {
                        ["sessionId"] = SessionId,
                        ["configId"] = _thoughtLevelOption["id"]?.ToString() ?? "thought_level",
                        ["value"] = effortValue
                    }, cancellationToken);
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ACP: could not set model '{model}': {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Recognized effort suffixes in a Devin <c>model_uid</c>. Matched against the whole last
        /// dash-separated segment rather than as a substring, so "high" can never shadow "xhigh".
        /// </summary>
        private static readonly string[] ThoughtLevelEffortSuffixes = { "low", "medium", "high", "xhigh", "max" };

        /// <summary>
        /// Splits a Devin <c>model_uid</c> like "claude-sonnet-5-high" into its family
        /// ("claude-sonnet-5") and effort ("high") when the last dash-separated segment is one of
        /// <see cref="ThoughtLevelEffortSuffixes"/>. Returns false for ids with no such suffix
        /// ("adaptive", "swe-1-6", "MODEL_PRIVATE_11") — those are matched directly or not at all.
        /// </summary>
        private static bool TrySplitModelAndEffort(string model, out string family, out string effort)
        {
            family = model;
            effort = string.Empty;

            if (string.IsNullOrEmpty(model)) return false;

            int dashIndex = model.LastIndexOf('-');
            if (dashIndex <= 0 || dashIndex == model.Length - 1) return false;

            string lastSegment = model.Substring(dashIndex + 1);
            foreach (string suffix in ThoughtLevelEffortSuffixes)
            {
                if (string.Equals(lastSegment, suffix, StringComparison.OrdinalIgnoreCase))
                {
                    family = model.Substring(0, dashIndex);
                    effort = suffix;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The model picker out of a <c>configOptions</c> array, or null when the agent publishes none.
        /// Matched on the id first and the category second — Devin and OpenCode both publish one;
        /// Reasonix publishes neither and takes its model as a launch flag instead.
        /// </summary>
        public static JToken FindModelOption(JToken configOptions)
        {
            return FindConfigOption(configOptions, "model");
        }

        /// <summary>
        /// A <c>configOptions</c> entry matched by id first, category second — the same rule
        /// <see cref="FindModelOption"/> always used, generalized so <c>thought_level</c> (Devin's
        /// separate reasoning-effort picker) can be looked up the same way.
        /// </summary>
        public static JToken FindConfigOption(JToken configOptions, string idOrCategory)
        {
            var options = configOptions as JArray;
            if (options == null) return null;

            foreach (JToken option in options)
            {
                if (string.Equals(option?["id"]?.ToString(), idOrCategory, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(option?["category"]?.ToString(), idOrCategory, StringComparison.OrdinalIgnoreCase))
                {
                    return option;
                }
            }

            return null;
        }

        /// <summary>
        /// Turns a configured model into the value the agent expects, or empty when it lists no such
        /// model. Both the id and the display name are accepted, and everything that is not a letter or
        /// a digit is ignored while comparing, so the "Claude Opus 4.8 High" stored by the model menu
        /// matches the "claude-opus-4-8-high" the protocol wants.
        /// </summary>
        public static string ResolveModelValue(JToken modelOption, string model)
        {
            if (modelOption == null || string.IsNullOrWhiteSpace(model)) return string.Empty;

            string wanted = NormalizeModelKey(model);
            var candidates = modelOption["options"] as JArray;
            if (candidates == null) return string.Empty;

            foreach (JToken candidate in candidates)
            {
                string value = candidate?["value"]?.ToString();
                if (string.IsNullOrEmpty(value)) continue;

                if (NormalizeModelKey(value) == wanted ||
                    NormalizeModelKey(candidate["name"]?.ToString()) == wanted)
                {
                    return value;
                }
            }

            return string.Empty;
        }

        private static string NormalizeModelKey(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            var builder = new System.Text.StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            }

            return builder.ToString();
        }

        /// <summary>
        /// Sends one turn — or steers the turn already in flight.
        /// <para>
        /// A second <c>session/prompt</c> issued while the first is still outstanding is accepted by the
        /// agent and injected into the running turn: it stops what it is doing and follows the new
        /// instruction, rather than rejecting the request or holding it until the turn ends. That is why
        /// the follow-up is handed straight over instead of being queued locally.
        /// </para>
        /// <para>
        /// The agent resolves *every* outstanding prompt request with the same end-of-turn result, so a
        /// per-request <c>TurnCompleted</c> would print one turn footer per steering message. Only the
        /// call that takes <see cref="_inFlightPrompts"/> back to zero completes the turn for the UI.
        /// </para>
        /// </summary>
        public async Task SendAsync(string text, CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AcpSession));
            if (_host == null || string.IsNullOrEmpty(SessionId))
            {
                throw new InvalidOperationException("The ACP session is not started.");
            }
            if (string.IsNullOrWhiteSpace(text)) return;

            Interlocked.Increment(ref _inFlightPrompts);
            Interlocked.Increment(ref _promptGeneration);

            JToken result = null;
            ExceptionDispatchInfo failure = null;

            try
            {
                result = await RequestAsync("session/prompt", new JObject
                {
                    ["sessionId"] = SessionId,
                    ["prompt"] = new JArray(new JObject { ["type"] = "text", ["text"] = text })
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            // Decremented exactly once, on both paths, before anything that can throw on its own —
            // a counter left above zero would leave the session permanently reading as busy.
            bool lastPrompt = Interlocked.Decrement(ref _inFlightPrompts) == 0;

            if (failure != null)
            {
                Raise(AgentEvent.SessionError($"The turn failed: {failure.SourceException.Message}"));

                if (lastPrompt)
                {
                    Raise(AgentEvent.TurnCompleted(null, null, false));
                }

                failure.Throw();
            }

            if (lastPrompt)
            {
                CompleteTurn(result);
            }
        }

        private void CompleteTurn(JToken result)
        {
            string stopReason = result?["stopReason"]?.ToString() ?? string.Empty;

            AgentUsage usage = null;
            JToken usageToken = result?["usage"];
            if (usageToken != null)
            {
                usage = new AgentUsage
                {
                    InputTokens = ReadInt(usageToken["inputTokens"]),
                    OutputTokens = ReadInt(usageToken["outputTokens"]),
                    CacheReadTokens = ReadInt(usageToken["cachedReadTokens"])
                };
            }

            bool cancelled = string.Equals(stopReason, "cancelled", StringComparison.OrdinalIgnoreCase);

            // "refusal" and "max_tokens" are ordinary endings the user needs to see; without this
            // line the answer would just stop mid-sentence with no explanation.
            if (string.Equals(stopReason, "error", StringComparison.OrdinalIgnoreCase))
            {
                Raise(AgentEvent.SessionError("The agent ended the turn with an error."));
            }
            else if (string.Equals(stopReason, "max_tokens", StringComparison.OrdinalIgnoreCase))
            {
                Raise(AgentEvent.SessionError("The answer was cut short by the model's output limit."));
            }
            else if (string.Equals(stopReason, "refusal", StringComparison.OrdinalIgnoreCase))
            {
                Raise(AgentEvent.SessionError("The agent refused to complete this request."));
            }

            Raise(AgentEvent.TurnCompleted(usage, null, cancelled));

            if (string.Equals(stopReason, "end_turn", StringComparison.OrdinalIgnoreCase) &&
                _options.RequestPromptSuggestion?.Invoke() == true)
            {
                RequestPromptSuggestionAsync(Interlocked.Read(ref _promptGeneration)).Forget();
            }
        }

        /// <summary>
        /// Asks Grok what the user is likely to type next. Best effort: an agent that does not know the
        /// request, an error or a timeout only means there is no suggestion.
        /// </summary>
        private async Task RequestPromptSuggestionAsync(long generation)
        {
            try
            {
                using (var timeout = new CancellationTokenSource(SuggestionTimeout))
                {
                    JToken result = await RequestAsync(GrokSuggestionMethod, new JObject
                    {
                        ["sessionId"] = SessionId,
                        ["generation"] = generation
                    }, timeout.Token).ConfigureAwait(false);

                    string suggestion = ReadSuggestion(result?["result"] as JObject ?? result as JObject);
                    if (suggestion.Length > 0 && !_disposed && Interlocked.Read(ref _promptGeneration) == generation)
                    {
                        Raise(AgentEvent.PromptSuggested(suggestion));
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ACP: no prompt suggestion: {ex.Message}");
            }
        }

        /// <summary>
        /// The <c>suggestion</c> text of a payload, or the first of <c>suggestions</c> (Qwen Code sends a
        /// list instead when it is configured for more than one). Empty when there is none.
        /// </summary>
        internal static string ReadSuggestion(JObject payload)
        {
            string text = payload?["suggestion"]?.Type == JTokenType.String ? (string)payload["suggestion"] : null;

            if (string.IsNullOrWhiteSpace(text) && payload?["suggestions"] is JArray list && list.Count > 0 &&
                list[0].Type == JTokenType.String)
            {
                text = (string)list[0];
            }

            return text?.Trim() ?? string.Empty;
        }

        public async Task InterruptAsync(CancellationToken cancellationToken)
        {
            if (_host == null || !_host.IsRunning || string.IsNullOrEmpty(SessionId))
            {
                return;
            }

            // session/cancel is a notification: the pending session/prompt request is what returns,
            // with stopReason "cancelled". Nothing is awaited here.
            await NotifyAsync("session/cancel", new JObject { ["sessionId"] = SessionId }, cancellationToken);
        }

        #endregion

        #region JSON-RPC plumbing

        private async Task<JToken> RequestAsync(string method, JObject parameters, CancellationToken cancellationToken)
        {
            long id = Interlocked.Increment(ref _nextRequestId);
            var completion = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = completion;

            var message = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters ?? new JObject()
            };

            try
            {
                await _host.WriteLineAsync(message.ToString(Formatting.None), cancellationToken);
            }
            catch
            {
                _pending.TryRemove(id, out _);
                throw;
            }

            // A turn can legitimately run for many minutes, so there is no timeout here. The session
            // is unblocked instead by the process exiting, which faults every pending request.
            using (cancellationToken.Register(() => completion.TrySetCanceled()))
            {
                return await completion.Task;
            }
        }

        private Task NotifyAsync(string method, JObject parameters, CancellationToken cancellationToken)
        {
            var message = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters ?? new JObject()
            };

            return _host.WriteLineAsync(message.ToString(Formatting.None), cancellationToken);
        }

        private void OnLineReceived(object sender, string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;

            JObject message;
            try
            {
                message = JObject.Parse(line);
            }
            catch (Exception ex)
            {
                // Some CLIs print a startup banner on stdout before the first JSON-RPC frame.
                // Dropping the line is right: one stray banner must not end the session.
                Debug.WriteLine($"ACP: ignoring non-JSON output ({ex.Message}): {Truncate(line, 200)}");
                return;
            }

            try
            {
                DispatchMessage(message);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ACP: failed to handle message: {ex}");
            }
        }

        private void DispatchMessage(JObject message)
        {
            string method = message["method"]?.ToString();
            JToken idToken = message["id"];

            if (!string.IsNullOrEmpty(method))
            {
                if (idToken == null || idToken.Type == JTokenType.Null)
                {
                    HandleNotification(method, message["params"]);
                }
                else
                {
                    HandleServerRequest(method, idToken, message["params"]);
                }
                return;
            }

            // Response to one of our requests.
            if (idToken == null) return;

            long id;
            if (!long.TryParse(idToken.ToString(), out id)) return;

            TaskCompletionSource<JToken> completion;
            if (!_pending.TryRemove(id, out completion)) return;

            JToken error = message["error"];
            if (error != null && error.Type != JTokenType.Null)
            {
                string errorMessage = error["message"]?.ToString() ?? error.ToString(Formatting.None);
                completion.TrySetException(new InvalidOperationException(errorMessage));
            }
            else
            {
                completion.TrySetResult(message["result"]);
            }
        }

        private void HandleNotification(string method, JToken parameters)
        {
            if (string.Equals(method?.TrimStart('_'), QwenSuggestionMethod, StringComparison.Ordinal))
            {
                string suggestion = ReadSuggestion(parameters as JObject);
                if (suggestion.Length > 0 && !IsBusy &&
                    string.Equals(parameters["sessionId"]?.ToString(), SessionId, StringComparison.Ordinal))
                {
                    Raise(AgentEvent.PromptSuggested(suggestion));
                }
                return;
            }

            if (!string.Equals(method, "session/update", StringComparison.Ordinal))
            {
                return;
            }

            JToken update = parameters?["update"];
            string kind = update?["sessionUpdate"]?.ToString();
            if (string.IsNullOrEmpty(kind)) return;

            switch (kind)
            {
                case "agent_message_chunk":
                    Raise(AgentEvent.AssistantText(ReadContentText(update["content"])));
                    break;

                case "agent_thought_chunk":
                    Raise(AgentEvent.Thinking(ReadContentText(update["content"])));
                    break;

                case "tool_call":
                    HandleToolCall(update);
                    break;

                case "tool_call_update":
                    HandleToolCallUpdate(update);
                    break;

                case "current_mode_update":
                    // The agent switched modes on its own (v1); keeps the composer's caption honest.
                    string modeId = update["currentModeId"]?.ToString();
                    if (!string.IsNullOrEmpty(modeId))
                    {
                        lock (_modeLock) { _currentModeId = modeId; }
                    }
                    break;

                case "config_option_update":
                    UpdateModes(update);
                    break;

                default:
                    // plan / available_commands_update / usage_update and vendor extensions:
                    // inventory chatter with no place in the transcript.
                    break;
            }
        }

        private void HandleToolCall(JToken update)
        {
            string id = update["toolCallId"]?.ToString() ?? string.Empty;

            // ACP names the call in "title" ("Wrote .\acp.txt"); the raw tool name only shows up in
            // vendor metadata, so the title is the honest label to show.
            string title = update["title"]?.ToString();
            if (string.IsNullOrEmpty(title))
            {
                title = update["kind"]?.ToString() ?? "tool";
            }

            if (!string.IsNullOrEmpty(id))
            {
                _toolNames[id] = title;
            }

            JToken rawInput = update["rawInput"];
            string inputJson = rawInput != null && rawInput.Type != JTokenType.Null
                ? rawInput.ToString(Formatting.Indented)
                : string.Empty;

            // ACP's own answer to "which file did this touch", straight from the protocol rather than
            // guessed from rawInput's field names — those vary with whatever tool schema the underlying
            // CLI happens to use internally. Only the first location is used: the transcript's "open
            // file" icon opens one file, and a call touching several is rare enough not to design for.
            string filePath = (update["locations"] as JArray)?.FirstOrDefault()?["path"]?.ToString();

            Raise(AgentEvent.ToolCallStarted(id, title, inputJson, filePath));

            // Some agents deliver a completed call in one notification, with no follow-up update.
            string status = update["status"]?.ToString();
            if (IsTerminalStatus(status))
            {
                RaiseToolCompletion(id, update, status);
            }
        }

        private void HandleToolCallUpdate(JToken update)
        {
            string status = update["status"]?.ToString();
            if (!IsTerminalStatus(status))
            {
                // pending / in_progress are progress ticks; the card is already on screen.
                return;
            }

            string id = update["toolCallId"]?.ToString() ?? string.Empty;
            RaiseToolCompletion(id, update, status);
        }

        private void RaiseToolCompletion(string id, JToken update, string status)
        {
            bool isError = string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase);
            string text = ReadToolContent(update["content"]);

            _toolNames.TryRemove(id, out _);
            Raise(AgentEvent.ToolCallCompleted(id, text, isError));
        }

        private static bool IsTerminalStatus(string status)
        {
            return string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Answers a request the agent sent us. Every request must get a reply — an unanswered one
        /// leaves the agent blocked forever, which looks exactly like a hung CLI.
        /// </summary>
        private void HandleServerRequest(string method, JToken idToken, JToken parameters)
        {
            if (string.Equals(method, "session/request_permission", StringComparison.Ordinal))
            {
                HandlePermissionRequest(idToken, parameters);
                return;
            }

            // Unknown and vendor-prefixed requests (e.g. "_cognition.ai/agent_stopped") are
            // acknowledged with an empty result. Verified against Devin: replying this way keeps the
            // turn moving, whereas a "method not found" error risks aborting it over a notification
            // we never needed.
            RespondAsync(idToken, new JObject()).Forget();
        }

        private void HandlePermissionRequest(JToken idToken, JToken parameters)
        {
            var options = new List<AgentPermissionOption>();
            var optionsArray = parameters?["options"] as JArray;
            if (optionsArray != null)
            {
                foreach (JToken option in optionsArray)
                {
                    options.Add(new AgentPermissionOption
                    {
                        OptionId = option?["optionId"]?.ToString() ?? string.Empty,
                        Name = option?["name"]?.ToString() ?? string.Empty,
                        Kind = option?["kind"]?.ToString() ?? string.Empty
                    });
                }
            }

            JToken toolCall = parameters?["toolCall"];
            string toolCallId = toolCall?["toolCallId"]?.ToString() ?? string.Empty;
            string title = toolCall?["title"]?.ToString() ?? string.Empty;

            string key = Guid.NewGuid().ToString("N");

            if (TryRaiseUserQuestion(key, idToken, toolCall, toolCallId, options))
            {
                return;
            }

            var request = new AgentPermissionRequest(optionId => AnswerPermission(key, idToken, optionId, null))
            {
                ToolCallId = toolCallId,
                ToolName = title,
                Description = string.IsNullOrEmpty(title) ? "The agent is asking for permission." : title,
                Options = options
            };

            _openPermissions[key] = request;

            if (options.Count == 0)
            {
                // Nothing to choose from — refuse rather than show an empty dialog.
                request.Cancel();
                return;
            }

            Raise(AgentEvent.PermissionRequested(request));
        }

        /// <summary>
        /// Qwen Code's <c>ask_user_question</c> arrives as an ordinary permission request whose only
        /// options are "Submit" and "Cancel" — the questions themselves ride in the tool call's
        /// <c>_meta</c>/<c>rawInput</c>, and the answers go back in an extra <c>answers</c> member of
        /// the reply. Shown as a plain permission dialog the user saw two buttons and no question
        /// (issue #203), so it is raised as the same question card Claude's <c>AskUserQuestion</c> uses.
        /// Returns false when the request is not a question, leaving it to the permission dialog.
        /// </summary>
        private bool TryRaiseUserQuestion(
            string key,
            JToken idToken,
            JToken toolCall,
            string toolCallId,
            IReadOnlyList<AgentPermissionOption> options)
        {
            JArray questionArray = ReadUserQuestions(toolCall);
            if (questionArray == null)
            {
                return false;
            }

            IReadOnlyList<AgentQuestion> questions =
                ClaudeStreamParser.ParseQuestions(new JObject { ["questions"] = questionArray });
            if (questions.Count == 0)
            {
                return false;
            }

            string submitOptionId = FindOptionId(options, "allow");
            string cancelOptionId = FindOptionId(options, "reject");
            if (string.IsNullOrEmpty(submitOptionId))
            {
                return false;
            }

            // The gate is what teardown cancels, and what makes the reply go out exactly once.
            JObject answerMap = null;
            var gate = new AgentPermissionRequest(optionId => AnswerPermission(key, idToken, optionId, answerMap));
            _openPermissions[key] = gate;

            JToken rawInput = toolCall?["rawInput"];
            var interaction = new AgentInteractionRequest((allow, denyMessage, answers) =>
            {
                if (allow)
                {
                    answerMap = BuildUserQuestionAnswers(questionArray, answers);
                    gate.Respond(submitOptionId);
                }
                else
                {
                    // No reject option means the only way to say no is to cancel the request.
                    gate.Respond(cancelOptionId);
                }
            })
            {
                Kind = AgentInteractionKind.Question,
                ToolName = "ask_user_question",
                ToolUseId = toolCallId,
                ToolInputJson = rawInput != null ? rawInput.ToString(Formatting.Indented) : string.Empty,
                Questions = questions
            };

            Log($"ask_user_question: {questions.Count} question(s)");
            Raise(AgentEvent.InteractionRequested(interaction));
            return true;
        }

        /// <summary>
        /// The questions of a Qwen Code <c>ask_user_question</c> permission request, or null when the
        /// request is anything else. Same detection as Qwen's own ACP bridge: the
        /// <c>_meta.qwenInteractionKind</c> tag, then the questions from <c>_meta.qwenQuestions</c>
        /// falling back to <c>rawInput.questions</c>. The tool name is accepted as well, for builds
        /// that predate the tag.
        /// </summary>
        internal static JArray ReadUserQuestions(JToken toolCall)
        {
            JObject meta = toolCall?["_meta"] as JObject;
            JObject rawInput = toolCall?["rawInput"] as JObject;

            bool isQuestion =
                string.Equals((string)meta?["qwenInteractionKind"], "user_question", StringComparison.Ordinal) ||
                string.Equals((string)meta?["toolName"], "ask_user_question", StringComparison.Ordinal);
            if (!isQuestion)
            {
                return null;
            }

            return meta?["qwenQuestions"] as JArray ?? rawInput?["questions"] as JArray;
        }

        /// <summary>
        /// Converts the card's answers (keyed by question text) into the map Qwen Code reads: keyed by
        /// the question's position in the original array, as a string ("0", "1", ...). Questions left
        /// blank are omitted.
        /// </summary>
        internal static JObject BuildUserQuestionAnswers(JArray questionArray, IDictionary<string, string> answers)
        {
            var map = new JObject();
            if (questionArray == null || answers == null)
            {
                return map;
            }

            for (int i = 0; i < questionArray.Count; i++)
            {
                string text = (string)questionArray[i]?["question"];
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                if (answers.TryGetValue(text, out string answer) && !string.IsNullOrEmpty(answer))
                {
                    map[i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = answer;
                }
            }

            return map;
        }

        /// <summary>First option whose ACP kind starts with the prefix ("allow" / "reject"), or null.</summary>
        internal static string FindOptionId(IReadOnlyList<AgentPermissionOption> options, string kindPrefix)
        {
            AgentPermissionOption match = options?.FirstOrDefault(o =>
                o != null &&
                !string.IsNullOrEmpty(o.OptionId) &&
                (o.Kind ?? string.Empty).StartsWith(kindPrefix, StringComparison.OrdinalIgnoreCase));

            return match?.OptionId;
        }

        private void AnswerPermission(string key, JToken idToken, string optionId, JObject answers)
        {
            _openPermissions.TryRemove(key, out _);

            JObject outcome = string.IsNullOrEmpty(optionId)
                ? new JObject { ["outcome"] = new JObject { ["outcome"] = "cancelled" } }
                : new JObject
                {
                    ["outcome"] = new JObject
                    {
                        ["outcome"] = "selected",
                        ["optionId"] = optionId
                    }
                };

            // Qwen Code's ask_user_question reads the answers from beside the outcome.
            if (answers != null && !string.IsNullOrEmpty(optionId))
            {
                outcome["answers"] = answers;
            }

            RespondAsync(idToken, outcome).Forget();
        }

        private Task RespondAsync(JToken idToken, JObject result)
        {
            JsonLineProcessHost host = _host;
            if (host == null || !host.IsRunning)
            {
                return Task.FromResult(0);
            }

            var message = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idToken,
                ["result"] = result ?? new JObject()
            };

            return host.WriteLineAsync(message.ToString(Formatting.None), CancellationToken.None);
        }

        private void OnErrorLineReceived(object sender, string line)
        {
            // stderr is the agents' human-facing log channel (Reasonix prints its MCP handshake
            // there), never protocol. Recorded for diagnosis, never shown as an agent error.
            Debug.WriteLine($"ACP stderr: {Truncate(line, 400)}");

            if (string.IsNullOrWhiteSpace(line)) return;

            lock (_stderrTail)
            {
                _stderrTail.Enqueue(line);
                while (_stderrTail.Count > StderrTailLines) _stderrTail.Dequeue();
            }
        }

        /// <summary>
        /// Builds the message for a handshake that never completed, folding in what the process
        /// actually did — exit code and stderr tail — instead of the bare pipe-level IOException.
        /// </summary>
        private string DescribeStartFailure(Exception cause)
        {
            var detail = new StringBuilder();
            detail.Append($"{_options.DisplayName} did not complete the ACP handshake: ")
                  .Append(cause?.Message ?? "unknown error");

            JsonLineProcessHost host = _host;
            try
            {
                if (host != null && !host.IsRunning)
                {
                    // WaitForExitAsync is not available here; the host already saw the exit, and its
                    // pumps need a moment to surface the last stderr line the CLI wrote on its way out.
                    detail.Append($" (process {host.ProcessId} is no longer running)");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ACP: could not read process state: {ex.Message}");
            }

            string stderr = GetStderrTail();
            if (!string.IsNullOrWhiteSpace(stderr))
            {
                detail.Append(Environment.NewLine).Append("stderr: ").Append(stderr);
            }

            string message = detail.ToString();
            Log("start FAILED: " + message);

            return message;
        }

        /// <summary>The recent stderr lines as one block, or empty when the agent said nothing.</summary>
        private string GetStderrTail()
        {
            lock (_stderrTail)
            {
                if (_stderrTail.Count == 0) return string.Empty;

                return Truncate(string.Join(Environment.NewLine, _stderrTail.ToArray()), StderrExcerptLength);
            }
        }

        /// <summary>Reports to the diagnostic sink, if the caller wired one up. Never throws.</summary>
        private void Log(string message)
        {
            Action<string> sink = _options.DiagnosticLog;
            if (sink == null) return;

            try
            {
                sink($"ACP[{_options.DisplayName}]: {message}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ACP: diagnostic sink threw: {ex.Message}");
            }
        }

        private void OnHostExited(object sender, int exitCode)
        {
            Log($"process exited: code={exitCode}, pendingRequests={_pending.Count}" +
                (string.IsNullOrWhiteSpace(GetStderrTail()) ? "" : ", stderr=" + GetStderrTail()));

            foreach (KeyValuePair<long, TaskCompletionSource<JToken>> entry in _pending)
            {
                entry.Value.TrySetException(new InvalidOperationException(
                    $"{_options.DisplayName} exited with code {exitCode} before answering."));
            }
            _pending.Clear();

            CancelOpenPermissions();

            if (_disposed) return;

            // No counter reset here: every outstanding prompt request was just faulted above, and each
            // one decrements itself on the way out. Forcing it to zero as well would push the counter
            // negative and leave a relaunched session reading as idle while a turn was running.
            Raise(AgentEvent.SessionError($"{_options.DisplayName} exited with code {exitCode}."));
        }

        private void CancelOpenPermissions()
        {
            foreach (KeyValuePair<string, AgentPermissionRequest> entry in _openPermissions)
            {
                try
                {
                    entry.Value.Cancel();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ACP: failed to cancel a pending permission: {ex.Message}");
                }
            }
            _openPermissions.Clear();
        }

        #endregion

        #region Helpers

        private static IReadOnlyList<string> ReadCommandNames(JToken session)
        {
            var array = session?["availableCommands"] as JArray;
            if (array == null) return null;

            var names = new List<string>();
            foreach (JToken command in array)
            {
                string name = command?["name"]?.ToString();
                if (!string.IsNullOrEmpty(name)) names.Add(name);
            }
            return names;
        }

        private static string ReadContentText(JToken content)
        {
            if (content == null) return string.Empty;

            if (content.Type == JTokenType.String) return content.ToString();

            return content["text"]?.ToString() ?? string.Empty;
        }

        /// <summary>
        /// Flattens a tool-call content array into display text. Diff blocks are summarized rather
        /// than dumped: the transcript card is a summary, and the Changes view already shows diffs.
        /// </summary>
        private static string ReadToolContent(JToken content)
        {
            var array = content as JArray;
            if (array == null) return ReadContentText(content);

            var parts = new List<string>();
            foreach (JToken item in array)
            {
                string type = item?["type"]?.ToString();

                if (string.Equals(type, "diff", StringComparison.Ordinal))
                {
                    string path = item["path"]?.ToString();
                    parts.Add(string.IsNullOrEmpty(path) ? "(diff)" : "Edited " + path);
                }
                else if (string.Equals(type, "content", StringComparison.Ordinal))
                {
                    parts.Add(ReadContentText(item["content"]));
                }
                else
                {
                    parts.Add(ReadContentText(item));
                }
            }

            return string.Join(Environment.NewLine, parts.FindAll(p => !string.IsNullOrEmpty(p)));
        }

        private static int ReadInt(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return 0;

            int value;
            return int.TryParse(token.ToString(), out value) ? value : 0;
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max) return value ?? string.Empty;
            return value.Substring(0, max) + "...";
        }

        private void Raise(AgentEvent agentEvent)
        {
            EventHandler<AgentEvent> handler = Received;
            if (handler == null) return;

            try
            {
                handler(this, agentEvent);
            }
            catch (Exception ex)
            {
                // A throwing subscriber must never take the reader thread down with it.
                Debug.WriteLine($"ACP: subscriber threw on {agentEvent.Kind}: {ex}");
            }
        }

        #endregion

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            CancelOpenPermissions();

            JsonLineProcessHost host = _host;
            _host = null;

            if (host != null)
            {
                host.LineReceived -= OnLineReceived;
                host.ErrorLineReceived -= OnErrorLineReceived;
                host.Exited -= OnHostExited;

                try
                {
                    host.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ACP: host dispose failed: {ex.Message}");
                }
            }
        }
    }

    /// <summary>One session mode an ACP agent offers — for OpenCode, one of its primary agents.</summary>
    public sealed class AcpModeOption
    {
        public AcpModeOption(string id, string name, string description)
        {
            Id = id ?? string.Empty;
            Name = string.IsNullOrWhiteSpace(name) ? Id : name;
            Description = description?.Trim() ?? string.Empty;
        }

        /// <summary>What the agent is told to switch to.</summary>
        public string Id { get; }

        /// <summary>What the menu shows; the id when the agent gives no name.</summary>
        public string Name { get; }

        /// <summary>The agent's own description, shown as the menu entry's tooltip. May be empty.</summary>
        public string Description { get; }
    }

    /// <summary>The modes read from one ACP payload, and how they are switched.</summary>
    internal sealed class AcpModeSet
    {
        public IReadOnlyList<AcpModeOption> Modes { get; set; }
        public string CurrentModeId { get; set; }

        /// <summary>The v2 config option's id, or null when the modes came from the v1 field only.</summary>
        public string ConfigId { get; set; }

        /// <summary>True when the payload carried the v1 <c>modes</c> field.</summary>
        public bool HasV1Modes { get; set; }
    }

    internal static class AcpTaskExtensions
    {
        /// <summary>
        /// Marks a task as deliberately unobserved. Writing a reply is fire-and-forget: the caller is
        /// the reader thread, and blocking it on the write would deadlock the moment the pipe fills.
        /// </summary>
        public static void Forget(this Task task)
        {
            if (task == null) return;

#pragma warning disable VSTHRD110 // The continuation is the observation; awaiting it is the very thing being avoided
            task.ContinueWith(
                t => Debug.WriteLine($"ACP: background write failed: {t.Exception?.GetBaseException().Message}"),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
#pragma warning restore VSTHRD110
        }
    }
}
