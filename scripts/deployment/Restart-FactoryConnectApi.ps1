# Explicit Api-only restart. Never stops acquisition or performs stack reconciliation.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$InstallRoot,
    [switch]$RecoverAbsentApi,
    [Parameter()][ValidateRange(1,300)][int]$ApiStabilizationSeconds = 5,
    [Parameter()][ValidateRange(1,300)][int]$HealthTimeoutSeconds = 60,
    [Parameter()][ValidateRange(1,600)][int]$ShutdownTimeoutSeconds
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'FactoryConnect.ProcessTermination.ps1')
if (-not $PSBoundParameters.ContainsKey('ShutdownTimeoutSeconds')) {
    $ShutdownTimeoutSeconds = $script:FactoryConnectShutdownTimeoutDefaultSeconds
}
function Get-CanonicalPath { param([string]$Path);
 [System.IO.Path]::GetFullPath($Path).TrimEnd([System.IO.Path]::DirectorySeparatorChar,[System.IO.Path]::AltDirectorySeparatorChar) }
function Read-JsonFile { param([string]$Path);
 Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json }
function Write-JsonFileAtomic {
    param([string]$Path,$Value)
    $directory = Split-Path $Path -Parent
    $temp = Join-Path $directory ((Split-Path $Path -Leaf) + '.tmp.' + [Guid]::NewGuid().ToString('N'))
    $backup = $temp + '.backup'
    try {
        ($Value|ConvertTo-Json -Depth 30)|Set-Content -LiteralPath $temp -Encoding utf8
        if(Test-Path -LiteralPath $Path){[System.IO.File]::Replace($temp,$Path,$backup,$true)}else{Move-Item -LiteralPath $temp -Destination $Path}
    }
    finally {
        foreach ($candidate in @($temp, $backup)) {
            if (Test-Path -LiteralPath $candidate) {
                Remove-Item -LiteralPath $candidate -Force -ErrorAction SilentlyContinue
            }
        }
    }
}
function Assert-NoPlaceholders { param([string]$Path,[string]$Name);
$m=[regex]::Matches((Get-Content -Raw -LiteralPath $Path),'__[A-Z0-9_]+__');
if($m.Count -gt 0){throw "$Name site configuration is not commissioned."} }
function Assert-NonEmpty { param($Value,[string]$Description);
if([string]::IsNullOrWhiteSpace([string]$Value)){throw "$Description is required."} }
function Assert-AbsoluteHttpUri { param($Value,[string]$Description);
Assert-NonEmpty $Value $Description;
$u=$null;
if(-not[Uri]::TryCreate([string]$Value,[UriKind]::Absolute,[ref]$u)-or$u.Scheme-notin@('http','https')){throw "$Description must be an absolute HTTP/HTTPS URI."};
$u }
function Assert-PositiveDuration { param($Value,[string]$Description);
$d=[TimeSpan]::Zero;
if(-not[TimeSpan]::TryParse([string]$Value,[ref]$d)-or$d-le[TimeSpan]::Zero){throw "$Description must be a positive duration."} }
# Missing timing settings use the release's application defaults (or a valid
# inherited environment override). Present malformed values are not defaults.
function Assert-OptionalPositiveDuration {
    param($Configuration,[string[]]$Path,[string]$Description)
    $node = $Configuration
    foreach ($segment in $Path) {
        if ($node -isnot [pscustomobject]) { throw "$Description must be a positive duration; configuration section must be an object." }
        $property = $node.PSObject.Properties[$segment]
        if ($null -eq $property) {
            foreach ($separator in @('__', ':')) {
                $inherited = [Environment]::GetEnvironmentVariable(($Path -join $separator), 'Process')
                if ($null -ne $inherited) { Assert-PositiveDuration $inherited $Description }
            }
            return
        }
        $node = $property.Value
    }
    Assert-PositiveDuration $node $Description
}
function Assert-SingleHostUrl { param($Value,[string]$Description);
$p=@(([string]$Value).Split(';',[System.StringSplitOptions]::RemoveEmptyEntries));
if($p.Count-ne1){throw "$Description must contain exactly one URL."};
[void](Assert-AbsoluteHttpUri $p[0] $Description) }
function Add-ConfigurationEnvironment { param($Value,[string]$Prefix='',[hashtable]$Environment);
if($null-eq$Value){if($Prefix){$Environment[$Prefix]=''};
return};
if($Value-is[System.Management.Automation.PSCustomObject]){foreach($p in $Value.PSObject.Properties){Add-ConfigurationEnvironment $p.Value $(if($Prefix){"$Prefix`__$($p.Name)"}else{$p.Name}) $Environment};
return};
if($Value-is[System.Collections.IEnumerable]-and$Value-isnot[string]){$i=0;
foreach($item in $Value){Add-ConfigurationEnvironment $item $(if($Prefix){"$Prefix`__$i"}else{[string]$i}) $Environment;
$i++};
return};
if(-not$Prefix){throw 'A scalar configuration value cannot be projected without a key.'};
$Environment[$Prefix]=if($Value-is[bool]){$Value.ToString().ToLowerInvariant()}else{[string]$Value} }
function Get-ConfigurationEnvironment { param([string]$Path);
$e=@{};
Add-ConfigurationEnvironment (Read-JsonFile $Path) '' $e;
$e }
function Get-BaseAddressFromConfiguration { param($Configuration,[string]$Name);
$p=@(([string]$Configuration.Urls).Split(';',[System.StringSplitOptions]::RemoveEmptyEntries));
if($p.Count-ne1){throw "$Name configuration must define exactly one Urls address."};
$u=Assert-AbsoluteHttpUri $p[0] "$Name Urls";
if($u.Host-in@('0.0.0.0','+','*')){$b=[UriBuilder]$u;
$b.Host='localhost';
return $b.Uri.AbsoluteUri.TrimEnd('/')};
$u.AbsoluteUri.TrimEnd('/') }
function Get-RecordedProcessState { param($Record);
if($null-eq$Record){return [pscustomobject]@{State='Absent';
Process=$null}};
$p=Get-Process -Id ([int]$Record.pid) -ErrorAction SilentlyContinue;
if($null-eq$p){return [pscustomobject]@{State='Absent';
Process=$null}};
try{$p.Refresh();
if($p.HasExited){return [pscustomobject]@{State='Absent';Process=$null}};
$samePath=[System.IO.Path]::GetFullPath($p.Path)-eq[System.IO.Path]::GetFullPath([string]$Record.executablePath);
$sameStart=$p.StartTime.ToUniversalTime().ToString('o')-eq[string]$Record.startTimeUtc;
if($samePath-and$sameStart){return [pscustomobject]@{State='Owned';
Process=$p}};
return [pscustomobject]@{State='Mismatch';
Process=$p}}catch{return [pscustomobject]@{State='Mismatch';
Process=$p}} }
function Test-HttpOk { param([string]$Uri);
try{$r=Invoke-WebRequest -Uri $Uri -UseBasicParsing -TimeoutSec 5;
[int]$r.StatusCode-eq200}catch{$false} }
function Wait-HttpOk { param([string]$Uri,[int]$TimeoutSeconds);
$d=[DateTime]::UtcNow.AddSeconds($TimeoutSeconds);
do{if(Test-HttpOk $Uri){return};
Start-Sleep -Milliseconds 500}while([DateTime]::UtcNow-lt$d);
throw "Health check did not return HTTP 200 within $TimeoutSeconds seconds: $Uri" }
function Start-OwnedProcess {
    param([string]$Name,[string]$Executable,[hashtable]$Environment,[string]$Log)
    $saved=@{}
    try {
        # Removed configuration entries must not survive through an operator shell's inherited environment.
        foreach ($entry in [Environment]::GetEnvironmentVariables('Process').GetEnumerator()) {
            $key=[string]$entry.Key
            if ($key -match '^(Api(__|:)|Persistence(__|:)|PersistenceProviders(__|:)|MTConnect(__|:)|CurrentState(__|:)|Commissioning(__|:)|Supervisor[^_:]*(__|:)|Urls$|ASPNETCORE_URLS$|DOTNET_URLS$)') {
                $saved[$key]=[string]$entry.Value
                [Environment]::SetEnvironmentVariable($key,$null,'Process')
            }
        }
        foreach ($entry in $Environment.GetEnumerator()) {
            if (-not $saved.ContainsKey($entry.Key)) { $saved[$entry.Key]=[Environment]::GetEnvironmentVariable($entry.Key,'Process') }
            [Environment]::SetEnvironmentVariable($entry.Key,[string]$entry.Value,'Process')
        }
        foreach ($nameKey in @('DOTNET_ENVIRONMENT','ASPNETCORE_ENVIRONMENT')) {
            if (-not $saved.ContainsKey($nameKey)) { $saved[$nameKey]=[Environment]::GetEnvironmentVariable($nameKey,'Process') }
            [Environment]::SetEnvironmentVariable($nameKey,'Production','Process')
        }
        $process=Start-Process -FilePath $Executable -WorkingDirectory (Split-Path $Executable -Parent) -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $Log "$Name.out.log") -RedirectStandardError (Join-Path $Log "$Name.err.log")
        return [ordered]@{name=$Name;pid=$process.Id;executablePath=[IO.Path]::GetFullPath($Executable);startTimeUtc=$process.StartTime.ToUniversalTime().ToString('o')}
    } finally {
        foreach ($entry in $saved.GetEnumerator()) { [Environment]::SetEnvironmentVariable($entry.Key,$entry.Value,'Process') }
    }
}

