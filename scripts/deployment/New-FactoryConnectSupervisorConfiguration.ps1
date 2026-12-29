[CmdletBinding()]
param(
    [string]$InstallRoot = 'D:\FactoryConnect',
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [Parameter(Mandatory=$true)][string]$ReadOnlyConnectionString,
    [Parameter(Mandatory=$true)][string]$WriteConnectionString,
    [switch]$EnableLanAccess,
    [string]$TrustedDashboardAddress
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ReadOnlyConnectionString) -or
    [string]::IsNullOrWhiteSpace($WriteConnectionString)) { throw 'Explicit SQL reader and writer connections are required.' }
if ($EnableLanAccess) {
    $parsedAddress = $null
    if (-not [Net.IPAddress]::TryParse($TrustedDashboardAddress,[ref]$parsedAddress) -or
        $parsedAddress.Equals([Net.IPAddress]::Any) -or $parsedAddress.Equals([Net.IPAddress]::IPv6Any)) {
        throw 'LAN activation requires an explicit trusted Dashboard transport IP address.'
    }
} elseif ($PSBoundParameters.ContainsKey('TrustedDashboardAddress')) {
    throw 'TrustedDashboardAddress requires EnableLanAccess.'
}
$root = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\','/')
$output = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\','/')
if ($output.Equals($root,[StringComparison]::OrdinalIgnoreCase) -or
    $output.StartsWith($root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Candidate directory must be outside the installation root.'
}
if (-not (Test-Path -LiteralPath $output -PathType Container)) { throw 'Create a private, access-controlled candidate directory first.' }
$item = Get-Item -LiteralPath $output -Force
if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Candidate directory cannot be a reparse point.' }
$apiPath = Join-Path $output 'api.production.json'
$dashboardPath = Join-Path $output 'dashboard.production.json'
foreach ($path in @($apiPath,$dashboardPath)) {
    if (Test-Path -LiteralPath $path) { throw 'Refusing to overwrite existing candidate files.' }
}
function Set-SectionValue($Config,[string]$Section,[string]$Key,$Value) {
    if ($null -eq $Config.PSObject.Properties[$Section]) {
        $Config | Add-Member -NotePropertyName $Section -NotePropertyValue ([pscustomobject]@{})
    }
    $target = $Config.$Section
    if ($target -isnot [pscustomobject]) { throw "Invalid configuration section: $Section" }
    $target | Add-Member -NotePropertyName $Key -NotePropertyValue $Value -Force
}
$api = Get-Content -Raw -LiteralPath (Join-Path $root 'config/api.production.json') | ConvertFrom-Json
$dashboard = Get-Content -Raw -LiteralPath (Join-Path $root 'config/dashboard.production.json') | ConvertFrom-Json
Set-SectionValue $api 'Commissioning' 'Enabled' $true
Set-SectionValue $api 'Commissioning' 'ReadOnlyConnectionString' $ReadOnlyConnectionString
# An explicit standard activation replaces the same gates previously set individually.
# Preserve unrelated fields in legacy sections, but do not duplicate writer credentials.
function Remove-SectionValues($Config,[string]$Section,[string[]]$Keys) {
    $property = $Config.PSObject.Properties[$Section]
    if ($null -eq $property) { return }
    if ($property.Value -isnot [pscustomobject]) { throw "Invalid configuration section: $Section" }
    foreach ($key in $Keys) { $property.Value.PSObject.Properties.Remove($key) }
    if (@($property.Value.PSObject.Properties).Count -eq 0) { $Config.PSObject.Properties.Remove($Section) }
}
Set-SectionValue $api 'SupervisorLocal' 'EnableWrites' $true
Set-SectionValue $api 'SupervisorLocal' 'WriteConnectionString' $WriteConnectionString
Set-SectionValue $dashboard 'SupervisorLocal' 'EnableGateway' $true
foreach ($feature in @('Entry','ShiftTarget','ShiftIdealCycle','CycleReview','Review','Revision','Downtime','DowntimeReasons')) {
    Remove-SectionValues $api "SupervisorLocal$feature" @('EnableWrites','WriteConnectionString')
}
foreach ($feature in @('Entry','ShiftTarget','ShiftIdealCycle','DowntimeReasons')) {
    Remove-SectionValues $dashboard "SupervisorLocal$feature" @('EnableGateway')
}
if ($EnableLanAccess) {
foreach ($feature in @('Part','Operation')) {
    Set-SectionValue $api "Local${feature}Master" 'EnableWrites' $true
    Set-SectionValue $api "Local${feature}Master" 'WriteConnectionString' $WriteConnectionString
    Set-SectionValue $dashboard "Local${feature}Master" 'EnableGateway' $true
}
    Set-SectionValue $api 'SupervisorOperationalAccess' 'EnableLanAccess' $true
    Set-SectionValue $api 'SupervisorOperationalAccess' 'TrustedDashboardAddress' $parsedAddress.ToString()
    Set-SectionValue $dashboard 'SupervisorOperationalAccess' 'EnableLanAccess' $true
}
# CreateNew prevents accidental overwrite even if a file appears after preflight.
foreach ($candidate in @(@{Path=$apiPath;Value=$api},@{Path=$dashboardPath;Value=$dashboard})) {
    $stream = [IO.File]::Open($candidate.Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($candidate.Value | ConvertTo-Json -Depth 100))
        $stream.Write($bytes,0,$bytes.Length)
    } finally { $stream.Dispose() }
}
Write-Host 'Candidates prepared. They contain credentials; restrict access. No live configuration was changed. Existing role restrictions remain in force; LAN access requires explicit activation and proxy configuration.'
