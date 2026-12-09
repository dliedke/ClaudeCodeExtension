/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: AI provider detection, switching, and installation instructions
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.Shell;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS
{
    public partial class ClaudeCodeControl
    {
        #region Provider Fields

        /// <summary>
        /// Flag to show Claude installation notification only once per session
        /// </summary>
        private static bool _claudeNotificationShown = false;

        /// <summary>
        /// Flag to show Claude Code (WSL) installation notification only once per session
        /// </summary>
        private static bool _claudeCodeWSLNotificationShown = false;

        /// <summary>
        /// Flag to show Codex (WSL) installation notification only once per session
        /// </summary>
        private static bool _codexNotificationShown = false;

        /// <summary>
        /// Flag to show Codex (native) installation notification only once per session
        /// </summary>
        private static bool _codexNativeNotificationShown = false;

        /// <summary>
        /// Flag to show Cursor Agent (WSL) installation notification only once per session
        /// </summary>
        private static bool _cursorAgentNotificationShown = false;

        /// <summary>
        /// Flag to show Cursor (native) installation notification only once per session
        /// </summary>
        private static bool _cursorAgentNativeNotificationShown = false;

        /// <summary>
        /// Flag to show Open Code installation notification only once per session
        /// </summary>
        private static bool _openCodeNotificationShown = false;

        /// <summary>
        /// Flag to show Devin installation notification only once per session
        /// </summary>
        private static bool _devinNotificationShown = false;

        /// <summary>
        /// Flag to show PI installation notification only once per session
        /// </summary>
        private static bool _piNotificationShown = false;

        /// <summary>
        /// Flag to show Antigravity installation notification only once per session
        /// </summary>
        private static bool _antigravityNotificationShown = false;

        /// <summary>
        /// Flag to show Reasonix installation notification only once per session
        /// </summary>
        private static bool _reasonixNotificationShown = false;

        /// <summary>
        /// Flag to show Qwen Code installation notification only once per session
        /// </summary>
        private static bool _qwenCodeNotificationShown = false;

        /// <summary>
        /// Flag to show Grok installation notification only once per session
        /// </summary>
        private static bool _grokNotificationShown = false;

        /// <summary>
        /// Flag to show Devin (native) installation notification only once per session
        /// </summary>
        private static bool _devinNativeNotificationShown = false;

        #endregion

        #region Provider Availability Cache

        /// <summary>
        /// Cache entry for provider availability with timestamp
        /// </summary>
        private class ProviderCacheEntry
        {
            public bool IsAvailable { get; set; }
            public DateTime CachedAt { get; set; }
        }

        /// <summary>
        /// Cache for provider availability results to avoid repeated slow checks
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<AiProvider, ProviderCacheEntry> _providerCache
            = new System.Collections.Generic.Dictionary<AiProvider, ProviderCacheEntry>();

        /// <summary>
        /// Cache for WSL installation status
        /// </summary>
        private static ProviderCacheEntry _wslCache = null;

        /// <summary>
        /// How long to cache provider availability results (5 minutes)
        /// </summary>
        private static readonly TimeSpan ProviderCacheExpiry = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Lock object for thread-safe cache access
        /// </summary>
        private static readonly object _cacheLock = new object();

        /// <summary>
        /// Checks if a cached provider result is still valid
        /// </summary>
        private static bool IsCacheValid(ProviderCacheEntry entry)
        {
            return entry != null && (DateTime.UtcNow - entry.CachedAt) < ProviderCacheExpiry;
        }

        /// <summary>
        /// Clears the provider availability cache (call when user explicitly checks or after install)
        /// </summary>
        public static void ClearProviderCache()
        {
            lock (_cacheLock)
            {
                _providerCache.Clear();
                _wslCache = null;
            }
        }

        #endregion

        #region Provider Detection

        /// <summary>
        /// Checks if Claude Code CLI is available on Windows.
        /// Prioritizes native installation at %USERPROFILE%\.local\bin\claude.exe,
        /// then falls back to any claude executable in PATH (claude.exe from winget,
        /// claude.cmd from NPM, etc.) via `where claude` which honors PATHEXT.
        /// Uses caching to avoid repeated slow checks.
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if claude is available, false otherwise</returns>
        private async Task<bool> IsClaudeCmdAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.ClaudeCode, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.ClaudeCode, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                // First, check for native installation at %USERPROFILE%\.local\bin\claude.exe
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string nativeClaudePath = Path.Combine(userProfile, ".local", "bin", "claude.exe");


                if (File.Exists(nativeClaudePath))
                {
                    CacheProviderResult(AiProvider.ClaudeCode, true);
                    return true;
                }


                cancellationToken.ThrowIfCancellationRequested();

                // Fall back to any claude executable in PATH — `where claude` (no extension)
                // lets cmd.exe search PATHEXT so it matches claude.exe (winget), claude.cmd (NPM), etc.
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where claude",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed claude is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    // Use async wait with cancellation support
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.ClaudeCode, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();


                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.ClaudeCode, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Claude: {ex.Message}");
                CacheProviderResult(AiProvider.ClaudeCode, false);
                return false;
            }
        }

        /// <summary>
        /// Caches a provider availability result
        /// </summary>
        private static void CacheProviderResult(AiProvider provider, bool isAvailable)
        {
            lock (_cacheLock)
            {
                _providerCache[provider] = new ProviderCacheEntry
                {
                    IsAvailable = isAvailable,
                    CachedAt = DateTime.UtcNow
                };
            }
        }

        /// <summary>
        /// Waits for a process to exit with timeout and cancellation support
        /// </summary>
        private static async Task<bool> WaitForProcessExitAsync(Process process, int timeoutMs, CancellationToken cancellationToken = default)
        {
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(timeoutMs);
                    await Task.Run(() =>
                    {
                        while (!process.HasExited)
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            Thread.Sleep(50);
                        }
                    }, cts.Token);
                    return true;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Timeout occurred, not user cancellation
                return false;
            }
        }

        /// <summary>
        /// Checks if Claude Code CLI is available in WSL
        /// Uses retry logic with generous timeouts to handle WSL cold boot delays.
        /// Uses non-interactive login shell (-lc) for faster, cleaner detection.
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if claude is available in WSL, false otherwise</returns>
        private async Task<bool> IsClaudeCodeWSLAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.ClaudeCodeWSL, isWsl: true))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.ClaudeCodeWSL, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                // Check if WSL is installed first
                bool wslInstalled = await IsWslInstalledAsync(cancellationToken);
                if (!wslInstalled)
                {
                    CacheProviderResult(AiProvider.ClaudeCodeWSL, false);
                    return false;
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Retry logic with timeouts to handle WSL cold boot
                int[] timeouts = { 8000, 20000 }; // 8s, 20s — generous for cold WSL boot
                int maxRetries = 2;

                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Check if claude is available in WSL using 'which claude'
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c wsl bash -lc \"which claude\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };

                    using (var process = Process.Start(startInfo))
                    {
                        var completed = await WaitForProcessExitAsync(process, timeouts[attempt - 1], cancellationToken);

                        if (!completed)
                        {
                            try { process.Kill(); } catch { }

                            // If not the last attempt, wait before retrying (reduced delay)
                            if (attempt < maxRetries)
                            {
                                await Task.Delay(1000, cancellationToken);
                                continue;
                            }
                            CacheProviderResult(AiProvider.ClaudeCodeWSL, false);
                            return false;
                        }

                        string output = await process.StandardOutput.ReadToEndAsync();
                        string error = await process.StandardError.ReadToEndAsync();


                        // Check if output contains a path to claude
                        bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) && output.Contains("claude");

                        if (isAvailable)
                        {
                            CacheProviderResult(AiProvider.ClaudeCodeWSL, true);
                            return true;
                        }

                        // If we got a definitive response (stdout has content, meaning WSL
                        // responded but claude was not found), no need to retry.
                        // Ignore stderr-only output (shell warnings from .bashrc, etc.)
                        if (!string.IsNullOrEmpty(output))
                        {
                            CacheProviderResult(AiProvider.ClaudeCodeWSL, false);
                            return false;
                        }

                        // WSL didn't respond properly, retry if we have attempts left
                        if (attempt < maxRetries)
                        {
                            await Task.Delay(1000, cancellationToken);
                        }
                    }
                }

                CacheProviderResult(AiProvider.ClaudeCodeWSL, false);
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for claude in WSL: {ex.Message}");
                CacheProviderResult(AiProvider.ClaudeCodeWSL, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Codex CLI is available in WSL
        /// Uses retry logic to handle WSL initialization delays after boot
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if codex is available in WSL, false otherwise</returns>
        private async Task<bool> IsCodexCmdAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.Codex, isWsl: true))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.Codex, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                // Check if WSL is installed first
                bool wslInstalled = await IsWslInstalledAsync(cancellationToken);
                if (!wslInstalled)
                {
                    CacheProviderResult(AiProvider.Codex, false);
                    return false;
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Retry logic with timeouts to handle WSL cold boot
                int[] timeouts = { 8000, 20000 }; // 8s, 20s — generous for cold WSL boot
                int maxRetries = 2;

                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Check if codex is available in WSL using an interactive login shell.
                    // Codex is often installed through nvm, which may only be loaded for interactive shells.
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c wsl bash -lic \"which codex\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };

                    using (var process = Process.Start(startInfo))
                    {
                        var completed = await WaitForProcessExitAsync(process, timeouts[attempt - 1], cancellationToken);

                        if (!completed)
                        {
                            try { process.Kill(); } catch { }

                            // If not the last attempt, wait before retrying (reduced delay)
                            if (attempt < maxRetries)
                            {
                                await Task.Delay(1000, cancellationToken);
                                continue;
                            }
                            CacheProviderResult(AiProvider.Codex, false);
                            return false;
                        }

                        string output = await process.StandardOutput.ReadToEndAsync();
                        string error = await process.StandardError.ReadToEndAsync();


                        // Check if output contains a path to codex (like /home/user/.nvm/versions/node/v22.20.0/bin/codex)
                        bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) && output.Contains("codex");

                        if (isAvailable)
                        {
                            CacheProviderResult(AiProvider.Codex, true);
                            return true;
                        }

                        // If we got a definitive response (stdout has content, meaning WSL
                        // responded but codex was not found), no need to retry.
                        // Ignore stderr-only output (shell warnings from .bashrc, etc.)
                        if (!string.IsNullOrEmpty(output))
                        {
                            CacheProviderResult(AiProvider.Codex, false);
                            return false;
                        }

                        // WSL didn't respond properly, retry if we have attempts left
                        if (attempt < maxRetries)
                        {
                            await Task.Delay(1000, cancellationToken);
                        }
                    }
                }

                CacheProviderResult(AiProvider.Codex, false);
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for codex in WSL: {ex.Message}");
                CacheProviderResult(AiProvider.Codex, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Codex CLI is available natively on Windows
        /// Uses 'where codex' to check if codex is in PATH
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if codex is available natively, false otherwise</returns>
        private async Task<bool> IsCodexNativeAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.CodexNative, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.CodexNative, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where codex",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed codex is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.CodexNative, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.CodexNative, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Codex native: {ex.Message}");
                CacheProviderResult(AiProvider.CodexNative, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if WSL is installed on the system
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if WSL is installed, false otherwise</returns>
        private async Task<bool> IsWslInstalledAsync(CancellationToken cancellationToken = default)
        {
            // Check cache first
            lock (_cacheLock)
            {
                if (IsCacheValid(_wslCache))
                {
                    return _wslCache.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c wsl --status",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheWslResult(false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();


                    bool isInstalled = process.ExitCode == 0;

                    CacheWslResult(isInstalled);
                    return isInstalled;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for WSL: {ex.Message}");
                CacheWslResult(false);
                return false;
            }
        }

        /// <summary>
        /// Caches WSL installation result
        /// </summary>
        private static void CacheWslResult(bool isInstalled)
        {
            lock (_cacheLock)
            {
                _wslCache = new ProviderCacheEntry
                {
                    IsAvailable = isInstalled,
                    CachedAt = DateTime.UtcNow
                };
            }
        }

        /// <summary>
        /// Checks if cursor-agent is installed inside WSL by checking for the symlink at ~/.local/bin/cursor-agent
        /// Uses retry logic to handle WSL initialization delays after boot
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if cursor-agent is available in WSL, false otherwise</returns>
        private async Task<bool> IsCursorAgentInstalledInWslAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.CursorAgent, isWsl: true))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.CursorAgent, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                // Retry logic with timeouts to handle WSL cold boot
                int[] timeouts = { 8000, 20000 }; // 8s, 20s — generous for cold WSL boot
                int maxRetries = 2;

                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var startInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c wsl bash -lc \"test -L ~/.local/bin/cursor-agent && echo 'exists' || echo 'notfound'\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };

                    using (var process = Process.Start(startInfo))
                    {
                        var completed = await WaitForProcessExitAsync(process, timeouts[attempt - 1], cancellationToken);

                        if (!completed)
                        {
                            try { process.Kill(); } catch { }

                            // If not the last attempt, wait before retrying (reduced delay)
                            if (attempt < maxRetries)
                            {
                                await Task.Delay(1000, cancellationToken);
                                continue;
                            }
                            CacheProviderResult(AiProvider.CursorAgent, false);
                            return false;
                        }

                        string output = await process.StandardOutput.ReadToEndAsync();
                        string error = await process.StandardError.ReadToEndAsync();


                        bool isInstalled = output.Trim().Equals("exists", StringComparison.OrdinalIgnoreCase);

                        if (isInstalled)
                        {
                            CacheProviderResult(AiProvider.CursorAgent, true);
                            return true;
                        }

                        // If we got "notfound" response, agent is not installed, no need to retry
                        if (output.Trim().Equals("notfound", StringComparison.OrdinalIgnoreCase))
                        {
                            CacheProviderResult(AiProvider.CursorAgent, false);
                            return false;
                        }

                        // WSL didn't respond properly, retry if we have attempts left
                        if (attempt < maxRetries)
                        {
                            await Task.Delay(1000, cancellationToken);
                        }
                    }
                }

                CacheProviderResult(AiProvider.CursorAgent, false);
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for cursor-agent in WSL: {ex.Message}");
                CacheProviderResult(AiProvider.CursorAgent, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Devin is available inside WSL
        /// Uses 'which devin' command to verify installation
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if devin is available in WSL, false otherwise</returns>
        private async Task<bool> IsDevinAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.Devin, isWsl: true))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.Devin, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                // Check if WSL is installed first
                bool wslInstalled = await IsWslInstalledAsync(cancellationToken);
                if (!wslInstalled)
                {
                    CacheProviderResult(AiProvider.Devin, false);
                    return false;
                }

                // Retry logic with timeouts to handle WSL cold boot
                int[] timeouts = { 8000, 20000 }; // 8s, 20s — generous for cold WSL boot
                int maxRetries = 2;

                for (int attempt = 1; attempt <= maxRetries; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var startInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c wsl bash -lc \"which devin\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };

                    using (var process = Process.Start(startInfo))
                    {
                        var completed = await WaitForProcessExitAsync(process, timeouts[attempt - 1], cancellationToken);

                        if (!completed)
                        {
                            try { process.Kill(); } catch { }

                            if (attempt < maxRetries)
                            {
                                await Task.Delay(1000, cancellationToken);
                                continue;
                            }
                            CacheProviderResult(AiProvider.Devin, false);
                            return false;
                        }

                        string output = await process.StandardOutput.ReadToEndAsync();

                        bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) && output.Contains("devin");

                        if (isAvailable)
                        {
                            CacheProviderResult(AiProvider.Devin, true);
                            return true;
                        }

                        // If stdout has content, WSL responded -- no need to retry
                        if (!string.IsNullOrEmpty(output))
                        {
                            CacheProviderResult(AiProvider.Devin, false);
                            return false;
                        }

                        // WSL didn't respond properly, retry if we have attempts left
                        if (attempt < maxRetries)
                        {
                            await Task.Delay(1000, cancellationToken);
                        }
                    }
                }

                CacheProviderResult(AiProvider.Devin, false);
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for devin in WSL: {ex.Message}");
                CacheProviderResult(AiProvider.Devin, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Cursor Agent is available natively on Windows
        /// Checks for agent.cmd at %LOCALAPPDATA%\cursor-agent\ first,
        /// then falls back to checking 'where agent' in PATH
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if cursor agent is available natively, false otherwise</returns>
        private async Task<bool> IsCursorAgentNativeAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.CursorAgentNative, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.CursorAgentNative, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                // First, check for installation at %LOCALAPPDATA%\cursor-agent\agent.cmd
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string nativeAgentPath = Path.Combine(localAppData, "cursor-agent", "agent.cmd");

                if (File.Exists(nativeAgentPath))
                {
                    CacheProviderResult(AiProvider.CursorAgentNative, true);
                    return true;
                }

                cancellationToken.ThrowIfCancellationRequested();

                // If native exe not found, check for agent in PATH (agent.cmd etc.)
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where agent",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed agent is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.CursorAgentNative, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    // Grok Build ships its own agent.exe in ~\.grok\bin, which is on PATH too —
                    // that hit is not Cursor Agent and must not make it look installed.
                    bool isAvailable = process.ExitCode == 0 && HasNonGrokPathHit(output);

                    CacheProviderResult(AiProvider.CursorAgentNative, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Cursor Agent native: {ex.Message}");
                CacheProviderResult(AiProvider.CursorAgentNative, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Open Code CLI is available (NPM installation)
        /// Uses 'where opencode' to check if opencode is in PATH
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if opencode is available, false otherwise</returns>
        private async Task<bool> IsOpenCodeAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.OpenCode, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.OpenCode, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where opencode",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed opencode is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.OpenCode, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();


                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.OpenCode, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Open Code: {ex.Message}");
                CacheProviderResult(AiProvider.OpenCode, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if PI CLI is available (NPM installation)
        /// Uses 'where pi' to check if pi is in PATH
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if pi is available, false otherwise</returns>
        private async Task<bool> IsPiAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.Pi, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.Pi, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where pi",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed pi is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.Pi, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.Pi, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for PI: {ex.Message}");
                CacheProviderResult(AiProvider.Pi, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Antigravity CLI is available (native Windows installation under %LocalAppData%\agy)
        /// Uses 'where agy' to check if agy is in PATH
        /// Uses caching to avoid repeated slow checks
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if agy is available, false otherwise</returns>
        private async Task<bool> IsAntigravityAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.Antigravity, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.Antigravity, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where agy",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed agy is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.Antigravity, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.Antigravity, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Antigravity: {ex.Message}");
                CacheProviderResult(AiProvider.Antigravity, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Reasonix CLI is available (native Windows installation via 'npm i -g reasonix').
        /// Uses 'where reasonix' to check if reasonix is in PATH.
        /// Uses caching to avoid repeated slow checks.
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if reasonix is available, false otherwise</returns>
        private async Task<bool> IsReasonixAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.Reasonix, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.Reasonix, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where reasonix",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed reasonix is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.Reasonix, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.Reasonix, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Reasonix: {ex.Message}");
                CacheProviderResult(AiProvider.Reasonix, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Qwen Code CLI is available (native Windows installation via 'npm install -g @qwen-code/qwen-code').
        /// Uses 'where qwen' to check if qwen is in PATH.
        /// Uses caching to avoid repeated slow checks.
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if qwen is available, false otherwise</returns>
        private async Task<bool> IsQwenCodeAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.QwenCode, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.QwenCode, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where qwen",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed qwen is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.QwenCode, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.QwenCode, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Qwen Code: {ex.Message}");
                CacheProviderResult(AiProvider.QwenCode, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Grok CLI is available (Grok Build, native Windows installation into %USERPROFILE%\.grok\bin).
        /// Uses 'where grok' to check if grok is in PATH, then the installer's default location.
        /// Uses caching to avoid repeated slow checks.
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if grok is available, false otherwise</returns>
        private async Task<bool> IsGrokAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.Grok, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.Grok, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where grok",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed grok is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.Grok, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    bool isAvailable = (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                        || File.Exists(GetGrokDefaultExecutablePath());

                    CacheProviderResult(AiProvider.Grok, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Grok: {ex.Message}");
                CacheProviderResult(AiProvider.Grok, false);
                return false;
            }
        }

        /// <summary>
        /// Where the Grok Build installer puts grok.exe. Checked as a fallback because the installer
        /// adds this folder to the user PATH, which an already-running Visual Studio may not have yet.
        /// </summary>
        internal static string GetGrokDefaultExecutablePath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".grok", "bin", "grok.exe");
        }

        /// <summary>
        /// True when 'where' output lists at least one path outside Grok's install folder. Grok Build
        /// installs an agent.exe of its own next to grok.exe, which collides with Cursor Agent's
        /// "agent" command name.
        /// </summary>
        internal static bool HasNonGrokPathHit(string whereOutput)
        {
            if (string.IsNullOrWhiteSpace(whereOutput)) return false;

            foreach (string line in whereOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string path = line.Trim();
                if (path.Length == 0) continue;
                if (path.IndexOf(@"\.grok\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Checks if Devin CLI is available natively on Windows (installed via the
        /// 'irm https://static.devin.ai/cli/setup.ps1 | iex' setup script).
        /// Uses 'where devin' to check if devin is in PATH. Cached to avoid repeated slow checks.
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>True if devin is available, false otherwise</returns>
        private async Task<bool> IsDevinNativeAvailableAsync(CancellationToken cancellationToken = default)
        {
            // A configured custom CLI path means the tool is usable even when it is not on PATH.
            if (CustomExecutableConfigured(AiProvider.DevinNative, isWsl: false))
            {
                return true;
            }

            // Check cache first
            lock (_cacheLock)
            {
                if (_providerCache.TryGetValue(AiProvider.DevinNative, out var cached) && IsCacheValid(cached))
                {
                    return cached.IsAvailable;
                }
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c where devin",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                // Refresh PATH from registry so a freshly installed devin is detected without VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    var completed = await WaitForProcessExitAsync(process, 3000, cancellationToken);

                    if (!completed)
                    {
                        try { process.Kill(); } catch { }
                        CacheProviderResult(AiProvider.DevinNative, false);
                        return false;
                    }

                    string output = await process.StandardOutput.ReadToEndAsync();
                    string error = await process.StandardError.ReadToEndAsync();

                    bool isAvailable = process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);

                    CacheProviderResult(AiProvider.DevinNative, isAvailable);
                    return isAvailable;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Devin (native): {ex.Message}");
                CacheProviderResult(AiProvider.DevinNative, false);
                return false;
            }
        }

        /// <summary>
        /// Checks if Windows Terminal is installed and available.
        /// <para>
        /// Resolves wt.exe against the PATH (refreshed from registry) in managed code rather than
        /// shelling out to "where wt.exe". A redirected console child writes its output in the OEM
        /// code page, so any character that page cannot represent comes back best-fit mapped: a
        /// profile such as "C:\Users\LarryD’xxx" (U+2019 RIGHT SINGLE QUOTATION MARK) came
        /// back as "C:\Users\LarryD'xxx", and launching that non-existent path failed with "the system
        /// cannot find the file specified" (issue #138). Probing PATH entries with File.Exists
        /// keeps the path in Unicode end to end.
        /// </para>
        /// </summary>
        /// <param name="cancellationToken">Optional cancellation token (unused, kept for callers)</param>
        /// <returns>True if Windows Terminal is available, false otherwise</returns>
        public Task<bool> IsWindowsTerminalAvailableAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                string resolved = ResolveExecutableOnPath("wt", GetFreshPathFromRegistry());

                // Not on the registry PATH: try the PATH this Visual Studio process started with,
                // then the App Execution Alias location Windows Terminal installs itself into.
                if (string.Equals(resolved, "wt", StringComparison.Ordinal))
                {
                    resolved = ResolveExecutableOnPath("wt", Environment.GetEnvironmentVariable("PATH"));
                }

                if (string.Equals(resolved, "wt", StringComparison.Ordinal))
                {
                    string aliasPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Microsoft", "WindowsApps", "wt.exe");
                    resolved = File.Exists(aliasPath) ? aliasPath : null;
                }

                if (string.IsNullOrEmpty(resolved) || string.Equals(resolved, "wt", StringComparison.Ordinal))
                {
                    return Task.FromResult(false);
                }

                // Store the full resolved path so we can use it to launch wt.exe reliably
                _wtExePath = resolved;
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error checking for Windows Terminal: {ex.Message}");
                return Task.FromResult(false);
            }
        }

        #endregion

        #region Installation Instructions

        /// <summary>
        /// Shows installation instructions for Claude Code CLI
        /// </summary>
        private void ShowClaudeInstallationInstructions()
        {
            string instructions = L("Claude Code is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "RECOMMENDED: Native Installation (Windows)\r\n\r\n" +
                  "Open cmd as administrator and run:\r\n\r\n" +
                  "curl -fsSL https://claude.ai/install.cmd -o install.cmd && install.cmd && del install.cmd\r\n\r\n" +
                  "Then add claude.exe to the PATH environment variable:\r\n" +
                  "C:\\Users\\%username%\\.local\\bin\r\n\r\n" +
                  "ALTERNATIVE: NPM Installation\r\n\r\n" +
                  "If you prefer using NPM, you can install it with:\r\n\r\n" +
                  "npm install -g @anthropic-ai/claude-code\r\n\r\n" +
                  "For more details, visit: https://docs.claude.com/en/docs/claude-code/setup");

            MessageBox.Show(instructions, L("Claude Code Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for Claude Code CLI in WSL
        /// </summary>
        private void ShowClaudeCodeWSLInstallationInstructions()
        {
            string instructions = L("To use Claude Code (WSL), you need to install WSL and Claude Code inside WSL.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "Make sure virtualization is enabled in BIOS.\r\n\r\n" +
                  "Open PowerShell as Administrator and run:\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:Microsoft-Windows-Subsystem-Linux /all /norestart\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart\r\n\r\n" +
                  "wsl --install\r\n\r\n" +
                  "# Start a shell inside of Windows Subsystem for Linux\r\n" +
                  "wsl\r\n\r\n" +
                  "# https://learn.microsoft.com/en-us/windows/dev-environment/javascript/nodejs-on-wsl\r\n" +
                  "# Install Node.js in WSL\r\n" +
                  "curl -o- https://raw.githubusercontent.com/nvm-sh/nvm/master/install.sh | bash\r\n\r\n" +
                  "# In a new tab or after exiting and running `wsl` again to install Node.js\r\n" +
                  "nvm install 22\r\n\r\n" +
                  "# Install and run Claude Code in WSL\r\n" +
                  "npm i -g @anthropic-ai/claude-code\r\n" +
                  "claude");

            MessageBox.Show(instructions, L("Claude Code (WSL) Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for Codex CLI in WSL
        /// </summary>
        private void ShowCodexInstallationInstructions()
        {
            string instructions = L("To use Codex, you need to install WSL and Codex inside WSL.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "Make sure virtualization is enabled in BIOS.\r\n\r\n" +
                  "Open PowerShell as Administrator and run:\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:Microsoft-Windows-Subsystem-Linux /all /norestart\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart\r\n\r\n" +
                  "wsl --install\r\n\r\n" +
                  "# Start a shell inside of Windows Subsystem for Linux\r\n" +
                  "wsl\r\n\r\n" +
                  "# https://learn.microsoft.com/en-us/windows/dev-environment/javascript/nodejs-on-wsl\r\n" +
                  "# Install Node.js in WSL\r\n" +
                  "curl -o- https://raw.githubusercontent.com/nvm-sh/nvm/master/install.sh | bash\r\n\r\n" +
                  "# In a new tab or after exiting and running `wsl` again to install Node.js\r\n" +
                  "nvm install 22\r\n\r\n" +
                  "# Install and run Codex in WSL\r\n" +
                  "npm i -g @openai/codex\r\n" +
                  "codex");

            MessageBox.Show(instructions, L("Codex (WSL) Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for Codex CLI (native Windows)
        /// </summary>
        private void ShowCodexNativeInstallationInstructions()
        {
            string instructions = L("Codex is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "INSTALLATION: NPM Installation\r\n\r\n" +
                  "Open cmd and run:\r\n\r\n" +
                  "npm install -g @openai/codex\r\n\r\n" +
                  "Requirements:\r\n" +
                  "- Node.js installed\r\n" +
                  "- Chat GPT Plus or better paid subscription\r\n\r\n" +
                  "For more details, visit: https://github.com/openai/codex");

            MessageBox.Show(instructions, L("Codex Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for Cursor Agent (requires WSL)
        /// </summary>
        private void ShowCursorAgentInstallationInstructions()
        {
            string instructions = L("To use Cursor Agent, you need to install WSL and cursor-agent.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "Make sure virtualization is enabled in BIOS.\r\n\r\n" +
                  "Open PowerShell as Administrator and run:\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:Microsoft-Windows-Subsystem-Linux /all /norestart\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart\r\n\r\n" +
                  "wsl --install\r\n\r\n" +
                  "Install cursor agent inside WSL:\r\n\r\n" +
                  "wsl \r\n\r\n" +
                  "curl https://cursor.com/install -fsS | bash\r\n\r\n" +
                  "Copy and paste the 2 suggested commands to add cursor to path:\r\n\r\n" +
                  "echo 'export PATH=\"$HOME/.local/bin:$PATH\"' >> ~/.bashrc\r\n" +
                  "source ~/.bashrc\r\n\r\n" +
                  "Start cursor-agent to login:\r\n\r\n" +
                  "cursor-agent");

            MessageBox.Show(instructions, L("Cursor Agent Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for Cursor Agent (native Windows)
        /// </summary>
        private void ShowCursorAgentNativeInstallationInstructions()
        {
            string instructions = L("Cursor Agent is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "INSTALLATION: Native Installation (Windows)\r\n\r\n" +
                  "Open PowerShell and run:\r\n\r\n" +
                  "irm 'https://cursor.com/install?win32=true' | iex\r\n\r\n" +
                  "Then add agent.cmd to the PATH environment variable:\r\n" +
                  "C:\\Users\\%username%\\AppData\\Local\\cursor-agent\r\n\r\n" +
                  "Also install ripgrep (required dependency):\r\n\r\n" +
                  "winget install -e --id BurntSushi.ripgrep.MSVC\r\n\r\n" +
                  "For more details, visit: https://cursor.com");

            MessageBox.Show(instructions, L("Cursor Agent Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for Open Code CLI
        /// </summary>
        private void ShowOpenCodeInstallationInstructions()
        {
            string instructions = L("Open Code is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "INSTALLATION: NPM Installation\r\n\r\n" +
                  "Open cmd and run:\r\n\r\n" +
                  "npm i -g opencode-ai\r\n\r\n" +
                  "Requirements:\r\n" +
                  "- Node.js installed\r\n\r\n" +
                  "For more details, visit: https://opencode.ai");

            MessageBox.Show(instructions, L("Open Code Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for the Devin CLI in WSL
        /// </summary>
        private void ShowDevinInstallationInstructions()
        {
            string instructions = L("To use Devin, you need to install WSL and Devin inside WSL.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "Make sure virtualization is enabled in BIOS.\r\n\r\n" +
                  "Open PowerShell as Administrator and run:\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:Microsoft-Windows-Subsystem-Linux /all /norestart\r\n\r\n" +
                  "dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart\r\n\r\n" +
                  "wsl --install\r\n\r\n" +
                  "Install Devin inside WSL:\r\n\r\n" +
                  "wsl\r\n\r\n" +
                  "curl -fsSL https://cli.devin.ai/install.sh | bash\r\n\r\n" +
                  "Start devin to login:\r\n\r\n" +
                  "devin");

            MessageBox.Show(instructions, L("Devin Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation instructions for PI CLI
        /// </summary>
        private void ShowPiInstallationInstructions()
        {
            string instructions = L("PI is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "INSTALLATION: NPM Installation\r\n\r\n" +
                  "Open cmd and run:\r\n\r\n" +
                  "npm install -g @earendil-works/pi-coding-agent\r\n\r\n" +
                  "Requirements:\r\n" +
                  "- Node.js installed\r\n" +
                  "- Git for Windows (Git Bash) installed for bash support\r\n\r\n" +
                  "For more details, visit: https://pi.dev");

            MessageBox.Show(instructions, L("PI Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ShowAntigravityInstallationInstructions()
        {
            // Expand %LocalAppData%\agy to the actual path so the user can copy it
            // straight into the Environment Variables dialog without guessing.
            string agyPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "agy");

            string instructions =
                L("Antigravity is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                  "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                  "INSTALLATION\r\n\r\n" +
                  "Open PowerShell and run:\r\n\r\n" +
                  "irm https://antigravity.google/cli/install.ps1 | iex\r\n\r\n" +
                  "Then add the install folder to your PATH:\r\n\r\n" +
                  "{0}\r\n\r\n" +
                  "(Open a new terminal afterwards so the updated PATH takes effect.)\r\n\r\n" +
                  "The agent is launched with the 'agy' command.\r\n\r\n" +
                  "For more details, visit: https://antigravity.google/download",
                  agyPath);

            MessageBox.Show(instructions, L("Antigravity Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation/configuration instructions for Reasonix when it is not detected on PATH.
        /// Reasonix is a DeepSeek-native coding agent installed via npm.
        /// </summary>
        private void ShowReasonixInstallationInstructions()
        {
            string instructions =
                L("Reasonix is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                "INSTALLATION\r\n\r\n" +
                "Open a terminal and run:\r\n\r\n" +
                "npm i -g reasonix\r\n\r\n" +
                "(Open a new terminal afterwards so the updated PATH takes effect.)\r\n\r\n" +
                "CONFIGURATION\r\n\r\n" +
                "Set your DeepSeek API key before launching, e.g.:\r\n\r\n" +
                "setx DEEPSEEK_API_KEY sk-...\r\n\r\n" +
                "(or let the Reasonix setup wizard save it.)\r\n\r\n" +
                "The agent is launched with the 'reasonix' command.\r\n\r\n" +
                "For more details, visit: https://github.com/esengine/DeepSeek-Reasonix/releases");

            MessageBox.Show(instructions, L("Reasonix Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation/configuration instructions for Qwen Code when it is not detected on PATH.
        /// Qwen Code is installed via npm; its free Qwen OAuth tier is discontinued, so it needs
        /// a Coding Plan or an API key configured through its own /auth command.
        /// </summary>
        private void ShowQwenCodeInstallationInstructions()
        {
            string instructions =
                L("Qwen Code is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                "INSTALLATION\r\n\r\n" +
                "Requires Node.js 22 or later. Open a terminal and run:\r\n\r\n" +
                "npm install -g @qwen-code/qwen-code@latest\r\n\r\n" +
                "(Open a new terminal afterwards so the updated PATH takes effect.)\r\n\r\n" +
                "CONFIGURATION\r\n\r\n" +
                "Run 'qwen' once in a terminal and type /auth to set up a Coding Plan or an API key.\r\n" +
                "(The free Qwen OAuth sign-in is discontinued.)\r\n\r\n" +
                "The agent is launched with the 'qwen' command.\r\n\r\n" +
                "For more details, visit: https://github.com/QwenLM/qwen-code");

            MessageBox.Show(instructions, L("Qwen Code Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation/configuration instructions for Grok (Grok Build) when it is not
        /// detected on PATH. Grok installs through xAI's PowerShell script into %USERPROFILE%\.grok\bin
        /// and signs in with a grok.com account.
        /// </summary>
        private void ShowGrokInstallationInstructions()
        {
            string instructions =
                L("Grok is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                "INSTALLATION\r\n\r\n" +
                "Open PowerShell and run:\r\n\r\n" +
                "irm https://x.ai/cli/install.ps1 | iex\r\n\r\n" +
                "(Alternatively: winget install xAI.GrokBuild. Open a new terminal afterwards\r\n" +
                "so the updated PATH takes effect.)\r\n\r\n" +
                "CONFIGURATION\r\n\r\n" +
                "Run 'grok login' once in a terminal to sign in with your grok.com account.\r\n\r\n" +
                "The agent is launched with the 'grok' command.\r\n\r\n" +
                "For more details, visit: https://grok.com/build");

            MessageBox.Show(instructions, L("Grok Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows installation/configuration instructions for Devin (native) when it is not
        /// detected on PATH. Devin's native Windows CLI is installed via a PowerShell setup
        /// script that requires Windows Terminal.
        /// </summary>
        private void ShowDevinNativeInstallationInstructions()
        {
            string instructions =
                L("Devin is not installed. A regular CMD terminal will be used instead.\r\n\r\n" +
                "(you may click CTRL+C to copy full instructions)\r\n\r\n" +
                "INSTALLATION\r\n\r\n" +
                "Open Windows Terminal and run:\r\n\r\n" +
                "irm https://static.devin.ai/cli/setup.ps1 | iex\r\n\r\n" +
                "(Installation must be done from Windows Terminal. Open a new terminal\r\n" +
                "afterwards so the updated PATH takes effect.)\r\n\r\n" +
                "Once installed, the 'devin' command works in both Windows Terminal and the\r\n" +
                "regular Command Prompt. The agent is launched with the 'devin' command.\r\n\r\n" +
                "For more details, visit: https://devin.ai");

            MessageBox.Show(instructions, L("Devin Installation"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        #endregion

        #region Provider Switching

        /// <summary>
        /// Handles Open Code menu item click - switches to Open Code provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void OpenCodeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool openCodeAvailable = await IsOpenCodeAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.OpenCode;
            UpdateProviderSelection();
            SaveSettings();

            if (!openCodeAvailable)
            {
                ShowOpenCodeInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.OpenCode);
                }
            }
        }

        /// <summary>
        /// Handles Devin (WSL) menu item click - switches to Devin provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void DevinMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool wslInstalled = await IsWslInstalledAsync();
            bool devinAvailable = false;

            if (wslInstalled)
            {
                devinAvailable = await IsDevinAvailableAsync();
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.Devin;
            UpdateProviderSelection();
            SaveSettings();

            if (!wslInstalled || !devinAvailable)
            {
                ShowDevinInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.Devin);
                }
            }
        }

        /// <summary>
        /// Handles PI menu item click - switches to PI provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void PiMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool piAvailable = await IsPiAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.Pi;
            UpdateProviderSelection();
            SaveSettings();

            if (!piAvailable)
            {
                ShowPiInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.Pi);
                }
            }
        }

        /// <summary>
        /// Handles Antigravity menu item click - switches to Antigravity provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void AntigravityMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool antigravityAvailable = await IsAntigravityAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.Antigravity;
            UpdateProviderSelection();
            SaveSettings();

            if (!antigravityAvailable)
            {
                ShowAntigravityInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.Antigravity);
                }
            }
        }

        /// <summary>
        /// Handles Reasonix menu item click - switches to Reasonix provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void ReasonixMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool reasonixAvailable = await IsReasonixAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.Reasonix;
            UpdateProviderSelection();
            SaveSettings();

            if (!reasonixAvailable)
            {
                ShowReasonixInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.Reasonix);
                }
            }
        }

        /// <summary>
        /// Handles Qwen Code menu item click - switches to Qwen Code provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void QwenCodeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool qwenCodeAvailable = await IsQwenCodeAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.QwenCode;
            UpdateProviderSelection();
            SaveSettings();

            if (!qwenCodeAvailable)
            {
                ShowQwenCodeInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.QwenCode);
                }
            }
        }

        /// <summary>
        /// Handles Grok menu item click - switches to Grok provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void GrokMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool grokAvailable = await IsGrokAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.Grok;
            UpdateProviderSelection();
            SaveSettings();

            if (!grokAvailable)
            {
                ShowGrokInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.Grok);
                }
            }
        }

        /// <summary>
        /// Handles Devin (native) menu item click - switches to the native Windows Devin provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void DevinNativeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool devinAvailable = await IsDevinNativeAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.DevinNative;
            UpdateProviderSelection();
            SaveSettings();

            if (!devinAvailable)
            {
                ShowDevinNativeInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.DevinNative);
                }
            }
        }

        /// <summary>
        /// Handles Claude Code menu item click - switches to Claude Code provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void ClaudeCodeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool claudeAvailable = await IsClaudeCmdAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.ClaudeCode;
            UpdateProviderSelection();
            SaveSettings();

            if (!claudeAvailable)
            {
                ShowClaudeInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.ClaudeCode);
                }
            }
        }

        /// <summary>
        /// Handles Claude Code (WSL) menu item click - switches to Claude Code (WSL) provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void ClaudeCodeWSLMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool claudeWSLAvailable = await IsClaudeCodeWSLAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.ClaudeCodeWSL;
            UpdateProviderSelection();
            SaveSettings();

            if (!claudeWSLAvailable)
            {
                ShowClaudeCodeWSLInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.ClaudeCodeWSL);
                }
            }
        }

        /// <summary>
        /// Handles Codex (WSL) menu item click - switches to Codex (WSL) provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void CodexMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool codexAvailable = await IsCodexCmdAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.Codex;
            UpdateProviderSelection();
            SaveSettings();

            if (!codexAvailable)
            {
                ShowCodexInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.Codex);
                }
            }
        }

        /// <summary>
        /// Handles Codex (native) menu item click - switches to Codex native provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void CodexNativeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool codexNativeAvailable = await IsCodexNativeAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.CodexNative;
            UpdateProviderSelection();
            SaveSettings();

            if (!codexNativeAvailable)
            {
                ShowCodexNativeInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.CodexNative);
                }
            }
        }

        /// <summary>
        /// Handles Cursor Agent menu item click - switches to Cursor Agent provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void CursorAgentMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool wslInstalled = await IsWslInstalledAsync();
            bool cursorAgentInstalled = false;

            if (wslInstalled)
            {
                cursorAgentInstalled = await IsCursorAgentInstalledInWslAsync();
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.CursorAgent;
            UpdateProviderSelection();
            SaveSettings();

            if (!wslInstalled || !cursorAgentInstalled)
            {
                ShowCursorAgentInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.CursorAgent);
                }
            }
        }

        /// <summary>
        /// Handles Cursor Agent (native) menu item click - switches to Cursor Agent native provider
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void CursorAgentNativeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            bool cursorAgentNativeAvailable = await IsCursorAgentNativeAvailableAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Always update the selection regardless of availability
            _settings.SelectedProvider = AiProvider.CursorAgentNative;
            UpdateProviderSelection();
            SaveSettings();

            if (!cursorAgentNativeAvailable)
            {
                ShowCursorAgentNativeInstallationInstructions();
                await StartEmbeddedTerminalAsync(null); // Regular CMD
            }
            else
            {
                if (!await TryStartNativeModeAsync())
                {
                    await StartEmbeddedTerminalAsync(AiProvider.CursorAgentNative);
                }
            }
        }

        /// <summary>
        /// Updates UI to reflect the currently selected provider
        /// </summary>
        private void UpdateProviderSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings == null) return;

            AiProvider? activeProvider = GetActiveOrSelectedProvider();

            // Update menu item checkmarks
            ClaudeCodeMenuItem.IsChecked = activeProvider == AiProvider.ClaudeCode;
            ClaudeCodeWSLMenuItem.IsChecked = activeProvider == AiProvider.ClaudeCodeWSL;
            CodexNativeMenuItem.IsChecked = activeProvider == AiProvider.CodexNative;
            CodexMenuItem.IsChecked = activeProvider == AiProvider.Codex;
            CursorAgentNativeMenuItem.IsChecked = activeProvider == AiProvider.CursorAgentNative;
            CursorAgentMenuItem.IsChecked = activeProvider == AiProvider.CursorAgent;
            OpenCodeMenuItem.IsChecked = activeProvider == AiProvider.OpenCode;
            DevinMenuItem.IsChecked = activeProvider == AiProvider.Devin;
            PiMenuItem.IsChecked = activeProvider == AiProvider.Pi;
            AntigravityMenuItem.IsChecked = activeProvider == AiProvider.Antigravity;
            ReasonixMenuItem.IsChecked = activeProvider == AiProvider.Reasonix;
            QwenCodeMenuItem.IsChecked = activeProvider == AiProvider.QwenCode;
            GrokMenuItem.IsChecked = activeProvider == AiProvider.Grok;
            DevinNativeMenuItem.IsChecked = activeProvider == AiProvider.DevinNative;

            // Update GroupBox header to show the running provider when a terminal is active.
            // The header is hidden only when the terminal is on top (inverted horizontal
            // layout), where it is redundant with the tool window title. In a vertical
            // (side-by-side) split the terminal sits beside the prompt, so keep it visible.
            string providerName = GetProviderDisplayName(activeProvider);
            bool terminalOnTop = _settings?.InvertLayout == true
                && _settings?.SelectedLayoutOrientation == LayoutOrientation.Horizontal;
            if (terminalOnTop)
            {
                TerminalGroupBox.Header = null;
            }
            else
            {
                TerminalGroupBox.Header = new System.Windows.Controls.TextBlock { Text = providerName, Opacity = 0.93 };
            }

            UpdateInlineUsagePanelVisibility();

            // Swap the configurable features between dedicated toolbar buttons and the "⚙"
            // menu, applying provider constraints (Show Usage and Session History are
            // Claude/Devin-only). It also owns the model button, whose visibility depends on
            // the provider and on whether a console is there to type into.
            RefreshToolbarLayout();

            // Reflect the running provider immediately in the VS tool window title.
            UpdateToolWindowTitle(GetProviderDisplayName(activeProvider));
        }

        /// <summary>
        /// Central swap between one-click toolbar buttons and "⚙" menu entries for the
        /// configurable features. For each feature: when its constraint holds AND the user
        /// promoted it (Settings → Toolbar), it shows as a toolbar button and is hidden from
        /// the menu; otherwise it stays in the menu (constraint permitting) and the button is
        /// hidden. Features whose constraint is not met are hidden from both places.
        /// See <see cref="ToolbarButton"/> and ClaudeCodeControl.SettingsDialog.cs.
        /// </summary>
        private void RefreshToolbarLayout()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings == null) return;

            // The strip is Left-aligned in XAML (v177: one scroller holding every button). This
            // pins it back to the right edge for users who want the older look. Only the position
            // of a strip narrower than the row changes - the DockPanel still caps the scroller at
            // the remaining width, so overflow scrolling behaves identically.
            if (RightButtonsScroller != null)
            {
                RightButtonsScroller.HorizontalAlignment = _settings.ToolbarButtonsRightAligned
                    ? System.Windows.HorizontalAlignment.Right
                    : System.Windows.HorizontalAlignment.Left;
            }

            var promoted = _settings.VisibleToolbarButtons
                ?? new System.Collections.Generic.List<ToolbarButton>();

            // Apply the button/menu swap for one feature.
            void Apply(ToolbarButton id, bool constraintOk,
                System.Windows.Controls.Button button, System.Windows.Controls.MenuItem menuItem)
            {
                (bool asButton, bool asMenu) = ResolveToolbarPlacement(constraintOk, promoted.Contains(id));
                if (button != null) button.Visibility = asButton ? Visibility.Visible : Visibility.Collapsed;
                if (menuItem != null) menuItem.Visibility = asMenu ? Visibility.Visible : Visibility.Collapsed;
            }

            // Native mode runs the agent headless, so anything whose only implementation is typing
            // into a console window has nothing to act on. Those controls are hidden rather than
            // disabled: a permanently greyed button in a mode the user chose reads as breakage.
            // Everything else stays — Restart, View Changes, Session History, Show Usage,
            // Set Working Directory and Send Build Errors all work through paths native mode shares.
            // Detach is the one exception: it is dropped from native mode's own toolbar entirely
            // (see the dedicated comment at its Apply call below).
            bool hasConsole = !IsNativeModeActive;

            // Every configurable feature is always offered (button when promoted, otherwise menu
            // entry). Features that only apply to certain providers or workspaces — View Changes
            // (git repo only), Session History (Claude/Codex), Show Usage (Claude/Devin only) —
            // are no longer hidden for the active agent; instead each shows a friendly explanation
            // at click time when it isn't applicable (issue #97).

            // Updating the CLI always works: the terminal path types the installer into the console,
            // and native mode runs it in its own console window and resumes the conversation afterward
            // (UpdateNativeAgentAsync).
            Apply(ToolbarButton.UpdateAgent, true, UpdateAgentToolbarButton, UpdateAgentMenuItem);
            // Detach means "give this conversation its own tab" for the terminal — it re-parents the
            // embedded console window. Native mode reuses the same button/click handler to move the
            // chat view between the panel and its own document tab (ToggleChatTabAsync). Re-enabled
            // for native mode in v177.0: closing the tab now reopens it rather than leaving the
            // conversation docked in the panel, so this ⧉ is the deliberate way to dock it there and
            // back. Issue #151 round 4's "lone floating ⧉ in an empty panel" concern still holds for
            // the chat-in-its-own-tab state — the IsChatDetachedToOwnTab block below collapses the
            // whole panel toolbar there, and the reachable copy in that state is the composer mirror
            // added at the end of this method.
            Apply(ToolbarButton.DetachTerminal, true, DetachToolbarButton, DetachTerminalMenuItem);
            Apply(ToolbarButton.RestartAgent, true, RestartTerminalButton, RestartTerminalMenuItem);
            Apply(ToolbarButton.ViewChanges, true, ViewChangesToolbarButton, ViewChangesMenuItem);
            Apply(ToolbarButton.SessionHistory, true, SessionHistoryToolbarButton, SessionHistoryViewMenuItem);
            Apply(ToolbarButton.ShowUsage, true, ShowUsageToolbarButton, ShowUsageViewMenuItem);
            Apply(ToolbarButton.SetWorkingDirectory, true, SetWorkingDirectoryToolbarButton, SetWorkingDirectoryMenuItem);
            Apply(ToolbarButton.SendBuildErrors, true, SendBuildErrorsToolbarButton, SendBuildErrorsMenuItem);
            Apply(ToolbarButton.GenerateCommitMessage, true, GenerateCommitMessageToolbarButton, GenerateCommitMessageMenuItem);
            Apply(ToolbarButton.GenerateCommitMessageAndPush, true, GenerateCommitMessageAndPushToolbarButton, GenerateCommitMessageAndPushMenuItem);
            // Offered for every agent and explained at click time when the agent is not Claude Code,
            // like Session History and Show Usage (issue #97).
            Apply(ToolbarButton.RecommendModel, true, RecommendModelToolbarButton, RecommendModelMenuItem);
            Apply(ToolbarButton.GitHubIssues, true, GitHubIssuesToolbarButton, GitHubIssuesMenuItem);

            // The model button (🤖) is console-only from top to bottom: every entry either sends a
            // command to the CLI's TUI ("/model <name>", the effort slider's "/effort") or changes
            // the model the next launch starts with, and Change Account, Set Language and Install
            // Caveman are scripted key sequences against that TUI. In native mode the chat composer
            // owns agent, model, effort and permissions, so the button is hidden instead of
            // silently doing nothing.
            AiProvider? modelProvider = GetActiveOrSelectedProvider();
            bool hasModelMenu = IsClaudeProvider(modelProvider) || ProviderHasModelCatalog(modelProvider);
            if (ModelDropdownButton != null)
            {
                ModelDropdownButton.Visibility = (hasConsole && hasModelMenu)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            // The Tools dropdown button is shown only when at least one feature is parked in it
            // (not promoted to its own button, and its constraint allows it). When every feature is
            // a toolbar button the dropdown is empty, so it collapses instead of showing an empty menu.
            bool anyInDropdown =
                IsMenuItemVisible(UpdateAgentMenuItem) ||
                IsMenuItemVisible(RestartTerminalMenuItem) ||
                IsMenuItemVisible(DetachTerminalMenuItem) ||
                IsMenuItemVisible(ViewChangesMenuItem) ||
                IsMenuItemVisible(SessionHistoryViewMenuItem) ||
                IsMenuItemVisible(ShowUsageViewMenuItem) ||
                IsMenuItemVisible(SetWorkingDirectoryMenuItem) ||
                IsMenuItemVisible(SendBuildErrorsMenuItem) ||
                IsMenuItemVisible(GenerateCommitMessageMenuItem) ||
                IsMenuItemVisible(GenerateCommitMessageAndPushMenuItem) ||
                IsMenuItemVisible(RecommendModelMenuItem) ||
                IsMenuItemVisible(GitHubIssuesMenuItem);
            // The user can also hide ☰ altogether (Settings → Toolbar, v280.0); the unpromoted features
            // are then unreachable, which the Toolbar tab warns about.
            bool showTools = anyInDropdown && _settings.ShowToolsMenuButton;
            if (ToolsDropdownButton != null)
                ToolsDropdownButton.Visibility = showTools ? Visibility.Visible : Visibility.Collapsed;
            ChatTranscript?.SetToolsMenuHasItems(showTools);

            // Parallel session tabs (_nativeSessions) have no toolbar of their own — their composer is
            // always ComposerMode.Full (ShowSessionInTabAsync), so it needs the ☰ has-items flag mirrored
            // the same way the default session's tab gets it above.
            List<ChatTranscriptView> parallelTranscripts;
            lock (_sessionLock)
            {
                parallelTranscripts = _nativeSessions.Values
                    .Select(s => s.ChatTranscript)
                    .Where(t => t != null)
                    .ToList();
            }
            foreach (ChatTranscriptView sessionTranscript in parallelTranscripts)
            {
                sessionTranscript.SetToolsMenuHasItems(showTools);
            }

            // Issue #151 follow-up: once the chat has its own tab, every one of these toolbar Buttons is
            // mirrored there (Change C) — leaving both copies visible is just clutter (and the reporter's
            // screenshot). Collapse the panel's own copies down to ⧉ (the only way back) whenever the
            // chat has actually left; while it's still docked (ActionsOnly) the panel is the only surface
            // open, so its own toolbar stays put.
            //
            // The MenuItems are a different story: unlike the toolbar buttons, the composer's ☰ Tools
            // mirror has no menu items of its own to fall back on — OnComposerConfigMenuClicked reopens
            // this exact ToolsContextMenu instance re-anchored to the composer button, rather than a
            // second copy. Collapsing these MenuItems here used to undo the button/menu swap the Apply()
            // calls above had just computed, so every unpromoted feature vanished the moment native mode
            // put the chat in its own tab — the ☰ button opened, but the dropdown was empty.
            if (IsChatDetachedToOwnTab)
            {
                foreach (ToolbarButton id in DefaultToolbarButtonOrder)
                {
                    System.Windows.Controls.Button btn = GetToolbarButtonControl(id);
                    if (btn != null) btn.Visibility = Visibility.Collapsed;
                }
                if (ModelDropdownButton != null) ModelDropdownButton.Visibility = Visibility.Collapsed;
                if (ToolsDropdownButton != null) ToolsDropdownButton.Visibility = Visibility.Collapsed;
                if (CustomCommandsButton != null) CustomCommandsButton.Visibility = Visibility.Collapsed;
                if (MenuDropdownButton != null) MenuDropdownButton.Visibility = Visibility.Collapsed;

                // AttachDropdownButton sits in the toolbar strip (RightButtonsPanel), not inside
                // PromptGroupBox — so auto-hiding the prompt box (ApplyPromptPanelHiddenState) does not
                // take it with it. It only makes sense next to the prompt text box it acts on, which is
                // exactly what just got hidden. SendPromptButton lives inside the prompt box now (issue
                // #186) and goes with it; it is collapsed here too so a later un-hide starts from a known state.
                if (AttachDropdownButton != null) AttachDropdownButton.Visibility = Visibility.Collapsed;
                if (SendPromptButton != null) SendPromptButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                // Issue #151 round 10: the collapses above were one-way for ⚙, ⚡, 📎 and ▶. Every other
                // control in that block is recomputed from scratch earlier in this method (the Apply()
                // loop for the feature buttons, the hasConsole/hasModelMenu gate for 🤖, anyInDropdown
                // for ☰), so it comes back by itself — these four have no such authority, so once the
                // chat had been detached to its own tab they stayed collapsed forever. Turning native
                // mode back off dropped straight into this else-branch with nothing restoring them,
                // which is how the classic terminal panel lost its ⚙ Settings/Agent button (and the 📎
                // attach button) with no way left to reach either.
                if (MenuDropdownButton != null) MenuDropdownButton.Visibility = Visibility.Visible;

                // 📎 is terminal-only since v291.0: with the chat docked in the panel its action row
                // already carries the composer's own 📎, so the panel's copy was a duplicate.
                if (AttachDropdownButton != null) AttachDropdownButton.Visibility = hasConsole ? Visibility.Visible : Visibility.Collapsed;

                // Each of these two has its own rule, so defer rather than forcing Visible: ▶ Send is
                // for send-with-Enter-off only, and ⚡ hides when no custom commands are configured.
                if (SendPromptButton != null)
                {
                    SendPromptButton.Visibility = ShouldShowSendButton
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                RefreshCustomCommandsButton();
            }

            // Issue #151 round 9: collapsing every control inside ControlsRow/CheckboxRow still left
            // both rows reserving height — the ◀/▶ scroll arrows are Hidden rather than Collapsed by
            // design (so the row's footprint doesn't jump as they come and go), and the empty file-chips
            // row contributes its own margins. With the prompt box auto-hidden in this state too, that
            // showed up as a dead strip between the panel's title bar and the usage bars, which are the
            // only thing left in the panel once the chat owns its tab.
            Visibility panelRows = IsChatDetachedToOwnTab ? Visibility.Collapsed : Visibility.Visible;
            if (ControlsRow != null) ControlsRow.Visibility = panelRows;
            if (CheckboxRow != null) CheckboxRow.Visibility = panelRows;

            // Issue #168: with the toolbar gone the panel holds nothing that leads back to the chat, so
            // a tab VS hid (or the user lost) was unreachable. 💬 Show Chat takes ControlsRow's place.
            if (ShowChatTabButton != null)
            {
                ShowChatTabButton.Visibility = IsChatDetachedToOwnTab ? Visibility.Visible : Visibility.Collapsed;
            }

            // Keep the detach control's icon/tooltip in sync with the detached state. Native mode
            // tracks its own "detached" concept (the chat owns its tab, IsChatDetachedToOwnTab) rather
            // than _isTerminalDetached, which never gets set while native mode is active — passing
            // _isTerminalDetached unconditionally left the ☰ Tools menu's "Detach Chat to Separate Tab"
            // header stuck on the un-detached wording every time this ran after the chat had already
            // moved to its tab (e.g. ToolsContextMenu_Opened calls RefreshToolbarLayout on every open).
            UpdateDetachButtonIcon(IsNativeModeActive ? IsChatDetachedToOwnTab : _isTerminalDetached);

            // Issue #151 (Change C): mirror the same promoted set into the chat tab's own composer,
            // reading each button's actual glyph/tooltip off the panel control so the mirror can never
            // drift out of sync with it. RestartAgent is left out of the promoted loop — it is already
            // covered by the composer's own ↻ restart button (see ComposerClearButton).
            //
            // v177.0 round 4 (Daniel: "leave detach icon only in the tools menu, it will not be very
            // used" — extended to the tab): DetachTerminal used to be force-mirrored here as a
            // standalone "⧉" icon regardless of promotion, so it wouldn't be stranded once the panel's
            // whole toolbar (☰ included) collapsed behind the chat's own tab. That is no longer needed
            // — the composer's ☰ Tools button reopens this exact ToolsContextMenu (OnComposerConfigMenuClicked),
            // which already carries DetachTerminalMenuItem whenever Detach isn't promoted — so ⧉ now
            // follows the same promoted/menu rule as every other feature, on both surfaces.
            if (ChatTranscript != null)
            {
                if (IsNativeModeActive)
                {
                    var mirrored = new System.Collections.Generic.List<(string Id, object Content, object ToolTip)>();
                    foreach (ToolbarButton id in GetEffectiveToolbarOrder())
                    {
                        if (id == ToolbarButton.RestartAgent) continue;

                        // 📎 and 🤖 have no mirror: the composer's own 📎 sits among the session
                        // actions and its selectors stand in for the 🤖 menu.
                        if (IsPanelOnlyToolbarControl(id)) continue;

                        // The composer has its own ☰ ⚡ ⚙ and 🕘 (Session History, which also targets the
                        // tab it is clicked in); they are passed by id only, at their configured place in
                        // the order, and ChatTranscriptView slots its own button in there. ☰ and ⚡ still
                        // hide themselves when they would open an empty menu.
                        if (!IsToolbarFeature(id) || id == ToolbarButton.SessionHistory)
                        {
                            if (id == ToolbarButton.SessionHistory && !promoted.Contains(id)) continue;
                            mirrored.Add((id.ToString(), null, null));
                            continue;
                        }

                        if (!promoted.Contains(id)) continue;

                        System.Windows.Controls.Button source = GetToolbarButtonControl(id);
                        if (source == null) continue;

                        // DetachToolbarButton's Content is a live Viewbox (DetachButtonIcon, a hand-drawn
                        // vector arrow) that WPF can only parent once — reusing that same reference here
                        // would rip the icon out of the panel's own button the moment this mirror runs.
                        // Every other toolbar button's Content is a plain string/emoji, which is a value
                        // safe to reuse on a second Button. This only matters if the user promotes ⧉ to a
                        // real toolbar button (it defaults to the ☰ Tools menu — see round 4 above).
                        object mirroredContent = id == ToolbarButton.DetachTerminal ? "⧉" : source.Content;

                        mirrored.Add((id.ToString(), mirroredContent, source.ToolTip));
                    }

                    ChatTranscript.SetPromotedButtons(mirrored);

                    // Parallel session tabs (_nativeSessions) are always ComposerMode.Full but have no
                    // docked panel of their own to promote buttons from — mirror the same set there too,
                    // so every open tab shows identical toolbar buttons instead of just ⚡/☰/⚙.
                    foreach (ChatTranscriptView sessionTranscript in parallelTranscripts)
                    {
                        if (ReferenceEquals(sessionTranscript, ChatTranscript)) continue;
                        sessionTranscript.SetPromotedButtons(mirrored);
                    }
                }
                else
                {
                    ChatTranscript.SetPromotedButtons(null);
                    foreach (ChatTranscriptView sessionTranscript in parallelTranscripts)
                    {
                        if (ReferenceEquals(sessionTranscript, ChatTranscript)) continue;
                        sessionTranscript.SetPromotedButtons(null);
                    }
                }
            }
        }

        private static bool IsMenuItemVisible(System.Windows.Controls.MenuItem item)
            => item != null && item.Visibility == Visibility.Visible;

        /// <summary>
        /// Where one feature shows: its own toolbar button when promoted, otherwise a ☰ Tools entry —
        /// never both, and neither only when the feature does not apply at all (<paramref name="constraintOk"/>).
        /// </summary>
        internal static (bool AsButton, bool AsMenu) ResolveToolbarPlacement(bool constraintOk, bool promoted)
        {
            bool asButton = constraintOk && promoted;
            return (asButton, constraintOk && !asButton);
        }

        /// <summary>
        /// Default left-to-right order of the toolbar: the configurable features, then the toolbar's own
        /// ☰ ⚡ ⚙ (movable since v280.0, in the order they had before).
        /// </summary>
        internal static readonly ToolbarButton[] DefaultToolbarButtonOrder =
        {
            ToolbarButton.UpdateAgent, ToolbarButton.DetachTerminal, ToolbarButton.RestartAgent,
            ToolbarButton.ViewChanges, ToolbarButton.SessionHistory, ToolbarButton.ShowUsage,
            ToolbarButton.SetWorkingDirectory, ToolbarButton.SendBuildErrors,
            ToolbarButton.GenerateCommitMessage, ToolbarButton.GenerateCommitMessageAndPush,
            ToolbarButton.RecommendModel, ToolbarButton.GitHubIssues,
            ToolbarButton.AttachMenu, ToolbarButton.ToolsMenu, ToolbarButton.CustomCommands,
            ToolbarButton.ModelMenu, ToolbarButton.Settings
        };

        /// <summary>
        /// A feature that is either a toolbar button or a ☰ Tools entry, as opposed to the toolbar's own
        /// 📎 ☰ ⚡ 🤖 ⚙, which only have a position.
        /// </summary>
        internal static bool IsToolbarFeature(ToolbarButton b)
            => b != ToolbarButton.ToolsMenu && b != ToolbarButton.CustomCommands && b != ToolbarButton.Settings
               && !IsPanelOnlyToolbarControl(b);

        /// <summary>
        /// 📎 and 🤖 exist only on the panel: the chat tab's composer has its own 📎 among the session
        /// actions and its selectors replace the 🤖 menu, so neither is mirrored there (v291.0).
        /// </summary>
        internal static bool IsPanelOnlyToolbarControl(ToolbarButton b)
            => b == ToolbarButton.AttachMenu || b == ToolbarButton.ModelMenu;

        /// <summary>
        /// Returns the configured order, completed with any buttons missing from the saved list and
        /// stripped of unknowns/duplicates — so it always contains every <see cref="ToolbarButton"/>
        /// exactly once in a valid order.
        /// </summary>
        private System.Collections.Generic.List<ToolbarButton> GetEffectiveToolbarOrder()
            => NormalizeToolbarOrder(_settings?.ToolbarButtonOrder);

        /// <summary>
        /// A button the saved order lacks (added in a newer version) is slotted in where the default
        /// order has it: right before the first of its default successors the user kept, or at the end
        /// when none follows. Appending it blindly moved 📎 and 🤖 from their places to the end of every
        /// existing user's toolbar when they joined the order in v291.0.
        /// </summary>
        internal static System.Collections.Generic.List<ToolbarButton> NormalizeToolbarOrder(
            System.Collections.Generic.IEnumerable<ToolbarButton> saved)
        {
            var order = new System.Collections.Generic.List<ToolbarButton>();
            if (saved != null)
            {
                foreach (var b in saved)
                    if (System.Array.IndexOf(DefaultToolbarButtonOrder, b) >= 0 && !order.Contains(b))
                        order.Add(b);
            }

            for (int i = 0; i < DefaultToolbarButtonOrder.Length; i++)
            {
                ToolbarButton missing = DefaultToolbarButtonOrder[i];
                if (order.Contains(missing)) continue;

                int insertAt = order.Count;
                for (int j = i + 1; j < DefaultToolbarButtonOrder.Length; j++)
                {
                    int successorAt = order.IndexOf(DefaultToolbarButtonOrder[j]);
                    if (successorAt >= 0)
                    {
                        insertAt = successorAt;
                        break;
                    }
                }
                order.Insert(insertAt, missing);
            }
            return order;
        }

        private System.Windows.Controls.Button GetToolbarButtonControl(ToolbarButton b)
        {
            switch (b)
            {
                case ToolbarButton.UpdateAgent: return UpdateAgentToolbarButton;
                case ToolbarButton.DetachTerminal: return DetachToolbarButton;
                case ToolbarButton.RestartAgent: return RestartTerminalButton;
                case ToolbarButton.ViewChanges: return ViewChangesToolbarButton;
                case ToolbarButton.SessionHistory: return SessionHistoryToolbarButton;
                case ToolbarButton.ShowUsage: return ShowUsageToolbarButton;
                case ToolbarButton.SetWorkingDirectory: return SetWorkingDirectoryToolbarButton;
                case ToolbarButton.SendBuildErrors: return SendBuildErrorsToolbarButton;
                case ToolbarButton.GenerateCommitMessage: return GenerateCommitMessageToolbarButton;
                case ToolbarButton.GenerateCommitMessageAndPush: return GenerateCommitMessageAndPushToolbarButton;
                case ToolbarButton.RecommendModel: return RecommendModelToolbarButton;
                case ToolbarButton.GitHubIssues: return GitHubIssuesToolbarButton;
                case ToolbarButton.ToolsMenu: return ToolsDropdownButton;
                case ToolbarButton.CustomCommands: return CustomCommandsButton;
                case ToolbarButton.Settings: return MenuDropdownButton;
                case ToolbarButton.AttachMenu: return AttachDropdownButton;
                case ToolbarButton.ModelMenu: return ModelDropdownButton;
                default: return null;
            }
        }

        private System.Windows.Controls.MenuItem GetToolbarMenuItemControl(ToolbarButton b)
        {
            switch (b)
            {
                case ToolbarButton.UpdateAgent: return UpdateAgentMenuItem;
                case ToolbarButton.DetachTerminal: return DetachTerminalMenuItem;
                case ToolbarButton.RestartAgent: return RestartTerminalMenuItem;
                case ToolbarButton.ViewChanges: return ViewChangesMenuItem;
                case ToolbarButton.SessionHistory: return SessionHistoryViewMenuItem;
                case ToolbarButton.ShowUsage: return ShowUsageViewMenuItem;
                case ToolbarButton.SetWorkingDirectory: return SetWorkingDirectoryMenuItem;
                case ToolbarButton.SendBuildErrors: return SendBuildErrorsMenuItem;
                case ToolbarButton.GenerateCommitMessage: return GenerateCommitMessageMenuItem;
                case ToolbarButton.GenerateCommitMessageAndPush: return GenerateCommitMessageAndPushMenuItem;
                case ToolbarButton.RecommendModel: return RecommendModelMenuItem;
                case ToolbarButton.GitHubIssues: return GitHubIssuesMenuItem;
                default: return null;
            }
        }

        /// <summary>
        /// Applies the configured feature order to both the toolbar feature buttons (moved to the
        /// front of the right-hand button panel, ahead of the ☰/🤖/⚙ buttons) and the ☰ Tools
        /// dropdown items. Called at startup and after the Toolbar settings are applied — not on every
        /// RefreshToolbarLayout, to avoid reshuffling while a menu is open.
        /// </summary>
        private void ReorderToolbarControls()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var order = GetEffectiveToolbarOrder();

            if (RightButtonsPanel != null)
            {
                // Every button in the strip is in the order (📎 and 🤖 included since v291.0), so this
                // is the whole layout — nothing is kept next to a neighbour behind the user's back.
                ApplyToolbarButtonOrder(RightButtonsPanel,
                    order.Select(b => (System.Windows.UIElement)GetToolbarButtonControl(b)).ToList());
            }

            if (ToolsContextMenu != null)
            {
                ApplyToolsMenuOrder(ToolsContextMenu,
                    order.Select(b => (object)GetToolbarMenuItemControl(b)).ToList());
            }

            // ▶ Send is not in the order; when it sits in the strip, put it back just left of 📎.
            ApplySendButtonPlacement();
        }

        /// <summary>
        /// Moves <paramref name="ordered"/> (nulls and controls not in the panel skipped) to the front of
        /// <paramref name="panel"/> in that order.
        /// </summary>
        internal static void ApplyToolbarButtonOrder(System.Windows.Controls.Panel panel,
            System.Collections.Generic.IReadOnlyList<System.Windows.UIElement> ordered)
        {
            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                var btn = ordered[i];
                if (btn == null || !panel.Children.Contains(btn)) continue;
                panel.Children.Remove(btn);
                panel.Children.Insert(0, btn);
            }
        }

        /// <summary>Moves <paramref name="ordered"/> (nulls and foreign items skipped) to the front of the menu in that order.</summary>
        internal static void ApplyToolsMenuOrder(System.Windows.Controls.ItemsControl menu,
            System.Collections.Generic.IReadOnlyList<object> ordered)
        {
            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                var item = ordered[i];
                if (item == null || !menu.Items.Contains(item)) continue;
                menu.Items.Remove(item);
                menu.Items.Insert(0, item);
            }
        }

        // Issue #151 round 7: the panel's toolbar row (RightButtonsPanel) had no overflow handling,
        // so a narrow tool window with several buttons promoted would push ☰/⚡/🤖/⚙ — including
        // Settings, which has no fallback anywhere else — past the visible edge with no indication
        // anything was hidden. v177.0 folded every panel-toolbar button into this one strip, so the
        // ◀/▶ pair now scrolls the whole toolbar. Mirrors the ◀/▶ scroll handling already used by
        // the native-mode composer's action row (ChatTranscriptView.xaml.cs).
        private void RightButtonsScroller_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (RightButtonsScroller.ScrollableWidth <= 0)
            {
                return;
            }

            RightButtonsScroller.ScrollToHorizontalOffset(RightButtonsScroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        }

        private const double RightButtonsScrollStep = 90;

        private void RightButtonsScrollLeftButton_Click(object sender, RoutedEventArgs e)
        {
            RightButtonsScroller.ScrollToHorizontalOffset(RightButtonsScroller.HorizontalOffset - RightButtonsScrollStep);
        }

        private void RightButtonsScrollRightButton_Click(object sender, RoutedEventArgs e)
        {
            RightButtonsScroller.ScrollToHorizontalOffset(RightButtonsScroller.HorizontalOffset + RightButtonsScrollStep);
        }

        // Hidden, not Collapsed: both arrows are docked, so a Collapsed button would give its slice
        // back and shift the scroller every time an arrow appeared or disappeared. Hidden keeps the
        // slice reserved either way — only the buttons underneath scroll, the toolbar's own
        // footprint never changes.
        //
        // Issue #151 round 9: both arrows show together as soon as the row can scroll at all,
        // greyed out at each end instead of vanishing. Hiding the one that has nowhere to go left
        // a single lone arrow on screen, which reads as decoration rather than as "there is more
        // over here" — the reporter didn't recognize the row as scrollable at all.
        //
        // v291.0: while nothing scrolls, both arrow slots collapse, so the strip sits flush against
        // whichever edge it is aligned to. The left slot used to stay Hidden (reserved) so the strip
        // would not shift when the arrows appeared, but that reserved slice read as an unexplained
        // gap before the first button; the right-aligned strip had already given up its ▶ slice for
        // the same reason, so this just makes the two sides behave alike. The one-slot shift when
        // the row starts to scroll is the price, as it already was on the right.
        //
        // v304.0: whether the row overflows is judged against the room it would have without the
        // arrows. The arrows' own slots used to count, so once they showed up the row had to be
        // widened by their width before they went away again, and a toolbar first laid out narrow
        // (VS start) kept them after reaching its full width.
        private void RightButtonsScroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            bool canScroll = ScrollArrows.ContentOverflows(
                RightButtonsScroller.ExtentWidth,
                RightButtonsScroller.ViewportWidth,
                ScrollArrows.ShownWidth(RightButtonsScrollLeftButton) + ScrollArrows.ShownWidth(RightButtonsScrollRightButton));
            Visibility arrows = canScroll ? Visibility.Visible : Visibility.Collapsed;

            RightButtonsScrollLeftButton.Visibility = arrows;
            RightButtonsScrollRightButton.Visibility = arrows;

            RightButtonsScrollLeftButton.IsEnabled = canScroll && RightButtonsScroller.HorizontalOffset > 0.5;
            RightButtonsScrollRightButton.IsEnabled = canScroll
                && RightButtonsScroller.HorizontalOffset < RightButtonsScroller.ScrollableWidth - 0.5;
        }

        private AiProvider? GetActiveOrSelectedProvider()
        {
            if (_currentRunningProvider.HasValue)
            {
                return _currentRunningProvider.Value;
            }

            if (terminalHandle != IntPtr.Zero && IsWindow(terminalHandle))
            {
                return null;
            }

            return _settings?.SelectedProvider;
        }

        private static bool IsClaudeProvider(AiProvider? provider)
        {
            return provider == AiProvider.ClaudeCode || provider == AiProvider.ClaudeCodeWSL;
        }

        private static bool IsCodexProvider(AiProvider? provider)
        {
            return provider == AiProvider.Codex || provider == AiProvider.CodexNative;
        }

        private static bool IsCursorAgentProvider(AiProvider? provider)
        {
            return provider == AiProvider.CursorAgent || provider == AiProvider.CursorAgentNative;
        }

        /// <summary>
        /// Updates the tool window title to reflect the current provider/model
        /// </summary>
        /// <param name="title">Tool window title</param>
        private void UpdateToolWindowTitle(string title)
        {
            try
            {
#pragma warning disable VSSDK007, VSTHRD110 // Fire-and-forget to avoid blocking the caller
                _ = ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    _toolWindow?.UpdateTitle(title);
                    _detachedTerminalWindow?.UpdateCaption(title);
                });
