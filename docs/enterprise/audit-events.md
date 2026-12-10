# Audit events in the Windows Event Log

Every change Sparewise applies is recorded twice: in its own file,
`%LocalAppData%\DevStorage\audit.jsonl` (one JSON line per run, the record the `undo`
commands read), and as a copy in the Windows **Application** event log under source
**Sparewise**, so Event Viewer, Intune device logs, Sentinel, Splunk or any other collector
sees it without reading Sparewise's files.

Read-only facts about the change are written: run id, plan id, time, who confirmed it (a
person, or an AI agent's name and its stated reason), and for each step the action, the path,
the size and the result. **File contents are never written**, and no event lists the files
inside a folder. Scans, reports and anything else that only reads the disk write no event.

## Event IDs

| ID | Level | Written when | Text begins |
|---|---|---|---|
| 100 | Information | A plan was applied after a person confirmed it (window, `sparewise apply` with the confirmation code, `sparewise free`) | `Sparewise applied a plan confirmed by a person.` |
| 101 | Information | A plan was applied without a person because the policy allowed it: an AI agent over MCP (`apply_plan`, `free_space_goal`), autopilot, or `sparewise autopilot --apply` | `Sparewise applied a plan without a person, as the policy allows (an AI agent or autopilot).` |
| 110 | Information | A run was put back: set-aside items put back, or compressed folders decompressed (`sparewise undo`, `undo_run`, Undo in the window) | `Sparewise put back run <id> ...` |
| 120 | Information | System actions were applied (startup programs off/on, Windows junk to the Recycle Bin, npm tools, WSL disks, unused cache parts, model sharing), with who asked and why | `Sparewise applied system actions. Run <id> at <time>, by <agent or person> ... Reason: ...` |
| 121 | Information | System actions were put back (`sparewise actions undo`, `undo_system_actions`, Undo in Settings) | `Sparewise put back system actions.` |
| 190 | Warning | The organization's policy (`HKLM/HKCU\SOFTWARE\Policies\Sparewise`) could not be used, so the computer fell back to "nothing unattended". Once per process start. | `Sparewise could not use the organization's policy ...` |

Each event has one insertion string: the text above followed by one line per step
(`Done Hold C:\Users\me\AppData\Local\npm-cache (1.2 GB)`), at most 50 steps (more are
counted and the file has them all), and the exact undo command.

Example, event 101:

```
Sparewise applied a plan without a person, as the policy allows (an AI agent or autopilot). Run 3f2a..., plan 9c1d..., at 2026-10-12 09:30:12Z. Steps: 2 done, 0 skipped, 0 failed; 3.4 GB removed from their folders (recoverable: set aside or Recycle Bin).
Done Hold C:\Users\me\AppData\Local\npm-cache (2.1 GB)
Done Compress C:\Users\me\.nuget\packages (1.3 GB)
Undo: sparewise undo 3f2a...
```

The agent's name and reason appear in 120/121 (system actions carry them). For plans
(100/101) the MCP server records the agent's name in its own log; the event says whether a
person confirmed. Agent runs are also listed in the window under Settings > Changes made by
agents, with Undo.

## Registering the source

Writing to the Application log needs no rights. Showing the text plainly in Event Viewer
needs the source **Sparewise** registered under
`HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Application\Sparewise`, which an ordinary
user cannot write. Sparewise tries once per start; when it cannot, events are still written
and Event Viewer shows them with the usual note "The description for Event ID ... cannot be
found" in front of the text, and the app log notes it once.

An administrator registers the source once per machine, by either:

```powershell
New-EventLog -LogName Application -Source Sparewise
```

or, from an elevated prompt, `sparewise audit register` (uses `EventCreate.exe` as the message
file, which covers IDs up to 1000). The same line in an Intune remediation or SCCM task
sequence does it fleet-wide. `sparewise audit --json` reports where events go and whether the
source is registered (`devstorage.audit/1`).

## Collecting

- **Event Viewer:** Windows Logs > Application, filter by source `Sparewise`.
- **PowerShell:** `Get-WinEvent -FilterHashtable @{LogName='Application'; ProviderName='Sparewise'} -MaxEvents 50`
  once the source is registered; before that, `Get-WinEvent` does not know the provider, so use
  `Get-EventLog -LogName Application -Source Sparewise -Newest 50` (which also prefixes the
  "description cannot be found" note to each text).
- **Sentinel / Log Analytics (AMA):** collect `Application` with XPath
  `Application!*[System[Provider[@Name='Sparewise']]]`.
- **Alerting suggestion:** ID 190 (policy fell back to locked default), and 101 above a rate you
  expect.

## What is not here

Nothing is sent anywhere by Sparewise itself; the event log is local and leaves the PC only
through whatever collector the organization already runs. The `release` command (permanent
removal of what is already set aside) needs a person at a console and is recorded
in the file audit; it is not exposed to agents.