function Assert-ApiConfiguration {
    param($Api)
    if ([string]$Api.Persistence.Provider -cne 'SqlServer') { throw 'API requires SqlServer persistence.' }
    Assert-NonEmpty $Api.PersistenceProviders.SqlServer.ConnectionString 'API SQL connection string'
    Assert-SingleHostUrl $Api.Urls 'API Urls'
    # The installed JSON must explicitly select SQL inventory before omitting the static list.
    # The runtime already resolves this mode from the commissioned site's acquisition masters.
    $sqlInventory = $false
    $apiSection = $Api.PSObject.Properties['Api']
    if ($null -ne $apiSection) {
        if ($apiSection.Value -isnot [pscustomobject]) { throw 'API Api section must be an object.' }
        $mode = $apiSection.Value.PSObject.Properties['SqlAcquisitionInventoryEnabled']
        if ($null -ne $mode) {
            if ($mode.Value -isnot [bool]) { throw 'API SqlAcquisitionInventoryEnabled must be a JSON boolean.' }
            $sqlInventory = $mode.Value
        }
    }
    if ($sqlInventory) {
        $site = $apiSection.Value.PSObject.Properties['OrganizationSiteId']
        $siteId = [guid]::Empty
        if ($null -eq $site -or -not [guid]::TryParse([string]$site.Value,[ref]$siteId) -or $siteId -eq [guid]::Empty) {
            throw 'API SQL acquisition inventory requires a non-empty OrganizationSiteId GUID.'
        }
        $mtconnect = $Api.PSObject.Properties['MTConnect']
        $polling = if ($null -ne $mtconnect -and $mtconnect.Value -is [pscustomobject]) {
            $mtconnect.Value.PSObject.Properties['PollingInterval']
        }
        $duration = [TimeSpan]::Zero
        if ($null -eq $polling -or -not [TimeSpan]::TryParse([string]$polling.Value,[Globalization.CultureInfo]::InvariantCulture,[ref]$duration) -or $duration -le [TimeSpan]::Zero) {
            throw 'API SQL acquisition inventory requires a positive MTConnect.PollingInterval.'
        }
        # File values are exported with double underscores. A colon-form inherited
        # alias may otherwise normalize to the same configuration key in the child.
        foreach ($key in @('Api:SqlAcquisitionInventoryEnabled','Api:OrganizationSiteId','MTConnect:PollingInterval','PersistenceProviders:SqlServer:ConnectionString')) {
            if ($null -ne [Environment]::GetEnvironmentVariable($key,'Process')) {
                throw "Remove inherited API SQL inventory configuration alias: $key"
            }
        }
    } else {
        $mtconnect = $Api.PSObject.Properties['MTConnect']
        $machines = if ($null -ne $mtconnect -and $mtconnect.Value -is [pscustomobject]) {
            $mtconnect.Value.PSObject.Properties['Machines']
        }
        if ($null -eq $machines -or $null -eq $machines.Value -or @($machines.Value).Count -lt 1) {
            throw 'API must configure at least one MTConnect machine.'
        }
        foreach ($machine in @($machines.Value)) {
            [void](Assert-AbsoluteHttpUri $machine.BaseUri 'API MTConnect machine BaseUri')
            Assert-NonEmpty $machine.MachineId 'API MTConnect machine MachineId'
            Assert-NonEmpty $machine.DeviceKey 'API MTConnect machine DeviceKey'
        }
    }
    Assert-OptionalPositiveDuration $Api @('CurrentState','Freshness','MaximumCurrentAge') 'API CurrentState.Freshness.MaximumCurrentAge'
}
function New-ApiRestartRuntime {
    param([string]$Status,[string]$Phase)
    $value=$oldRuntime | ConvertTo-Json -Depth 30 | ConvertFrom-Json
    $states=[ordered]@{edge=(Get-RecordedProcessState $oldRuntime.edge).State;dashboard=(Get-RecordedProcessState $oldRuntime.dashboard).State;api=$apiState}
    # Preserve extension properties and all unrelated role records/state.
    $processStates=if ($null -ne $value.PSObject.Properties['processStates']) { $value.processStates } else { [pscustomobject]@{} }
    foreach ($name in $states.Keys) { $processStates | Add-Member -MemberType NoteProperty -Name $name -Value $states[$name] -Force }
    $changes=@{
        api=$apiRecord;processStates=$processStates
        runtimeRunning=(@($states.Values | Where-Object { $_ -eq 'Owned' }).Count -gt 0)
        deploymentStatus=$Status;failurePhase=$(if ($Status -eq 'Failed') { $Phase } else { $null })
        updatedAtUtc=[DateTime]::UtcNow.ToString('o')
        apiRestart=[ordered]@{
            schemaVersion='1.0';attemptId=$attempt;status=$Status;phase=$Phase
            configurationSha256=$configurationHash;oldApi=$oldRuntime.api
            terminationConfirmed=$terminationConfirmed;replacementPublished=$replacementPublished
            launchIntentUnresolved=(Test-Path -LiteralPath $intentPath)
            replacementObservation=$(if ($null -ne $replacement) { [ordered]@{record=$replacement;state=(Get-RecordedProcessState $replacement).State} } else { $null })
            terminationObservations=$script:TerminationObservations.ToArray()
        }
    }
    foreach ($name in $changes.Keys) { $value | Add-Member -MemberType NoteProperty -Name $name -Value $changes[$name] -Force }
    return $value
}
function Assert-ApiAbsent {
    if ((Get-RecordedProcessState $oldRuntime.api).State -ne 'Absent') { throw 'Api absence is not proven.' }
    if (@(Get-Process -ErrorAction Stop | Where-Object { $_.ProcessName -eq 'FactoryConnect.Api' }).Count -gt 0) {
        throw 'Unrecorded Api process detected; recovery blocked.'
    }
}
function Assert-PreservedRuntime {
    foreach ($name in @('edge','dashboard')) {
        if ((Get-RecordedProcessState $oldRuntime.$name).State -ne 'Owned') { throw "Preserved $name ownership verification failed." }
    }
    foreach ($name in @('edge','dashboard')) {
        if ((Get-RecordedProcessState $oldRuntime.$name).State -ne 'Owned') { throw "Preserved $name ownership changed during health verification." }
    }
}
function Assert-ReplacementApi {
    if ((Get-RecordedProcessState $replacement).State -ne 'Owned') { throw 'Replacement Api identity verification failed.' }
    Wait-HttpOk $apiHealth $HealthTimeoutSeconds
    Wait-HttpOk $dashboardReady $HealthTimeoutSeconds
    if ((Get-RecordedProcessState $replacement).State -ne 'Owned') { throw 'Replacement Api ownership changed during health verification.' }
}

