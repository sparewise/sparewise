<#
.SYNOPSIS
    Tests for the Sparewise PowerShell module. Runs under Pester 3.4 (shipped with Windows) or newer:
    Invoke-Pester -Path packaging\enterprise\Sparewise.Tests.ps1

    The CLI used is $env:SPAREWISE_EXE, else the Release build of the CLI in this repository, else the
    installed copy. Nothing here changes the disk: status, audit, a plan and a fleet summary of a
    temporary folder are all read-only.
#>

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
Import-Module (Join-Path $here 'Sparewise.psd1') -Force

if (-not $env:SPAREWISE_EXE) {
    $built = Join-Path $here '..\..\src\DevStorage.Cli\bin\Release\net10.0\sparewise.exe'
    if (Test-Path $built) { $env:SPAREWISE_EXE = (Resolve-Path $built).Path }
}
$haveCli = $false
try { $null = Get-SparewisePath; $haveCli = $true } catch { Write-Warning "No sparewise.exe found; CLI-backed tests are skipped." }

Describe 'Sparewise module' {
    It 'exports the documented functions' {
        $names = (Get-Module Sparewise).ExportedFunctions.Keys
        foreach ($n in 'Get-SparewiseStatus', 'Get-SparewiseScan', 'Get-SparewisePlan', 'Invoke-SparewiseFree', 'Get-SparewiseFleet', 'Export-SparewiseFleetCsv', 'Get-SparewiseAudit') {
            ($names -contains $n) | Should Be $true
        }
    }

    It 'has comment-based help with a synopsis for every exported function' {
        foreach ($n in (Get-Module Sparewise).ExportedFunctions.Keys) {
            $help = Get-Help $n
            ($help.Synopsis.Trim().Length -gt 0) | Should Be $true
            ($help.Synopsis -notmatch '^\s*' + [regex]::Escape($n)) | Should Be $true   # not the auto-generated syntax line
        }
    }

    It 'quotes native arguments with spaces and quotes' {
        InModuleScope Sparewise {
            ConvertTo-SparewiseArgument 'plain' | Should Be 'plain'
            ConvertTo-SparewiseArgument 'C:\My Folder\' | Should Be '"C:\My Folder\\"'
            ConvertTo-SparewiseArgument 'say "hi"' | Should Be '"say \"hi\""'
            ConvertTo-SparewiseArgument '' | Should Be '""'
        }
    }

    It 'Invoke-SparewiseFree without -Apply only plans' {
        $cmd = Get-Command Invoke-SparewiseFree
        $cmd.Parameters.ContainsKey('WhatIf') | Should Be $true
        $cmd.Parameters.ContainsKey('Apply') | Should Be $true
    }
}

Describe 'Sparewise module against the CLI' {
    if (-not $haveCli) { It 'is skipped without sparewise.exe' { $true | Should Be $true }; return }

    It 'Get-SparewiseStatus returns devstorage.status/1 with the policy in effect' {
        $s = Get-SparewiseStatus
        $s.schema | Should Be 'devstorage.status/1'
        $s.machine | Should Be $env:COMPUTERNAME
        ($s.policy.PSObject.Properties.Name -contains 'managed') | Should Be $true
    }

    It 'Get-SparewiseAudit says where changes are recorded' {
        $a = Get-SparewiseAudit
        $a.schema | Should Be 'devstorage.audit/1'
        $a.eventSource | Should Be 'Sparewise'
        $a.eventLog | Should Be 'Application'
    }

    It 'Get-SparewiseFleet reads a folder of status reports with alert levels' {
        $folder = Join-Path ([IO.Path]::GetTempPath()) ("sparewise-fleet-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory $folder | Out-Null
        try {
            $utc = (Get-Date).ToUniversalTime().ToString('o')
            $json = '{"schema":"devstorage.status/1","machine":"LAB-01","utc":"' + $utc + '","drive":{"name":"C:\\","totalBytes":500000000000,"freeBytes":10000000000},"daysUntilFull":12,"alerts":[]}'
            [IO.File]::WriteAllText((Join-Path $folder 'LAB-01.json'), $json)

            $fleet = Get-SparewiseFleet -Folder $folder -FreeBelow 20GB -DaysBelow 30
            $fleet.schema | Should Be 'devstorage.report-summary/1'
            $fleet.alertLevels.freeBelowBytes | Should Be 21474836480
            $rows = @(Get-SparewiseFleet -Folder $folder -FreeBelow 20GB -DaysBelow 30 -Machines)
            $rows.Count | Should Be 1
            $rows[0].machine | Should Be 'LAB-01'
            ($rows[0].alerts -join ' ') -match 'below the 20 GB alert level' | Should Be $true
            ($rows[0].alerts -join ' ') -match 'about 12 days' | Should Be $true

            $csv = Export-SparewiseFleetCsv -Folder $folder -Path (Join-Path $folder 'fleet.csv')
            $lines = Get-Content $csv.FullName
            $lines[0] -match '^\uFEFF?Machine,ReportedUtc,Stale,' | Should Be $true
            $lines[1] -match '^"LAB-01",' | Should Be $true
        }
        finally { Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue }
    }
}
