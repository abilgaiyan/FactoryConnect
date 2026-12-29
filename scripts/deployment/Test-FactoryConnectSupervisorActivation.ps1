[CmdletBinding()]
param(
    [string]$InstallRoot = 'D:\FactoryConnect',
    [Parameter(Mandatory=$true)][string]$BackupDirectory,
    [Parameter(Mandatory=$true)][string]$CandidateDirectory,
    [switch]$RequireLanAccess
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($InstallRoot).TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar)
$manifest = Get-Content -Raw -LiteralPath (Join-Path $BackupDirectory 'backup-manifest.json') | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1 -or $manifest.installRoot -cne $root) { throw 'Backup belongs to another installation or schema.' }
function Remove-AllowedSettings($Config,[string]$Name) {
    $features = if ($Name -eq 'api') { @('Entry','ShiftTarget','ShiftIdealCycle','CycleReview','Review','Revision','Downtime','DowntimeReasons') } else { @('Entry','ShiftTarget','ShiftIdealCycle','DowntimeReasons') }
    $sections = @{}
    $sections['SupervisorLocal'] = if ($Name -eq 'api') { @('EnableWrites','WriteConnectionString') } else { @('EnableGateway') }
    foreach ($feature in $features) {
        $sections["SupervisorLocal$feature"] = if ($Name -eq 'api') { @('EnableWrites','WriteConnectionString') } else { @('EnableGateway') }
    }
    if ($Name -eq 'api') { $sections['Commissioning'] = @('Enabled','ReadOnlyConnectionString') }
    if ($RequireLanAccess) {
        foreach ($feature in @('Part','Operation')) {
            $sections["Local${feature}Master"] = if ($Name -eq 'api') { @('EnableWrites','WriteConnectionString') } else { @('EnableGateway') }
        }
        $sections['SupervisorOperationalAccess'] = if ($Name -eq 'api') { @('EnableLanAccess','TrustedDashboardAddress') } else { @('EnableLanAccess') }
    }
    foreach ($section in $sections.Keys) {
        $property = $Config.PSObject.Properties[$section]
        if ($null -eq $property) { continue }
        if ($property.Value -isnot [pscustomobject]) { throw 'Invalid commissioning section.' }
        foreach ($key in $sections[$section]) { $property.Value.PSObject.Properties.Remove($key) }
        if (@($property.Value.PSObject.Properties).Count -eq 0) { $Config.PSObject.Properties.Remove($section) }
    }
}
foreach ($name in @('api','dashboard')) {
    $file = "$name.production.json"
    $live = Join-Path $root "config/$file"
    $backup = Join-Path $BackupDirectory $file
    $candidate = Join-Path $CandidateDirectory $file
    $expected = $manifest.sha256.PSObject.Properties[$file].Value
    if ($expected -notmatch '^[0-9A-Fa-f]{64}$') { throw 'Invalid backup hash.' }
    foreach ($path in @($live,$backup)) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) { throw "Stale or invalid backup: $file" }
    }
    $before = Get-Content -Raw -LiteralPath $backup | ConvertFrom-Json
    $after = Get-Content -Raw -LiteralPath $candidate | ConvertFrom-Json
    Remove-AllowedSettings $before $name
    Remove-AllowedSettings $after $name
    if (($before | ConvertTo-Json -Depth 100 -Compress) -cne ($after | ConvertTo-Json -Depth 100 -Compress)) {
        throw "Candidate changes unrelated configuration: $file"
    }
}
$validator = Join-Path $PSScriptRoot 'Test-FactoryConnectSupervisorCommissioning.ps1'
$engine = (Get-Process -Id $PID).Path
$arguments = @('-NoProfile','-NonInteractive','-File',$validator,'-CandidateDirectory',$CandidateDirectory)
if ($RequireLanAccess) { $arguments += '-RequireLanAccess' }
& $engine @arguments
if ($LASTEXITCODE -ne 0) { throw 'Candidate commissioning validation failed.' }
Write-Host 'Activation preflight passed. No configuration or runtime changes made. Revalidate under deployment lock before activation.'