$root = Get-CanonicalPath $InstallRoot
$deployment=Join-Path $root 'deployment'
$runtimePath=Join-Path $deployment 'runtime.json'
$intentPath=Join-Path $deployment 'runtime-start.intent.json'
$lockPath=Join-Path $deployment 'deployment.lock'
$current=Join-Path $root 'current'
$lock=$null
$attempt='api-restart-'+[Guid]::NewGuid().ToString('N')
$oldRuntime=$null;$apiRecord=$null;$apiState='Unproven'
$terminationConfirmed=$false;$replacementPublished=$false;$transitionPublished=$false
$replacement=$null;$configurationHash=$null;$phase='Preflight'
try {
    try { $lock=[IO.File]::Open($lockPath,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None) }
    catch { throw "Another FactoryConnect operation holds the deployment lock, or it is unavailable: $lockPath" }
    if (Test-Path -LiteralPath (Join-Path $deployment 'moxa-maintenance.intent.json')) { throw 'Unresolved MOXA maintenance blocks this operation.' }
    foreach ($barrier in @('supervisor-configuration.intent.json','maintenance.flag')) {
        if (Test-Path -LiteralPath (Join-Path $deployment $barrier)) { throw "Maintenance barrier blocks Api recovery: $barrier" }
    }
    if (Test-Path -LiteralPath $intentPath) { throw 'Unresolved runtime-start intent requires explicit reconciliation before Api restart.' }
    $oldRuntime=Read-JsonFile $runtimePath
    if ([string]$oldRuntime.deploymentStatus -cne 'Succeeded') { throw 'Api restart requires a successfully published runtime; reconcile interrupted operations first.' }
    foreach ($operation in @('edgeRestart','dashboardRestart','apiRestart')) {
        if ($null -ne $oldRuntime.PSObject.Properties[$operation] -and [string]$oldRuntime.$operation.status -cne 'Succeeded') {
            throw "Unresolved $operation transition requires explicit reconciliation."
        }
    }
    $item=Get-Item -LiteralPath $current -Force
    $targets=@($item.Target)
    if ([string]$item.LinkType -cne 'Junction' -or $targets.Count -ne 1 -or [string]::IsNullOrWhiteSpace([string]$targets[0])) {
        throw 'Selected release must be exactly one junction target.'
    }
    $release=Get-CanonicalPath $(if ([IO.Path]::IsPathRooted([string]$targets[0])) { [string]$targets[0] } else { Join-Path $root ([string]$targets[0]) })
    $prefix=(Get-CanonicalPath (Join-Path $root 'releases'))+[IO.Path]::DirectorySeparatorChar
    if (-not $release.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw 'Selected release is outside the releases root.' }
    $releaseId=$release.Substring($prefix.Length)
    if ($releaseId -cnotmatch '^[0-9a-f]{40}$') { throw 'Selected release identity is invalid or nested.' }
    if ([string]$oldRuntime.selectedRelease -cne $releaseId -or (Get-CanonicalPath ([string]$oldRuntime.releasePath)) -ne $release) {
        throw 'Selected release does not match durable runtime ownership.'
    }
    $expected=[ordered]@{}
    foreach ($name in @('edge','api','dashboard')) {
        $role=@{edge='Edge';api='Api';dashboard='Dashboard'}[$name]
        $expected[$name]=Join-Path $release "apps/$name/FactoryConnect.$role.exe"
        if (-not (Test-Path -LiteralPath $expected[$name] -PathType Leaf)) { throw "Selected release executable is missing for $name." }
        $record=$oldRuntime.$name
        if ($null -eq $record -or [string]$record.name -cne $name -or
            (Get-CanonicalPath ([string]$record.executablePath)) -ne (Get-CanonicalPath $expected[$name]) -or
            (Get-RecordedProcessState $record).State -ne $(if ($name -eq 'api' -and $RecoverAbsentApi) { 'Absent' } else { 'Owned' })) {
            throw "Runtime identity mismatch or absence for $name; no process will be terminated."
        }
    }
    $apiPath=Join-Path $root 'config/api.production.json'
    $dashboardPath=Join-Path $root 'config/dashboard.production.json'
    Assert-NoPlaceholders $apiPath 'Api'
    $configurationHash=(Get-FileHash -LiteralPath $apiPath -Algorithm SHA256).Hash
    $apiConfiguration=Read-JsonFile $apiPath
    Assert-ApiConfiguration $apiConfiguration
    # Freeze the validated object; do not reread potentially edited configuration for launch.
    $apiEnvironment=@{}
    Add-ConfigurationEnvironment $apiConfiguration '' $apiEnvironment
    $apiHealth=(Get-BaseAddressFromConfiguration $apiConfiguration 'API')+'/health'
    $dashboardReady=(Get-BaseAddressFromConfiguration (Read-JsonFile $dashboardPath) 'Dashboard')+'/health/ready'
    Assert-PreservedRuntime
    if ($RecoverAbsentApi) { Assert-ApiAbsent }
    elseif ((Get-RecordedProcessState $oldRuntime.api).State -ne 'Owned') { throw 'Api ownership changed during preflight.' }
    if ((Get-FileHash -LiteralPath $apiPath -Algorithm SHA256).Hash -cne $configurationHash) { throw 'Api configuration changed during preflight.' }
    $attemptLog=Join-Path $deployment "logs/$attempt"
    New-Item -ItemType Directory -Path $attemptLog -Force | Out-Null
    $apiRecord=$oldRuntime.api;$phase='Termination'
    Write-JsonFileAtomic $runtimePath (New-ApiRestartRuntime 'ApiRestarting' $phase)
    $transitionPublished=$true
    if ($RecoverAbsentApi) { Assert-ApiAbsent }
    else { Stop-RecordedOwnedProcess $oldRuntime.api }
    $terminationConfirmed=$true;$apiRecord=$null;$apiState='Absent';$phase='AbsencePublication'
    Write-JsonFileAtomic $runtimePath (New-ApiRestartRuntime 'ApiRestarting' $phase)
    Assert-PreservedRuntime
    Assert-ApiAbsent
    $phase='LaunchIntent'
    Write-JsonFileAtomic $intentPath ([ordered]@{
        schemaVersion='1.0';attemptId=$attempt;processName='api';operation='ApiRestart'
        selectedRelease=$releaseId;executablePath=(Get-CanonicalPath $expected.api)
        configurationSha256=$configurationHash;createdAtUtc=[DateTime]::UtcNow.ToString('o')
    })
    $phase='Launch'
    $replacement=Start-OwnedProcess 'api' $expected.api $apiEnvironment $attemptLog
    $phase='Stabilization'
    if ((Get-RecordedProcessState $replacement).State -ne 'Owned') { throw 'Replacement Api identity verification failed.' }
    Start-Sleep -Seconds $ApiStabilizationSeconds
    $phase='HealthVerification'
    Assert-ReplacementApi
    Assert-PreservedRuntime
    if ((Get-RecordedProcessState $replacement).State -ne 'Owned') { throw 'Replacement Api ownership changed before publication.' }
    $phase='OwnershipPublication';$apiRecord=$replacement;$apiState='Owned';$replacementPublished=$true
    try { Write-JsonFileAtomic $runtimePath (New-ApiRestartRuntime 'ApiRestarting' $phase) }
    catch { $replacementPublished=$false;$apiRecord=$null;$apiState='Unproven';throw }
    $phase='IntentClear'
    $liveIntent=Read-JsonFile $intentPath
    if ([string]$liveIntent.attemptId -cne $attempt -or [string]$liveIntent.processName -cne 'api' -or [string]$liveIntent.operation -cne 'ApiRestart') {
        throw 'Launch intent identity changed; reconciliation is required.'
    }
    Remove-Item -LiteralPath $intentPath -Force
    $phase='FinalVerification'
    Assert-ReplacementApi
    Assert-PreservedRuntime
    Write-JsonFileAtomic $runtimePath (New-ApiRestartRuntime 'Succeeded' 'Complete')
    [pscustomobject]@{Status='Succeeded';Operation='ApiRestart';AttemptId=$attempt;SourceCommit=$releaseId;InstallRoot=$root;ApiPid=$apiRecord.pid}
} catch {
    # No preserved-role stop, no automatic second launch, no intent clearing on failure.
    $primary=$_
    if ($transitionPublished) {
        if (-not $replacementPublished) {
            $apiRecord=$(if ($terminationConfirmed) { $null } else { $oldRuntime.api })
            $apiState=$(if ($terminationConfirmed -and ($phase -in @('AbsencePublication','LaunchIntent') -or
                ($null -ne $replacement -and (Get-RecordedProcessState $replacement).State -eq 'Absent'))) { 'Absent' } else { 'Unproven' })
        } else { $apiState=(Get-RecordedProcessState $apiRecord).State }
        try { Write-JsonFileAtomic $runtimePath (New-ApiRestartRuntime 'Failed' $phase) }
        catch { Write-Warning "Failure evidence publication failed; retain transition/intent and reconcile explicitly: $($_.Exception.Message)" }
    }
    throw $primary
} finally { if ($null -ne $lock) { $lock.Dispose() } }
