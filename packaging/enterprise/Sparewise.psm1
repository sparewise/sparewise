#Requires -Version 5.1
<#
.SYNOPSIS
    PowerShell wrapper for the Sparewise command line (sparewise.exe), for IT scripts, remediations and reports.

.DESCRIPTION
    Every function runs the CLI with --json and returns the parsed object, so the output is the same
    the CLI documents (schema field, for example devstorage.status/1). Nothing here changes a disk
    except Invoke-SparewiseFree with -Apply, which still goes through Sparewise's own engine: the
    person's (or the organization's) policy decides whether it runs unattended, every change is
    reversible, and it is recorded in the file audit and the Windows Application log.

    The executable is found in this order: -SparewisePath, $env:SPAREWISE_EXE, "sparewise" on PATH,
    then %LocalAppData%\Sparewise\current\sparewise.exe (the installed copy).
#>

Set-StrictMode -Version 2.0

function Get-SparewisePath {
    <#
    .SYNOPSIS
        Finds sparewise.exe: -SparewisePath, $env:SPAREWISE_EXE, PATH, then the installed copy.
    .OUTPUTS
        System.String. The full path, or an error when none is found.
    #>
    [CmdletBinding()]
    param([string]$SparewisePath)

    $candidates = @()
    if ($SparewisePath) { $candidates += $SparewisePath }
    if ($env:SPAREWISE_EXE) { $candidates += $env:SPAREWISE_EXE }
    $onPath = Get-Command sparewise -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += $onPath.Source }
    if ($env:LOCALAPPDATA) { $candidates += (Join-Path $env:LOCALAPPDATA 'Sparewise\current\sparewise.exe') }

    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c -PathType Leaf)) { return (Resolve-Path -LiteralPath $c).Path }
    }
    throw "sparewise.exe was not found. Install Sparewise, add it to PATH, set `$env:SPAREWISE_EXE, or pass -SparewisePath."
}

function ConvertTo-SparewiseArgument {
    <#
    .SYNOPSIS
        Quotes one command-line argument for a native program (backslashes before a quote are doubled, quotes escaped).
    #>
    param([string]$Value)
    if ($Value -eq '') { return '""' }
    if ($Value -notmatch '[\s"]') { return $Value }
    $escaped = [regex]::Replace($Value, '(\\*)"', { param($m) ($m.Groups[1].Value * 2) + '\"' })
    $escaped = [regex]::Replace($escaped, '(\\+)$', { param($m) $m.Groups[1].Value * 2 })
    return '"' + $escaped + '"'
}

function Invoke-SparewiseJson {
    <#
    .SYNOPSIS
        Runs sparewise.exe with the given arguments plus --json and returns the parsed result.
    .DESCRIPTION
        Exit code 0 (done) and 3 (refused or partly done, the JSON says why) both return the object.
        Exit code 2 (bad arguments) and anything else throw. Exit code 1 (a person cancelled) returns $null.
    .PARAMETER Arguments
        The CLI arguments, without --json.
    .PARAMETER SparewisePath
        The executable, when it is not installed in the usual place.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [string]$SparewisePath
    )

    $exe = Get-SparewisePath -SparewisePath $SparewisePath
    $all = @($Arguments) + '--json'
    Write-Verbose ("sparewise " + ($all -join ' '))

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exe
    # Windows PowerShell 5.1 has no ArgumentList: quote each argument the way the C runtime parses it.
    $psi.Arguments = ($all | ForEach-Object { ConvertTo-SparewiseArgument $_ }) -join ' '
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8

    $p = [System.Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEnd()
    $err = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    $code = $p.ExitCode

    if ($code -eq 1) { Write-Verbose "Cancelled by the person."; return $null }
    if ($code -ne 0 -and $code -ne 3) { throw "sparewise exited with code $code. $($err.Trim())" }
    if (-not $out.Trim()) { throw "sparewise returned nothing (exit code $code). $($err.Trim())" }

    $result = $out | ConvertFrom-Json
    if ($code -eq 3) { Write-Warning "Sparewise refused or only partly finished; see the returned object (exit code 3)." }
    return $result
}

