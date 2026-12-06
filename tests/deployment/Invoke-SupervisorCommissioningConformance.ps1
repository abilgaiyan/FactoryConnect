[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$generator = Join-Path $PSScriptRoot '../../scripts/deployment/New-FactoryConnectSupervisorConfiguration.ps1'
$base = Join-Path ([IO.Path]::GetTempPath()) ('fc-supervisor-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $base 'installation'
$output = Join-Path $base 'candidate'
function Assert-True([bool]$Condition,[string]$Message) { if (-not $Condition) { throw $Message } }
try {
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'config'),$output | Out-Null
    $apiPath = Join-Path $root 'config/api.production.json'
    $dashboardPath = Join-Path $root 'config/dashboard.production.json'
    $api = '{"MTConnect":{"Machines":[{"DeviceKey":"GG003"},{"DeviceKey":"MOXA001"}]},"Persistence":{"Provider":"SqlServer"},"LocalAuthentication":{"Fixture":"preserve"},"Commissioning":{"CapturedEdgeConfigurationPath":"fixture"},"Unrelated":{"Value":42}}'
    $dashboard = '{"Dashboard":{"Sources":[{"ProcessorId":"fixture-processor","MachineId":"fixture-machine"}]},"Urls":"http://localhost:5081","Unrelated":{"Value":true}}'
    Set-Content -LiteralPath $apiPath -Value $api
    Set-Content -LiteralPath $dashboardPath -Value $dashboard
    $apiHash = (Get-FileHash -LiteralPath $apiPath).Hash
    $dashboardHash = (Get-FileHash -LiteralPath $dashboardPath).Hash
    & $generator -InstallRoot $root -OutputDirectory $output -ReadOnlyConnectionString 'fixture-reader' -WriteConnectionString 'fixture-writer'
    $a = Get-Content -Raw (Join-Path $output 'api.production.json') | ConvertFrom-Json
    $d = Get-Content -Raw (Join-Path $output 'dashboard.production.json') | ConvertFrom-Json
    Assert-True ($a.MTConnect.Machines.Count -eq 2 -and $a.MTConnect.Machines[1].DeviceKey -eq 'MOXA001') 'Machine configuration changed.'
    Assert-True ($a.Persistence.Provider -eq 'SqlServer' -and $a.LocalAuthentication.Fixture -eq 'preserve' -and $a.Unrelated.Value -eq 42) 'Unrelated API configuration changed.'
    Assert-True ($a.Commissioning.CapturedEdgeConfigurationPath -eq 'fixture' -and $a.Commissioning.Enabled -and $a.Commissioning.ReadOnlyConnectionString -eq 'fixture-reader') 'Commissioning settings incorrect.'
    foreach ($feature in @('Entry','ShiftTarget','ShiftIdealCycle','CycleReview','Review','Revision','Downtime','DowntimeReasons')) {
        $section = $a."SupervisorLocal$feature"
        Assert-True ($section.EnableWrites -and $section.WriteConnectionString -eq 'fixture-writer') "Missing writer: $feature"
    }
    foreach ($feature in @('Entry','ShiftTarget','ShiftIdealCycle','DowntimeReasons')) {
        Assert-True ($d."SupervisorLocal$feature".EnableGateway -eq $true) "Missing gateway: $feature"
    }
    Assert-True ($d.Dashboard.Sources[0].ProcessorId -eq 'fixture-processor' -and $d.Urls -eq 'http://localhost:5081' -and $d.Unrelated.Value) 'Dashboard configuration changed.'
    Assert-True ($null -eq $a.PSObject.Properties['SupervisorDemo']) 'Obsolete demo dependency introduced.'
    $candidateHash = (Get-FileHash (Join-Path $output 'api.production.json')).Hash
    $rejected = $false
    try { & $generator -InstallRoot $root -OutputDirectory $output -ReadOnlyConnectionString 'other-reader' -WriteConnectionString 'other-writer' } catch { $rejected = $true }
    Assert-True $rejected 'Existing candidates were not rejected.'
    Assert-True ((Get-FileHash (Join-Path $output 'api.production.json')).Hash -eq $candidateHash) 'Candidate overwritten.'
    Assert-True ((Get-FileHash -LiteralPath $apiPath).Hash -eq $apiHash -and (Get-FileHash -LiteralPath $dashboardPath).Hash -eq $dashboardHash) 'Live files modified.'
    $validator = Join-Path $PSScriptRoot '../../scripts/deployment/Test-FactoryConnectSupervisorCommissioning.ps1'
    $engine = (Get-Process -Id $PID).Path
    function Assert-Validation([string]$Directory,[int]$Expected) {
        & $engine -NoProfile -NonInteractive -File $validator -CandidateDirectory $Directory | Out-Host
        $actual = $LASTEXITCODE
        Assert-True ($actual -eq $Expected) "Unexpected candidate validation exit code: $actual"
        # Consume the verified child exit status so CI does not inherit an expected rejection.
        $global:LASTEXITCODE = 0
    }
    Assert-Validation $output 0
    $candidateApi = Join-Path $output 'api.production.json'
    $candidateDashboard = Join-Path $output 'dashboard.production.json'
    $originalApi = Get-Content -Raw -LiteralPath $candidateApi
    $originalDashboard = Get-Content -Raw -LiteralPath $candidateDashboard
    $a.SupervisorLocalEntry.WriteConnectionString = 123
    $a | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $candidateApi
    Assert-Validation $output 1
    Set-Content -LiteralPath $candidateApi -Value $originalApi
    $d.SupervisorLocalEntry.EnableGateway = $false
    $d | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $candidateDashboard
    Assert-Validation $output 1
    Set-Content -LiteralPath $candidateDashboard -Value $originalDashboard
    Assert-Validation $output 0
    Remove-Item -LiteralPath $candidateDashboard
    Assert-Validation $output 1
    Assert-True ((Get-FileHash -LiteralPath $apiPath).Hash -eq $apiHash -and (Get-FileHash -LiteralPath $dashboardPath).Hash -eq $dashboardHash) 'Live files modified during validation.'
    $backupScript = Join-Path $PSScriptRoot '../../scripts/deployment/Backup-FactoryConnectSupervisorConfiguration.ps1'
    $backup = Join-Path $base 'backup'
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'deployment'),$backup | Out-Null
    & $backupScript -InstallRoot $root -BackupDirectory $backup
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $backup 'backup-manifest.json') | ConvertFrom-Json
    Assert-True ($manifest.schemaVersion -eq 1 -and $manifest.installRoot -eq $root) 'Invalid backup manifest.'
    foreach ($name in @('api.production.json','dashboard.production.json')) {
        $expected = (Get-FileHash -LiteralPath (Join-Path $root "config/$name")).Hash
        Assert-True ((Get-FileHash -LiteralPath (Join-Path $backup $name)).Hash -eq $expected) 'Backup content mismatch.'
        Assert-True ($manifest.sha256.$name -eq $expected) 'Backup manifest hash mismatch.'
    }
    $rejected = $false
    try { & $backupScript -InstallRoot $root -BackupDirectory $backup } catch { $rejected = $true }
    Assert-True $rejected 'Existing backup was not rejected.'
    $blockedBackup = Join-Path $base 'blocked-backup'
    New-Item -ItemType Directory -Path $blockedBackup | Out-Null
    $lock = [IO.File]::Open((Join-Path $root 'deployment/deployment.lock'),[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {
        $rejected = $false
        try { & $backupScript -InstallRoot $root -BackupDirectory $blockedBackup } catch { $rejected = $true }
        Assert-True $rejected 'Concurrent deployment backup was not rejected.'
        Assert-True (@(Get-ChildItem -LiteralPath $blockedBackup -Force).Count -eq 0) 'Blocked backup produced files.'
    } finally { $lock.Dispose() }
    Assert-True ((Get-FileHash -LiteralPath $apiPath).Hash -eq $apiHash -and (Get-FileHash -LiteralPath $dashboardPath).Hash -eq $dashboardHash) 'Live files modified during backup.'
    Set-Content -LiteralPath $candidateDashboard -Value $originalDashboard
    $installer = Join-Path $PSScriptRoot '../../scripts/deployment/Install-FactoryConnectSupervisorConfiguration.ps1'
    & $installer -InstallRoot $root -BackupDirectory $backup -CandidateDirectory $output
    & $installer -InstallRoot $root -BackupDirectory $backup -CandidateDirectory $output -Activate -WhatIf
    Assert-True ((Get-FileHash -LiteralPath $apiPath).Hash -eq $apiHash -and (Get-FileHash -LiteralPath $dashboardPath).Hash -eq $dashboardHash) 'Preview modified live configuration.'
    $modified = Get-Content -Raw -LiteralPath $candidateApi | ConvertFrom-Json
    $modified.Unrelated.Value = 99
    $modified | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $candidateApi
    $rejected = $false
    try { & $installer -InstallRoot $root -BackupDirectory $backup -CandidateDirectory $output -Activate } catch { $rejected = $true }
    Assert-True $rejected 'Unrelated configuration change accepted.'
    Assert-True ((Get-FileHash -LiteralPath $apiPath).Hash -eq $apiHash -and (Get-FileHash -LiteralPath $dashboardPath).Hash -eq $dashboardHash) 'Rejected activation modified live configuration.'
    Set-Content -LiteralPath $candidateApi -Value $originalApi
    & $installer -InstallRoot $root -BackupDirectory $backup -CandidateDirectory $output -Activate
    foreach ($name in @('api.production.json','dashboard.production.json')) {
        Assert-True ((Get-FileHash -LiteralPath (Join-Path $root "config/$name")).Hash -eq (Get-FileHash -LiteralPath (Join-Path $output $name)).Hash) 'Activated configuration mismatch.'
        Assert-True ((Get-FileHash -LiteralPath (Join-Path $backup $name)).Hash -eq $manifest.sha256.$name) 'Backup changed during activation.'
    }
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $root 'deployment/supervisor-configuration.intent.json'))) 'Successful activation retained intent.'
    $rejected = $false
    try { & $installer -InstallRoot $root -BackupDirectory $backup -CandidateDirectory $output -Activate } catch { $rejected = $true }
    Assert-True $rejected 'Stale baseline accepted.'
    $lanOutput = Join-Path $base 'lan-candidate'
    New-Item -ItemType Directory -Path $lanOutput | Out-Null
    & $generator -InstallRoot $root -OutputDirectory $lanOutput -ReadOnlyConnectionString 'fixture-reader' -WriteConnectionString 'fixture-writer' -EnableLanAccess -TrustedDashboardAddress '192.0.2.10'
    & $engine -NoProfile -NonInteractive -File $validator -CandidateDirectory $lanOutput -RequireLanAccess | Out-Host
    Assert-True ($LASTEXITCODE -eq 0) 'LAN candidate validation failed.'
    $global:LASTEXITCODE = 0
    $lanBackup = Join-Path $base 'lan-backup'
    New-Item -ItemType Directory -Path $lanBackup | Out-Null
    & $backupScript -InstallRoot $root -BackupDirectory $lanBackup
    $rejected = $false
    try { & $installer -InstallRoot $root -BackupDirectory $lanBackup -CandidateDirectory $lanOutput } catch { $rejected = $true }
    Assert-True $rejected 'LAN activation without explicit opt-in accepted.'
    & $installer -InstallRoot $root -BackupDirectory $lanBackup -CandidateDirectory $lanOutput -RequireLanAccess
    & $installer -InstallRoot $root -BackupDirectory $lanBackup -CandidateDirectory $lanOutput -RequireLanAccess -Activate
    foreach ($name in @('api.production.json','dashboard.production.json')) {
        Assert-True ((Get-FileHash (Join-Path $root "config/$name")).Hash -eq (Get-FileHash (Join-Path $lanOutput $name)).Hash) 'LAN activation mismatch.'
    }
    $iisSource = Join-Path $base 'web.config'
    $iisOutput = Join-Path $base 'candidate.web.config'
    Set-Content -LiteralPath $iisSource -Value '<configuration><system.webServer><rewrite><rules><rule name="Block Restricted Workspaces"><match url="^(supervisor|masters|commissioning)(/.*)?$"/><action type="CustomResponse" statusCode="403"/></rule><rule name="Block Other API Routes"><match url="^api(/.*)?$"/><action type="CustomResponse" statusCode="403"/></rule></rules></rewrite></system.webServer></configuration>'
    $iisHash = (Get-FileHash $iisSource).Hash
    & (Join-Path $PSScriptRoot '../../scripts/deployment/New-FactoryConnectSupervisorIisConfiguration.ps1') -SourceWebConfig $iisSource -OutputWebConfig $iisOutput
    [xml]$iis = Get-Content -Raw -LiteralPath $iisOutput
    $rules = @($iis.SelectNodes('/configuration/system.webServer/rewrite/rules/rule'))
    Assert-True ($rules.Count -eq 6 -and $rules[0].name -eq 'Allow Operational Workspace Pages' -and $rules[5].name -eq 'Block Other API Routes') 'IIS rule order incorrect.'
    $machine = 'api/supervisor/v1/machines/677b030b-1ede-4a67-82ae-6a494791357f'
    $posts = $rules | Where-Object name -eq 'Allow Operational Posts'
    Assert-True ("$machine/entries" -match $posts.match.url) 'Production entry not allowed.'
    Assert-True ("$machine/entries/677b030b-1ede-4a67-82ae-6a494791357f/qualify" -notmatch $posts.match.url) 'Qualification exposed.'
    Assert-True ("$machine/qualification-receipts/677b030b-1ede-4a67-82ae-6a494791357f/publish" -notmatch $posts.match.url) 'Publication exposed.'
    Assert-True ('commissioning' -notmatch $rules[0].match.url) 'Commissioning workspace exposed.'
    Assert-True ((Get-FileHash $iisSource).Hash -eq $iisHash) 'Live IIS source modified.'
    Write-Host 'Supervisor commissioning conformance PASS'
} finally {
    if (Test-Path -LiteralPath $base) { Remove-Item -LiteralPath $base -Recurse -Force }
}
