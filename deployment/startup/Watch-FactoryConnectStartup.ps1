param(
  [Parameter(Mandatory=$true)][string]$ConfigPath,
  [switch]$Once,
  [switch]$CheckOnly,
  [ValidateRange(15,3600)][int]$IntervalSeconds=30
)
$ErrorActionPreference='Stop'
$config=Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json
$logDir=Join-Path $config.installRoot 'deployment\logs\startup'
if (-not $CheckOnly) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
$logPath=Join-Path $logDir 'watch.log'
function Log([string]$message) {
  $line='{0} {1}' -f (Get-Date -Format o),$message
  if (-not $CheckOnly) { Add-Content -LiteralPath $logPath -Value $line }
  Write-Output $line
}
function Find-Processes([string]$exe) {
  $name=[IO.Path]::GetFileName($exe)
  @(Get-CimInstance Win32_Process -Filter "Name='$name'" | Where-Object {
    $_.ExecutablePath -and $_.ExecutablePath.Equals($exe,[StringComparison]::OrdinalIgnoreCase)
  })
}
function Check-Http([string]$url) {
  try { (Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200 }
  catch { $false }
}
function Start-ConfiguredComponent($c) {
  if (-not $c.authorized) { return }
  if (-not (Test-Path -LiteralPath $c.executable -PathType Leaf)) { Log "ERROR $($c.name) executable missing"; return }
  if (-not (Test-Path -LiteralPath $c.workingDirectory -PathType Container)) { Log "ERROR $($c.name) working directory missing"; return }
  if ([string]::IsNullOrWhiteSpace([string]$c.matchArgument)) { Log "ERROR $($c.name) matchArgument is required"; return }
  $found=@(Find-Processes $c.executable)
  $matching=@($found | Where-Object { $_.CommandLine -and $_.CommandLine.Contains([string]$c.matchArgument) })
  if ($matching.Count -gt 1) { Log "WARNING $($c.name) duplicate matching processes detected"; return }
  if ($matching.Count -eq 1) { return }
  if ($found.Count -gt 0 -and [IO.Path]::GetFileName($c.executable) -ine 'powershell.exe') { Log "WARNING $($c.name) executable already running with different arguments; refusing duplicate"; return }
  if ($CheckOnly) { Log "CHECK would start $($c.name)"; return }
  Log "START $($c.name)"
  try {
    Start-Process -FilePath $c.executable -ArgumentList ([string]$c.arguments) -WorkingDirectory $c.workingDirectory -WindowStyle Hidden -ErrorAction Stop
  } catch { Log "ERROR $($c.name) start failed: $($_.Exception.Message)" }
}
# Reserve an attempt durably before starting a child. No automatic reset.
function Reserve-RecoveryAttempt([string]$role) {
  $directory=Join-Path $config.installRoot 'deployment'
  $statePath=Join-Path $directory 'startup-recovery-budget.json'
  $lockPath=Join-Path $directory 'startup-recovery-budget.lock'
  $lock=$null
  $temp=$null
  $backup=$null
  try {
    $lock=[IO.File]::Open($lockPath,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $state=[ordered]@{schemaVersion=1;edge=0;api=0;dashboard=0}
    if ([IO.File]::Exists($statePath)) {
      $saved=Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json
      if ($saved.schemaVersion -ne 1) { throw 'Unknown recovery budget schema.' }
      foreach ($name in @('edge','api','dashboard')) {
        $value=$saved.$name
        if (($value -isnot [int] -and $value -isnot [long]) -or $value -lt 0 -or $value -gt 3) { throw 'Invalid recovery budget counter.' }
        $state[$name]=[int]$value
      }
    }
    if ($state[$role] -ge 3) { return 0 }
    $state[$role]++
    $temp=$statePath+'.tmp.'+[Guid]::NewGuid().ToString('N')
    $bytes=[Text.Encoding]::UTF8.GetBytes(($state | ConvertTo-Json -Compress))
    $stream=[IO.File]::Open($temp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    if ([IO.File]::Exists($statePath)) {
      $backup=$temp+'.backup'
      [IO.File]::Replace($temp,$statePath,$backup)
    }
    else { [IO.File]::Move($temp,$statePath) }
    return $state[$role]
  } finally {
    try {
      foreach ($candidate in @($temp,$backup)) {
        if ($null -ne $candidate -and [IO.File]::Exists($candidate)) { [IO.File]::Delete($candidate) }
      }
    } finally { if ($null -ne $lock) { $lock.Dispose() } }
  }
}
function Cycle {
  try {
    if (Test-Path -LiteralPath (Join-Path $config.installRoot 'deployment\maintenance.flag')) { Log 'SKIP maintenance mode'; return }
    foreach ($c in @($config.components)) { Start-ConfiguredComponent $c }
    foreach ($url in @($config.acquisitionHealthUrls)) {
      if (-not (Check-Http $url)) { Log "WARNING acquisition endpoint unavailable: $url" }
    }
    if ($config.enableRuntime -eq $false) { Log 'SKIP runtime disabled by configuration'; return }
    $sql=Get-Service -Name $config.sqlService -ErrorAction SilentlyContinue
    if (-not $sql -or $sql.Status -ne 'Running') { Log 'WAIT SQL service not running'; return }
    $names=@('FactoryConnect.Edge.exe','FactoryConnect.Api.exe','FactoryConnect.Dashboard.exe')
    $running=@($names | Where-Object { @(Get-CimInstance Win32_Process -Filter "Name='$_'").Count -gt 0 })
    if ($running.Count -eq 0) {
      $launcher=Join-Path $config.installRoot 'current\Start-FactoryConnectRuntime.ps1'
      if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) { Log 'ERROR runtime launcher missing'; return }
      if ($CheckOnly) { Log 'CHECK would start FactoryConnect runtime BootSafe'; return }
      Log 'START FactoryConnect runtime BootSafe'
      $ps=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
      $args='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -InstallRoot "{1}" -StartupMode BootSafe' -f $launcher,$config.installRoot
      $p=Start-Process -FilePath $ps -ArgumentList $args -WorkingDirectory $config.installRoot -PassThru -Wait -WindowStyle Hidden
      Log "Runtime launcher exit code $($p.ExitCode)"
    } elseif ($running.Count -eq 2 -and $running -notcontains 'FactoryConnect.Edge.exe' -and $config.enableEdgeRecovery -eq $true) {
      $restart=Join-Path $config.installRoot 'current\Restart-FactoryConnectEdge.ps1'
      if (-not (Test-Path -LiteralPath $restart -PathType Leaf)) { Log 'ERROR Edge recovery authority missing'; return }
      if ($CheckOnly) { Log 'CHECK would recover absent Edge'; return }
      $attempt=Reserve-RecoveryAttempt 'edge'
      if ($attempt -eq 0) { Log 'WARNING Edge recovery attempt limit reached; operator intervention required'; return }
      Log "START absent Edge recovery attempt $attempt of 3"
      $ps=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
      $args='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -InstallRoot "{1}" -RecoverAbsentEdge' -f $restart,$config.installRoot
      $p=Start-Process -FilePath $ps -ArgumentList $args -WorkingDirectory $config.installRoot -PassThru -Wait -WindowStyle Hidden
      Log "Edge recovery exit code $($p.ExitCode)"
    } elseif ($running.Count -eq 2 -and $running -notcontains 'FactoryConnect.Api.exe' -and $config.enableApiRecovery -eq $true) {
      $restart=Join-Path $config.installRoot 'current\Restart-FactoryConnectApi.ps1'
      if (-not (Test-Path -LiteralPath $restart -PathType Leaf)) { Log 'ERROR Api recovery authority missing'; return }
      if ($CheckOnly) { Log 'CHECK would recover absent Api'; return }
      $attempt=Reserve-RecoveryAttempt 'api'
      if ($attempt -eq 0) { Log 'WARNING Api recovery attempt limit reached; operator intervention required'; return }
      Log "START absent Api recovery attempt $attempt of 3"
      $ps=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
      $args='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -InstallRoot "{1}" -RecoverAbsentApi' -f $restart,$config.installRoot
      $p=Start-Process -FilePath $ps -ArgumentList $args -WorkingDirectory $config.installRoot -PassThru -Wait -WindowStyle Hidden
      Log "Api recovery exit code $($p.ExitCode)"
    } elseif ($running.Count -eq 2 -and $running -notcontains 'FactoryConnect.Dashboard.exe' -and $config.enableDashboardRecovery -eq $true) {
      $restart=Join-Path $config.installRoot 'current\Restart-FactoryConnectDashboard.ps1'
      if (-not (Test-Path -LiteralPath $restart -PathType Leaf)) { Log 'ERROR Dashboard recovery authority missing'; return }
      $machine=[Guid]::Empty
      if (-not [Guid]::TryParse([string]$config.dashboardRecoveryMachineId,[ref]$machine) -or $machine -eq [Guid]::Empty) { Log 'ERROR Dashboard recovery machine identity invalid'; return }
      $processor=[string]$config.dashboardRecoveryProcessorId
      if ($processor -notmatch ('^operational-metrics:' + [regex]::Escape($machine.ToString()) + ':[A-Za-z0-9._-]+\z')) { Log 'ERROR Dashboard recovery processor identity invalid'; return }
      if ($CheckOnly) { Log 'CHECK would recover absent Dashboard'; return }
      $attempt=Reserve-RecoveryAttempt 'dashboard'
      if ($attempt -eq 0) { Log 'WARNING Dashboard recovery attempt limit reached; operator intervention required'; return }
      Log "START absent Dashboard recovery attempt $attempt of 3"
      $ps=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
      $args='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -InstallRoot "{1}" -RecoverAbsentDashboard -MachineId "{2}" -ExpectedProcessorId "{3}"' -f $restart,$config.installRoot,$machine,$processor
      $p=Start-Process -FilePath $ps -ArgumentList $args -WorkingDirectory $config.installRoot -PassThru -Wait -WindowStyle Hidden
      Log "Dashboard recovery exit code $($p.ExitCode)"
    } elseif ($running.Count -ne 3) {
      Log 'WARNING partial runtime; manual investigation required, no forced restart'
    }
    foreach ($url in @($config.runtimeHealthUrls)) {
      if (-not (Check-Http $url)) { Log "WARNING runtime endpoint unavailable: $url" }
    }
  } catch { Log "ERROR cycle: $($_.Exception.Message)" }
}
Log 'FactoryConnect startup supervisor launched'
do {
  Cycle
  if ($Once -or $CheckOnly) { break }
  Start-Sleep -Seconds $IntervalSeconds
} while ($true)