#pragma warning restore VSSDK007, VSTHRD110
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error updating tool window title: {ex.Message}");
            }
        }

        /// <summary>
        /// Gets the provider name without model detail for compact labels inside the control.
        /// </summary>
        private string GetProviderDisplayName(AiProvider? provider)
        {
            switch (provider)
            {
                case AiProvider.CursorAgentNative:
                case AiProvider.CursorAgent:
                    return "Cursor Agent";
                case AiProvider.CodexNative:
                case AiProvider.Codex:
                    return "Codex";
                case AiProvider.ClaudeCodeWSL:
                case AiProvider.ClaudeCode:
                    return "Claude Code";
                case AiProvider.OpenCode:
                    return "Open Code";
                case AiProvider.Devin:
                    return "Devin";
                case AiProvider.DevinNative:
                    return "Devin";
                case AiProvider.Pi:
                    return "PI";
                case AiProvider.Antigravity:
                    return "Antigravity";
                case AiProvider.Reasonix:
                    return "Reasonix";
                case AiProvider.QwenCode:
                    return "Qwen Code";
                case AiProvider.Grok:
                    return "Grok";
                default:
                    return "CMD";
            }
        }

        #endregion

        #region Menu Handlers

        /// <summary>
        /// Handles set terminal type menu item click - shows dialog to select Command Prompt or Windows Terminal
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void SetTerminalTypeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            TerminalType currentType = _settings.SelectedTerminalType;

            // Resolve VS theme colors for the dialog
            System.Windows.Media.Brush themeBg;
            System.Windows.Media.Brush themeFg;
            try
            {
                themeBg = (System.Windows.Media.SolidColorBrush)FindResource(VsBrushes.WindowKey);
                themeFg = (System.Windows.Media.SolidColorBrush)FindResource(VsBrushes.WindowTextKey);
            }
            catch
            {
                themeBg = System.Windows.SystemColors.WindowBrush;
                themeFg = System.Windows.SystemColors.WindowTextBrush;
            }

            // Show a simple dialog with radio button options
            var window = new System.Windows.Window
            {
                Title = L("Select Terminal Type"),
                Width = 400,
                Height = 240,
                WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
                ResizeMode = System.Windows.ResizeMode.NoResize,
                Background = themeBg,
                Foreground = themeFg,
                ShowInTaskbar = false
            };

            // Try to set owner to VS main window
            try
            {
                window.Owner = System.Windows.Application.Current?.MainWindow;
            }
            catch
            {
                // Ignore if owner cannot be set
            }

            var grid = new System.Windows.Controls.Grid();
            grid.Margin = new System.Windows.Thickness(15);
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });

            var stackPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Vertical
            };

            // Command Prompt option
            var cmdRadio = new System.Windows.Controls.RadioButton
            {
                Content = L("Command Prompt (default)"),
                Margin = new System.Windows.Thickness(0, 10, 0, 15),
                IsChecked = currentType == TerminalType.CommandPrompt,
                Foreground = themeFg
            };
            stackPanel.Children.Add(cmdRadio);

            // Windows Terminal option
            var wtRadio = new System.Windows.Controls.RadioButton
            {
                Content = L("Windows Terminal (better emoji/unicode support)"),
                Margin = new System.Windows.Thickness(0, 0, 0, 15),
                IsChecked = currentType == TerminalType.WindowsTerminal,
                Foreground = themeFg
            };
            stackPanel.Children.Add(wtRadio);

            // Note label
            var noteLabel = new System.Windows.Controls.TextBlock
            {
                Text = L("Note: Windows Terminal requires installation. If not found, it will show installation instructions."),
                FontSize = 11,
                Foreground = themeFg,
                TextWrapping = System.Windows.TextWrapping.Wrap,
                Margin = new System.Windows.Thickness(0, 10, 0, 0),
                Opacity = 0.8
            };
            stackPanel.Children.Add(noteLabel);

            System.Windows.Controls.Grid.SetRow(stackPanel, 0);
            grid.Children.Add(stackPanel);

            // Button panel
            var buttonPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };
            System.Windows.Controls.Grid.SetRow(buttonPanel, 1);

            var okButton = new System.Windows.Controls.Button
            {
                Content = "OK",
                Width = 75,
                Height = 25,
                Margin = new System.Windows.Thickness(0, 0, 8, 0),
                IsDefault = true,
                Background = themeBg,
                Foreground = themeFg
            };
            okButton.Click += (s, okArgs) => window.DialogResult = true;
            buttonPanel.Children.Add(okButton);

            var cancelButton = new System.Windows.Controls.Button
            {
                Content = L("Cancel"),
                Width = 75,
                Height = 25,
                IsCancel = true,
                Background = themeBg,
                Foreground = themeFg
            };
            cancelButton.Click += (s, cancelArgs) => window.DialogResult = false;
            buttonPanel.Children.Add(cancelButton);

            grid.Children.Add(buttonPanel);
            window.Content = grid;

            if (window.ShowDialog() == true)
            {
                TerminalType selectedType = wtRadio.IsChecked == true ? TerminalType.WindowsTerminal : TerminalType.CommandPrompt;

                // If Windows Terminal selected, check if it's available
                if (selectedType == TerminalType.WindowsTerminal)
                {
                    bool wtAvailable = await IsWindowsTerminalAvailableAsync();
                    if (!wtAvailable)
                    {
                        MessageBox.Show(
                            L("Windows Terminal (wt.exe) was not found in PATH.\n\n" +
                            "To install, open Command Prompt as Administrator and run:\n\n" +
                            "    winget install --id Microsoft.WindowsTerminal -e\n\n" +
                            "Or install from:\n" +
                            "• Microsoft Store: https://aka.ms/terminal\n" +
                            "• GitHub: https://github.com/microsoft/terminal/releases\n\n" +
                            "After installing, restart Visual Studio and try again.\n\n" +
                            "(Press Ctrl+C to copy this message)"),
                            L("Windows Terminal Not Found"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                        return;
                    }
                }

                if (selectedType != currentType)
                {
                    _settings.SelectedTerminalType = selectedType;
                    SaveSettings();

                    // Restart terminal to apply new terminal type
                    try
                    {
                        await RestartTerminalWithSelectedProviderAsync();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Error restarting terminal after terminal type change: {ex.Message}");
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        MessageBox.Show(L("Failed to restart terminal: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        /// <summary>
        /// Handles set theme menu item click - shows dialog to select Automatic, Dark, or Light theme
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void SetThemeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            ThemePreference currentPref = _settings.SelectedThemePreference;

            // Resolve VS theme colors for the dialog
            System.Windows.Media.Brush themeBg;
            System.Windows.Media.Brush themeFg;
            try
            {
                themeBg = (System.Windows.Media.SolidColorBrush)FindResource(VsBrushes.WindowKey);
                themeFg = (System.Windows.Media.SolidColorBrush)FindResource(VsBrushes.WindowTextKey);
            }
            catch
            {
                themeBg = System.Windows.SystemColors.WindowBrush;
                themeFg = System.Windows.SystemColors.WindowTextBrush;
            }

            // Show a simple dialog with radio button options
            var window = new System.Windows.Window
            {
                Title = L("Select Theme"),
                Width = 400,
                Height = 240,
                WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
                ResizeMode = System.Windows.ResizeMode.NoResize,
                Background = themeBg,
                Foreground = themeFg,
                ShowInTaskbar = false
            };

            // Try to set owner to VS main window
            try
            {
                window.Owner = System.Windows.Application.Current?.MainWindow;
            }
            catch
            {
                // Ignore if owner cannot be set
            }

            var grid = new System.Windows.Controls.Grid();
            grid.Margin = new System.Windows.Thickness(15);
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });

            var stackPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Vertical
            };

            // Automatic option
            var autoRadio = new System.Windows.Controls.RadioButton
            {
                Content = L("Automatic (follow Visual Studio theme)"),
                Margin = new System.Windows.Thickness(0, 10, 0, 15),
                IsChecked = currentPref == ThemePreference.Automatic,
                Foreground = themeFg
            };
            stackPanel.Children.Add(autoRadio);

            // Dark option
            var darkRadio = new System.Windows.Controls.RadioButton
            {
                Content = L("Dark"),
                Margin = new System.Windows.Thickness(0, 0, 0, 15),
                IsChecked = currentPref == ThemePreference.Dark,
                Foreground = themeFg
            };
            stackPanel.Children.Add(darkRadio);

            // Light option
            var lightRadio = new System.Windows.Controls.RadioButton
            {
                Content = L("Light"),
                Margin = new System.Windows.Thickness(0, 0, 0, 15),
                IsChecked = currentPref == ThemePreference.Light,
                Foreground = themeFg
            };
            stackPanel.Children.Add(lightRadio);

            System.Windows.Controls.Grid.SetRow(stackPanel, 0);
            grid.Children.Add(stackPanel);

            // Button panel
            var buttonPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };
            System.Windows.Controls.Grid.SetRow(buttonPanel, 1);

            var okButton = new System.Windows.Controls.Button
            {
                Content = "OK",
                Width = 75,
                Height = 25,
                Margin = new System.Windows.Thickness(0, 0, 8, 0),
                IsDefault = true,
                Background = themeBg,
                Foreground = themeFg
            };
            okButton.Click += (s, okArgs) => window.DialogResult = true;
            buttonPanel.Children.Add(okButton);

            var cancelButton = new System.Windows.Controls.Button
            {
                Content = L("Cancel"),
                Width = 75,
                Height = 25,
                IsCancel = true,
                Background = themeBg,
                Foreground = themeFg
            };
            cancelButton.Click += (s, cancelArgs) => window.DialogResult = false;
            buttonPanel.Children.Add(cancelButton);

            grid.Children.Add(buttonPanel);
            window.Content = grid;

            if (window.ShowDialog() == true)
            {
                ThemePreference selectedPref = ThemePreference.Automatic;
                if (darkRadio.IsChecked == true)
                    selectedPref = ThemePreference.Dark;
                else if (lightRadio.IsChecked == true)
                    selectedPref = ThemePreference.Light;

                if (selectedPref != currentPref)
                {
                    _settings.SelectedThemePreference = selectedPref;
                    SaveSettings();

                    // Update terminal theme immediately
                    UpdateTerminalTheme();
                    UpdateInlineUsageBarColors();

                    // Skip the restart prompt entirely when no terminal is
                    // running, or when the new panel color matches what the
                    // agent was launched with -- e.g. forcing Dark while VS
                    // is already on a dark theme that resolves to the same
                    // RGB. Same-color restarts are pure churn.
                    if (terminalHandle == IntPtr.Zero || !IsWindow(terminalHandle))
                        return;
                    if (terminalPanel != null &&
                        _terminalAgentColor != System.Drawing.Color.Empty &&
                        terminalPanel.BackColor == _terminalAgentColor)
                        return;

                    // Restart terminal to apply new theme colors
                    var result = MessageBox.Show(
                        L("Theme preference changed. Restart the AI code agent to apply the new terminal colors?"),
                        L("Theme Changed"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (result == MessageBoxResult.Yes)
                    {
                        try
                        {
                            await RestartTerminalWithSelectedProviderAsync();
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Error restarting terminal after theme change: {ex.Message}");
                            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                            MessageBox.Show(L("Failed to restart terminal: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Handles About menu item click - displays extension information
        /// </summary>
        private void AboutMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var assemblyVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            string version = $"{assemblyVersion.Major}.{assemblyVersion.Minor}";
            string aboutMessage = L("Claude Code Extension for Visual Studio\n\n" +
                                    "Version: {0}\n" +
                                    "Author: Daniel Carvalho Liedke\n" +
                                    "Copyright © Daniel Carvalho Liedke 2026\n\n" +
                                    "Provides seamless integration with Claude Code, Codex, Cursor Agent, Open Code, Devin, PI, Antigravity, Reasonix, Qwen Code and Grok AI assistants directly within Visual Studio 2022/2026 IDE.",
                                    version);

            MessageBox.Show(aboutMessage, L("About Claude Code Extension"),
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Handles dropdown button click - shows the provider selection menu
        /// </summary>
        private void MenuDropdownButton_Click(object sender, RoutedEventArgs e)
        {
            // Show the context menu when the dropdown button is clicked
            var button = sender as System.Windows.Controls.Button;
            OpenMenuAt(button?.ContextMenu, button);
        }

        /// <summary>
        /// Handles model dropdown button click - shows the model selection menu
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods - WPF event handler
        private async void ModelDropdownButton_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Every provider now has a menu: a fixed one for Claude that its CLI's list adds to, and
            // for the rest the models their CLI lists (fetched here so the entries are ready by the
            // time it opens).
            AiProvider? activeProvider = GetActiveOrSelectedProvider();
            bool refresh = activeProvider != null && (IsClaudeProvider(activeProvider)
                ? ShouldRefreshClaudeListedModels(activeProvider.Value)
                : ShouldRefreshProviderModels(activeProvider.Value));
            if (refresh)
            {
                _ = RefreshProviderModelsAsync(activeProvider.Value)
                    .ContinueWith(
                        t => RebuildProviderModelMenuItems(GetActiveOrSelectedProvider()),
                        System.Threading.CancellationToken.None,
                        TaskContinuationOptions.OnlyOnRanToCompletion,
                        TaskScheduler.FromCurrentSynchronizationContext());
            }

            var button = sender as System.Windows.Controls.Button;
            OpenMenuAt(button?.ContextMenu, button);
        }

        /// <summary>
        /// Returns the command that opens the CLI's own model picker, or null for the agents that
        /// have none (Claude, Devin — both are driven entirely from the extension's menu). Codex,
        /// Cursor, PI, Antigravity, Reasonix, Qwen Code and Grok use <c>/model</c>; Open Code uses <c>/models</c>.
        /// </summary>
        private static string GetSimpleModelCommand(AiProvider? provider)
        {
            switch (provider)
            {
                case AiProvider.Codex:
                case AiProvider.CodexNative:
                case AiProvider.CursorAgent:
                case AiProvider.CursorAgentNative:
                case AiProvider.Pi:
                case AiProvider.Antigravity:
                case AiProvider.Reasonix:
                case AiProvider.QwenCode:
                case AiProvider.Grok:
                    return "/model";
                case AiProvider.OpenCode:
                    return "/models";
                default:
                    return null;
            }
        }

        /// <summary>
        /// Shows Claude's fixed model items or the active provider's own model list.
        /// </summary>
        private void ModelContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            AiProvider? activeProvider = GetActiveOrSelectedProvider();
            bool isClaude = IsClaudeProvider(activeProvider) || activeProvider == null;
            bool isCodex = IsCodexProvider(activeProvider);
            bool hasReasoningLevel = isClaude || isCodex;

            // Claude-specific items
            // Fable needs usage credits — hidden on a zero balance unless it is the current pick.
            bool offerFable = IsFableModelOffered() || _settings?.SelectedClaudeModel == ClaudeModel.Fable;
            FableMenuItem.Visibility = isClaude && offerFable ? Visibility.Visible : Visibility.Collapsed;
            OpusMenuItem.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
            SonnetMenuItem.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
            HaikuMenuItem.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
            OpusPlanSeparator.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
            OpusPlanMenuItem.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
            EffortSeparator.Visibility = hasReasoningLevel ? Visibility.Visible : Visibility.Collapsed;
            EffortSliderMenuItem.Visibility = hasReasoningLevel ? Visibility.Visible : Visibility.Collapsed;

            // Keep the shared slider in sync with the active provider whenever the menu opens.
            if (hasReasoningLevel)
            {
                UpdateEffortSelection();
            }
            ClaudeAccountSeparator.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
            ChangeAccountMenuItem.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
            SetLanguageMenuItem.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;

            // Every non-Claude provider gets its own model list, read from its CLI and cached,
            // rebuilt each time the menu opens.
            RebuildProviderModelMenuItems(activeProvider);
            DevinModelsSeparator.Visibility = isClaude ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>
        /// Dynamically-inserted model menu items, tracked so they can be removed and rebuilt each
        /// time the model menu opens (the list changes per provider and can be refreshed in place).
        /// </summary>
        private readonly System.Collections.Generic.List<System.Windows.Controls.MenuItem> _dynamicDevinModelItems
            = new System.Collections.Generic.List<System.Windows.Controls.MenuItem>();

        /// <summary>
        /// Rebuilds the model entries at the top of the model context menu for the given provider,
        /// followed by "Refresh Models" and an entry that opens the agent's own picker. Removes any
        /// previously-inserted dynamic items first. Claude keeps the fixed items declared in XAML and
        /// gets one inserted item behind them: "More Models", with what its CLI lists besides.
        /// </summary>
        private void RebuildProviderModelMenuItems(AiProvider? provider)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            foreach (var item in _dynamicDevinModelItems)
            {
                ModelContextMenu.Items.Remove(item);
            }
            _dynamicDevinModelItems.Clear();

            if (provider == null || _settings == null) return;

            if (IsClaudeProvider(provider))
            {
                InsertClaudeListedModelMenuItems(provider.Value);
                return;
            }

            if (!ProviderHasModelCatalog(provider)) return;

            int insertIndex = 0;
            string selected = GetSelectedProviderModelId(provider);
            System.Collections.Generic.List<Agents.ModelOption> models = GetCachedProviderModels(provider.Value);

            // Devin swaps the model list for the searchable picker: the menu keeps the current pick
            // and the last few used, and "Select Model..." opens the window for everything else.
            if (ProviderUsesModelPicker(provider))
            {
                InsertDevinModelMenuItems(provider.Value, models, selected, ref insertIndex);
                InsertModelCatalogTailItems(provider.Value, ref insertIndex);
                return;
            }

            System.Collections.Generic.List<Agents.ModelGroup> groups = Agents.ModelCatalogGrouping.Group(models);

            // With the list broken into submenus the selection would be buried in one of them, so it
            // is repeated at the top — the only place the user can see it without hunting.
            bool grouped = groups.Exists(g => g.IsSubmenu);
            if (grouped && !string.IsNullOrWhiteSpace(selected))
            {
                InsertDynamicModelItem(CreateProviderModelItem(
                    GetSelectedModelOption(provider, models, selected), selected, provider), ref insertIndex);
            }

            foreach (Agents.ModelGroup group in groups)
            {
                if (!group.IsSubmenu)
                {
                    foreach (Agents.ModelOption model in group.Models)
                    {
                        InsertDynamicModelItem(CreateProviderModelItem(model, selected, provider), ref insertIndex);
                    }

                    continue;
                }

                var parent = new System.Windows.Controls.MenuItem { Header = group.Name };
                foreach (Agents.ModelOption model in group.Models)
                {
                    parent.Items.Add(CreateProviderModelItem(model, selected, provider));
                }

                InsertDynamicModelItem(parent, ref insertIndex);
            }

            if (models.Count == 0)
            {
                var empty = new System.Windows.Controls.MenuItem
                {
                    Header = ShouldRefreshProviderModels(provider.Value)
                        ? L("Loading models…")
                        : L("No models reported by the agent"),
                    IsEnabled = false
                };
                InsertDynamicModelItem(empty, ref insertIndex);
            }

            InsertModelCatalogTailItems(provider.Value, ref insertIndex);
        }

        /// <summary>
        /// Claude's part of the rebuilt menu: a "More Models" submenu behind the fixed entries, with
        /// every other model Claude Code reports for the account (see
        /// <see cref="Agents.ClaudeModelCatalog"/>) and "Refresh Models". Like the fixed entries it
        /// shows no checkmark: in the terminal the CLI owns the active model. Left out altogether
        /// when the CLI reports nothing beyond the fixed entries, so the menu is then what it
        /// always was.
        /// </summary>
        private void InsertClaudeListedModelMenuItems(AiProvider provider)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            System.Collections.Generic.List<Agents.ModelOption> more = GetClaudeListedModels(provider);
            bool refreshing = ShouldRefreshClaudeListedModels(provider);
            if (more.Count == 0 && !refreshing) return;

            var parent = new System.Windows.Controls.MenuItem { Header = L("More Models") };

            foreach (Agents.ModelOption model in more)
            {
                var item = new System.Windows.Controls.MenuItem
                {
                    Header = model.BuildMenuCaption(),
                    Tag = model.Id,
                    IsCheckable = false
                };
                item.Click += ClaudeListedModelMenuItem_Click;
                parent.Items.Add(item);
            }

            if (more.Count == 0)
            {
                parent.Items.Add(new System.Windows.Controls.MenuItem { Header = L("Loading models…"), IsEnabled = false });
            }
            else
            {
                var refresh = new System.Windows.Controls.MenuItem { Header = L("Refresh Models") };
                refresh.Click += RefreshProviderModelsMenuItem_Click;
                parent.Items.Add(refresh);
            }

            int insertIndex = ModelContextMenu.Items.IndexOf(OpusPlanMenuItem) + 1;
            InsertDynamicModelItem(parent, ref insertIndex);
        }

        /// <summary>
        /// A model picked from Claude's "More Models". Recorded as the id, which takes over from the
        /// fixed entry until one of those is picked again, and sent to a running terminal the way
        /// the fixed entries send their alias.
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods - WPF event handler
        private async void ClaudeListedModelMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            var item = sender as System.Windows.Controls.MenuItem;
            string model = item?.Tag as string;
            if (string.IsNullOrWhiteSpace(model)) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            AiProvider? provider = GetActiveOrSelectedProvider();
            if (!IsClaudeProvider(provider)) return;

            // Native mode has no console for the slash command below; the chat composer's own
            // model selector switches the live session instead.
            if (IsNativeModeActive)
            {
                OnChatClaudeListedModelSelected(model);
                return;
            }

            SetSelectedProviderModelId(provider.Value, model);
            UpdateModelSelection();
            SaveSettings();

            // Send /model command directly without restarting terminal
            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/model " + model);
            }
        }

        /// <summary>
        /// The two entries every catalog-backed provider ends with: re-read the list from the CLI,
        /// and open the agent's own picker, which is authoritative whatever the extension knows.
        /// </summary>
        private void InsertModelCatalogTailItems(AiProvider provider, ref int insertIndex)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (ModelCatalogSources.ContainsKey(provider))
            {
                var refresh = new System.Windows.Controls.MenuItem { Header = L("Refresh Models") };
                refresh.Click += RefreshProviderModelsMenuItem_Click;
                InsertDynamicModelItem(refresh, ref insertIndex);
            }

            if (GetSimpleModelCommand(provider) != null)
            {
                var picker = new System.Windows.Controls.MenuItem
                {
                    Header = L("Choose in the Agent..."),
                    IsEnabled = _currentRunningProvider == provider
                };
                picker.Click += OpenAgentModelPickerMenuItem_Click;
                InsertDynamicModelItem(picker, ref insertIndex);
            }
        }

        /// <summary>
        /// Devin's model entries: the model in use, the starred favorites, and the entry that opens
        /// the searchable picker (where the star lives). 158 models in 31 families do not belong in a
        /// context menu, but the handful the user has starred do.
        /// </summary>
        private void InsertDevinModelMenuItems(
            AiProvider provider, System.Collections.Generic.List<Agents.ModelOption> models,
            string selected, ref int insertIndex)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (!string.IsNullOrWhiteSpace(selected))
            {
                InsertDynamicModelItem(CreateProviderModelItem(
                    GetSelectedModelOption(provider, models, selected), selected, provider), ref insertIndex);
            }

            foreach (string favorite in GetFavoriteDevinModelIds())
            {
                if (string.Equals(favorite, selected, StringComparison.OrdinalIgnoreCase)) continue;

                Agents.ModelOption model = FindProviderModel(models, favorite);
                if (model == null) continue;

                InsertDynamicModelItem(CreateProviderModelItem(model, selected, provider), ref insertIndex);
            }

            var browse = new System.Windows.Controls.MenuItem { Header = L("Select Model...") };
            browse.Click += OpenModelPickerMenuItem_Click;
            InsertDynamicModelItem(browse, ref insertIndex);

            if (models.Count != 0) return;

            var empty = new System.Windows.Controls.MenuItem
            {
                Header = ShouldRefreshProviderModels(provider) ? L("Loading models…") : L("No models reported by the agent"),
                IsEnabled = false
            };
            InsertDynamicModelItem(empty, ref insertIndex);
        }

        /// <summary>The catalog entry for an id, or null when the CLI no longer lists it.</summary>
        private static Agents.ModelOption FindProviderModel(
            System.Collections.Generic.List<Agents.ModelOption> models, string modelId)
        {
            if (models == null || string.IsNullOrWhiteSpace(modelId)) return null;

            foreach (Agents.ModelOption model in models)
            {
                if (string.Equals(model.Id, modelId, StringComparison.OrdinalIgnoreCase)) return model;
            }

            return null;
        }

        /// <summary>
        /// Opens the searchable picker and applies what comes back through the same path a menu entry
        /// takes, so the live switch (or the restart prompt) behaves identically either way.
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void OpenModelPickerMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            AiProvider? provider = GetActiveOrSelectedProvider();
            if (provider == null) return;

            string picked = ShowProviderModelPickerDialog(provider.Value, GetSelectedProviderModelId(provider));
            if (picked == null) return;

            ApplyPickedProviderModel(provider.Value, picked);
        }

        /// <summary>
        /// One model entry of the model context menu.
        /// </summary>
        private System.Windows.Controls.MenuItem CreateProviderModelItem(
            Agents.ModelOption model, string selected, AiProvider? provider)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = model.BuildMenuCaption(),
                Tag = model.Id,
                IsCheckable = false,
                IsChecked = string.Equals(model.Id, selected, StringComparison.OrdinalIgnoreCase)
            };

            item.Click += ProviderModelMenuItem_Click;

            return item;
        }

        private void InsertDynamicModelItem(System.Windows.Controls.MenuItem item, ref int insertIndex)
        {
            ModelContextMenu.Items.Insert(insertIndex++, item);
            _dynamicDevinModelItems.Add(item);
        }

        /// <summary>
        /// Handles Opus menu item click - switches to Opus model
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void OpusMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _settings.SelectedClaudeModel = ClaudeModel.Opus;
            ClearClaudeListedModel();
            UpdateModelSelection();
            SaveSettings(nameof(ClaudeCodeSettings.SelectedClaudeModel));

            // Send /model command directly without restarting terminal
            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/model opus");
            }
        }

        /// <summary>
        /// Handles Sonnet menu item click - switches to Sonnet model
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void SonnetMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _settings.SelectedClaudeModel = ClaudeModel.Sonnet;
            ClearClaudeListedModel();
            UpdateModelSelection();
            SaveSettings(nameof(ClaudeCodeSettings.SelectedClaudeModel));

            // Send /model command directly without restarting terminal
            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/model sonnet");
            }
        }

        /// <summary>
        /// Handles Haiku menu item click - switches to Haiku model
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void HaikuMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _settings.SelectedClaudeModel = ClaudeModel.Haiku;
            ClearClaudeListedModel();
            UpdateModelSelection();
            SaveSettings(nameof(ClaudeCodeSettings.SelectedClaudeModel));

            // Send /model command directly without restarting terminal
            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/model haiku");
            }
        }

        /// <summary>
        /// Handles Fable menu item click - switches to the "fable" model alias
        /// (the latest Claude Fable model, for the most demanding tasks)
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void FableMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _settings.SelectedClaudeModel = ClaudeModel.Fable;
            ClearClaudeListedModel();
            UpdateModelSelection();
            SaveSettings(nameof(ClaudeCodeSettings.SelectedClaudeModel));

            // Send /model command directly without restarting terminal
            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/model fable");
            }
        }

        /// <summary>
        /// Handles Opus Plan menu item click - switches to the "opusplan" mode
        /// (Opus during plan mode, Sonnet during execution)
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void OpusPlanMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _settings.SelectedClaudeModel = ClaudeModel.OpusPlan;
            ClearClaudeListedModel();
            UpdateModelSelection();
            SaveSettings(nameof(ClaudeCodeSettings.SelectedClaudeModel));

            // Send /model command directly without restarting terminal
            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/model opusplan");
            }
        }

        /// <summary>
        /// Refreshes the model menu UI after a model change. Model items are never shown as
        /// selected - the CLI owns the active model and it can be changed from inside the
        /// terminal - so only the effort slider and the tool window title are updated here.
        /// </summary>
        private void UpdateModelSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings == null) return;

            // Update effort selection checkmarks
            UpdateEffortSelection();

            UpdateToolWindowTitle(GetProviderDisplayName(GetActiveOrSelectedProvider()));
        }

        #endregion

        #region Provider Model Selection

        /// <summary>
        /// Handles a click on a dynamically-built model menu item. Records the selection, then
        /// applies it: Devin and Reasonix switch live through their own slash command, and every
        /// other agent takes its model at launch, so the user is offered a restart.
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods - WPF event handler
        private async void ProviderModelMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (_settings == null) return;

            var item = sender as System.Windows.Controls.MenuItem;
            string model = item?.Tag as string;
            if (string.IsNullOrWhiteSpace(model)) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            AiProvider? provider = GetActiveOrSelectedProvider();
            if (provider == null) return;

            ApplyPickedProviderModel(provider.Value, model);
        }

        /// <summary>
        /// Applies a model picked from the menu or the picker window: native mode switches the live
        /// chat session, the terminal gets the agent's own slash command, and an agent that only reads
        /// its model at launch is offered a restart.
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void ApplyPickedProviderModel(AiProvider provider, string model)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Native mode has no console for the slash command below, and the chat composer's own
            // model selector already switches a live ACP session in place — route the menu into it.
            if (IsNativeModeActive)
            {
                OnChatProviderModelSelected(model);
                return;
            }

            SetSelectedProviderModelId(provider, model);
            UpdateModelSelection();
            SaveSettings();

            if (_currentRunningProvider != provider) return;

            string liveCommand = GetLiveModelSwitchCommand(provider, model);
            if (liveCommand != null)
            {
                await SendTextToTerminalAsync(liveCommand);
                return;
            }

            var answer = MessageBox.Show(
                L("{0} takes its model when it starts.\n\n" +
                  "Restart it now to run on \"{1}\"?",
                  GetProviderDisplayName(provider), GetSelectedProviderModelLabel(provider)),
                L("Model Changed"), MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                await RestartTerminalWithSelectedProviderAsync();
            }
        }

        /// <summary>
        /// Handles the "Refresh Models" menu item click - re-reads the list from the CLI and
        /// rebuilds the menu entries in place, so a menu left open shows the new list.
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods - WPF event handler
        private async void RefreshProviderModelsMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            AiProvider? provider = GetActiveOrSelectedProvider();
            if (provider == null) return;

            var item = sender as System.Windows.Controls.MenuItem;
            if (item != null)
            {
                item.Header = L("Refreshing…");
                item.IsEnabled = false;
            }

            // Drop the timestamp so the fetch is not skipped as still-fresh.
            if (_settings?.ModelCatalogs != null)
            {
                _settings.ModelCatalogs.Remove(provider.Value.ToString());
            }

            await RefreshProviderModelsAsync(provider.Value);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            RebuildProviderModelMenuItems(GetActiveOrSelectedProvider());
        }

        /// <summary>
        /// Handles the "Choose in the Agent..." menu item click - sends the CLI's own
        /// model-selection command so the user picks in the agent's native picker.
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods - WPF event handler
        private async void OpenAgentModelPickerMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            AiProvider? provider = GetActiveOrSelectedProvider();
            string command = GetSimpleModelCommand(provider);
            if (command == null || _currentRunningProvider != provider) return;

            // Codex's /model picker is two-stage (model then effort) and its TUI counts both the
            // Enter key-down and key-up, so the normal Enter over-submits and jumps past the model
            // list. Send it a single Enter event (lone WM_KEYDOWN). The other providers open a
            // single-stage picker fine with the normal Enter.
            bool isCodex = provider == AiProvider.Codex || provider == AiProvider.CodexNative;
            await SendTextToTerminalAsync(command, singleEnterEvent: isCodex);
        }


        /// <summary>
        /// Handles Devin Show Usage menu item click - opens the Devin usage page in the browser
        /// </summary>
        private void DevinShowUsageMenuItem_Click(object sender, RoutedEventArgs e)
        {
            System.Diagnostics.Process.Start("https://windsurf.com/subscription/usage?referrer=windsurf");
        }

        #endregion

        #region Effort Level Selection

        /// <summary>
        /// Handles effort level menu item click - sends /effort command to terminal
        /// </summary>
        private async Task SetEffortLevelAsync(EffortLevel level)
        {
            if (_settings == null) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _settings.SelectedEffortLevel = level;
            if (!IsSessionOnlyEffort(level))
            {
                _lastPersistableEffortLevel = level;
            }
            UpdateEffortSelection();
            SaveSettings();

            // Send /effort command to Claude Code terminal
            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync($"/effort {level.ToString().ToLower()}");
            }
        }

        /// <summary>
        /// Saves the Codex reasoning override and offers to restart a running terminal so its
        /// startup-only configuration takes effect. Native chat updates its one-shot adapter
        /// directly and therefore does not use this terminal path.
        /// </summary>
        private async Task SetCodexReasoningLevelAsync(CodexReasoningLevel level)
        {
            if (_settings == null || _settings.SelectedCodexReasoningLevel == level) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            _settings.SelectedCodexReasoningLevel = level;
            UpdateEffortSelection();
            SaveSettings();

            if (!IsCodexProvider(_currentRunningProvider))
            {
                return;
            }

            MessageBoxResult answer = MessageBox.Show(
                L("Codex reads its reasoning level when the terminal starts.\n\n" +
                  "Restart it now with \"{0}\" reasoning?",
                  GetCodexReasoningLabel(level)),
                L("Reasoning Level Changed"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                await RestartTerminalWithSelectedProviderAsync();
            }
        }

        // Effort slider state. The slider's left-to-right order is defined explicitly so it
        // is independent of the EffortLevel enum's integer values — that keeps persisted
        // settings stable as new levels are appended. Mirrors the VS Code effort slider:
        // Low, Medium, High, Extra High (xhigh), Max, Ultracode (xhigh + workflows), with Auto first.
        // Auto (no --effort flag, the CLI's own default) was on the pre-v42.0 list and was dropped when
        // the slider replaced it, leaving no way back to the CLI default once a level had been picked;
        // it is the first stop again since v280.0.
        private static readonly EffortLevel[] _effortSliderOrder =
        {
            EffortLevel.Auto,
            EffortLevel.Low, EffortLevel.Medium, EffortLevel.High,
            EffortLevel.XHigh, EffortLevel.Max, EffortLevel.Ultracode
        };

        private static readonly CodexReasoningLevel[] _codexReasoningSliderOrder =
        {
            CodexReasoningLevel.Default, CodexReasoningLevel.Low,
            CodexReasoningLevel.Medium, CodexReasoningLevel.High,
            CodexReasoningLevel.XHigh, CodexReasoningLevel.Max,
            CodexReasoningLevel.Ultra
        };

        private bool _suppressEffortSliderChange;
        private bool _effortSliderDragging;
        private EffortLevel _pendingEffortLevel = EffortLevel.High;
        private CodexReasoningLevel _pendingCodexReasoningLevel = CodexReasoningLevel.Default;

        // Max and Ultracode are session-only, mirroring the Claude Code CLI where
        // "/effort max" is applied for "this session only" and Ultracode (xhigh +
        // dynamic workflows) is likewise transient. They apply live to the running
        // session but are never persisted, so the next VS launch starts from the
        // last durable level (Low/Medium/High/Extra High) instead.
        private static bool IsSessionOnlyEffort(EffortLevel level)
            => level == EffortLevel.Max || level == EffortLevel.Ultracode;

        // The last durable (non-session-only) effort level the user selected. This is
        // what SaveSettings writes when the live level is a session-only one, so config
        // never carries Max/Ultracode across sessions.
        private EffortLevel _lastPersistableEffortLevel = EffortLevel.High;

        private static EffortLevel EffortFromSliderIndex(double value)
        {
            int idx = (int)Math.Round(value);
            if (idx < 0) idx = 0;
            if (idx >= _effortSliderOrder.Length) idx = _effortSliderOrder.Length - 1;
            return _effortSliderOrder[idx];
        }

        private static int EffortToSliderIndex(EffortLevel level)
        {
            int idx = Array.IndexOf(_effortSliderOrder, level);
            // Levels not on the slider (e.g. legacy Auto) fall back to High.
            if (idx < 0) idx = Array.IndexOf(_effortSliderOrder, EffortLevel.High);
            return idx < 0 ? 0 : idx;
        }

        private static CodexReasoningLevel CodexReasoningFromSliderIndex(double value)
        {
            int index = (int)Math.Round(value);
            if (index < 0) index = 0;
            if (index >= _codexReasoningSliderOrder.Length)
            {
                index = _codexReasoningSliderOrder.Length - 1;
            }

            return _codexReasoningSliderOrder[index];
        }

        private static int CodexReasoningToSliderIndex(CodexReasoningLevel level)
        {
            int index = Array.IndexOf(_codexReasoningSliderOrder, level);
            return index < 0 ? 0 : index;
        }

        private static string GetCodexReasoningLabel(CodexReasoningLevel level)
        {
            switch (level)
            {
                case CodexReasoningLevel.Default: return "Model default";
                case CodexReasoningLevel.XHigh: return "Extra High";
                default: return level.ToString();
            }
        }

        /// <summary>
        /// Slider value changed. Updates the label live; commits the new level immediately
        /// for click/keyboard changes, but defers commits made while dragging until release
        /// (see <see cref="EffortSlider_DragCompleted"/>) so we don't spam /effort commands.
        /// </summary>
        private void EffortSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_settings == null) return;

            bool isCodex = IsCodexProvider(GetActiveOrSelectedProvider());
            EffortLevel level = EffortLevel.High;
            CodexReasoningLevel codexLevel = CodexReasoningLevel.Default;

            if (isCodex)
            {
                codexLevel = CodexReasoningFromSliderIndex(e.NewValue);
                UpdateCodexReasoningLabel(codexLevel);
            }
            else
            {
                level = EffortFromSliderIndex(e.NewValue);
                UpdateEffortLabel(level);
            }

            if (_suppressEffortSliderChange) return;

            if (_effortSliderDragging)
            {
                if (isCodex)
                {
                    _pendingCodexReasoningLevel = codexLevel;
                }
                else
                {
                    _pendingEffortLevel = level;
                }
                return;
            }

            if (isCodex)
            {
                _ = SetCodexReasoningLevelAsync(codexLevel);
            }
            else
            {
                _ = SetEffortLevelAsync(level);
            }
        }

        private void EffortSlider_DragStarted(object sender, DragStartedEventArgs e)
        {
            _effortSliderDragging = true;
            if (IsCodexProvider(GetActiveOrSelectedProvider()))
            {
                _pendingCodexReasoningLevel = CodexReasoningFromSliderIndex(EffortSlider.Value);
            }
            else
            {
                _pendingEffortLevel = EffortFromSliderIndex(EffortSlider.Value);
            }
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void EffortSlider_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            _effortSliderDragging = false;
            if (IsCodexProvider(GetActiveOrSelectedProvider()))
            {
                await SetCodexReasoningLevelAsync(_pendingCodexReasoningLevel);
            }
            else
            {
                await SetEffortLevelAsync(_pendingEffortLevel);
            }
        }
