[CmdletBinding()]
param(
    [string]$InstallRoot = 'D:\FactoryConnect',
    [string]$CandidateDirectory,
    [switch]$RequireLanAccess
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$checks = [Collections.Generic.List[object]]::new()
$configDirectory = if ($PSBoundParameters.ContainsKey('CandidateDirectory')) {
    if ([string]::IsNullOrWhiteSpace($CandidateDirectory) -or
        -not (Test-Path -LiteralPath $CandidateDirectory -PathType Container)) {
        throw 'Candidate directory must exist.'
    }
    $CandidateDirectory
} else { Join-Path $InstallRoot 'config' }
function Read-Config([string]$Name) {
    Get-Content -Raw -LiteralPath (Join-Path $configDirectory "$Name.production.json") | ConvertFrom-Json
}
function Get-Setting($Config,[string]$Path) {
    $value = $Config
    foreach ($segment in $Path.Split(':')) {
        if ($null -eq $value) { return $null }
        $property = $value.PSObject.Properties[$segment]
        if ($null -eq $property) { return $null }
        $value = $property.Value
    }
    return $value
}
function Test-Setting($Config,[string]$Component,[string]$Path,[bool]$Flag) {
    $value = Get-Setting $Config $Path
    $ready = if ($Flag) { $value -is [bool] -and $value } else {
        $value -is [string] -and -not [string]::IsNullOrWhiteSpace($value) -and [string]$value -notmatch '__[A-Z0-9_]+__'
    }
    $checks.Add([pscustomobject]@{Component=$Component;Setting=$Path;Configured=[bool]$ready})
}
function Resolve-SupervisorSection($Config,[string]$Section,[string[]]$Keys) {
    $property = $Config.PSObject.Properties[$Section]
    if ($null -ne $property) {
        if ($property.Value -isnot [pscustomobject]) { return $Section }
        foreach ($key in $Keys) {
            if ($null -ne $property.Value.PSObject.Properties[$key]) { return $Section }
        }
    }
    return 'SupervisorLocal'
}
$api = Read-Config 'api'
$dashboard = Read-Config 'dashboard'
Test-Setting $api 'API' 'Commissioning:Enabled' $true
Test-Setting $api 'API' 'Commissioning:ReadOnlyConnectionString' $false
foreach ($feature in @('Entry','ShiftTarget','ShiftIdealCycle','CycleReview','Review','Revision','Downtime','DowntimeReasons')) {
    $section = Resolve-SupervisorSection $api "SupervisorLocal${feature}" @('EnableWrites','WriteConnectionString')
    Test-Setting $api 'API' "${section}:EnableWrites" $true
    Test-Setting $api 'API' "${section}:WriteConnectionString" $false
}
foreach ($feature in @('Entry','ShiftTarget','ShiftIdealCycle','DowntimeReasons')) {
    $section = Resolve-SupervisorSection $dashboard "SupervisorLocal${feature}" @('EnableGateway')
    Test-Setting $dashboard 'Dashboard' "${section}:EnableGateway" $true
}
if ($RequireLanAccess) {
    foreach ($feature in @('Part','Operation')) {
        Test-Setting $api 'API' "Local${feature}Master:EnableWrites" $true
        Test-Setting $api 'API' "Local${feature}Master:WriteConnectionString" $false
        Test-Setting $dashboard 'Dashboard' "Local${feature}Master:EnableGateway" $true
    }
    Test-Setting $api 'API' 'SupervisorOperationalAccess:EnableLanAccess' $true
    Test-Setting $dashboard 'Dashboard' 'SupervisorOperationalAccess:EnableLanAccess' $true
    $address = Get-Setting $api 'SupervisorOperationalAccess:TrustedDashboardAddress'
    $parsed = $null
    $valid = $address -is [string] -and [Net.IPAddress]::TryParse($address,[ref]$parsed) -and
        -not $parsed.Equals([Net.IPAddress]::Any) -and -not $parsed.Equals([Net.IPAddress]::IPv6Any)
    $checks.Add([pscustomobject]@{Component='API';Setting='SupervisorOperationalAccess:TrustedDashboardAddress';Configured=[bool]$valid})
}
$checks | Format-Table -AutoSize | Out-Host
Write-Host 'Configuration presence only: SQL permissions, effective runtime settings, authenticated roles and loopback access require separate verification.'
if (@($checks | Where-Object { -not $_.Configured }).Count -gt 0) { exit 1 }
exit 0
