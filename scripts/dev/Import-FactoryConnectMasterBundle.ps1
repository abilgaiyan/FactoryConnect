#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess, ConfirmImpact='High')]
param(
    [Parameter(Mandatory)][uri]$ApiBaseUri,
    [Parameter(Mandatory)][string]$BundlePath,
    [Parameter(Mandatory)][Microsoft.PowerShell.Commands.WebRequestSession]$Session,
    [switch]$Apply
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $ApiBaseUri.IsAbsoluteUri -or -not $ApiBaseUri.IsLoopback -or
    $ApiBaseUri.Scheme -notin @('http','https') -or $ApiBaseUri.UserInfo) {
    throw 'Use a local isolated qualification API endpoint.'
}
$base = $ApiBaseUri.GetLeftPart([System.UriPartial]::Authority)
$bundle = Get-Content -LiteralPath $BundlePath -Raw | ConvertFrom-Json
if ($bundle.version -ne 1 -or $null -eq $bundle.organization -or
    $null -eq $bundle.machines -or $null -eq $bundle.planning) {
    throw 'A reviewed version 1 organization, machines and planning bundle is required.'
}
$machineDocument = ConvertTo-Json -InputObject $bundle.machines -Depth 100 -Compress
function Invoke-BootstrapRequest {
    param([string]$Path, [string]$Action, [object]$Body)
    Invoke-RestMethod -Uri ($base + '/api/admin/v1/bootstrap/' + $Path) -Method Post `
        -WebSession $Session -Headers @{'X-FC-Request'=$Action} `
        -ContentType 'application/json; charset=utf-8' `
        -Body ([System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Body -Depth 100 -Compress)))
}
$preview = Invoke-BootstrapRequest 'machines/preview' 'preview-machine-bootstrap' @{document=$machineDocument}
$preview | Write-Output
Write-Host 'Preview validates machine document only; organization and planning SQL conflicts are not preflighted.'
if (-not $Apply) {
    Write-Host 'Preview only. No import requests sent.'
    return
}
if (-not $PSCmdlet.ShouldProcess($base, 'Import reviewed organization, machine and planning masters')) { return }
Write-Host 'Importing organization hierarchy'
Invoke-BootstrapRequest 'organization/import' 'import-organization-bootstrap' @{organization=$bundle.organization}
Write-Host 'Importing machine masters'
$result = Invoke-BootstrapRequest 'machines/import' 'import-machine-bootstrap' @{
    document=$machineDocument; expectedSha256=$preview.sourceSha256
}
$result | Write-Output
if (-not $result.completed) { throw 'Machine import incomplete; inspect receipts before retrying.' }
foreach ($planning in @($bundle.planning)) {
    Write-Host ('Importing planning for site ' + $planning.siteId)
    Invoke-BootstrapRequest 'planning/import' 'import-planning-bootstrap' $planning
}
Write-Host 'Import requests completed. Runtime activation and historical qualification are separate.'