#pragma warning restore VSTHRD100

        /// <summary>
        /// Updates the effort slider position and label to match the persisted selection.
        /// </summary>
        private void UpdateEffortSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings == null || EffortSlider == null) return;

            _suppressEffortSliderChange = true;
            try
            {
                if (IsCodexProvider(GetActiveOrSelectedProvider()))
                {
                    EffortSlider.Maximum = _codexReasoningSliderOrder.Length - 1;
                    EffortSlider.Value =
                        CodexReasoningToSliderIndex(_settings.SelectedCodexReasoningLevel);
                }
                else
                {
                    EffortSlider.Maximum = _effortSliderOrder.Length - 1;
                    EffortSlider.Value = EffortToSliderIndex(_settings.SelectedEffortLevel);
                }
            }
            finally
            {
                _suppressEffortSliderChange = false;
            }

            if (IsCodexProvider(GetActiveOrSelectedProvider()))
            {
                UpdateCodexReasoningLabel(_settings.SelectedCodexReasoningLevel);
            }
            else
            {
                UpdateEffortLabel(_settings.SelectedEffortLevel);
            }
        }

        /// <summary>
        /// Updates the "Effort (Level)" caption above the slider.
        /// </summary>
        private void UpdateEffortLabel(EffortLevel level)
        {
            if (EffortSliderLabel == null) return;

            string name;
            switch (level)
            {
                case EffortLevel.XHigh: name = "Extra High"; break;
                case EffortLevel.Ultracode: name = "Ultracode - xhigh + workflows"; break;
                default: name = level.ToString(); break;
            }
            EffortSliderLabel.Text = L("Effort ({0})", name);
        }

        private void UpdateCodexReasoningLabel(CodexReasoningLevel level)
        {
            if (EffortSliderLabel == null) return;

            EffortSliderLabel.Text = L("Reasoning ({0})", GetCodexReasoningLabel(level));
        }

        #endregion

        #region Config Menu Handlers

        /// <summary>
        /// Handles Show Usage menu item click - sends /usage command directly
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void ShowUsageMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/usage");
            }
        }

        /// <summary>
        /// Handles Change Account menu item click - sends /logout, prompts user, then resumes claude
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void ChangeAccountMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                // Send /logout command
                await SendTextToTerminalAsync("/logout");

                // Sign out the embedded usage WebView2 so the new account is picked up
                await SignOutUsageWindowIfActiveAsync();

                // Wait for logout to complete
                await Task.Delay(3000);

                // Prompt user to switch accounts in the browser
                MessageBox.Show(
                    L("Please switch to the desired account in your browser, then click OK to resume Claude Code."),
                    L("Change Account"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                // Build resume command with --dangerously-skip-permissions if needed
                bool isWsl = _currentRunningProvider == AiProvider.ClaudeCodeWSL;
                string baseCmd = "claude --resume";
                if (_settings?.ClaudeDangerouslySkipPermissions == true)
                {
                    baseCmd += " --dangerously-skip-permissions";
                }
                else if (_settings?.ClaudePlanMode == true)
                {
                    baseCmd += " --permission-mode plan";
                }

                string resumeCommand;
                if (isWsl)
                {
                    resumeCommand = $"wsl bash -lic \"{baseCmd}\"";
                }
                else
                {
                    string claudeCmd = GetClaudeCommand(isWsl: false).Replace(" --dangerously-skip-permissions", "");
                    resumeCommand = $"{claudeCmd} --resume";
                    if (_settings?.ClaudeDangerouslySkipPermissions == true)
                    {
                        resumeCommand += " --dangerously-skip-permissions";
                    }
                }

                await SendTextToTerminalAsync(resumeCommand);
            }
        }

        /// <summary>
        /// Handles Set Language menu item click - sends /config, types language, navigates and selects
        /// </summary>
