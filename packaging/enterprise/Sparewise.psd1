@{
    RootModule        = 'Sparewise.psm1'
    ModuleVersion     = '0.3.43'
    GUID              = '7c3f3f0a-5d2e-4b7e-9a0f-2f4b8e1c6d21'
    Author            = 'Sparewise'
    CompanyName       = 'Sparewise'
    Copyright         = '(c) Sparewise. All rights reserved.'
    Description       = 'PowerShell wrapper for the Sparewise command line: machine status, scans, plans, free-space goals under policy, fleet summaries and audit, all as objects from the CLI JSON.'
    PowerShellVersion = '5.1'
    FunctionsToExport = @(
        'Get-SparewisePath', 'Invoke-SparewiseJson', 'Get-SparewiseStatus', 'Get-SparewiseScan', 'Get-SparewisePlan',
        'Invoke-SparewiseFree', 'Get-SparewiseFleet', 'Export-SparewiseFleetCsv', 'Get-SparewiseAudit'
    )
    CmdletsToExport   = @()
    VariablesToExport = @()
    AliasesToExport   = @()
    PrivateData       = @{
        PSData = @{
            Tags         = @('Sparewise', 'disk', 'storage', 'fleet', 'Intune')
            ProjectUri   = 'https://sparewise.app'
            ReleaseNotes = 'First release of the module, alongside Sparewise 0.3.43: central policy, event-log audit, fleet CSV.'
        }
    }
}