function Get-SparewiseStatus {
    <#
    .SYNOPSIS
        One summary of this machine: free space, days until full, what could be freed, what is set aside, the last agent change, the policy in effect, alerts.
    .DESCRIPTION
        Wraps "sparewise status --json" (schema devstorage.status/1). Under one second; the junk and npm totals
        are kept up to a day (measuredUtc). Reads only.
    .PARAMETER Fresh
        Measure the junk and npm totals again instead of using the kept ones.
    .EXAMPLE
        Get-SparewiseStatus | Select-Object machine, @{n='FreeGB';e={[math]::Round($_.drive.freeBytes/1GB,1)}}, daysUntilFull
    .EXAMPLE
        (Get-SparewiseStatus).policy.managed
        True when the organization's registry policy is in effect.
    #>
    [CmdletBinding()]
    param([switch]$Fresh, [string]$SparewisePath)

    $cliArgs = @('status')
    if ($Fresh) { $cliArgs += '--fresh' }
    Invoke-SparewiseJson -Arguments $cliArgs -SparewisePath $SparewisePath
}

function Get-SparewiseScan {
    <#
    .SYNOPSIS
        Scans the known locations: sizes, safety verdicts, evidence, regrowth. Reads only (records a history snapshot).
    .DESCRIPTION
        Wraps "sparewise --json" (schema devstorage.scan/1). Takes seconds to a minute.
    .EXAMPLE
        (Get-SparewiseScan).locations | Sort-Object bytes -Descending | Select-Object -First 10 name, bytes, verdict
    #>
    [CmdletBinding()]
    param([string]$SparewisePath)

    Invoke-SparewiseJson -Arguments @() -SparewisePath $SparewisePath
}

function Get-SparewisePlan {
    <#
    .SYNOPSIS
        Proposes what Sparewise would do to free a given amount, or to compress cold folders. Changes nothing.
    .DESCRIPTION
        Wraps "sparewise plan --free SIZE --json" or "sparewise plan --compress --json" (schema devstorage.plan/1).
        The plan id can be applied later with "sparewise apply <id>" by a person, or by an agent under policy.
    .PARAMETER Free
        How much to free, for example 20GB.
    .PARAMETER Compress
        Plan compression of cold folders instead (frees space now, nothing removed).
    .EXAMPLE
        Get-SparewisePlan -Free 20GB
    #>
    [CmdletBinding(DefaultParameterSetName = 'Free')]
    param(
        [Parameter(ParameterSetName = 'Free', Mandatory = $true, Position = 0)][string]$Free,
        [Parameter(ParameterSetName = 'Compress', Mandatory = $true)][switch]$Compress,
        [string]$SparewisePath
    )

    $cliArgs = if ($Compress) { @('plan', '--compress') } else { @('plan', '--free', $Free) }
    Invoke-SparewiseJson -Arguments $cliArgs -SparewisePath $SparewisePath
}