#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void SetLanguageMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_currentRunningProvider == AiProvider.ClaudeCode ||
                _currentRunningProvider == AiProvider.ClaudeCodeWSL)
            {
                await SendTextToTerminalAsync("/config");
                await Task.Delay(1500);

                bool isWindowsTerminal = _wtTabBarHeight > 0;

                // Type "language" to filter
                foreach (char c in "language")
                {
                    if (isWindowsTerminal)
                    {
                        // For Windows Terminal, use keybd_event (PostMessage WM_CHAR doesn't work)
                        short vk = (short)(c >= 'a' && c <= 'z' ? c - 32 : c); // to uppercase VK
                        keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
                        await Task.Delay(30);
                        keybd_event((byte)vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                    }
                    else
                    {
                        PostMessage(terminalHandle, WM_CHAR, new IntPtr(c), IntPtr.Zero);
                    }
                    await Task.Delay(50);
                }
                await Task.Delay(500);

                // Press Down arrow to highlight
                if (isWindowsTerminal)
                {
                    keybd_event(VK_DOWN, 0, 0, UIntPtr.Zero);
                    await Task.Delay(30);
                    keybd_event(VK_DOWN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                }
                else
                {
                    PostMessage(terminalHandle, WM_KEYDOWN, new IntPtr(VK_DOWN), IntPtr.Zero);
                    PostMessage(terminalHandle, WM_KEYUP, new IntPtr(VK_DOWN), IntPtr.Zero);
                }
                await Task.Delay(200);

                // Press Space to select
                if (isWindowsTerminal)
                {
                    keybd_event(VK_SPACE, 0, 0, UIntPtr.Zero);
                    await Task.Delay(30);
                    keybd_event(VK_SPACE, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                }
                else
                {
                    PostMessage(terminalHandle, WM_CHAR, new IntPtr(VK_SPACE), IntPtr.Zero);
                }
            }
        }

        /// <summary>
        /// Handles Install Caveman menu item click - installs the Caveman skill (JuliusBrussee/caveman)
        /// globally with <c>npx skills add</c> in its own visible command prompt, then reloads the agent
        /// (terminal or native) once the user closes that prompt. Started from the Settings dialog's
        /// Automation tab once the dialog has closed. Windows and WSL keep their skills separately,
        /// so the target environment is chosen explicitly and does not depend on the active provider.
        /// </summary>
        private async Task InstallCavemanAsync(bool isWsl)
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                string environment = isWsl ? "WSL" : "Windows";

                var confirm = MessageBox.Show(
                    L("This will open a command prompt and install Caveman for {0}:\n\n" +
                      "  npx skills add JuliusBrussee/caveman -g\n\n" +
                      "Follow the prompts there. When you close the command prompt, the code agent will be reloaded so the Caveman skill is picked up" +
                      " (only if Claude Code ({0}) is the active agent).\n\n" +
                      "Continue?",
                      environment),
                    L("Install Caveman"),
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Question);

                if (confirm != MessageBoxResult.OK)
                {
                    return;
                }

                // Claude Code (WSL) keeps its skills inside the distro, so the install has to run there.
                // `/k` keeps the window open after npx finishes so the user can read the result; the
                // reload below waits for the user to close it.
                string arguments = isWsl
                    ? "/k wsl bash -lic \"npx skills add JuliusBrussee/caveman -g\""
                    : "/k npx skills add JuliusBrussee/caveman -g";

                var startInfo = new ProcessStartInfo("cmd.exe", arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = false
                };

                // Refresh PATH from registry so a freshly installed Node.js is found without a VS restart
                string freshPath = GetFreshPathFromRegistry();
                if (!string.IsNullOrEmpty(freshPath))
                {
                    startInfo.EnvironmentVariables["PATH"] = freshPath;
                }

                using (var process = Process.Start(startInfo))
                {
                    if (process == null)
                    {
                        return;
                    }

                    await Task.Run(() => process.WaitForExit());
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // Only the agent running in the environment we just installed into can pick the skill up
                AiProvider? reloadProvider = GetActiveOrSelectedProvider();
                if (reloadProvider != (isWsl ? AiProvider.ClaudeCodeWSL : AiProvider.ClaudeCode))
                {
                    return;
                }

                if (IsNativeModeActive)
                {
                    await RelaunchNativeSessionAsync(L("Caveman installed — reloading"));
                }
                else
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"InstallCavemanAsync failed: {ex.Message}");
                MessageBox.Show(L("Failed to install Caveman: {0}", ex.Message), L("Install Caveman"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion

        #region Provider Context Menu

        /// <summary>
        /// Handles the provider context menu opening - shows/hides git-specific options
        /// </summary>
        private void ProviderContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            // Show/hide menu options based on context
            AiProvider? activeProvider = GetActiveOrSelectedProvider();
            bool isClaudeProvider = IsClaudeProvider(activeProvider);
            bool isCodexProvider = IsCodexProvider(activeProvider);
            bool isCursorAgentProvider = IsCursorAgentProvider(activeProvider);
            bool isDevinProvider = activeProvider == AiProvider.Devin;
            bool isPiProvider = activeProvider == AiProvider.Pi;
            bool isAntigravityProvider = activeProvider == AiProvider.Antigravity;
            bool isReasonixProvider = activeProvider == AiProvider.Reasonix;
            bool isQwenCodeProvider = activeProvider == AiProvider.QwenCode;
            bool isDevinNativeProvider = activeProvider == AiProvider.DevinNative;
            bool isGrokProvider = activeProvider == AiProvider.Grok;

            // Show/hide individual provider menu items based on VisibleProviders.
            // The currently selected provider is always shown so users keep access to it.
            ApplyProviderMenuVisibility();

            AutoOpenChangesSeparator.Visibility = (isClaudeProvider || isCodexProvider || isCursorAgentProvider || isDevinProvider || isPiProvider || isAntigravityProvider || isReasonixProvider || isQwenCodeProvider || isDevinNativeProvider || isGrokProvider) ? Visibility.Visible : Visibility.Collapsed;
            ClaudeDangerouslySkipPermissionsMenuItem.Visibility = isClaudeProvider ? Visibility.Visible : Visibility.Collapsed;
            // Native mode has its own Plan mode entry in the composer's permission selector.
            ClaudePlanModeMenuItem.Visibility = isClaudeProvider && !IsNativeModeActive ? Visibility.Visible : Visibility.Collapsed;
            CodexFullAutoMenuItem.Visibility = isCodexProvider ? Visibility.Visible : Visibility.Collapsed;
            CursorAgentAutoRunMenuItem.Visibility = isCursorAgentProvider ? Visibility.Visible : Visibility.Collapsed;
            DevinDangerousModeMenuItem.Visibility = (isDevinProvider || isDevinNativeProvider) ? Visibility.Visible : Visibility.Collapsed;
            AntigravityDangerouslySkipPermissionsMenuItem.Visibility = isAntigravityProvider ? Visibility.Visible : Visibility.Collapsed;
            QwenCodeYoloModeMenuItem.Visibility = isQwenCodeProvider ? Visibility.Visible : Visibility.Collapsed;
            GrokAlwaysApproveMenuItem.Visibility = isGrokProvider ? Visibility.Visible : Visibility.Collapsed;

            // Change Account has no console to act on outside native mode — the 🤖 menu's own
            // Change Account item (scripted /logout keystrokes) covers the terminal case instead.
            bool showChangeAccountNative = IsNativeModeActive && isClaudeProvider;
            ChangeAccountNativeMenuItem.Visibility = showChangeAccountNative ? Visibility.Visible : Visibility.Collapsed;
            ChangeAccountNativeSeparator.Visibility = showChangeAccountNative ? Visibility.Visible : Visibility.Collapsed;
            // Same for Set Language: the terminal drives /config, native mode has its own picker.
            SetLanguageNativeMenuItem.Visibility = showChangeAccountNative ? Visibility.Visible : Visibility.Collapsed;

            // Terminal-only: native mode decides the prompt box from where the chat is drawn instead.
            HidePromptPanelMenuItem.Visibility = IsNativeModeActive ? Visibility.Collapsed : Visibility.Visible;

            // Update checkbox state from settings
            if (_settings != null)
            {
                ClaudeDangerouslySkipPermissionsMenuItem.IsChecked = _settings.ClaudeDangerouslySkipPermissions;
                ClaudePlanModeMenuItem.IsChecked = _settings.ClaudePlanMode && !_settings.ClaudeDangerouslySkipPermissions;
                CodexFullAutoMenuItem.IsChecked = _settings.CodexFullAuto;
                CursorAgentAutoRunMenuItem.IsChecked = _settings.CursorAgentAutoRun;
                DevinDangerousModeMenuItem.IsChecked = _settings.DevinDangerousMode;
                AntigravityDangerouslySkipPermissionsMenuItem.IsChecked = _settings.AntigravityDangerouslySkipPermissions;
                QwenCodeYoloModeMenuItem.IsChecked = _settings.QwenCodeYoloMode;
                GrokAlwaysApproveMenuItem.IsChecked = _settings.GrokAlwaysApprove;
                HidePromptPanelMenuItem.IsChecked = _settings.HidePromptPanel;
            }
        }

        /// <summary>
        /// Opens the Tools dropdown (the configurable features the user did not promote to their own
        /// toolbar button).
        /// </summary>
        private void ToolsDropdownButton_Click(object sender, RoutedEventArgs e)
        {
            OpenMenuAt(ToolsDropdownButton?.ContextMenu, ToolsDropdownButton);
        }

        /// <summary>
        /// Refreshes the Tools dropdown contents on open: usage state, the Set Working Directory
        /// header, and the button/menu swap so the parked feature entries reflect current context.
        /// </summary>
        private void ToolsContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            SyncShowUsageMenuCheckState();
            UpdateSetWorkingDirectoryMenuHeader();
            RefreshToolbarLayout();
        }

        /// <summary>
        /// Updates the Set Working Directory menu item to show the current custom directory, with the
        /// path in red when it doesn't exist on disk. Shows the plain "Set Working Directory..." label
        /// when no custom directory is configured.
        /// </summary>
        private void UpdateSetWorkingDirectoryMenuHeader()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (SetWorkingDirectoryMenuItem == null || _settings == null) return;

            string effectiveCustomDir = GetEffectiveCustomWorkingDirectory();
            if (!string.IsNullOrWhiteSpace(effectiveCustomDir))
            {
                string customDir = effectiveCustomDir.Trim();
                bool directoryExists = false;
                try
                {
                    if (Path.IsPathRooted(customDir))
                    {
                        directoryExists = Directory.Exists(customDir);
                    }
                    else
                    {
                        // Resolve relative path against cached workspace directory
                        // to avoid blocking the UI thread during menu open
                        string baseDir = _lastWorkspaceDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                        string resolved = Path.GetFullPath(Path.Combine(baseDir, customDir));
                        directoryExists = Directory.Exists(resolved);
                    }
                }
                catch
                {
                    directoryExists = false;
                }

                var headerBlock = new System.Windows.Controls.TextBlock();
                headerBlock.Inlines.Add(L("📁  Set Working Directory") + " (");
                var pathRun = new System.Windows.Documents.Run(customDir);
                if (!directoryExists)
                {
                    pathRun.Foreground = System.Windows.Media.Brushes.Red;
                }
                headerBlock.Inlines.Add(pathRun);
                headerBlock.Inlines.Add(")");
                SetWorkingDirectoryMenuItem.Header = headerBlock;
            }
            else
            {
                SetWorkingDirectoryMenuItem.Header = L("📁  Set Working Directory...");
            }
        }

        /// <summary>
        /// Handles Claude dangerous skip permissions menu item click
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void ClaudeDangerouslySkipPermissionsMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.ClaudeDangerouslySkipPermissions = ClaudeDangerouslySkipPermissionsMenuItem.IsChecked;

            // An explicit pick replaces whatever a plan approval switched the native conversation to.
            _nativePlanExitChoice = null;

            // This item is visible in native mode too, where skipping is one of four mutually
            // exclusive permission states — so it has to drop the other three, exactly as the composer's
            // own "Skip permissions" entry does. Leaving them set made the composer name a state the
            // session was not launched in, and left the entry for the stale flag no-opping because that
            // flag was already on.
            if (_settings.ClaudeDangerouslySkipPermissions)
            {
                _settings.ClaudePlanMode = false;
                _settings.ClaudeAutoPermissions = false;
                _settings.ClaudeManualMode = false;
            }

            SaveSettings();

            // The composer caption reads those flags, so a change made from this menu has to refresh it
            // (no-op outside native mode).
            UpdateChatComposerState();

            // Reload Claude terminal immediately so the new startup flag is applied.
            if (_settings.SelectedProvider == AiProvider.ClaudeCode ||
                _settings.SelectedProvider == AiProvider.ClaudeCodeWSL)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reloading Claude Code after skip permissions change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to reload Claude Code: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Handles "Claude Code: Start in Plan Mode" (terminal mode): every launch, Restart included,
        /// starts the CLI with --permission-mode plan (#181). Deliberately no restart here — unlike
        /// skip permissions, shift+tab already switches the running session, and a restart would end
        /// the conversation just to change its mode.
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void ClaudePlanModeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.ClaudePlanMode = ClaudePlanModeMenuItem.IsChecked;

            // Same shared, mutually exclusive permission state the native composer uses.
            if (_settings.ClaudePlanMode)
            {
                _settings.ClaudeDangerouslySkipPermissions = false;
                _settings.ClaudeAutoPermissions = false;
                _settings.ClaudeManualMode = false;
            }

            _nativePlanExitChoice = null;
            SaveSettings();
            UpdateChatComposerState();
        }

        /// <summary>
        /// Handles Codex full auto menu item click
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void CodexFullAutoMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.CodexFullAuto = CodexFullAutoMenuItem.IsChecked;
            SaveSettings();

            // Reload Codex terminal immediately so the new startup flag is applied.
            if (_settings.SelectedProvider == AiProvider.Codex ||
                _settings.SelectedProvider == AiProvider.CodexNative)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reloading Codex after full auto change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to reload Codex: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Handles Cursor Agent auto-run menu item click
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void CursorAgentAutoRunMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.CursorAgentAutoRun = CursorAgentAutoRunMenuItem.IsChecked;
            SaveSettings();

            // Reload Cursor Agent terminal immediately so the new startup flag is applied.
            if (_settings.SelectedProvider == AiProvider.CursorAgent ||
                _settings.SelectedProvider == AiProvider.CursorAgentNative)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reloading Cursor Agent after auto-run change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to reload Cursor Agent: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Handles Devin dangerous mode menu item click
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void DevinDangerousModeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.DevinDangerousMode = DevinDangerousModeMenuItem.IsChecked;
            SaveSettings();

            // Reload Devin terminal immediately so the new startup flag is applied.
            if (_settings.SelectedProvider == AiProvider.Devin)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reloading Devin after dangerous mode change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to reload Devin: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Handles Antigravity dangerous skip permissions menu item click
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void AntigravityDangerouslySkipPermissionsMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.AntigravityDangerouslySkipPermissions = AntigravityDangerouslySkipPermissionsMenuItem.IsChecked;
            SaveSettings();

            // Reload Antigravity terminal immediately so the new startup flag is applied.
            if (_settings.SelectedProvider == AiProvider.Antigravity)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reloading Antigravity after skip permissions change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to reload Antigravity: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Handles Qwen Code yolo mode menu item click
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void QwenCodeYoloModeMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.QwenCodeYoloMode = QwenCodeYoloModeMenuItem.IsChecked;
            SaveSettings();

            // Reload Qwen Code immediately so the new startup flag is applied.
            if (_settings.SelectedProvider == AiProvider.QwenCode)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reloading Qwen Code after yolo mode change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to reload Qwen Code: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Handles Grok always-approve menu item click
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void GrokAlwaysApproveMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            _settings.GrokAlwaysApprove = GrokAlwaysApproveMenuItem.IsChecked;
            SaveSettings();

            // Reload Grok immediately so the new startup flag is applied.
            if (_settings.SelectedProvider == AiProvider.Grok)
            {
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error reloading Grok after always-approve change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to reload Grok: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Toggles <see cref="ClaudeCodeSettings.HidePromptPanel"/>: collapses (or restores)
        /// the multi-line prompt text box, keeping the controls row, file chips, and usage
        /// bars reachable so the box can always be turned back on from this same menu.
        /// </summary>
        private void HidePromptPanelMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings == null) return;

            _settings.HidePromptPanel = HidePromptPanelMenuItem.IsChecked;
            ApplyPromptPanelHiddenState();
            SaveSettings();
        }

        /// <summary>
        /// Handles set working directory menu item click - prompts user for a custom working directory
        /// </summary>
