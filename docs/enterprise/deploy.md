# Deploying and managing Sparewise in an organization

For IT administrators. Sparewise is a per-user Windows app (installer: Velopack, in
`%LocalAppData%\Sparewise`; also in the Microsoft Store, ID 9NHXHFH3CF1B). Everything it
does is reversible, nothing leaves the PC, and the settings an organization cares about
can be set centrally through the registry, by Group Policy or Intune.

## 1. What is managed, and where it lives

Sparewise reads **`HKLM\SOFTWARE\Policies\Sparewise`** first, then
**`HKCU\SOFTWARE\Policies\Sparewise`**. A machine value wins over a user value, and a
managed value wins over the person's own `%LocalAppData%\DevStorage\policy.json`, one
field at a time. Fields that are not managed stay the person's.

| Value | Kind | Meaning |
|---|---|---|
| `DisableAgentChanges` | DWORD 0/1 | 1: AI agents (MCP) and autopilot change nothing without a person, whatever else says |
| `AllowUnattendedReversible` | DWORD 0/1 | Agents may apply plans every step of which Sparewise can undo |
| `MaxUnattendedGB` | DWORD 1..1000000 | The largest plan an agent may apply alone, in GB (app default 20) |
| `AutopilotFloorGB` | DWORD 0..1000000 | Free space autopilot keeps by compressing cold folders; 0 = off |
| `UnattendedActions` | REG_MULTI_SZ | System actions agents may apply alone: `startup-off`, `startup-on`, `clean-junk`, `npm-uninstall`, `npm-install`, `wsl-sparse`, `cache-unused`, `model-share` |
| `ExcludedPaths\` (sub-key) | values `1`, `2`, ... (REG_SZ) | Full paths or patterns never touched (`C:\Work\keep`, `C:\Work\*\cache`, `**\keep-*`) |
| `AutomaticUpdates` | DWORD | `1` On (person cannot turn off), `2` Pause allowed (app default), `0` Off (never checks or downloads) |
| `UndoRetentionDays` | DWORD 1..365 | Days a set-aside item can still be put back (app default 14) |
| `UndoMaxGB` | DWORD 0..1000000 | Most that may be set aside at once; oldest items go to the Recycle Bin first; 0 = no limit |
| `FleetAlertFreeBelowGB` | DWORD | `report --summary`: flag machines with less free space than this; 0 = off |
| `FleetAlertDaysUntilFullBelow` | DWORD | `report --summary`: flag machines that may fill within this many days; 0 = off |

**Fail closed.** If any value cannot be read (wrong kind, an action name this version does
not know, a relative never-touch path), the whole policy is treated as "nothing unattended":
agents must ask, autopilot is off, updates are off, and the Settings screen tells the person
to ask IT. `sparewise status --json` reports the policy in effect; the app log
(`%LocalAppData%\DevStorage\log.txt`) names the broken value once per start.

What the person sees: managed groups in Settings are shown as the policy says, locked, with
"Managed by your organization" under them. Saving keeps the person's own values for managed
fields in their file, so their choice comes back when the policy is lifted.

Sparewise only ever **reads** these keys. It never writes a policy key.

## 2. Group Policy (Active Directory or local)

1. Copy `packaging\enterprise\Sparewise.admx` to `%SystemRoot%\PolicyDefinitions` (or the
   Central Store, `\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions`), and
   `packaging\enterprise\en-US\Sparewise.adml` to the `en-US` folder beside it.
2. In the Group Policy editor, the settings are under **Computer Configuration** (or **User
   Configuration**) **> Administrative Templates > Sparewise**, in four folders: AI agents and
   autopilot, Updates, Undo window, Fleet reports.
3. The policy applies at the next `gpupdate` and from the next Sparewise change on; the app
   re-reads the keys on every policy decision, so no restart is needed.

## 3. Microsoft Intune

Sparewise is third-party software, so it is not in the Settings catalog. Use one of these.

### 3a. Imported ADMX (recommended)

1. **Devices > Configuration > Import ADMX > Import**: upload `Sparewise.admx` and
   `en-US\Sparewise.adml`. The template depends only on `Microsoft.Policies.Windows`
   (`Windows.admx`), which Intune already has, so no other upload is needed.
2. Create a profile: **Devices > Configuration > Create > Windows 10 and later > Templates >
   Imported Administrative templates (Preview)**. The Sparewise settings appear under
   Computer Configuration and User Configuration, with the same names and explanations as in
   the Group Policy editor.
3. Assign it. Intune writes the values under `HKLM\SOFTWARE\Policies\Sparewise` (computer)
   or `HKCU\SOFTWARE\Policies\Sparewise` (user).

### 3b. Custom OMA-URI (if ADMX import is not available to you)

First ingest the template (one setting, string type), then set each policy.

Ingest: `./Device/Vendor/MSFT/Policy/ConfigOperations/ADMXInstall/Sparewise/Policy/SparewiseAdmx`
with the full text of `Sparewise.admx` as the value.

Then one setting per policy, string type, URI
`./Device/Vendor/MSFT/Policy/Config/Sparewise~Policy~Sparewise~SparewiseAgents/<PolicyName>`
(for the Updates, Undo window and Fleet folders replace `SparewiseAgents` with
`SparewiseUpdates`, `SparewiseUndo`, `SparewiseFleet`). Values:

| Policy | Value |
|---|---|
| `DisableAgentChanges` | `<enabled/>` or `<disabled/>` |
| `AllowUnattendedReversible` | `<enabled/>` or `<disabled/>` |
| `MaxUnattendedGB` | `<enabled/><data id="MaxUnattendedGB" value="20"/>` |
| `AutopilotFloorGB` | `<enabled/><data id="AutopilotFloorGB" value="50"/>` |
| `UnattendedActions` | `<enabled/><data id="UnattendedActions" value="startup-off&#xF000;clean-junk"/>` (items separated by `&#xF000;`) |
| `ExcludedPaths` | `<enabled/><data id="ExcludedPaths" value="1&#xF000;C:\Work\keep&#xF000;2&#xF000;**\keep-*"/>` (name, value pairs) |
| `AutomaticUpdates` | `<enabled/><data id="AutomaticUpdates" value="0"/>` (0 Off, 1 On, 2 Pause allowed) |
| `UndoRetentionDays` | `<enabled/><data id="UndoRetentionDays" value="30"/>` |
| `UndoMaxGB` | `<enabled/><data id="UndoMaxGB" value="10"/>` |
| `FleetAlertFreeBelowGB` | `<enabled/><data id="FleetAlertFreeBelowGB" value="20"/>` |
| `FleetAlertDaysUntilFullBelow` | `<enabled/><data id="FleetAlertDaysUntilFullBelow" value="30"/>` |

