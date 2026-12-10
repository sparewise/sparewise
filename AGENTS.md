# Using Sparewise from AI agents

Agents can read and plan freely. Anything that changes the disk goes
**plan → apply**, and apply runs unattended only when your policy allows it.
A plan an agent made (over MCP, or by running the command line from a script) that it may not
apply alone waits on Home in the window, with Approve and Dismiss. Plans a person makes at a
console, and autopilot's checks (including `autopilot_check`, which agents tend to call
repeatedly), are not shown there.

## Connect over MCP (recommended)

The CLI is an MCP server on stdio:

```
sparewise.exe mcp
```

Claude Code:

```
claude mcp add sparewise -- "C:\path\to\sparewise.exe" mcp
```

Codex (its CLI, and the Codex tab in the ChatGPT desktop app):

```
codex mcp add sparewise -- "C:\path\to\sparewise.exe" mcp
```

ChatGPT's ordinary chat only reaches remote servers, so it cannot use Sparewise; use its Codex tab.
The window's Settings has a copy button for each command.

After installing, the CLI is at `%LocalAppData%\Sparewise\current\sparewise.exe`.
Any MCP client that launches a stdio server works the same way: command
`sparewise.exe`, argument `mcp`.

| Tool | What it does | Changes the disk? |
|---|---|---|
| `scan` | Sizes, rule-based verdicts, evidence, regrowth, self-cleaning | No (records history) |
| `plan_free_space` | Proposes removing regenerating caches to reach a size | No |
| `plan_compress` | Proposes compressing cold folders (frees space now) | No |
| `apply_plan` | Applies a plan, only under your policy | Yes, reversibly |
| `undo_run` | Puts back what a run moved or compressed | Yes (restores) |
| `list_held` | What is set aside and can still be put back (Set aside in the window) | No |
| `autopilot_check` | Given a free-space floor, proposes compression then removal | No |
| `downloads_report` | Large Downloads files and where Windows recorded they came from | No |
| `stale_worktrees` | Extra git worktrees; merged and clean ones with git's removal command | No |
| `docker_reclaimable` | What Docker says is reclaimable, with its prune commands | No |
| `ai_models` | Local models one by one (Ollama, Hugging Face, LM Studio), last loaded, with remove commands; `alsoIn` when the same weights are kept by two tools; `ollamaUnused` for Ollama files no model uses (Ollama removes them when it starts) | No |
| `ai_tools` | Each AI tool (Claude, Codex, Cursor, Copilot, Ollama...): running now, what its folders hold, growth over 7 days | No |
| `growth` | What grew most over the last N days, from history | No |
| `large_media` | Largest videos and raw photos, and files saved twice (report only) | No |
| `drive_map` | Every folder under a drive or folder by size (lists folders only) | No |
| `find_files` | Files under a folder matching a query: words, `>1GB`/`<10MB`, `*.iso`/`ext:iso,zip`, `type:video\|archive\|installer\|picture\|music\|model\|code\|document\|disk`, `old:1y`, `unused:6mo` (last access only when Windows keeps it), `in:Downloads`; largest first with path, size, dates | No |
| `file_types` | Bytes and file counts by kind under a folder: videos, pictures, music, archives, installers, disk images, AI models, code and build output, documents, other | No |
| `file_ages` | How much of a folder was last changed when: under 1 month, 1-6 months, 6-12 months, 1-3 years, over 3 years | No |
| `installed_apps` | Installed Windows programs by size and last use | No |
| `windows_items` | Hibernation file, previous Windows, update downloads, thumbnails, error reports, Recycle Bin, browser data, each with its own route | No |
| `unused_nuget` | NuGet versions no project uses | No |
| `cache_limits` | Gradle's cache retention, Docker's build cache limit and whether Visual Studio keeps its installer packages, with where to change each | No |
| `can_it_come_back` | The drive in four parts: rebuilds itself, can be downloaded again, Windows itself, exists only here (a total, never a list) | No (keeps its folder map, no file names, for next time) |
| `backup_status` | Whether Desktop, Documents, Pictures, Videos and Music have a backup the tool can see (OneDrive, File History) | No |
| `explain_folder` | What a folder is and the right way to deal with it; unknown folders get no guess | No |
| `weekly_summary` | The last seven days: how free space changed, what grew most, AI models unused for 90 days, room for the next Windows update | No |
| `why_filling` | When the drive may be full and what grows fastest per week, from scan history; `freeSpaceByDay` is free space day by day for 30 days | No |
| `phone_backups` | iPhone and iPad backups with device, date and size; removed only in Apple's screens | No |
| `onedrive_space` | OneDrive totals and how much could stay in the cloud only; `icloud`: iCloud Drive and Photos downloaded to this PC, with iCloud's own route (never removed) | No |
| `used_installers` | Installers in Downloads for programs already installed | No |
| `storage_sense` | Whether Windows' own automatic cleanup is on | No |
| `why_slow` | Why the PC may feel slow, and `nextSteps`: the existing tool to call for each finding (for example `free_space_goal` with the size), or what only the person decides | No |
| `pc_health` | Blue screens, shutdowns without warning, crashed or frozen programs and failed updates in the last 30 days (Windows' own logs), and each laptop battery's wear and charge cycles | No |
| `memory_report` | What is using memory, whether memory is really short, and which of those programs start with Windows (never ends programs or empties memory) | No |
| `installed_games` | Steam, Epic Games and Xbox games with size, last played and how to remove each with its own launcher | No |
| `test_browsers` | Puppeteer and Playwright browser builds by size, which is newest, and how a project gets an older one back | No |
| `cache_age` | How much of each package cache nothing has read for 90 days, file by file from Windows' last-read dates (only where Windows keeps them) | No |
| `model_share` | Model weights kept twice by two tools, identical by SHA-256, and what storing them once would save; doing it needs a person (`sparewise models share --apply`) | No |
| `wsl_caches` | Caches inside running WSL distributions (npm, pip, apt, Cargo, Go, Hugging Face...) with the Linux command that clears each; never starts a distribution | No |
| `node_copies` | How much of the `node_modules` folders under a projects folder is the same npm package at the same version stored again, biggest first; pnpm keeps one copy (a floor: top level only) | No |
| `python_copies` | How much of the Python virtual environments under a projects folder is the same package at the same version installed again; uv keeps one copy | No |
| `editor_leftovers` | Extension folders VS Code, Cursor and Windsurf no longer use (old versions, unfinished installs), checked against every profile; and JetBrains IDE version folders a newer version replaced, unused 30 days (editor `JetBrains`); `stateBackups`: editors' second copy of their state database (Cursor's can be many GB) | No |
| `git_loose` | Git repositories with 50 MB or more of loose objects, with `git gc` for each (history stays complete), and Git LFS stores of 50 MB or more with `git lfs prune --verify-remote` (`lfs`) | No |
| `idle_projects` | Projects unchanged for 180 days (or `days`) that still hold build output, with the hibernate command for each (needs the person) | No |
| `project_models` | Model files copied into projects that are the same file a model tool already keeps (SHA-256), stored twice | No |
| `android_sdk` | Android SDK parts one by one (emulator images, NDKs, platforms, build tools), newest marked, with the sdkmanager command that removes each | No |
| `old_runtimes` | Node versions (nvm, fnm, Volta), Java JDKs, Python versions (pyenv, uv, installer) and Rust toolchains (rustup), which is in use, which have a newer patch, and the command that removes each | No |
| `app_updates` | Installed apps with a newer version in winget, with the command that updates each (never updates) | No |
| `browser_extensions` | Edge, Chrome and Brave extensions per profile with size, and where in the browser to remove each | No |
| `system_actions` | Changes besides files an agent can plan: startup programs off/on, Windows junk, npm tools, WSL disks, each with whether policy allows it unattended | No |
| `plan_system_actions` | Plans requests such as `startup-off:Discord,clean-junk`; all checked first, nothing planned if any is wrong | No |
| `apply_system_actions` | Applies a system action plan, only the kinds listed in `unattendedActions`; recorded with the agent's name and reason | Yes |
| `undo_system_actions` | Puts back a run: startup switches flipped back, npm tools reinstalled at the same version | Yes (restores) |
| `machine_status` | One summary for monitoring: free space, days until full (with an earliest-latest range), what could be freed, set aside, last agent change, policy, alerts; `updateRoom` when Windows Update failed because the drive was full (from Windows' own log), with the room still needed | No |
| `storage_overview` | Why the drive is full: the drive in parts, the biggest items, one sentence (same as the window's Home) | No |
| `free_space_goal` | "Free 20 GB" in one request: plans with the engine, applies only if policy allows, measures the result and says if the goal was reached; otherwise returns the plan and the command for the person | Yes, only under policy, reversibly |
| `system_action_runs` | Every system action run: when, which agent, why, what each step did | No |
| `fleet_status` | Many machines in one shared folder, most in need first; machines silent over 8 days flagged | No |

An agent can never permanently delete anything. `release` (permanent) is not
exposed over MCP and refuses to run without a person at a console.

The server answers up to four read-only calls at the same time, so a slow one (a full scan takes about a
minute) does not hold up the others; a tool that changes the disk waits for those and runs alone.
Sizes measured in one call are reused by later calls for five minutes, so `scan` followed by
`plan_free_space` and `storage_overview` measures the drive once. `scan` always measures fresh, and any tool
that changes the disk measures fresh and clears what was kept.

Each tool's `readOnlyHint` comes from the same table as this column, and a test keeps the two
the same. From protocol version 2025-06-18 on, every result also carries the JSON as
`structuredContent` (an object, the same document as the text), so an agent reads fields instead
of parsing text; older clients get the text only, unchanged.

A tool marked "No" above changes nothing on the disk, including the tool's own
housekeeping: set-aside items past their 14 days move on to the Recycle Bin, and
old plans are dropped, only when a command that changes the disk runs (`apply`,
`undo`, `free`, `release`, `autopilot --apply`, `actions apply|undo`) or when the
notification-area copy does its scheduled scan. `list_held` and `held` only list.

## Skill file

`agent-skill/SKILL.md` tells assistants that load skills (Claude Code and similar) when to use
this server and which tool answers what. Every connected assistant also gets the same guidance
in the server's own instructions when it connects.

## Or use the CLI with JSON

```
sparewise.exe --json                          scan (schema devstorage.scan/1; totals.deletableBytes is what can be
                                                   freed, regeneratingBytes also counts folders that rebuild but are
                                                   never removed whole, such as Temp)
sparewise.exe --help                          the command list
sparewise.exe plan --free 20GB --json         plan (devstorage.plan/1)
sparewise.exe plan --compress --json
sparewise.exe apply <plan-id> --json          (devstorage.apply/1)
sparewise.exe undo <run-id> --json
sparewise.exe autopilot --floor 50GB --json   (devstorage.autopilot/1)
sparewise.exe actions list --json             (devstorage.actions/1)
sparewise.exe actions plan startup-off:Discord npm-uninstall:jest --json   (devstorage.actions-plan/1)
sparewise.exe actions apply <plan-id> --by NAME --reason TEXT --json      (devstorage.actions-apply/1)
sparewise.exe actions undo <run-id> --json
sparewise.exe actions runs --json             (devstorage.actions-runs/1)
sparewise.exe map C:\ --fast --json           drive map from the NTFS file table when elevated, incremental via the change
                                                   journal on later runs (devstorage.map/1 with method, fellBack, fallbackReason,
                                                   fastSeconds/walkSeconds, snapshot); maps the usual way without admin
sparewise.exe overview --json                 why the drive is full (devstorage.overview/1)
sparewise.exe free 20GB --json                plan, apply under policy, verify (devstorage.apply/1 with planned, goal, verification)
sparewise.exe status --json                   (devstorage.status/1, one per machine, no scan; under 1 s: kept
                                                   junk and npm totals (see measuredUtc), measured again in the background after a day;
                                                   --fresh measures them again)
sparewise.exe autopilot --floor 50GB --apply  (keeps a floor; does nothing when above it)
sparewise.exe watch [--every 60] [--floor 50GB] [--once]   one JSON line per event (devstorage.event/1):
                                                   drive-low, drive-ok, fill-soon, agent-change, ai-growth (an AI
                                                   tool's folders grew several GB within an hour; `tool` names it);
                                                   each once, when it starts
sparewise.exe report --to FOLDER [--schedule daily|weekly]   writes MACHINE.json (devstorage.status/1) to a shared
                                                   folder; the schedule is a Task Scheduler task for you, no admin
sparewise.exe report --summary FOLDER --json   every machine in that folder, most in need first
                                                   (devstorage.report-summary/1); silent over 8 days is flagged
sparewise.exe report --unschedule
sparewise.exe node-copies FOLDER --json        npm packages at the same version kept in several projects (devstorage.node-copies/1)
sparewise.exe py-copies FOLDER --json          the same for Python virtual environments (devstorage.py-copies/1)
sparewise.exe idle-projects FOLDER [--days 180] --json   projects worth hibernating, grouped by repository (devstorage.idle-projects/1)
sparewise.exe git-loose FOLDER --json          repositories with 50 MB or more of loose objects, with git gc (devstorage.git-loose/1)
sparewise.exe project-models FOLDER --json     model files in projects that a model tool already keeps (devstorage.project-models/1)
sparewise.exe find "QUERY" [FOLDER] [--limit 200] [--from-snapshot] --json   files matching the drive map's query language, largest first (devstorage.find/1;
                                                   --from-snapshot answers from the drive's file-table snapshot, current as administrator; source says which)
sparewise.exe types [FOLDER] [--from-snapshot] --json   bytes and counts by kind of file (devstorage.types/1)
sparewise.exe ages [FOLDER] [--from-snapshot] --json    bytes and counts by when files were last changed (devstorage.ages/1)
sparewise.exe editor-leftovers --json          extension folders VS Code, Cursor, Windsurf, Antigravity no longer use (devstorage.editor-leftovers/1)
sparewise.exe hibernate PROJECT [--to FOLDER]  packs a project into one checked archive; removing the original needs a person typing yes
sparewise.exe restore-project ARCHIVE [--to FOLDER]   unpacks it where it was (never over an existing folder)
sparewise.exe clear-projects FOLDER [--idle] [--days 180]   lists build folders of projects; moving them to the Recycle Bin needs a person typing yes
```

Apply results (`apply`, `free`, `apply_plan`, `free_space_goal`) name the programs that kept files in use in `heldOpenBy` (Windows' Restart Manager), so an agent can ask the person to close them.

Schemas only ever gain fields within a version. Exit codes: 0 success, 1 cancelled by the person,
2 bad arguments, 3 refused or partly failed.

## The policy file

`%LocalAppData%\DevStorage\policy.json`. If it is missing or unreadable, the
locked default applies: **nothing runs without a person confirming**.

Most people set it from **Settings** in the window rather than by hand. The screen
writes the same file (keeping any field it does not know), refuses values the tool
would reject, and says in plain sentences what the settings will do. Turning
autopilot on there also turns on the agent permission below, because autopilot
needs it; the screen shows that switch locked on while autopilot is on. It can also
start the app in the notification area at sign-in (the per-user Run key, removed
again on uninstall), which is what runs autopilot.

```json
{
  "allowUnattendedReversible": true,
  "maxUnattendedBytes": 21474836480,
  "excludedPaths": [ "C:\\Users\\you\\.cache\\keep-this" ],
  "autopilotFloorBytes": 53687091200,
  "unattendedActions": [ "startup-off", "clean-junk" ]
}
```

- `allowUnattendedReversible`: lets an agent apply plans whose every step the
  engine can undo (shrink by compressing, or set aside), up to the cap.
  Recycle Bin steps always need a person.
- `maxUnattendedBytes`: the largest plan an agent may apply alone.
- `autopilotFloorBytes`: if set (for example 50 GB), the tray monitor (`Sparewise.App.exe --background`)
  compresses cold folders by itself when free space drops below it (checked every minute; at most once
  a day, remembered across restarts), and notifies you with the undo command. It needs `allowUnattendedReversible` too, and it only
  ever compresses: it never removes anything. 0 or absent turns it off.
- `unattendedActions`: system actions an agent may apply alone: `startup-off`, `startup-on`,
  `clean-junk` (to the Recycle Bin), `npm-uninstall`, `npm-install` (only puts back an exact version
  this app uninstalled, never a package an agent names), `wsl-sparse` (shuts WSL down first), `cache-unused` (the unused part of an npm, pip, NuGet or Yarn cache, set aside), `model-share` (AI models two programs keep twice, stored once; undo with `sparewise models unshare`).
  Empty or absent: none. An unknown name makes the whole policy fall back to the locked default.
  Startup tasks for all users, anything needing administrator rights, and uninstalling programs
  are never system actions: a person does those in the window. Only one change runs at a time,
  every run is recorded with the agent's name and reason, and the window lists them under
  Settings > Changes made by agents with Undo.
- `excludedPaths`: never planned or applied, with everything inside them. Each is a
  full path, or a pattern: `*` any characters within one folder name, `**` any
  number of folders, `?` one character (`C:\\work\\*\\cache`, `**\\keep-*`). A pattern
  must be rooted or start with `**`. Anything else (a relative path) makes the whole
  policy fall back to the locked default, because a path that silently matched
  nothing would protect nothing.

## Central policy for organizations

IT can set the same fields, and a few more, in the registry: `HKLM\SOFTWARE\Policies\Sparewise`
(wins) and `HKCU\SOFTWARE\Policies\Sparewise`. A managed field replaces the file's field, except
never-touch folders, which are added to the person's own (they only ever protect more); the
rest stay the person's. Values: `DisableAgentChanges`, `AllowUnattendedReversible`,
`MaxUnattendedGB`, `AutopilotFloorGB`, `UnattendedActions` (REG_MULTI_SZ), `ExcludedPaths\`
(sub-key list), `AutomaticUpdates` (0 off, 1 on, 2 pause allowed), `UndoRetentionDays`,
`UndoMaxGB`, `FleetAlertFreeBelowGB`, `FleetAlertDaysUntilFullBelow`. The same fail-closed rule:
one unreadable value and nothing runs unattended (updates off too) until it is fixed; Settings
shows managed groups locked with "Managed by your organization". Sparewise only reads these keys.
Group Policy templates: `packaging/enterprise/Sparewise.admx` (+ `en-US/Sparewise.adml`);
Intune and scripts: `docs/enterprise/deploy.md`. `status --json` has `policy.managed`.

Every applied change is also written to the Windows Application event log under source
`Sparewise` (IDs 100 plan by a person, 101 unattended, 110 undo, 120/121 system actions with the
agent's name and reason, 190 broken policy): `docs/enterprise/audit-events.md`; `sparewise audit
[register] --json` (devstorage.audit/1). Fleet: `report --summary FOLDER --csv FILE` and
`--free-below 20GB --days-below 30`. A PowerShell module wraps the JSON commands:
`packaging/enterprise/Sparewise.psm1`.

## Privacy when an agent is connected

The tool itself sends nothing anywhere. But whatever a tool returns (folder paths,
file names of downloads and videos, model names) becomes part of your chat with the
agent and is sent to that agent's AI provider, like any file the agent reads. If
that matters for a given folder, do not ask the agent to report on it; `downloads_report`
and `large_media` in particular list personal file names.

## What the policy is and is not

It stops well-behaved agents and mistakes. It is not a security boundary
against malicious software running as you, which could change files anyway.

## Remote agents

The tool opens no network port. Reach it over channels you already secure:
SSH to the machine, your device-management tool (such as Intune), or an MCP
gateway that launches `sparewise.exe mcp` locally.
