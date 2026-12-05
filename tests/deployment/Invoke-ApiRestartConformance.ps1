[CmdletBinding()]
param([string]$RestartScript, [switch]$Executable)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([string]::IsNullOrWhiteSpace($RestartScript)) {
    $RestartScript = Join-Path $PSScriptRoot '../../scripts/deployment/Restart-FactoryConnectApi.ps1'
}
$RestartScript = [IO.Path]::GetFullPath($RestartScript)
$tokens=$null; $errors=$null
$ast = [Management.Automation.Language.Parser]::ParseFile($RestartScript,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
$source = Get-Content -Raw -LiteralPath $RestartScript
$terminationHelper = Join-Path (Split-Path $RestartScript -Parent) 'FactoryConnect.ProcessTermination.ps1'
# Execute the complete production orchestration, including its real atomic
# publisher, filesystem/lock handling and catch/finally paths. Only process,
# junction and HTTP boundaries are substituted for deterministic fault cases.
$source = $source.Replace(". (Join-Path `$PSScriptRoot 'FactoryConnect.ProcessTermination.ps1')",'. $terminationHelper')
$source = $source.Replace('function Write-JsonFileAtomic {','function Write-JsonFileAtomicCore {')
$hooks = @'
function Get-Item {
    param([string]$LiteralPath,[switch]$Force)
    if ($LiteralPath -eq (Join-Path $proof.root 'current')) {
        return [pscustomobject]@{LinkType='Junction';Target=@($proof.release)}
    }
    Microsoft.PowerShell.Management\Get-Item @PSBoundParameters
}
function Get-RecordedProcessState {
    param($Record)
    $state='Absent'
    if ($null -ne $Record -and $proof.live.ContainsKey([int]$Record.pid)) {
        $live=$proof.live[[int]$Record.pid]
        $state=if ($live.executablePath -ceq $Record.executablePath -and
            $live.startTimeUtc -ceq $Record.startTimeUtc) { 'Owned' } else { 'Mismatch' }
    }
    [pscustomobject]@{State=$state;Process=$null}
}
function Get-Process {
    param($ErrorAction)
    if ($proof.fault -eq 'ForeignApi') { [pscustomobject]@{ProcessName='FactoryConnect.Api'} }
}
function Wait-HttpOk {
    param([string]$Uri,[int]$TimeoutSeconds)
    if (-not $proof.launched) { throw 'Health checked before API launch.' }
    $proof.events.Add('Health')
    $proof.healthUris.Add($Uri)
    if ($proof.launched -and $proof.fault -eq 'ApiReady' -and $Uri.EndsWith('/health/ready')) { throw 'Injected ready failure.' }
    if ($proof.launched -and $proof.fault -eq 'ApiLive' -and $Uri.EndsWith('/health')) { throw 'Injected live failure.' }
    if ($proof.fault -eq 'PreflightHealth' -or ($proof.fault -eq 'PreservationHealth' -and $proof.launched)) {
        throw 'Injected HTTP failure.'
    }
}
function Stop-RecordedOwnedProcess {
    param($Record)
    if ((Get-RecordedProcessState $Record).State -ne 'Owned') { throw 'Injected identity mismatch.' }
    if ($Record.name -cne 'api') { throw 'Attempted termination of a preserved process.' }
    $proof.events.Add('StopApi')
    $outcome=if ($proof.fault -eq 'TerminationTimeout') { 'Timeout' } else { 'Exited' }
    $script:TerminationObservations.Add([pscustomobject]@{processName='api';pid=$Record.pid;outcome=$outcome})
    if ($outcome -eq 'Timeout') { throw 'Injected termination timeout.' }
    $proof.live.Remove([int]$Record.pid)
}
function Start-OwnedProcess {
    param([string]$Name,[string]$Executable,[hashtable]$Environment,[string]$Log)
    if ($Name -cne 'api') { throw 'Attempted launch of a preserved process.' }
    $proof.events.Add('LaunchApi')
    if ($Environment['PersistenceProviders__SqlServer__ConnectionString'] -cne 'fixture') { throw 'Wrong configuration environment.' }
    if ($proof.fault -eq 'LaunchFailure') { throw 'Injected launch failure with no identity returned.' }
    $proof.nextPid++
    $record=@{name='api';pid=$proof.nextPid;executablePath=$Executable;startTimeUtc=('fixture-start-'+$proof.nextPid)}
    $proof.live[[int]$record.pid]=$record.Clone()
    $proof.launched=$true
    if ($proof.fault -eq 'UnknownLaunch') { throw 'Injected exception after child creation, before identity returned.' }
    if ($proof.fault -eq 'ReplacementIdentity') { $record.startTimeUtc='wrong' }
    return $record
}
function Start-Sleep {
    param([int]$Seconds)
    $proof.events.Add('Stabilize')
    if ($proof.fault -eq 'StabilizationExit') { $proof.live.Remove([int]$proof.nextPid) }
    if ($proof.fault -eq 'PreservedExit') { $proof.live.Remove(102) }
}
function Remove-Item {
    param([string]$LiteralPath,[switch]$Force)
    if ($proof.fault -eq 'Publication:IntentClear' -and $LiteralPath -eq (Join-Path $proof.root 'deployment/runtime-start.intent.json')) {
        throw 'Injected intent-clear failure.'
    }
    Microsoft.PowerShell.Management\Remove-Item @PSBoundParameters
}
function Write-JsonFileAtomic {
    param([string]$Path,$Value)
    $event=if ($Path -eq (Join-Path $proof.root 'deployment/runtime-start.intent.json')) { 'Intent' } else { [string]$Value.apiRestart.phase }
    $proof.events.Add('Publish:' + $event)
    if ($proof.fault -eq ('Publication:' + $event) -or
        ($proof.fault -eq 'Publication:OwnershipAndFailure' -and $event -in @('OwnershipPublication'))) {
        throw "Injected $event publication failure."
    }
    if ($proof.fault -eq 'Publication:OwnershipAndFailure' -and $event -ne 'Intent' -and $Value.deploymentStatus -eq 'Failed') {
        throw 'Injected failure evidence publication failure.'
    }
    if ($event -eq 'OwnershipPublication' -and -not $proof.events.Contains('Stabilize')) { throw 'Ownership published before stabilization.' }
    Write-JsonFileAtomicCore $Path $Value
    $proof.snapshots.Add([pscustomobject]@{event=$event;json=($Value|ConvertTo-Json -Depth 30)})
}
'@
$source = $source.Replace('$root = Get-CanonicalPath $InstallRoot', $hooks + "`n`$root = Get-CanonicalPath `$InstallRoot")
$operation = [scriptblock]::Create($source)
$results=[ordered]@{}
$roots=[Collections.Generic.List[string]]::new()
function Assert-True([bool]$Condition,[string]$Message) { if (-not $Condition) { throw $Message } }
function New-Proof([string]$Fault='') {
    $root=Join-Path ([IO.Path]::GetTempPath()) ('FC-api-contract-' + [Guid]::NewGuid().ToString('N'))
    $roots.Add($root)
    $release=Join-Path $root ('releases/' + ('1'*40))
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'deployment'),(Join-Path $root 'config') | Out-Null
    $live=@{}; $records=@{}
    foreach ($name in @('api','dashboard','edge')) {
        $role=@{api='Api';dashboard='Dashboard';edge='Edge'}[$name]
        $exe=Join-Path $release "apps/$name/FactoryConnect.$role.exe"
        New-Item -ItemType Directory -Force -Path (Split-Path $exe -Parent) | Out-Null
        Set-Content -LiteralPath $exe -Value 'non-executable contract fixture'
        $pidValue=@{api=101;dashboard=102;edge=103}[$name]
        $record=@{name=$name;pid=$pidValue;executablePath=$exe;startTimeUtc='fixture-original-start';extension='preserve'}
        $records[$name]=$record; $live[$pidValue]=$record.Clone()
    }
    $runtime=@{schemaVersion='1.0';selectedRelease=('1'*40);releasePath=$release;deploymentStatus='Succeeded';deploymentAttemptId='original-deployment';migrationOutcome='Succeeded';databaseMayHaveChanged=$true;api=$records.api;dashboard=$records.dashboard;edge=$records.edge}
    $runtime | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $root 'deployment/runtime.json')
    $machineId='00000000-0000-0000-0000-000000000001'
    $edge=@{Fixture='not reconfigured'}
    $api=@{Urls='http://127.0.0.1:5080';Persistence=@{Provider='SqlServer'};PersistenceProviders=@{SqlServer=@{ConnectionString='fixture'}};MTConnect=@{Machines=@(@{MachineId=$machineId;BaseUri='http://127.0.0.1:5001';DeviceKey='fixture'})};CurrentState=@{Freshness=@{MaximumCurrentAge='00:00:10'}}}
    $dashboard=@{Urls='http://127.0.0.1:5081'}
    foreach ($name in @('api','dashboard','edge')) {
        (Get-Variable $name -ValueOnly) | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $root "config/$name.production.json")
    }
    return @{root=$root;release=$release;live=$live;fault=$Fault;events=[Collections.Generic.List[string]]::new();healthUris=[Collections.Generic.List[string]]::new();snapshots=[Collections.Generic.List[object]]::new();nextPid=200;launched=$false;original=$runtime}
}
function Read-ProofRuntime { Get-Content -Raw (Join-Path $proof.root 'deployment/runtime.json') | ConvertFrom-Json }
function Write-ProofRuntime($Value) { $Value | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $proof.root 'deployment/runtime.json') }
function Invoke-Proof([bool]$ExpectFailure=$false,[switch]$RecoverAbsentApi) {
    $failed=$false
    $proof.lastError=''
    try { & $operation -RecoverAbsentApi:$RecoverAbsentApi -InstallRoot $proof.root -ApiStabilizationSeconds 1 -HealthTimeoutSeconds 1 -ShutdownTimeoutSeconds 1 | Out-Null }
    catch { $failed=$true; $proof.lastError=$_.Exception.Message }
    Assert-True ($failed -eq $ExpectFailure) "Unexpected operation outcome; expectedFailure=$ExpectFailure; error=$($proof.lastError)."
}
function Assert-Preserved {
    $value=Read-ProofRuntime
    foreach ($name in @('dashboard','edge')) {
        Assert-True (($value.$name | ConvertTo-Json -Compress) -ceq ($proof.original[$name] | ConvertTo-Json -Compress)) "$name record changed."
        Assert-True ($proof.live.ContainsKey([int]$proof.original[$name].pid)) "$name process was terminated."
    }
    Assert-True ($value.deploymentAttemptId -eq 'original-deployment' -and $value.migrationOutcome -eq 'Succeeded' -and $value.databaseMayHaveChanged) 'Deployment evidence was overwritten.'
}
function Assert-Rejected([switch]$RecoverAbsentApi) {
    $before=Get-Content -Raw (Join-Path $proof.root 'deployment/runtime.json')
    Invoke-Proof $true -RecoverAbsentApi:$RecoverAbsentApi
    Assert-True (-not $proof.events.Contains('StopApi') -and -not $proof.events.Contains('LaunchApi')) 'Preflight mutated a process.'
    Assert-True ($before -ceq (Get-Content -Raw (Join-Path $proof.root 'deployment/runtime.json'))) 'Rejection changed runtime evidence.'
}
function Invoke-Case([string]$Name,[scriptblock]$Body) {
    & $Body
    $results[$Name]='PASS'
    Write-Host "$Name PASS"
}
try {
    Invoke-Case D01 {
        $proof=New-Proof; Invoke-Proof; Assert-Preserved
        $value=Read-ProofRuntime
        Assert-True ($value.deploymentStatus -eq 'Succeeded' -and $value.api.pid -ne 101) 'Healthy restart failed.'
        $events=@($proof.events | Where-Object { $_ -ne 'Health' }) -join ','
        Assert-True ($events -ceq 'Publish:Termination,StopApi,Publish:AbsencePublication,Publish:Intent,LaunchApi,Stabilize,Publish:OwnershipPublication,Publish:Complete') "Wrong transition sequence: $events"
        Assert-True (-not (Test-Path (Join-Path $proof.root 'deployment/runtime-start.intent.json'))) 'Completed restart retained intent.'
        foreach ($uri in @('http://127.0.0.1:5080/health','http://127.0.0.1:5081/health/ready')) { Assert-True ($proof.healthUris.Contains($uri)) "Required health not verified: $uri" }
    }
    Invoke-Case D02 {
        foreach ($field in @('startTimeUtc','executablePath')) {
            $proof=New-Proof; $v=Read-ProofRuntime; $v.api.$field='wrong'; Write-ProofRuntime $v; Assert-Rejected
        }
    }
    Invoke-Case D03 {
        foreach ($name in @('dashboard','edge')) {
            $proof=New-Proof; $v=Read-ProofRuntime; $v.$name.startTimeUtc='wrong'; Write-ProofRuntime $v; Assert-Rejected
        }

    }
    Invoke-Case D04 {
        $proof=New-Proof
        $held=[IO.File]::Open((Join-Path $proof.root 'deployment/deployment.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        try { Assert-Rejected } finally { $held.Dispose() }
    }
    Invoke-Case D05 {
        $proof=New-Proof; $ip=Join-Path $proof.root 'deployment/runtime-start.intent.json'
        Set-Content $ip '{"attemptId":"foreign","processName":"api"}'; $before=Get-Content -Raw $ip
        Assert-Rejected
        Assert-True ($before -ceq (Get-Content -Raw $ip)) 'Foreign intent changed.'
    }
    Invoke-Case D06 {
        $proof=New-Proof 'TerminationTimeout'; Invoke-Proof $true; Assert-Preserved
        $v=Read-ProofRuntime
        Assert-True (-not $proof.events.Contains('LaunchApi') -and $v.deploymentStatus -eq 'Failed' -and $v.apiRestart.terminationObservations[0].outcome -eq 'Timeout') 'Termination timeout allowed replacement or lost evidence.'
    }
    Invoke-Case D07 {
        foreach ($fault in @('LaunchFailure','StabilizationExit','ReplacementIdentity')) {
            $proof=New-Proof $fault; Invoke-Proof $true; Assert-Preserved; $v=Read-ProofRuntime
            Assert-True ($v.deploymentStatus -eq 'Failed' -and $null -eq $v.api -and -not $v.apiRestart.replacementPublished) 'Launch failure claimed replacement ownership.'
            Assert-True (Test-Path (Join-Path $proof.root 'deployment/runtime-start.intent.json')) 'Launch failure lost its conservative intent.'
            if ($fault -eq 'StabilizationExit') { Assert-True ($v.processStates.api -eq 'Absent' -and $v.apiRestart.replacementObservation.state -eq 'Absent') 'Observed replacement exit was not recorded.' }
        }
    }
    Invoke-Case D08 {
        $proof=New-Proof 'UnknownLaunch'; Invoke-Proof $true; Assert-Preserved
        $v=Read-ProofRuntime
        Assert-True ($proof.live.ContainsKey(201) -and $null -eq $v.api -and $v.processStates.api -eq 'Unproven') 'Unknown launch made unsupported ownership claim.'
        Assert-True (Test-Path (Join-Path $proof.root 'deployment/runtime-start.intent.json')) 'Unknown launch lost durable intent.'
        $proof.events.Clear(); Assert-Rejected
    }
    Invoke-Case D09 {
        foreach ($phase in @('Termination','AbsencePublication','Intent','OwnershipPublication','IntentClear','Complete','OwnershipAndFailure')) {
            $proof=New-Proof ('Publication:'+$phase); Invoke-Proof $true; Assert-Preserved; $v=Read-ProofRuntime
            Assert-True ($v.deploymentStatus -ne 'Succeeded' -or $phase -eq 'Termination') 'Publication failure claimed success.'
            if ($phase -in @('Termination','AbsencePublication','Intent')) { Assert-True (-not $proof.events.Contains('LaunchApi')) 'Launch crossed a failed publication barrier.' }
            if ($phase -eq 'IntentClear') {
                Assert-True ($v.apiRestart.replacementPublished -and (Test-Path (Join-Path $proof.root 'deployment/runtime-start.intent.json'))) 'Intent-clear failure lost its ownership record or barrier.'
            }
            if ($phase -in @('OwnershipPublication','OwnershipAndFailure')) {
                Assert-True ($null -eq $v.api -and (Test-Path (Join-Path $proof.root 'deployment/runtime-start.intent.json'))) "Failed ownership publication lost intent or claimed ownership: $phase api=$($v.api|ConvertTo-Json -Compress) intent=$(Test-Path (Join-Path $proof.root 'deployment/runtime-start.intent.json'))."
            }
        }
    }
    Invoke-Case D10 {
        $proof=New-Proof; Invoke-Proof; Assert-Preserved
        foreach ($fault in @('PreservedExit','PreservationHealth','ApiLive','ApiReady')) {
            $proof=New-Proof $fault; Invoke-Proof $true; $v=Read-ProofRuntime
            Assert-True ($v.deploymentStatus -eq 'Failed' -and $null -eq $v.api) 'Preservation failure published replacement ownership.'
            Assert-True (Test-Path (Join-Path $proof.root 'deployment/runtime-start.intent.json')) 'Preservation failure cleared intent.'
        }
    }
    Invoke-Case D11 {
        foreach ($kind in @('record','outside','nested')) {
            $proof=New-Proof
            if ($kind -eq 'record') { $v=Read-ProofRuntime; $v.selectedRelease='2'*40; Write-ProofRuntime $v }
            elseif ($kind -eq 'outside') { $proof.release=Join-Path $proof.root 'outside' }
            else { $proof.release=Join-Path $proof.root ('releases/nested/'+('1'*40)) }
            Assert-Rejected
        }
    }
    Invoke-Case D12 {
        $proof=New-Proof; Invoke-Proof; $first=(Read-ProofRuntime).api.pid
        $proof.events.Clear(); Invoke-Proof; Assert-Preserved
        Assert-True ((Read-ProofRuntime).api.pid -ne $first) 'Explicit repeated restart was treated as an implicit no-op.'
        $proof=New-Proof 'TerminationTimeout'; Invoke-Proof $true; $proof.events.Clear(); $proof.fault=''; Assert-Rejected
        # Model both interruption points: before confirmed termination and after
        # confirmed termination but before the Absent publication.
        foreach ($stopOccurred in @($false,$true)) {
            $proof=New-Proof; $v=Read-ProofRuntime; $v.deploymentStatus='ApiRestarting'
            if ($stopOccurred) { $proof.live.Remove(101) }
            $v|Add-Member -MemberType NoteProperty -Name apiRestart -Value @{status='ApiRestarting';phase='Termination'}
            Write-ProofRuntime $v; Assert-Rejected
        }
    }
    Invoke-Case D14 {
        $proof=New-Proof
        $v=Read-ProofRuntime
        $v | Add-Member -MemberType NoteProperty -Name edgeRestart -Value @{status='Failed';phase='Launch'}
        Write-ProofRuntime $v; Assert-Rejected
        $proof=New-Proof
        $v=Read-ProofRuntime
        $v | Add-Member -MemberType NoteProperty -Name processStates -Value @{extension='preserve';edge='Owned';api='Owned';dashboard='Owned'}
        Write-ProofRuntime $v; Invoke-Proof; Assert-Preserved
        Assert-True ((Read-ProofRuntime).processStates.extension -ceq 'preserve') 'Unrelated process state extension was lost.'
    }
    Invoke-Case D15 {
        $proof=New-Proof; $proof.live.Remove(101)
        Invoke-Proof -RecoverAbsentApi; Assert-Preserved
        $v=Read-ProofRuntime
        Assert-True ($v.deploymentStatus -eq 'Succeeded' -and $v.api.pid -ne 101 -and -not $proof.events.Contains('StopApi')) 'Absent recovery failed or attempted termination.'
        $proof=New-Proof; Assert-Rejected -RecoverAbsentApi
        $proof=New-Proof 'ForeignApi'; $proof.live.Remove(101); Assert-Rejected -RecoverAbsentApi
        $proof=New-Proof; $proof.live.Remove(101); Assert-Rejected
        foreach ($barrier in @('maintenance.flag','supervisor-configuration.intent.json')) {
            $proof=New-Proof; $proof.live.Remove(101)
            Set-Content (Join-Path $proof.root "deployment/$barrier") 'hold'
            Assert-Rejected -RecoverAbsentApi
        }
    }
    Invoke-Case D13 {
        foreach ($fault in @('Provider','Machine','MalformedJson','Placeholders','Timeout')) {
            $proof=New-Proof
            $path=Join-Path $proof.root 'config/api.production.json'
            $cfg=Get-Content -Raw $path | ConvertFrom-Json
            if ($fault -eq 'Provider') { $cfg.Persistence.Provider='Memory' }
            if ($fault -eq 'Machine') { $cfg.MTConnect.Machines[0].DeviceKey='' }
            if ($fault -eq 'Placeholders') { $cfg.PersistenceProviders.SqlServer.ConnectionString='__SQL__' }
            if ($fault -eq 'Timeout') { $cfg.CurrentState.Freshness.MaximumCurrentAge='00:00:00' }
            $cfg | ConvertTo-Json -Depth 30 | Set-Content $path
            if ($fault -eq 'MalformedJson') { Set-Content $path '{' }
            Assert-Rejected
        }
    }
} finally {
    foreach ($root in $roots) { Remove-Item -LiteralPath $root -Recurse -Force }
}
[pscustomobject]$results