function Invoke-SparewiseFree {
    <#
    .SYNOPSIS
        "Free 20 GB": plans, and only with -Apply (and your confirmation) applies under the policy, then measures the result.
    .DESCRIPTION
        Without -Apply this only plans (the same as Get-SparewisePlan -Free SIZE): what would happen, nothing changed.
        With -Apply it runs "sparewise free SIZE --json" (schema devstorage.apply/1 with planned, goal and
        verification). The policy decides whether it runs unattended; otherwise the result carries the command
        for a person. Everything applied is reversible (undo window or Recycle Bin) and recorded in the Windows
        Application log. -WhatIf shows the command without running it; the confirmation prompt can be skipped
        in scripts with -Confirm:$false.
    .PARAMETER Size
        How much to free, for example 20GB.
    .PARAMETER Apply
        Actually apply, under the policy. Without it, only a plan is returned.
    .EXAMPLE
        Invoke-SparewiseFree -Size 20GB
        Shows the plan. Nothing changes.
    .EXAMPLE
        Invoke-SparewiseFree -Size 20GB -Apply -Confirm:$false
        Applies under the policy and reports whether the goal was reached.
    #>
    [CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
    param(
        [Parameter(Mandatory = $true, Position = 0)][string]$Size,
        [switch]$Apply,
        [string]$SparewisePath
    )

    if (-not $Apply) {
        Write-Verbose "Planning only (no -Apply): nothing changes."
        return Invoke-SparewiseJson -Arguments @('plan', '--free', $Size) -SparewisePath $SparewisePath
    }
    if ($PSCmdlet.ShouldProcess("this computer", "Free $Size with Sparewise (reversible, under the policy)")) {
        return Invoke-SparewiseJson -Arguments @('free', $Size) -SparewisePath $SparewisePath
    }
}

function Get-SparewiseFleet {
    <#
    .SYNOPSIS
        Every machine that writes its status to a shared folder, most in need first; silent machines flagged.
    .DESCRIPTION
        Wraps "sparewise report --summary FOLDER --json" (schema devstorage.report-summary/1). Alert levels come from
        the organization's policy (FleetAlertFreeBelowGB, FleetAlertDaysUntilFullBelow) unless given here.
    .PARAMETER Folder
        The shared folder the machines report to.
    .PARAMETER FreeBelow
        Flag machines with less free space than this, for example 20GB.
    .PARAMETER DaysBelow
        Flag machines that may be full within this many days.
    .PARAMETER Machines
        Return the machine rows only (ready for Format-Table or Export-Csv) instead of the whole summary.
    .EXAMPLE
        Get-SparewiseFleet -Folder \\server\sparewise -Machines | Format-Table machine, @{n='FreeGB';e={[math]::Round($_.freeBytes/1GB)}}, daysUntilFull, stale
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true, Position = 0)][string]$Folder,
        [string]$FreeBelow,
        [double]$DaysBelow,
        [switch]$Machines,
        [string]$SparewisePath
    )

    $cliArgs = @('report', '--summary', $Folder)
    if ($FreeBelow) { $cliArgs += @('--free-below', $FreeBelow) }
    if ($PSBoundParameters.ContainsKey('DaysBelow')) { $cliArgs += @('--days-below', [string]$DaysBelow) }
    $summary = Invoke-SparewiseJson -Arguments $cliArgs -SparewisePath $SparewisePath
    if ($Machines) { return $summary.machines }
    return $summary
}

function Export-SparewiseFleetCsv {
    <#
    .SYNOPSIS
        Writes the fleet summary as a CSV file for Excel or Power BI.
    .DESCRIPTION
        Wraps "sparewise report --summary FOLDER --csv PATH": fixed columns, invariant numbers, UTF-8.
    .EXAMPLE
        Export-SparewiseFleetCsv -Folder \\server\sparewise -Path C:\Reports\fleet.csv
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true, Position = 0)][string]$Folder,
        [Parameter(Mandatory = $true, Position = 1)][string]$Path,
        [string]$FreeBelow,
        [double]$DaysBelow,
        [string]$SparewisePath
    )

    $exe = Get-SparewisePath -SparewisePath $SparewisePath
    $cliArgs = @('report', '--summary', $Folder, '--csv', $Path)
    if ($FreeBelow) { $cliArgs += @('--free-below', $FreeBelow) }
    if ($PSBoundParameters.ContainsKey('DaysBelow')) { $cliArgs += @('--days-below', [string]$DaysBelow) }
    & $exe @cliArgs | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sparewise exited with code $LASTEXITCODE" }
    Get-Item -LiteralPath $Path
}

function Get-SparewiseAudit {
    <#
    .SYNOPSIS
        Where changes are recorded: the file audit and the Windows Application log (source Sparewise).
    .DESCRIPTION
        Wraps "sparewise audit --json" (schema devstorage.audit/1). With -Register, registers the event source so
        Event Viewer shows the text plainly (needs an elevated session; events are written either way).
    #>
    [CmdletBinding()]
    param([switch]$Register, [string]$SparewisePath)

    $cliArgs = @('audit')
    if ($Register) { $cliArgs += 'register' }
    Invoke-SparewiseJson -Arguments $cliArgs -SparewisePath $SparewisePath
}

Export-ModuleMember -Function Get-SparewisePath, Invoke-SparewiseJson, Get-SparewiseStatus, Get-SparewiseScan, Get-SparewisePlan, Invoke-SparewiseFree, Get-SparewiseFleet, Export-SparewiseFleetCsv, Get-SparewiseAudit