For user scope use `./User/Vendor/MSFT/Policy/Config/...`.

### 3c. Plain registry (script, remediation or any other tool)

The values are ordinary registry values, so a PowerShell script, Intune remediation, SCCM
baseline or any RMM tool can write them. Run as SYSTEM for the machine key:

```powershell
$k = 'HKLM:\SOFTWARE\Policies\Sparewise'
New-Item -Path $k -Force | Out-Null
Set-ItemProperty $k DisableAgentChanges 0 -Type DWord
Set-ItemProperty $k AllowUnattendedReversible 1 -Type DWord
Set-ItemProperty $k MaxUnattendedGB 10 -Type DWord
Set-ItemProperty $k UnattendedActions @('clean-junk','cache-unused') -Type MultiString
Set-ItemProperty $k AutomaticUpdates 0 -Type DWord
New-Item -Path "$k\ExcludedPaths" -Force | Out-Null
Set-ItemProperty "$k\ExcludedPaths" 1 'C:\Work\keep' -Type String
```

Check on a device: `sparewise status --json` (field `policy`) or
`Get-SparewiseStatus` from the PowerShell module in `packaging\enterprise`.

## 4. Deploying the program itself

- **Microsoft Store (recommended for Intune):** add the Store app (ID `9NHXHFH3CF1B`) in
  Intune as a Microsoft Store app (new); installs per user, updates come through the Store and
  Store policies. `AutomaticUpdates` here does not apply to the Store copy.
