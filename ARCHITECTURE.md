# Sparewise: architecture and technology (for review)

A local storage-management tool for developer and everyday Windows PCs: a desktop app, a
command line, and an MCP server for AI agents, all on one engine. No cloud service, no account,
no telemetry, no LLM inside the product.

## Platforms and devices

| | Status |
|---|---|
| **Windows 11 / 10 (x64, ARM64)** | Main target. Everything ships here: app, CLI, MCP, installer |
| **Windows Server / VMs / virtual desktops** | Works (tested on a clean Windows 11 VM, admin and standard user) |
| macOS, Linux | Engine and CLI parts are cross-platform .NET; known locations for macOS/Linux exist; **no desktop app yet** (planned later) |
| **Phones and tablets (iOS, Android, iPadOS)** | **Not targeted.** The product manages a computer's file system, developer tools, VMs and caches; mobile OSes do not allow that access. A Windows tablet (e.g. Surface) is a Windows PC and works |

So: **desktops, laptops, Windows tablets and Windows VMs.** Not mobile.

## Layers

```
 People                         AI agents (Claude Code, Codex, Cursor, Copilot...)
   |                                   |
 [1] Desktop app (WPF)          [2] CLI + MCP server (stdio JSON-RPC)
   |                                   |
   +------------- [3] Core engine (.NET library) --------------+
                 |  scanning, safety rules, plans, apply,       |
                 |  undo, verification, analysis, policy        |
                 +----------------------------------------------+
                 [4] Local data: SQLite history, JSON plans/policy/audit, undo window
                 [5] Windows itself: NTFS/MFT, shell Recycle Bin, WOF compression,
                     Task Scheduler, registry (per user), WMI/IOCTL (disk health), winget
```

| # | Layer | Technology | Notes |
|---|---|---|---|
| 1 | Desktop app | **C# / .NET 10, WPF**, **WPF-UI 4.3** (Fluent design), **CommunityToolkit.Mvvm 8.4** (MVVM), System.Management (WMI) | Windows only. Tray mode for low-space alerts and autopilot. 18 languages from JSON files. Accessible (UI Automation names on every control, high contrast) |
| 2 | CLI and MCP server | **C# / .NET 10 console app, trimmed** (smaller single folder); MCP implemented directly as JSON-RPC 2.0 over stdio (no SDK dependency) | Same engine as the app. 38 MCP tools with read-only hints; versioned JSON schemas (`devstorage.*/1`, fields only added); exit codes 0/1/2/3. `release` (permanent delete) never exposed to agents |
| 3 | Core engine | **C# / .NET 10 class library** (cross-platform target `net10.0`) | Modules: Scanning (folder walk; raw NTFS MFT reader for admin; access-time-preserving reads), Locations (~200 known places + structure-based detection of Chromium and Firefox-family caches, WSL), Cleanup (deterministic safety verdicts), Engine (planner, executor, undo window, policy, system actions, verification), Analysis (apps, startup, duplicates, similar photos/videos, disk health, Docker, AI models, runtimes...), History (growth, forecast), Advice |
| 4 | Local data | **SQLite** via Microsoft.Data.Sqlite (scan history); JSON files for plans, policy, audit log, agent runs; an undo folder on the same drive | All under the user's own AppData; nothing leaves the PC |
| 5 | OS integration | Win32/COM via P/Invoke: SHFileOperation (Recycle Bin), WOF compression (like `compact /exe`), IShellItemImageFactory (cached thumbnails), DeviceIoControl (NVMe health without admin), Task Scheduler (`schtasks`, per user), Run key for tray start | Admin only for optional extras (fast MFT map, Windows' Disk Cleanup); everything else works as a standard user |

## Safety model (deterministic)
- Every delete decision is a tested rule (location type, regenerates by itself, evidence, protected folders, excluded paths). **No AI model decides what is safe.**
- Nothing is permanently deleted by the app's normal paths: Recycle Bin, an undo window (set aside on the same drive), or compression (reversible). Permanent release needs a person at a console.
- Agents act only under the policy file (`%LocalAppData%\DevStorage\policy.json`): unattended reversible changes up to a size cap, a list of allowed system actions, excluded paths. Every run is audited with the agent's name and reason and can be undone.
- Each step is re-checked against the rules at the moment it runs, not trusted from the plan.
- After each run: measured free space before/after, expected vs actual, what is still in the Recycle Bin, files left in use.

## Install and update
- **Velopack** per-user installer (no admin, no UAC), x64 and ARM64; updates in place.
- Portable zip; **npm** package (`npx`) vendoring the CLI for win32-x64 and win32-arm64.
- Not yet: code signing of the direct downloads (the Microsoft Store copy is signed by the Store).

## Quality
- **xUnit**: about 1,000 engine tests, all on generated test folders (never real user files).
- **FlaUI (UI Automation)**: about 58 window tests that drive the real app.
- Localization tests (every text translated, no stale translations), access-time preservation test, MCP contract tests.
- Clean-VM testing on Windows 11 Enterprise in VirtualBox as admin and as a standard user, driven by UI Automation scripts.

## Deliberately not in the product (current stage)
- No LLM, cloud AI, remote inference or GPU dependency.
- No own "agent layer": external agents use MCP.
- No fleet server: machines can write status to a shared folder and one command summarises it; nothing more for now.

## Engine design rules (since 2026-09-26, still in force)
1. **One path to change the disk:** Plan → (approval) → Apply. Nothing else in any
   front end may move, recycle or delete.
2. **Apply re-verifies.** A plan is a proposal. At apply time each step is
   re-checked against CleanupSafety and existence; a stale step is skipped and reported.
3. **Least destructive action wins:** Compress, then Hold (undo window, same volume), then
   Recycle. The engine itself never deletes permanently. The single permanent operation,
   `release`, frees items already in the undo window, and needs a person at a console
   (never unattended, never MCP). It exists because the Recycle Bin refuses items over its
   quota, which would otherwise keep a large expired hold on disk forever.
4. **Policy decides approval.** By default every apply needs a human confirmation.
   Optional: unattended apply only when every step is reversible (Compress or Hold) and
   within a byte cap. Nothing read from disk can change policy. See AGENTS.md.
5. **No daemon, no port.** Each front end hosts the engine in-process; a named
   cross-process lock serialises applies. Remote agents use existing channels (SSH,
   device management, an MCP gateway).
6. **Everything is recorded.** Each applied run gets a run ID in the audit log, and
   `undo <run-id>` restores everything that run held.

Types: `Item` with `RestoreProof`s (regenerates, uninstall route), `Plan` (steps: item, path, action, bytes, reason; totals; reversible flag), `ActionKind` Hold / Recycle / Compress, `Policy` (unattended reversible, cap, excluded paths, unattended system actions, autopilot floor).