#pragma warning disable VSTHRD100 // async void is acceptable for event handlers
        private async void SetWorkingDirectoryMenuItem_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_settings == null) return;

            string currentValue = GetEffectiveCustomWorkingDirectory() ?? "";

            // Resolve base workspace directory for relative path validation in the dialog
            string baseDir = await GetBaseWorkspaceDirectoryAsync();

            // Show input dialog; returns null on Cancel, or the entered string on OK
            string input = ShowWorkingDirectoryInputDialog(currentValue, baseDir);
            if (input == null)
            {
                // User cancelled - no change
                return;
            }

            string trimmed = input.Trim();
            if (trimmed != currentValue)
            {
                // Tie the value to the currently open solution so switching solutions doesn't
                // carry over a working directory set for a different one (issue #100). Falls
                // back to the global setting only when no solution is open (e.g. Open Folder mode).
                string solutionName = GetCurrentSolutionName();
                if (!string.IsNullOrEmpty(solutionName))
                {
                    if (_settings.ProjectWorkingDirectories == null)
                    {
                        _settings.ProjectWorkingDirectories = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    }

                    if (string.IsNullOrEmpty(trimmed))
                    {
                        _settings.ProjectWorkingDirectories.Remove(solutionName);
                    }
                    else
                    {
                        _settings.ProjectWorkingDirectories[solutionName] = trimmed;
                    }
                }
                else
                {
                    _settings.CustomWorkingDirectory = trimmed;
                }

                SaveSettings();

                // Restart terminal to apply the new working directory
                try
                {
                    await RestartTerminalWithSelectedProviderAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error restarting terminal after working directory change: {ex.Message}");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    MessageBox.Show(L("Failed to restart terminal: {0}", ex.Message), L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Shows a WPF input dialog for the custom working directory setting.
        /// Validates the path in real-time, coloring the text red when the directory does not exist.
        /// </summary>
        /// <param name="currentValue">The current value to pre-populate</param>
        /// <param name="baseDir">The base workspace directory used to resolve relative paths</param>
        /// <returns>The entered string on OK, or null if the user cancelled</returns>
        private string ShowWorkingDirectoryInputDialog(string currentValue, string baseDir)
        {
            // Resolve VS theme colors for the dialog (same keys used in ClaudeCodeControl.Theme.cs)
            System.Windows.Media.Brush themeBg;
            System.Windows.Media.Brush themeFg;
            try
            {
                themeBg = (System.Windows.Media.SolidColorBrush)FindResource(VsBrushes.WindowKey);
                themeFg = (System.Windows.Media.SolidColorBrush)FindResource(VsBrushes.WindowTextKey);
            }
            catch
            {
                themeBg = System.Windows.SystemColors.WindowBrush;
                themeFg = System.Windows.SystemColors.WindowTextBrush;
            }

            // Build dialog window programmatically
            var dialog = new Window
            {
                Title = L("Set Working Directory"),
                Width = 500,
                Height = 200,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = themeBg,
                Foreground = themeFg,
                ShowInTaskbar = false
            };

            // Try to set owner to VS main window
            try
            {
                dialog.Owner = Application.Current?.MainWindow;
            }
            catch
            {
                // Ignore if owner cannot be set
            }

            var grid = new System.Windows.Controls.Grid();
            grid.Margin = new Thickness(12);
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

            // Label
            var label = new System.Windows.Controls.TextBlock
            {
                Text = L("Enter a custom working directory for the terminal:\n" +
                       "  - Absolute path (e.g. C:\\Projects\\MyRepo)\n" +
                       "  - Relative path to solution directory (e.g. ..\\OtherRepo)\n" +
                       "  - Leave empty to use the default solution directory"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            System.Windows.Controls.Grid.SetRow(label, 0);
            grid.Children.Add(label);

            // Default foreground for restoring after validation
            var defaultForeground = themeFg;

            // Label theme
            label.Foreground = themeFg;

            // TextBox
            var textBox = new System.Windows.Controls.TextBox
            {
                Text = currentValue,
                Margin = new Thickness(0, 0, 0, 12),
                Background = themeBg,
                Foreground = themeFg,
                BorderBrush = themeFg
            };
            textBox.SelectAll();
            System.Windows.Controls.Grid.SetRow(textBox, 1);
            grid.Children.Add(textBox);

            // Real-time path validation on text change
            textBox.TextChanged += (s, args) =>
            {
                string path = textBox.Text.Trim();
                if (string.IsNullOrEmpty(path))
                {
                    // Empty means default directory - always valid
                    textBox.Foreground = defaultForeground;
                    return;
                }

                bool exists = false;
                try
                {
                    if (Path.IsPathRooted(path))
                    {
                        exists = Directory.Exists(path);
                    }
                    else
                    {
                        string resolved = Path.GetFullPath(Path.Combine(baseDir, path));
                        exists = Directory.Exists(resolved);
                    }
                }
                catch
                {
                    exists = false;
                }

                textBox.Foreground = exists ? defaultForeground : System.Windows.Media.Brushes.Red;
            };

            // Button panel
            var buttonPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            System.Windows.Controls.Grid.SetRow(buttonPanel, 3);

            var okButton = new System.Windows.Controls.Button
            {
                Content = "OK",
                Width = 75,
                Height = 25,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true,
                Background = themeBg,
                Foreground = themeFg
            };
            okButton.Click += (s, args) => { dialog.DialogResult = true; };
            buttonPanel.Children.Add(okButton);

            var cancelButton = new System.Windows.Controls.Button
            {
                Content = L("Cancel"),
                Width = 75,
                Height = 25,
                IsCancel = true,
                Background = themeBg,
                Foreground = themeFg
            };
            buttonPanel.Children.Add(cancelButton);

            grid.Children.Add(buttonPanel);
            dialog.Content = grid;

            // Focus the text box and trigger initial validation when loaded
            dialog.Loaded += (s, args) => { textBox.Focus(); };

            if (dialog.ShowDialog() == true)
            {
                return textBox.Text;
            }

            return null;
        }

        #endregion

        #region Visible Agents Configuration

        /// <summary>
        /// All provider menu items keyed by their <see cref="AiProvider"/> value.
        /// Built lazily on first use so menu-item field references are guaranteed
        /// to be initialized by the XAML parser.
        /// </summary>
        private System.Collections.Generic.Dictionary<AiProvider, System.Windows.Controls.MenuItem> _providerMenuItems;

        private System.Collections.Generic.Dictionary<AiProvider, System.Windows.Controls.MenuItem> GetProviderMenuItems()
        {
            if (_providerMenuItems == null)
            {
                _providerMenuItems = new System.Collections.Generic.Dictionary<AiProvider, System.Windows.Controls.MenuItem>
                {
                    { AiProvider.ClaudeCode,         ClaudeCodeMenuItem },
                    { AiProvider.ClaudeCodeWSL,      ClaudeCodeWSLMenuItem },
                    { AiProvider.CodexNative,        CodexNativeMenuItem },
                    { AiProvider.Codex,              CodexMenuItem },
                    { AiProvider.CursorAgentNative,  CursorAgentNativeMenuItem },
                    { AiProvider.CursorAgent,        CursorAgentMenuItem },
                    { AiProvider.OpenCode,           OpenCodeMenuItem },
                    { AiProvider.DevinNative,        DevinNativeMenuItem },
                    { AiProvider.Devin,           DevinMenuItem },
                    { AiProvider.Pi,                 PiMenuItem },
                    { AiProvider.Antigravity,        AntigravityMenuItem },
                    { AiProvider.Reasonix,           ReasonixMenuItem },
                    { AiProvider.QwenCode,           QwenCodeMenuItem },
                    { AiProvider.Grok,               GrokMenuItem },
                };
            }
            return _providerMenuItems;
        }

        /// <summary>
        /// Friendly display name for a provider, used in the configure-visible-agents dialog.
        /// </summary>
        private static string GetProviderConfigLabel(AiProvider provider)
        {
            switch (provider)
            {
                case AiProvider.ClaudeCode:        return "Claude Code";
                case AiProvider.ClaudeCodeWSL:     return "Claude Code (WSL)";
                case AiProvider.CodexNative:       return "Codex";
                case AiProvider.Codex:             return "Codex (WSL)";
                case AiProvider.CursorAgentNative: return "Cursor Agent";
                case AiProvider.CursorAgent:       return "Cursor Agent (WSL)";
                case AiProvider.OpenCode:          return "Open Code";
                case AiProvider.Devin:          return "Devin (WSL)";
                case AiProvider.Pi:                return "PI";
                case AiProvider.Antigravity:       return "Antigravity";
                case AiProvider.Reasonix:          return "Reasonix";
                case AiProvider.QwenCode:          return "Qwen Code";
                case AiProvider.Grok:              return "Grok";
                case AiProvider.DevinNative:       return "Devin";
                default:                           return provider.ToString();
            }
        }

        /// <summary>
        /// Applies the user's VisibleProviders filter to the provider items in the
        /// agent menu. The currently selected provider is always visible so a user
        /// who already had a non-default agent picked before upgrading still sees it.
        /// <para>
        /// Native mode drops the list entirely: this menu belongs to the panel's terminal toolbar,
        /// and the chat composer's own "Agent" selector is where a running conversation switches
        /// agents. Two controls doing the same thing, one of them next to a terminal that isn't
        /// there, is what made it read as terminal-only UI. "Configure Visible Code Agents..." stays
        /// — the composer's menu is built from the same list.
        /// </para>
        /// </summary>
        private void ApplyProviderMenuVisibility()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_settings == null) return;

            bool nativeMode = IsNativeModeActive;

            var visible = _settings.VisibleProviders ?? new System.Collections.Generic.List<AiProvider>();
            var selected = GetActiveOrSelectedProvider();
            var items = GetProviderMenuItems();

            foreach (var pair in items)
            {
                if (pair.Value == null) continue;
                bool show = !nativeMode && (visible.Contains(pair.Key) || pair.Key == selected);
                pair.Value.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }

            // Without the list above it the separator would open the menu with a stray rule.
            if (ProviderListSeparator != null)
            {
                ProviderListSeparator.Visibility = nativeMode ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        /// <summary>
        /// Handles the "Configure Visible Code Agents..." menu item click.
        /// Opens a checkbox dialog letting the user pick which agents appear
        /// in the provider menu.
        /// </summary>
        private void ConfigureVisibleAgentsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (_settings == null) _settings = new ClaudeCodeSettings();
                if (_settings.VisibleProviders == null)
                {
                    _settings.VisibleProviders = new System.Collections.Generic.List<AiProvider> { AiProvider.ClaudeCode };
                }

                if (ShowVisibleAgentsDialog())
                {
                    SaveSettings();
                    ApplyProviderMenuVisibility();
                    RefreshAllChatComposers();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error configuring visible agents: {ex.Message}");
                MessageBox.Show(L("Error configuring visible agents: {0}", ex.Message),
                    L("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Shows the dialog with one checkbox per provider. Returns true when the
        /// user clicked OK and the selection was saved into <c>_settings.VisibleProviders</c>.
        /// The currently selected provider's checkbox is force-checked and disabled
        /// because hiding the active agent would leave the menu inconsistent with
        /// the live terminal title.
        /// </summary>
        private bool ShowVisibleAgentsDialog()
        {
            GetThemeBrushes(out System.Windows.Media.Brush themeBg, out System.Windows.Media.Brush themeFg);

            var dialog = new System.Windows.Window
            {
                Title = L("Configure Visible Code Agents"),
                Width = 420,
                Height = 460,
                WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
                ResizeMode = System.Windows.ResizeMode.NoResize,
                Background = themeBg,
                Foreground = themeFg,
                ShowInTaskbar = false
            };

            try { dialog.Owner = System.Windows.Application.Current?.MainWindow; } catch { }

            var grid = new System.Windows.Controls.Grid { Margin = new System.Windows.Thickness(12) };
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });

            var label = new System.Windows.Controls.TextBlock
            {
                Text = L("Select which code agents appear in the agent menu. " +
                       "The currently active agent is always shown."),
                TextWrapping = System.Windows.TextWrapping.Wrap,
                Foreground = themeFg,
                Margin = new System.Windows.Thickness(0, 0, 0, 10)
            };
            System.Windows.Controls.Grid.SetRow(label, 0);
            grid.Children.Add(label);

            var stack = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Vertical };
            var scroll = new System.Windows.Controls.ScrollViewer
            {
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                Content = stack
            };
            System.Windows.Controls.Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            var visible = _settings.VisibleProviders ?? new System.Collections.Generic.List<AiProvider>();
            var selected = GetActiveOrSelectedProvider();

            // Preserve menu order from the XAML provider list
            var providersInOrder = new[]
            {
                AiProvider.ClaudeCode,
                AiProvider.ClaudeCodeWSL,
                AiProvider.CodexNative,
                AiProvider.Codex,
                AiProvider.CursorAgentNative,
                AiProvider.CursorAgent,
                AiProvider.OpenCode,
                AiProvider.DevinNative,
                AiProvider.Devin,
                AiProvider.Pi,
                AiProvider.Antigravity,
                AiProvider.Reasonix,
                AiProvider.QwenCode,
                AiProvider.Grok,
            };

            var checkboxes = new System.Collections.Generic.Dictionary<AiProvider, System.Windows.Controls.CheckBox>();
            foreach (var provider in providersInOrder)
            {
                bool isActive = provider == selected;
                var cb = new System.Windows.Controls.CheckBox
                {
                    Content = isActive
                        ? GetProviderConfigLabel(provider) + "  (active)"
                        : GetProviderConfigLabel(provider),
                    IsChecked = isActive || visible.Contains(provider),
                    IsEnabled = !isActive,
                    Foreground = themeFg,
                    Margin = new System.Windows.Thickness(0, 4, 0, 4)
                };
                stack.Children.Add(cb);
                checkboxes[provider] = cb;
            }

            var buttonPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new System.Windows.Thickness(0, 10, 0, 0)
            };
            System.Windows.Controls.Grid.SetRow(buttonPanel, 2);

            System.Windows.Style buttonStyle = GetDialogButtonStyle();

            var okButton = new System.Windows.Controls.Button
            {
                Content = "OK",
                Width = 80,
                Height = 26,
                Margin = new System.Windows.Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            var cancelButton = new System.Windows.Controls.Button
            {
                Content = L("Cancel"),
                Width = 80,
                Height = 26,
                IsCancel = true
            };
            if (buttonStyle != null)
            {
                okButton.Style = buttonStyle;
                cancelButton.Style = buttonStyle;
            }
            else
            {
                okButton.Background = themeBg; okButton.Foreground = themeFg; okButton.BorderBrush = themeFg;
                cancelButton.Background = themeBg; cancelButton.Foreground = themeFg; cancelButton.BorderBrush = themeFg;
            }

            bool confirmed = false;
            okButton.Click += (s, args) =>
            {
                var newList = new System.Collections.Generic.List<AiProvider>();
                foreach (var provider in providersInOrder)
                {
                    if (checkboxes[provider].IsChecked == true)
                    {
                        newList.Add(provider);
                    }
                }
                _settings.VisibleProviders = newList;
                confirmed = true;
                dialog.DialogResult = true;
            };

            buttonPanel.Children.Add(okButton);
            buttonPanel.Children.Add(cancelButton);
            grid.Children.Add(buttonPanel);

            dialog.Content = grid;
            dialog.ShowDialog();
            return confirmed;
        }

        #endregion
    }
}
