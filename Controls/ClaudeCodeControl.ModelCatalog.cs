/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Discovers each provider's model list from its CLI and records the model the user picked
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using ClaudeCodeVS.Agents;

using Microsoft.VisualStudio.Shell;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        #region Catalog Sources

        /// <summary>How a provider's model list is obtained and how its output is read back.</summary>
        private class ModelCatalogSource
        {
            /// <summary>Command line appended to the provider's executable, e.g. "debug models".</summary>
            public string Arguments { get; set; } = string.Empty;

            /// <summary>Executable to run when the user configured no custom path.</summary>
            public string DefaultCommand { get; set; } = string.Empty;

            /// <summary>Runs inside WSL rather than on Windows.</summary>
            public bool UseWsl { get; set; }

            /// <summary>
            /// Text written to the command's standard input, which is then closed. Null leaves
            /// standard input alone. Claude Code lists its models in answer to a request on its
            /// headless protocol, not to a subcommand.
            /// </summary>
            public string StandardInput { get; set; }

            /// <summary>
            /// Runs in the temp folder instead of wherever Visual Studio happens to be. Claude Code
            /// reads the settings of the folder it starts in; the list belongs to the account, not
            /// to a project.
            /// </summary>
            public bool OutsideWorkspace { get; set; }

            public Func<string, List<ModelOption>> Parse { get; set; }
        }

        /// <summary>
        /// The listing command per provider, measured against the real CLIs. Absent from this table:
        /// Qwen Code, whose CLI (0.24.7) has no listing command — its models only surface inside its
        /// own /model picker and in the ACP handshake. Claude Code is listed, but its list only adds
        /// to a menu that keeps its fixed entries — see <see cref="ProviderHasModelCatalog"/>.
        /// </summary>
        private static readonly Dictionary<AiProvider, ModelCatalogSource> ModelCatalogSources =
            new Dictionary<AiProvider, ModelCatalogSource>
            {
                [AiProvider.ClaudeCode] = new ModelCatalogSource
                {
                    DefaultCommand = "claude",
                    Arguments = ClaudeModelCatalog.WindowsArguments,
                    StandardInput = ClaudeModelCatalog.ListingRequest,
                    OutsideWorkspace = true,
                    Parse = ModelCatalogParsers.ParseClaudeModelList
                },
                [AiProvider.ClaudeCodeWSL] = new ModelCatalogSource
                {
                    DefaultCommand = "claude",
                    Arguments = ClaudeModelCatalog.WslArguments,
                    UseWsl = true,
                    StandardInput = ClaudeModelCatalog.ListingRequest,
                    OutsideWorkspace = true,
                    Parse = ModelCatalogParsers.ParseClaudeModelList
                },
                [AiProvider.CodexNative] = new ModelCatalogSource
                {
                    DefaultCommand = "codex",
                    Arguments = "debug models",
                    Parse = ModelCatalogParsers.ParseCodexCatalog
                },
                [AiProvider.Codex] = new ModelCatalogSource
                {
                    DefaultCommand = "codex",
                    Arguments = "debug models",
                    UseWsl = true,
                    Parse = ModelCatalogParsers.ParseCodexCatalog
                },
                [AiProvider.CursorAgentNative] = new ModelCatalogSource
                {
                    DefaultCommand = "agent",
                    Arguments = "--list-models",
                    Parse = ModelCatalogParsers.ParseIdDashNameList
                },
                [AiProvider.CursorAgent] = new ModelCatalogSource
                {
                    DefaultCommand = "cursor-agent",
                    Arguments = "--list-models",
                    UseWsl = true,
                    Parse = ModelCatalogParsers.ParseIdDashNameList
                },
                [AiProvider.OpenCode] = new ModelCatalogSource
                {
                    DefaultCommand = "opencode",
                    Arguments = "models",
                    Parse = ModelCatalogParsers.ParsePlainList
                },
                [AiProvider.Pi] = new ModelCatalogSource
                {
                    DefaultCommand = "pi",
                    Arguments = "--list-models",
                    Parse = ModelCatalogParsers.ParsePiModelList
                },
                [AiProvider.Antigravity] = new ModelCatalogSource
                {
                    DefaultCommand = "agy",
                    Arguments = "models",
                    Parse = ModelCatalogParsers.ParsePlainList
                },
                [AiProvider.DevinNative] = new ModelCatalogSource
                {
                    DefaultCommand = "devin",
                    Arguments = "models list --format json",
                    Parse = ModelCatalogParsers.ParseDevinCatalog
                },
                [AiProvider.Devin] = new ModelCatalogSource
                {
                    DefaultCommand = "devin",
                    Arguments = "models list --format json",
                    UseWsl = true,
                    Parse = ModelCatalogParsers.ParseDevinCatalog
                },
                [AiProvider.Reasonix] = new ModelCatalogSource
                {
                    DefaultCommand = "reasonix",
                    // No listing subcommand exists, but doctor reports the configured providers — and
                    // those names are exactly what --model accepts. See ParseReasonixProviders.
                    Arguments = "doctor --json",
                    Parse = ModelCatalogParsers.ParseReasonixProviders
                },
                [AiProvider.Grok] = new ModelCatalogSource
                {
                    DefaultCommand = "grok",
                    Arguments = "models",
                    Parse = ModelCatalogParsers.ParseGrokModelList
                }
            };

        /// <summary>A cached list older than this is refreshed the next time the menu opens.</summary>
        private static readonly TimeSpan ModelCatalogTimeToLive = TimeSpan.FromHours(24);

        /// <summary>
        /// Providers whose list has already been read from the CLI in this Visual Studio session.
        /// A list cached by an earlier session is still shown immediately, but it is never trusted
        /// on its timestamp alone: the CLI can be updated (or the account's entitlements changed)
        /// while VS is closed, and an extension update can start reading fields the older cache does
        /// not carry — the Devin cost tier / context window added in v161.0 stayed invisible until
        /// the 24h stamp expired. Static, so the panel and a detached window share one read.
        /// </summary>
        private static readonly HashSet<AiProvider> ModelCatalogsReadThisSession = new HashSet<AiProvider>();

        /// <summary>
        /// Listing a model can reach the network (Cursor authenticates, PI reads its provider
        /// registry), so the wait is generous — it happens off the UI thread and at most once a day.
        /// </summary>
        private const int ModelCatalogTimeoutMs = 30000;

        /// <summary>Fetches in flight, so two menu openings do not start the same CLI twice.</summary>
        private readonly Dictionary<AiProvider, Task<List<ModelOption>>> _modelCatalogFetches
            = new Dictionary<AiProvider, Task<List<ModelOption>>>();

        #endregion

        #region Catalog Access

        /// <summary>
        /// Whether the model menu is built from this provider's list. Claude is deliberately
        /// excluded: its menu keeps the fixed entries the rest of the extension reasons about
        /// (<see cref="ClaudeModel"/>), and the list it does have only adds the models those entries
        /// do not cover — see the "Claude: Models Beyond The Fixed Entries" region.
        /// </summary>
        private static bool ProviderHasModelCatalog(AiProvider? provider)
        {
            if (provider == null || IsClaudeProvider(provider)) return false;

            return ModelCatalogSources.ContainsKey(provider.Value);
        }

        private static bool IsDevinProvider(AiProvider? provider)
        {
            return provider == AiProvider.Devin || provider == AiProvider.DevinNative;
        }

        /// <summary>
        /// The models to show right now, without starting a process: whatever the last CLI call
        /// cached. Empty means the caller should kick off <see cref="RefreshProviderModelsAsync"/>
        /// and show a placeholder.
        /// </summary>
        private List<ModelOption> GetCachedProviderModels(AiProvider provider)
        {
            ModelCatalogCache cache = GetModelCatalogCache(provider);

            return cache?.Models != null ? new List<ModelOption>(cache.Models) : new List<ModelOption>();
        }

        /// <summary>
        /// True when the cached list is missing, has not been read yet in this session, or is old
        /// enough to be worth re-reading.
        /// </summary>
        private bool ShouldRefreshProviderModels(AiProvider provider)
        {
            if (!ModelCatalogSources.ContainsKey(provider)) return false;

            lock (ModelCatalogsReadThisSession)
            {
                if (!ModelCatalogsReadThisSession.Contains(provider)) return true;
            }

            ModelCatalogCache cache = GetModelCatalogCache(provider);
            if (cache?.Models == null || cache.Models.Count == 0) return true;

            return DateTime.UtcNow - cache.FetchedUtc > ModelCatalogTimeToLive;
        }

        /// <summary>
        /// Reads the active agent's list once, shortly after the panel loads, so the first time the
        /// menu opens it already shows what the CLI offers today. Only the active provider: warming
        /// every one of them would start a process per agent for lists the user may never open.
        /// </summary>
        private void WarmUpActiveProviderModelCatalog()
        {
            try
            {
                AiProvider? provider = GetActiveOrSelectedProvider();
                if (provider == null || !ShouldRefreshProviderModels(provider.Value)) return;

                _ = RefreshProviderModelsAsync(provider.Value);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Model catalog: could not warm up the list: {ex.Message}");
            }
        }

        private ModelCatalogCache GetModelCatalogCache(AiProvider provider)
        {
            if (_settings?.ModelCatalogs == null) return null;

            ModelCatalogCache cache;
            return _settings.ModelCatalogs.TryGetValue(provider.ToString(), out cache) ? cache : null;
        }

        /// <summary>
        /// Runs the provider's listing command and stores the result. Concurrent calls for the same
        /// provider share one process. Returns the cached list unchanged when the CLI is missing or
        /// prints nothing usable — a failed refresh must not empty a list that was working.
        /// </summary>
        private Task<List<ModelOption>> RefreshProviderModelsAsync(AiProvider provider)
        {
            ModelCatalogSource source;
            if (!ModelCatalogSources.TryGetValue(provider, out source))
            {
                return Task.FromResult(GetCachedProviderModels(provider));
            }

            lock (_modelCatalogFetches)
            {
                Task<List<ModelOption>> running;
                if (_modelCatalogFetches.TryGetValue(provider, out running) && !running.IsCompleted)
                {
                    return running;
                }

                Task<List<ModelOption>> fetch = FetchProviderModelsAsync(provider, source);
                _modelCatalogFetches[provider] = fetch;

                return fetch;
            }
        }

        private async Task<List<ModelOption>> FetchProviderModelsAsync(AiProvider provider, ModelCatalogSource source)
        {
            List<ModelOption> models = null;

            try
            {
                string output = await Task.Run(() => RunModelListingCommand(provider, source));
                if (!string.IsNullOrWhiteSpace(output))
                {
                    models = source.Parse(output);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Model catalog: listing {provider} failed: {ex.Message}");
            }

            // Marked whether or not it worked: a CLI that is missing or broken would otherwise be
            // started again on every single menu open, each time waiting out its own timeout.
            // "Refresh Models" stays the way to retry within the session.
            lock (ModelCatalogsReadThisSession)
            {
                ModelCatalogsReadThisSession.Add(provider);
            }

            if (models == null || models.Count == 0)
            {
                Debug.WriteLine($"Model catalog: {provider} returned no models; keeping the previous list.");
                return GetCachedProviderModels(provider);
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings != null)
            {
                if (_settings.ModelCatalogs == null)
                {
                    _settings.ModelCatalogs = new Dictionary<string, ModelCatalogCache>();
                }

                _settings.ModelCatalogs[provider.ToString()] = new ModelCatalogCache
                {
                    Models = models,
                    FetchedUtc = DateTime.UtcNow
                };

                // A model that disappeared from the CLI (renamed, retired) would otherwise stay
                // selected and be rejected at launch with no menu entry to correct it.
                DropSelectionMissingFromCatalog(provider, models);

                SaveSettings();
            }

            return models;
        }

        /// <summary>
        /// Runs the listing command and returns its stdout. Windows commands go through cmd.exe so a
        /// .cmd/.ps1 npm shim resolves the same way the terminal resolves it; WSL commands go through
        /// an interactive bash, without which an nvm-managed CLI is not on PATH.
        /// </summary>
        private string RunModelListingCommand(AiProvider provider, ModelCatalogSource source)
        {
            // Claude Code on Windows is found the way its sessions find it: the user's own path,
            // then the native install, then PATH.
            string executable = provider == AiProvider.ClaudeCode
                ? ResolveNativeClaudeExecutable()
                : ResolveNativeProviderExecutable(provider, source.DefaultCommand);
            string commandLine = QuoteIfNeeded(executable) + " " + source.Arguments;

            var startInfo = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = source.StandardInput != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            if (source.OutsideWorkspace)
            {
                startInfo.WorkingDirectory = System.IO.Path.GetTempPath();
            }

            if (source.UseWsl)
            {
                startInfo.FileName = "wsl.exe";
                startInfo.Arguments = "bash -ic \"" + commandLine.Replace("\"", "\\\"") + "\"";
            }
            else
            {
                startInfo.FileName = "cmd.exe";
                startInfo.Arguments = BuildCmdArguments(commandLine);

                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrWhiteSpace(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }
            }

            using (var process = new Process { StartInfo = startInfo })
            {
                var stdout = new StringBuilder();
                process.OutputDataReceived += (s, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };

                // stderr is drained but discarded: these CLIs write update notices and MCP banners
                // there, and a full pipe would block the process instead of letting it exit.
                process.ErrorDataReceived += (s, e) => { };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                if (source.StandardInput != null)
                {
                    // Closing the stream is what ends the command: it has answered by then and
                    // has nothing further to read.
                    process.StandardInput.WriteLine(source.StandardInput);
                    process.StandardInput.Close();
                }

                if (!process.WaitForExit(ModelCatalogTimeoutMs))
                {
                    Debug.WriteLine($"Model catalog: {provider} listing timed out.");
                    try { ProcessTree.Kill(process.Id); } catch { }
                    return string.Empty;
                }

                return stdout.ToString();
            }
        }

        /// <summary>
        /// The <c>cmd.exe</c> arguments that run <paramref name="commandLine"/>. A line with at
        /// most the two quotes around the executable goes as it is; with more, <c>cmd /c</c> would
        /// strip the first and the last quote of the line and tear it apart, so the whole line is
        /// wrapped in the outer pair <c>/s</c> tells it to remove instead.
        /// </summary>
        internal static string BuildCmdArguments(string commandLine)
        {
            string value = commandLine ?? string.Empty;
            int quotes = 0;
            foreach (char c in value)
            {
                if (c == '"') quotes++;
            }

            return quotes > 2 ? "/s /c \"" + value + "\"" : "/c " + value;
        }

        private static string QuoteIfNeeded(string executable)
        {
            string value = (executable ?? string.Empty).Trim();
            if (value.Length == 0) return value;
            if (value.StartsWith("\"", StringComparison.Ordinal)) return value;

            return value.IndexOf(' ') >= 0 ? "\"" + value + "\"" : value;
        }

        #endregion

        #region Selection

        /// <summary>
        /// The model id chosen for this provider, or empty for the CLI's own default. Devin keeps its
        /// own setting because Devin (WSL) and Devin (native) run the same CLI against the same
        /// account: one pick has to survive switching between them.
        /// </summary>
        private string GetSelectedProviderModelId(AiProvider? provider)
        {
            if (provider == null || _settings == null) return string.Empty;

            if (IsDevinProvider(provider))
            {
                return _settings.SelectedDevinModel ?? string.Empty;
            }

            if (_settings.SelectedProviderModels == null) return string.Empty;

            string model;
            return _settings.SelectedProviderModels.TryGetValue(provider.Value.ToString(), out model)
                ? (model ?? string.Empty)
                : string.Empty;
        }

        /// <summary>
        /// The catalog entry a menu repeats at its top for the current selection. Taken out of the
        /// list itself, so the repeat carries the same details as the entry buried in the submenu;
        /// falls back to a bare caption for a selection the CLI no longer lists.
        /// </summary>
        private ModelOption GetSelectedModelOption(AiProvider? provider, List<ModelOption> models, string selected)
        {
            if (models != null)
            {
                foreach (ModelOption model in models)
                {
                    if (string.Equals(model.Id, selected, StringComparison.OrdinalIgnoreCase)) return model;
                }
            }

            return new ModelOption { Id = selected, Name = GetSelectedProviderModelLabel(provider) };
        }

        /// <summary>Records the choice. Does not save — callers batch the save with their own updates.</summary>
        private void SetSelectedProviderModelId(AiProvider provider, string modelId)
        {
            if (_settings == null) return;

            if (IsDevinProvider(provider))
            {
                _settings.SelectedDevinModel = modelId ?? string.Empty;
                return;
            }

            if (_settings.SelectedProviderModels == null)
            {
                _settings.SelectedProviderModels = new Dictionary<string, string>();
            }

            _settings.SelectedProviderModels[provider.ToString()] = modelId ?? string.Empty;
        }

        /// <summary>
        /// Clears a selection the CLI no longer offers, so the next launch falls back to the agent's
        /// default rather than to a model it will reject. A selection that matches a caption rather
        /// than an id is rewritten to the id instead of dropped — that is how the Devin picks made
        /// against the old hand-maintained list ("Claude Opus 5 High") become the ids the CLI wants.
        /// </summary>
        private void DropSelectionMissingFromCatalog(AiProvider provider, List<ModelOption> models)
        {
            string selected = GetSelectedProviderModelId(provider);
            if (string.IsNullOrWhiteSpace(selected)) return;

            foreach (ModelOption model in models)
            {
                if (string.Equals(model.Id, selected, StringComparison.OrdinalIgnoreCase)) return;
            }

            foreach (ModelOption model in models)
            {
                if (string.Equals(model.DisplayName, selected, StringComparison.OrdinalIgnoreCase))
                {
                    SetSelectedProviderModelId(provider, model.Id);
                    return;
                }
            }

            Debug.WriteLine($"Model catalog: {provider} no longer offers '{selected}'; falling back to its default.");
            SetSelectedProviderModelId(provider, string.Empty);
        }

        /// <summary>
        /// The caption for the selected model: the CLI's own display name when the catalog has one
        /// ("GPT-5.6-Sol" rather than "gpt-5.6-sol"), otherwise the id.
        /// </summary>
        private string GetSelectedProviderModelLabel(AiProvider? provider)
        {
            return GetSelectedProviderModelLabel(provider, GetSelectedProviderModelId(provider));
        }

        /// <summary>Same lookup, for a model id that did not come from the global selection — a parallel chat tab's own <c>NativeChatSessionState.SelectedModel</c>.</summary>
        private string GetSelectedProviderModelLabel(AiProvider? provider, string selected)
        {
            if (string.IsNullOrWhiteSpace(selected) || provider == null) return string.Empty;

            foreach (ModelOption model in GetCachedProviderModels(provider.Value))
            {
                if (string.Equals(model.Id, selected, StringComparison.OrdinalIgnoreCase))
                {
                    return model.DisplayName;
                }
            }

            return selected;
        }

        #endregion

        #region Claude: Models Beyond The Fixed Entries

        /// <summary>
        /// The models Claude Code reports that the fixed entries do not cover, from the cache —
        /// what both Claude model menus list under "More Models".
        /// </summary>
        private List<ModelOption> GetClaudeListedModels(AiProvider provider)
        {
            return ClaudeModelCatalog.ListedOnly(GetCachedProviderModels(provider));
        }

        /// <summary>
        /// Whether opening a Claude model menu should start a read of the list. Stricter than
        /// <see cref="ShouldRefreshProviderModels"/>, which keeps saying yes while the cache is
        /// empty: for the other agents an empty list is a fault worth retrying, for Claude it is
        /// also what an older CLI answers every time. One read per session settles it — after
        /// that only a list that exists and has aged out is read again — so such a CLI costs one
        /// process, not one for every time the menu opens.
        /// </summary>
        private bool ShouldRefreshClaudeListedModels(AiProvider provider)
        {
            if (!ShouldRefreshProviderModels(provider)) return false;

            lock (ModelCatalogsReadThisSession)
            {
                if (!ModelCatalogsReadThisSession.Contains(provider)) return true;
            }

            ModelCatalogCache cache = GetModelCatalogCache(provider);

            return cache?.Models != null && cache.Models.Count > 0;
        }

        /// <summary>
        /// The model picked from that list, or empty while one of the fixed entries
        /// (<see cref="ClaudeCodeSettings.SelectedClaudeModel"/>) is in effect. Stored where every
        /// other agent's pick is stored; a parallel chat tab keeps its own in
        /// <see cref="NativeChatSessionState.SelectedModel"/>.
        /// </summary>
        private string GetClaudeListedModelId(AiProvider? provider)
        {
            return IsClaudeProvider(provider) ? GetSelectedProviderModelId(provider) : string.Empty;
        }

        /// <summary>
        /// Puts the fixed entries back in charge. For both Claude agents: they share the fixed
        /// entry, so a pick among those has to take effect on either. Does not save — callers batch
        /// the save with the entry they are setting.
        /// </summary>
        private void ClearClaudeListedModel()
        {
            if (_settings?.SelectedProviderModels == null) return;

            _settings.SelectedProviderModels.Remove(AiProvider.ClaudeCode.ToString());
            _settings.SelectedProviderModels.Remove(AiProvider.ClaudeCodeWSL.ToString());
        }

        /// <summary>
        /// What <c>--model</c> and the live <c>set_model</c> request get for the panel's own
        /// session: the model picked from the CLI's list, otherwise the fixed entry's alias.
        /// </summary>
        private string GetClaudeModelArgument(AiProvider? provider)
        {
            if (_settings == null) return string.Empty;

            string listed = GetClaudeListedModelId(provider);

            return string.IsNullOrWhiteSpace(listed) ? MapClaudeModelArgument(_settings.SelectedClaudeModel) : listed;
        }

        /// <summary>The same for a parallel chat tab, read from that tab's own snapshot.</summary>
        private static string GetClaudeModelArgument(NativeChatSessionState session)
        {
            if (session == null) return string.Empty;

            return string.IsNullOrWhiteSpace(session.SelectedModel)
                ? MapClaudeModelArgument(session.SelectedClaudeModel)
                : session.SelectedModel;
        }

        #endregion

        #region Applying The Selection

        /// <summary>
        /// The launch flag that starts the agent on the selected model, or an empty string when
        /// nothing is selected. Only for the CLIs that accept a model on their interactive command
        /// line — Reasonix is switched with a slash command inside its own TUI instead.
        /// </summary>
        private string GetModelLaunchFlag(AiProvider provider)
        {
            string model = GetSelectedProviderModelId(provider);
            if (string.IsNullOrWhiteSpace(model)) return string.Empty;

            switch (provider)
            {
                case AiProvider.Codex:
                case AiProvider.CodexNative:
                case AiProvider.OpenCode:
                    return " -m " + QuoteModelArgument(model);

                case AiProvider.CursorAgent:
                case AiProvider.CursorAgentNative:
                case AiProvider.Pi:
                case AiProvider.Antigravity:
                case AiProvider.Devin:
                case AiProvider.DevinNative:
                case AiProvider.QwenCode:
                case AiProvider.Grok:
                    return " --model " + QuoteModelArgument(model);

                default:
                    return string.Empty;
            }
        }

        /// <summary>
        /// The slash command that switches the model of a running TUI, or null when the agent has
        /// none. Devin, Reasonix, Qwen Code and Grok all take a bare id.
        /// </summary>
        private string GetLiveModelSwitchCommand(AiProvider provider, string modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId)) return null;

            if (IsDevinProvider(provider)) return "/model " + QuoteModelArgument(modelId);
            if (provider == AiProvider.Reasonix) return "/model " + modelId;
            if (provider == AiProvider.QwenCode) return "/model " + QuoteModelArgument(modelId);
            if (provider == AiProvider.Grok) return "/model " + QuoteModelArgument(modelId);

            return null;
        }

        private static string QuoteModelArgument(string model)
        {
            return model.IndexOf(' ') >= 0 ? "\"" + model + "\"" : model;
        }

        #endregion
    }
}