- **Installer (Velopack):** `Sparewise-win-Setup.exe` from the GitHub release installs per user
  into `%LocalAppData%\Sparewise` without administrator rights. Silent: run it with
  `--silent`. It can be wrapped as a Win32 app in Intune (`.intunewin`), but it must run in
  the **user** context, not SYSTEM. See `msi-and-machine-wide-install.md` for the machine-wide
  question.
- **winget:** `winget install Sparewise` for devices where winget is allowed.
- **CLI / MCP only (agent hosts, build machines):** `npm i -g sparewise` or the CLI from the
  release zip; the MCP server is `sparewise.exe mcp` over stdio and opens no port.

## 5. Network

Sparewise opens no port and sends nothing anywhere. Its outgoing connections are:

| When | Where | Can be turned off |
|---|---|---|
| Update check and download (installed copy, once a day after the window opens) | `api.github.com`, `github.com`, `objects.githubusercontent.com` | `AutomaticUpdates = 0` |
| "Updates for installed apps" list | `winget` on the device (Microsoft's source) | Only when the person opens that list |
| "What is this folder?" guess | `http://localhost:11434` (the person's own Ollama) | Only when the person asks; localhost only |

All HTTP traffic uses the **system proxy** (WinHTTP / Internet Options, or `HTTPS_PROXY`)
with the signed-in user's default credentials, so an authenticated corporate proxy needs no
setting in Sparewise. Localhost calls bypass the proxy.

## 6. Audit

Every applied change (plans, undo, system actions, agent runs with the agent's name and
reason) is written to the Windows **Application** event log under source **Sparewise**, in
addition to the file audit in `%LocalAppData%\DevStorage\audit.jsonl`. Event IDs and how to
register the source are in `audit-events.md`.

## 7. Fleet reports

Each machine writes `MACHINE.json` to a shared folder on a schedule
(`sparewise report --to \\server\share\sparewise --schedule daily`, a Task Scheduler task for
the signed-in user, no administrator rights). Anyone with read access runs
`sparewise report --summary FOLDER` (text), `--json`, `--html REPORT.html` or
`--csv REPORT.csv` (for Excel or Power BI). Alert thresholds come from the two Fleet
policy values above, or from the command line (`--free-below 20GB --days-below 30`).

## 8. Rolling out new versions when updates are managed

With `AutomaticUpdates = 0`, Sparewise never checks, downloads or installs a new version by itself; you decide when.

1. **Watch for releases.** Every version is on https://github.com/sparewise/sparewise/releases with release notes and SHA-256 checksums (subscribe to the repository's releases to be told).
2. **Test it** on a few machines first. Policy names and the meaning of existing settings never change between versions, and JSON outputs only gain fields, so scripts and templates keep working.
3. **Roll it out.** Per user, no administrator rights: run `Sparewise-win-Setup.exe --silent` in the user's context (Intune Win32 app, SCCM, or a sign-in script). It updates an existing install in place and keeps set-aside items and history (they live in `%LocalAppData%\DevStorage`). For the Microsoft Store copy, approve the update in Intune's Store app settings instead.
4. **Check who is behind.** `sparewise report --summary FOLDER` (and `--csv`) now shows each machine's version, and flags a machine running an older Sparewise than the newest one reporting to the same folder ("Runs Sparewise 0.3.41; 0.3.43 is the newest in this folder"). Nothing is looked up online.

A good rhythm: test within a week of a release, roll out within a month. A copy over 60 days old tells its user so (without checking online), so long gaps are visible on the machine too.
