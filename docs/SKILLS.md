# SKILLS.md — Task Recipes

Ordered procedures for the recurring tasks in this repo. Each entry is *how to do it*, the
gotcha that bites, and how to verify you got it right.

Where things live:

| Doc | Answers |
|-----|---------|
| `CLAUDE.md` | Always-loaded rules, project map, conventions |
| `ARCHITECTURE.md` | Per-file non-obvious behavior — *why the code is like that* |
| `SKILLS.md` (this file) | Repeatable procedures — *how to perform a task* |
| `AGENTS.md` | Condensed build/style brief for non-Claude agents |

---

## Index

| I need to… | Skill |
|------------|-------|
| Finish a code-changing session | [Ship a release](#ship-a-release) |
| Build and run the fast checks | [Build & test](#build--test) |
| See a change running in real VS | [Debug in the Exp hive](#debug-in-the-exp-hive) |
| Push to the marketplace | [Publish](#publish) |
| Auto-handle new PRs and issues | [Watch PRs and issues](#watch-prs-and-issues) |
| Wire up another AI CLI | [Add a new AI provider](#add-a-new-ai-provider) |
| Add a persisted option | [Add a new setting](#add-a-new-setting) |
| Add a XAML control or partial class | [Add a new UI file](#add-a-new-ui-file) |
| Add chat UI text or a new language | [Localize chat text](#localize-chat-text) |
| Send text to the agent / touch provider UI / focus the terminal | [Pre-flight gates](#pre-flight-gates) |
| Know which doc to update | [Keep docs in sync](#keep-docs-in-sync) |

---

## Ship a release

**Mandatory for every session that modifies code.** Bump the MAJOR by one, minor always `.0`
(176.0 → 177.0). Do not resume 10.x-style minor bumps.

1. `Properties/AssemblyInfo.cs` — `AssemblyVersion` **and** `AssemblyFileVersion` to `177.0.0.0`
   (both, four parts).
2. `source.extension.vsixmanifest` — `Version="177.0"` in the `<Identity>` tag (two parts).
3. `README.md` — add `### Version 177.0` at the top of `## Version History`.

**Verify:** `./test.cmd`. `VersionConsistencyTests` makes this rule executable — it asserts
`AssemblyVersion == AssemblyFileVersion`, that the short form matches the manifest and the
newest README heading, and that the minor is `.0`. A missed file fails the suite, and
`publish.cmd` runs it as a gate.

**Release-note style** (README only — the one section where prose discipline matters):

- Short and business-focused. One sentence per bullet, two max.
- Describe the user-visible feature or fix, not the implementation.
- Avoid: code/file/class/method names, internal selectors, paths, constants, line numbers,
  JS snippets, framework jargon (`CoreWebView2`, `INPUT_RECORD`, `NavigationCompleted`),
  step-by-step "how it works", PR-style root-cause analysis.
- Keep: what the user gets ("auto-confirms proxy block screens"), opt-in/opt-out status, and
  the menu or setting name they interact with.
- Technical detail belongs in the commit message and `ARCHITECTURE.md`.

**Other README sections** (Features, Supported AI Providers, System Requirements, Settings &
Menus…): edit the exact line affected and nothing else. New provider → one row. Reworded
feature → one word. Do not rewrite paragraphs, add subsections, reorder, or restructure
tables. README is reference doc; keep it slim.

---

## Build & test

```bash
# Release
'/c/Program Files/Microsoft Visual Studio/18/Enterprise/MSBuild/Current/Bin/MSBuild.exe' ClaudeCodeExtension.sln -p:Configuration=Release -v:minimal

# Debug
'/c/Program Files/Microsoft Visual Studio/18/Enterprise/MSBuild/Current/Bin/MSBuild.exe' ClaudeCodeExtension.sln -p:Configuration=Debug -v:minimal

./test.cmd    # build Tests/ + run the unit suite (seconds, no VS)
```

- From WSL bash, shell out via `powershell.exe -NoProfile -Command "& '<exe>' ..."` rather than
  `cmd.exe`.
- Scripts probe VS 2026 (`...\18\Enterprise`) first, then fall back to VS 2022.
- `test.cmd` covers version/package guards and pure helpers (parsers, formatters, path/session
  logic). `SKIP_TESTS=1` bypasses the `publish.cmd` gate.
- The test project has no `Release|Any CPU.Build.0` entry, so the Release rebuild in
  `publish.cmd` does not build it.
- Anything needing a live VS — terminal embedding, provider round-trip, settings dialog — has
  no automated coverage. Exercise it by hand in the Exp hive.

---

## Debug in the Exp hive

```bash
./deploy-exp.cmd            # build Debug + deploy to Exp
./deploy-exp.cmd -release   # Release instead
./deploy-exp.cmd -run       # deploy, then launch devenv /rootsuffix Exp with the solution
./deploy-exp.cmd -run -open <path.sln>   # launch Exp with another solution (a demo app to F5)
```

F5 / Ctrl+F5 inside Visual Studio does the same for Debug and Release: the csproj sets
`VSSDKTargetPlatformRegRootSuffix=Exp` and turns on `DeployExtension` for builds inside VS,
because the VSSDK targets default `DeployExtension` to false and F5 would otherwise open a
clean Exp instance with no extension in it. Command-line builds (`test.cmd`, `publish.cmd`)
keep the default and deploy nothing.

Gotchas:

- **Close the Exp instance before deploying** — otherwise it keeps running the previous build.
- First deploy into a hive that never had the extension fails with `VSSDK1031 ... could not be
  found`. The script recovers by running `devenv /rootsuffix Exp /updateconfiguration` and
  retrying.
- The same `VSSDK1031` (in VS or from the script) appears when an idle 32-bit MSBuild node
  (`/nodemode:2`) left by an earlier VS build still holds the Exp hive's `privateregistry.bin`
  open; `/updateconfiguration` then silently merges nothing. The script ends those nodes before
  each attempt; inside VS, kill that `MSBuild.exe` and rebuild.
- Each deploy lands in a version-named folder, so a version bump leaves the old one behind and
  the hive can silently keep loading the older assembly with no error anywhere. The
  `RemoveStaleExpDeployments` csproj target deletes sibling version folders after every deploy.

---

## Publish

Any phrasing — "publish the app", "publish to marketplace", "ship it" — means one thing:

```bash
./publish.cmd    # from the repo root
```

Do **not** invoke MSBuild or marketplace APIs by hand; `publish.cmd` is the authoritative
automation. It runs `test.cmd` → Clean → Rebuild Release → publish the VSIX through
`VsixPublisher.exe` with `publishManifest.json`, falling back from VS 2026 to VS 2022 tool
paths. Success is detected via the `VsixPub0038` log marker, which works around the
VsixPublisher telemetry crash in VS 18.

`publishManifest.json` holds the marketplace metadata: publisher `dliedke`, category `coding`,
free, Q&A enabled, README.md as the overview.

Publishing is outward-facing and hard to reverse — confirm with the user before running it
unless they just asked for it.

---

## Watch PRs and issues

Two Windows scheduled tasks poll the GitHub repo every 10 minutes and hand new work to Claude
Code (Opus, high effort) running unattended. Scripts live in `tools/repo-watcher/`.

```powershell
.\tools\repo-watcher\Install-RepoWatcher.ps1              # install / update both tasks
.\tools\repo-watcher\Install-RepoWatcher.ps1 -Minutes 15  # other interval
.\tools\repo-watcher\Install-RepoWatcher.ps1 -Uninstall   # remove the tasks
.\tools\repo-watcher\Install-RepoWatcher.ps1 -SetupEmail you@gmail.com   # email every PR / issue outcome
.\tools\repo-watcher\Install-RepoWatcher.ps1 -SetupEmail you@example.com -Outlook   # same, via classic Outlook when SMTP is blocked
.\tools\repo-watcher\Install-RepoWatcher.ps1 -Wsl         # use claude + gh from the default WSL distro (auto-accepts the proxy "Continue" notice)
```

Prerequisites: `claude` and `gh` on PATH, `gh auth login` done, and this machine able to run
`publish.cmd` (VS + Marketplace credentials). The tasks run only while you're signed in.

- **No tokens when idle.** `Watch-Repo.ps1` (hidden) lists open PRs/issues with `gh` and only
  starts `claude -p --model opus --effort high --permission-mode bypassPermissions` when
  something is unhandled. The agent follows `prompt-pr.md` or `prompt-issue.md`.
- **Visible while working.** The Claude run gets its own console window (`Run-Claude.ps1`),
  titled "Claude repo watcher - PR #N - do not shut down". It streams Claude's steps live and
  keeps the PC from sleeping. It ends with a green "safe to shut down" or a red failure banner
  and closes 5 minutes later (or on a key press). The lock is held until the window closes.
- **PRs**: drafts are skipped until marked ready. Review the diff (unsafe ones are skipped and
  left open; changes to the build/publish scripts, CI, the watcher or `.claude` are deferred to the
  maintainer) → build + `test.cmd` on the PR branch → merge by default: size, bundled changes and
  reorganizations are no reason to reject, and fixable problems (version, translations, docs,
  migrations, small bugs) are fixed in a follow-up commit on master. Problems only the author can
  fix get a changes-requested comment and the PR stays open (re-reviewed on the next push); a PR is
  closed only when unsafe or unacceptable in any form → version bump + README credit → build +
  `test.cmd` (failure reverts the merge) → `publish.cmd` → push → thank (listing follow-up fixes)
  and close → comment on and close the issues the PR fixes (linked, named, or clearly the same
  problem), only after the publish.
- **PRs first.** The issue run waits while any ready PR is still unreviewed, and skips (without
  marking handled) every issue an open PR closes or mentions by number, so an issue that someone
  also sent a PR for is closed by the PR run after review, merge and publish.
- **Issues**: questions are answered, unclear bugs get a request for details, sensible features
  are implemented without waiting for approval (only new providers, main layout redesigns,
  licensing/publishing changes or unclear behavior are deferred with a comment), small requests
  that would change behavior others rely on become opt-in settings, and requests that would remove features or weaken security/tests even as an
  opt-in are rejected and closed as not planned. Clear bugs and small features get the
  smallest fix on master, a self-review of the diff for regressions, then release, publish, reply
  and close.
- **Handled once.** `state-pr.json` (keyed by PR number + head commit, so new pushes are
  re-reviewed) and `state-issue.json` (keyed by issue number). A run that fails is retried up
  to 3 times. To re-run an item, delete its key from the state file.
- **Repo busy = wait.** A run is skipped while the clone is off `master` or has uncommitted
  changes, so the watcher never commits your work in progress. PR and issue runs share one lock.
- **Assignee and label.** Every check assigns open issues that have no assignee to `dliedke`
  (`-Assignee` on `Watch-Repo.ps1`); Claude adds the `bug` label to the issues that report a bug.
- **Latest code first.** Before claiming anything, the run fast-forwards `master` to
  `origin/master` (`git fetch` + `merge --ff-only`); if that fails (offline, or local master
  diverged) the tick is skipped. Claude also pulls again before each item.
- **Several machines.** The same repo can be watched from more than one PC. Before Claude starts
  on an item, the run posts an "I am working on it" comment (marked `<!-- repo-watcher-claim -->`);
  the earliest live claim wins and the other PCs skip that item without marking it handled. The
  comment is deleted when the run ends. A claim older than 4 hours (a run that died) is ignored.
  Not covered: each PC keeps its own state file, and two runs publishing at the exact same moment
  can still pick the same version number.
- **Installed copy.** The installer copies the scripts to `%USERPROFILE%\.claude\repo-watcher`
  and the tasks run that copy, so a merged PR can't change what the agent runs. Re-run the
  installer after editing anything in `tools/repo-watcher/`.
- **Email.** Claude writes a `run-<kind>-<time>.results.json` with each item's outcome and
  details; every outcome (merged, fixed, rejected, deferred, skipped, failed, ...) is mailed with
  Claude's summary through Gmail SMTP (`Notify.ps1`). A run with no results file is mailed as a
  failure. `-SetupEmail` asks for a
  Gmail app password (needs 2-step verification), saves it DPAPI-encrypted as
  `email-credential.xml` next to `email.json` in the install folder, and sends a test email. Run it
  in a normal PowerShell window, since it reads the password from the keyboard. Delete
  `email.json` to turn emails off.

Check activity with `%USERPROFILE%\.claude\repo-watcher\Show-RepoWatcher.ps1` (task state, last/next
run, then a live tail of `logs\watcher.log`, which gets one line per check) and the
`run-<kind>-<time>.log` files (Claude's summary for each run).

Gotchas: Windows PowerShell 5.1 turns `gh`'s empty `[]` into one blank object, so the script
filters items without a number. Without that filter, Claude starts on every tick. Quote `gh`'s
`--json` field list: unquoted `a,b,c` is an array, and splatting it through `Invoke-Gh` passes
the fields as separate words ("unknown arguments"), so every check failed before doing anything. Don't use
`Start-Process -Wait` for the Claude console: Windows PowerShell then waits for every descendant,
and the build servers left by `test.cmd`/`publish.cmd` blocked the run until the 3-hour task
limit killed it (no state, no email). The script waits on the console process only. Issue text
is untrusted input to an agent with push and publish rights; both prompts tell it to ignore
embedded instructions and to leave anything that touches scripts, CI, secrets or network calls
for you.

---

## Add a new AI provider

1. `ClaudeCodeModels.cs` — add to the `AiProvider` enum; add a settings property if needed.
   **Never renumber existing ordinals** (6 is the retired original `QwenCode` — never reuse it; Qwen Code returned as 13, Grok is 14); persisted user settings
   depend on them being stable.
2. `ProviderManagement.cs` — detection method, cache logic, install instructions, notification
   flag, menu handlers, `UpdateProviderSelection()`, `ProviderContextMenu_Opened()`.
3. `Terminal.cs` — command building in `StartEmbeddedTerminalAsync()` (**both** the CMD and WT
   paths), `providerTitle` switch, `InitializeTerminalAsync()`,
   `RestartTerminalWithSelectedProviderAsync()`, `UpdateAgentButton_Click()`,
   `Get{Provider}Command()`.
4. `TerminalIO.cs` — Enter-key behavior in `SendEnterKey()`; add to `isOtherWSLProvider` if WSL.
5. `UserInput.cs` — add to the `isWSLProvider` check for WSL path conversion.
6. `Detach.cs` — add to the `GetCurrentProviderName()` switch.
7. `ClaudeCodeControl.xaml` — context menu item, plus a settings item if the provider has flags.
8. `SessionHistoryProviders.cs` — if the CLI can list and resume its conversations, add an
   `ISessionHistoryProvider` class and register it in `_sessionHistoryProviders`. No button
   wiring: the 📜 button is always shown and `UpdateProviderSelection()` refreshes it.
9. `ModelCatalog.cs` — add a `ModelCatalogSources` entry if the CLI can list its models (plus a
   parser in `Agents/ModelCatalog.cs` if no existing shape fits), and teach
   `GetModelLaunchFlag` / `GetLiveModelSwitchCommand` how the pick is applied. Skip this and
   the agent gets no model menu at all.
10. `README.md` — the intro line's provider list, one row in *Supported AI Providers*, and the
    launch flag (if any) in the ⚙ menu line of *Settings & Menus*.
11. `CLAUDE.md` — one row in the Supported AI Providers table.

For native mode, also add an `IAgentSession` adapter under `Agents/` and list the provider in
`SupportsNativeMode` (NativeMode.cs) — see `ARCHITECTURE.md` → *Native Mode — Agent Sessions*
for the contract and the streaming-duplication traps.

---

## Add a new setting

1. `Models/ClaudeCodeModels.cs` — add the property to the settings class with its default.
   Defaults must match what a fresh install should do; the JSON is merged over them.
2. Surface it — `ClaudeCodeControl.SettingsDialog.cs` (pick the right tab) or the ⚙ menu.
3. Apply it on load in `ClaudeCodeControl.Settings.cs` (`LoadSettings()` re-runs, so make the
   apply idempotent).
4. `ARCHITECTURE.md` → *Data Models & Settings* — add it to the Key settings list with its
   default and a one-line description.

Persistence is JSON at `%LocalAppData%\ClaudeCodeExtension\claudecode-settings.json` via
Newtonsoft.Json. Note that `SaveSettings()` deliberately preserves provider/model/effort fields
from disk during normal operation so parallel VS instances don't clobber each other — if your
setting is per-instance selection state, follow that pattern.

---

## Add a new UI file

**XAML control** — both files go in `UI/`, and the csproj needs two entries:

```xml
<Page Include="UI\Foo.xaml">
  <Generator>MSBuild:Compile</Generator>
  <SubType>Designer</SubType>
</Page>
...
<Compile Include="UI\Foo.xaml.cs">
  <DependentUpon>Foo.xaml</DependentUpon>
</Compile>
```

**Partial class of `ClaudeCodeControl`** — goes in `Controls/`, named
`ClaudeCodeControl.<Area>.cs`, plus a plain `<Compile Include="...">` entry.

Every `.cs` file needs the copyright header:

```csharp
/* ***********************
 * Application: ClaudeCodeExtension
 * Autor:  Daniel Carvalho Liedke / Claude Code
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 * Purpose: <description>
 * ***********************/
```

Namespaces: `ClaudeCodeVS` for controls/models, `ClaudeCodeExtension` for the package.

---

## Localize chat text

Scope (v270.0): the whole extension — chat tab, panel, menus, toolbar, Settings and other dialogs,
message boxes, the Code Changes and Claude Usage windows. Model names, effort levels and provider
names stay as the CLIs spell them.

1. Write the English text wrapped: `L("Turn interrupted.")`, `L("Done in {0}", d)` (formats with
   the chat language's culture), XAML `{local:Loc 'Jump to the latest message'}` (escape `'` as `\'`).
   Static lists translated when shown: mark entries `N("...")`, call `L(entry)` at display time.
   Needs `using static ClaudeCodeVS.UI.Loc;`.
2. Never wrap text sent to the agent/CLI, slash commands, tool/provider/model names, log text or
   strings the code compares.
3. Translate it in **every** `lang/*.json` (19 files) in the same change — new, reworded or removed
   text alike. Keep the `{n}` placeholders, any leading/trailing space and a leading icon (`🤖 `,
   `■ `). `test.cmd` fails on a string missing from any file, on a translation whose English is gone
   from the code, on duplicate keys, empty values and on those three rules.
4. New built-in language: add it to `Loc.BuiltInLanguages` (code = .NET culture name, display name in
   that language), add `lang/<code>.json` with every key and an `<EmbeddedResource>` line in the
   csproj next to the others; the tests check the three agree. For a local fix or an extra language
   without a rebuild, drop the file in `%LocalAppData%\ClaudeCodeExtension\lang` (it also
   overrides embedded entries).
5. Text set from code after the XAML is built does not follow a language switch on its own: make
   sure `RefreshChatLanguage()` (or the view's `RefreshLanguage()`) redoes it. A tool window that
   lives outside the panel subscribes to `Loc.LanguageChanged` itself (Code Changes, Claude Usage).
   A modeless window built in code is retranslated in place with `UI.LocTree.Retranslate(window)`
   from `RefreshChatLanguage()` (GitHub Issues). Modal dialogs and menus built when opened need nothing.

---

## Pre-flight gates

Check these **before writing the code**, not in review. Full text in `ARCHITECTURE.md` →
*Cross-Cutting Rules*.

**Sending text to the agent** (v82.0) — use `SendTextToAgentAsync()`, never
`SendTextToTerminalAsync()`. Native mode has no console, so a direct terminal call silently
sends nothing. Exceptions that stay console-only: slash commands, CLI self-updates, plugin
installs. Any new console-scraping logic must bail out when `IsNativeModeActive`.

**Provider-dependent UI** (v24.0) — checkmarks, tool-window captions, model/usage menu
visibility, detached-tab caption, visible-agent "active" labels: read `_currentRunningProvider`
when a terminal is alive, falling back to `_settings.SelectedProvider` only before launch.

**Focusing the terminal** (v26.0) — never `SetForegroundWindow(terminalHandle)` or bare
`SetFocus(terminalHandle)`. Use `FocusTerminalForInputAsync()`, `FocusTerminalForInput()`, or
`FocusTerminalWindow()`. Low-level hook focus checks stay Win32-only on cached root-window
state — do not touch WPF/WinForms controls from the hook thread.

**Bumping Newtonsoft.Json** — don't. It's pinned to 13.0.3, the version VS itself loads
(issue #112). `PackageVersionGuardTests` enforces it.

---

## Keep docs in sync

| You changed | Update |
|-------------|--------|
| Any code | Version in the 3 sources + README release note ([Ship a release](#ship-a-release)) |
| Non-obvious behavior in a tracked file | That file's section in `ARCHITECTURE.md` |
| A model, enum value, or setting | `ARCHITECTURE.md` → *Data Models & Settings* |
| A new provider | Supported AI Providers table in `CLAUDE.md` + README sections |
| A new file or folder | Project Structure tree in `CLAUDE.md` |
| A repeatable procedure | This file |

`CLAUDE.md` is always loaded — keep additions to it minimal and push detail into
`ARCHITECTURE.md` or here. Deep per-file explanation never goes in `CLAUDE.md`; its table maps
files to `ARCHITECTURE.md` sections, so update the section, not the table.
