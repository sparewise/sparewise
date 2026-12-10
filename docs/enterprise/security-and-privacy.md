# Sparewise: security and privacy for procurement

Sparewise is a Windows disk-space tool for developers and AI work. It reads sizes, says what
can go because it rebuilds, and why, and frees space in ways that can be undone. This page lists every way
data moves, so a security review can be short.

## Data flows: nothing leaves the PC

| Flow | Direction | Data | Can be turned off |
|---|---|---|---|
| Scans, reports, history | Local only | Folder sizes, names and dates, kept in `%LocalAppData%\DevStorage` (SQLite history, JSON plans, audit) | n/a |
| Telemetry, analytics, crash reporting | **None** | Nothing is collected or sent. There is no account and no sign-in. | n/a |
| Update check and download (installed copy) | Outgoing, HTTPS | A request to GitHub releases (`api.github.com`, `github.com`, `objects.githubusercontent.com`) through Velopack; the response is the release list and the package. No identifier is sent. Once a day after the window opens. | Yes: policy `AutomaticUpdates = 0`, or the person's switch in Settings |
| "Updates for installed apps" list | Local process | Runs `winget upgrade` on the device; winget talks to Microsoft's source as it does for any user | Only runs when the person opens that list; never on a schedule |
| "What is this folder?" guess | Outgoing to `localhost` only | A folder path to the person's own Ollama server at `127.0.0.1:11434`, when the person asks. Never a remote model. | Only when asked; off without Ollama |
| Report a problem | Opens the browser | A pre-filled GitHub issue (versions, redacted log lines) the person reads and sends, or not | Person's choice every time |
| Fleet reports | Local file write | `MACHINE.json` (status: free space, sizes, alerts) to a folder the organization chooses, by a per-user scheduled task | Only when set up with `report --to` |
| MCP server for AI agents | stdio only | Launched by the agent host as a child process; **no network port, no listener**. What a tool returns (paths, file names) becomes part of the person's chat with that agent and is sent to that agent's provider, like any file the agent reads. | The person connects an agent or not; policy limits what agents may change |
| Microsoft Store copy | Store | Install and updates through the Store, under the organization's Store policies | Store policy |

All outgoing HTTP uses the system proxy (WinHTTP / Internet Options, or `HTTPS_PROXY`) with the
signed-in user's default credentials. Sparewise never stores credentials.

## What Sparewise can and cannot do to files

- It never deletes anything permanently by itself. Removals are **set aside**
  (moved aside on the same volume, restorable for 14 days or the organization's setting) or the
  **Recycle Bin**. Compression is Windows' own transparent (WOF) compression, reversible.
- The one permanent command, `release`, frees items already set aside, needs a person at
  a console typing a confirmation, and is not exposed to agents.
- Removal verdicts are rule-based and tested on generated files; no AI model decides a deletion.
- It never changes NTFS last-access times: reads are metadata-only where Windows allows.
- Folders an organization lists under `ExcludedPaths` (policy) or the person lists under "Never
  touch these folders" are never planned or touched, with everything inside them.
- Changes that need administrator rights, uninstalling programs, and startup tasks for all users
  are never done unattended; a person does them in the window with the usual Windows prompts.

## AI agents (MCP) and autopilot

Agents can read and plan freely. Any change goes plan -> apply, and apply runs unattended only
when policy allows: reversible steps only, under a size cap, for listed system actions. The
default, and the result of any unreadable policy, is "nothing without a person". Every run is
recorded with the agent's name and reason, listed in the window with Undo, and written to the
Windows Application event log (see `audit-events.md`). The policy can be set centrally
(`deploy.md`): `DisableAgentChanges = 1` turns all unattended changes off fleet-wide.

The policy stops well-behaved agents and mistakes. It is not a security boundary against
malicious software running as the user, which could change files anyway.

## Privileges and footprint

- Installs per user (`%LocalAppData%\Sparewise`) without administrator rights; the Store copy
  is a normal MSIX. No service, no driver, no kernel component, no scheduled task unless the
  person sets up a fleet report (then one per-user task, least privilege).
- Optional "Start in the notification area when I sign in": a per-user `Run` key (or the Store
  startup task), removed on uninstall.
- The fast NTFS index (MFT) scan uses administrator rights only when the person already has them;
  otherwise it walks folders normally.
- Opens no port. Registers one event source when it is allowed to (otherwise events are still
  written, unregistered).

## Data at rest

Everything is under `%LocalAppData%\DevStorage` (settings, history, plans, set-aside items
manifests, `audit.jsonl`, `log.txt`) and `%LocalAppData%\DevStorage\undo` (set-aside items).
Nothing is encrypted by Sparewise beyond what BitLocker or the profile provides, and nothing is
synced by Sparewise. Uninstalling removes the program; the data folder stays until deleted, so
set-aside items can still be put back.

## Supply chain

- Source is open (GNU GPL version 3) in this repository; releases are published to GitHub
  releases, the Microsoft Store (ID 9NHXHFH3CF1B), npm (`sparewise`) and winget.
- Dependencies: .NET 10 and the NuGet packages in `packaging/enterprise/sbom/sparewise.cdx.json`
  (CycloneDX 1.5, regenerated with `packaging/enterprise/New-Sbom.ps1`). Twelve packages:
  CommunityToolkit.Mvvm, WPF-UI, Velopack (installer and updates), Microsoft.Data.Sqlite and
  SQLitePCLRaw (history), System.Management, and the .NET ILLink task (build-time trimming).
- Release builds are self-contained (.NET runtime included) and can be rebuilt from this source.
- Code signing: Store packages are signed by the Store; see each release's notes for the status of
  the direct downloads.

## Compliance notes

- No personal data is collected by the vendor: there is nothing to request, export or erase from
  the vendor's side (GDPR / CCPA). What the tool shows the person (paths, file names) stays on
  their PC unless they share a report or connect an agent.
- Audit: file audit plus Windows event log, both local; collect with the organization's own
  tooling (Sentinel, Splunk, Intune).
- Languages: English and 29 others; the CLI and MCP messages follow the Windows display language.

Questions for the vendor: the Report a problem link in the app, or the contact on sparewise.app.
