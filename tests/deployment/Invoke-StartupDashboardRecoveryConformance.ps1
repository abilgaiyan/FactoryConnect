$ErrorActionPreference='Stop'
$source=Get-Content -Raw (Join-Path $PSScriptRoot '../../deployment/startup/Watch-FactoryConnectStartup.ps1')
$root=Join-Path ([IO.Path]::GetTempPath()) ('fc-watch-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $root | Out-Null
$oldSystemRoot=$env:SystemRoot
try {
    $configPath=Join-Path $root 'config.json'
    $machine='00000000-0000-0000-0000-000000000001'
    $cfg=@{installRoot=$root;sqlService='fixture';components=@();acquisitionHealthUrls=@();runtimeHealthUrls=@();enableRuntime=$true;enableDashboardRecovery=$true;dashboardRecoveryMachineId=$machine;dashboardRecoveryProcessorId="operational-metrics:${machine}:builtins-v1"}
    $hooks=@'
function Get-Service { param($Name,$ErrorAction) [pscustomobject]@{Status='Running'} }
function Get-CimInstance { param($Class,$Filter) if ($Filter -match 'FactoryConnect\.(Edge|Api|Dashboard)\.exe' -and $Matches[1] -in $fixture.roles) { [pscustomobject]@{Name=$Matches[1]} } }
function Test-Path { param($LiteralPath,$PathType) if ($LiteralPath -like '*maintenance.flag') { return $fixture.maintenance }; return $true }
function Start-Process { param($FilePath,$ArgumentList,$WorkingDirectory,[switch]$PassThru,[switch]$Wait,$WindowStyle) $fixture.launches.Add($ArgumentList); [pscustomobject]@{ExitCode=0} }
function Log([string]$message) { $fixture.logs.Add($message) }
'@
    # Parse the unmodified watcher before injecting fixture boundaries.
    $null=[scriptblock]::Create($source)
    $source=$source.Replace("Log 'FactoryConnect startup supervisor launched'", $hooks+"`nLog 'FactoryConnect startup supervisor launched'")
    # Execute four cycles without sleeping; retain the actual lifetime counter.
    $source=$source.Substring(0,$source.LastIndexOf("do {"))
    $source+="`n1..4 | ForEach-Object { Cycle }"
    $operation=[scriptblock]::Create($source)
    $oldSystemRoot=$env:SystemRoot
    if (-not $env:SystemRoot) { $env:SystemRoot=$root }
    function Run-Case($roles,[bool]$enabled,[bool]$check,[bool]$maintenance,[bool]$valid,[int]$expected) {
        $budget=Join-Path $root 'deployment/startup-recovery-budget.json'
        if ([IO.File]::Exists($budget)) { [IO.File]::Delete($budget) }
        $cfg.enableDashboardRecovery=$enabled
        $cfg.dashboardRecoveryProcessorId=if($valid){"operational-metrics:${machine}:builtins-v1"}else{'invalid'}
        $cfg | ConvertTo-Json -Depth 8 | Set-Content $configPath
        $fixture=@{roles=$roles;maintenance=$maintenance;launches=[Collections.Generic.List[string]]::new();logs=[Collections.Generic.List[string]]::new()}
        & $operation -ConfigPath $configPath -CheckOnly:$check | Out-Null
        if(@($fixture.logs | Where-Object { $_ -like 'ERROR cycle:*' }).Count -gt 0){throw ($fixture.logs -join '; ')}
        if($fixture.launches.Count -ne $expected){throw "Expected $expected launches; got $($fixture.launches.Count): $($fixture.logs -join '; ')"}
        if ($expected -eq 3) {
            $fixture.launches.Clear()
            & $operation -ConfigPath $configPath | Out-Null
            if ($fixture.launches.Count -ne 0) { throw 'Watcher restart bypassed persistent budget.' }
            [IO.File]::WriteAllText($budget,'{broken')
            & $operation -ConfigPath $configPath | Out-Null
            if ($fixture.launches.Count -ne 0) { throw 'Corrupt budget allowed launch.' }
        }
        foreach($arg in $fixture.launches){if($arg -notmatch '-RecoverAbsentDashboard' -or $arg -notmatch [regex]::Escape($machine)){throw "Unexpected launch: $arg"}}
    }
    Run-Case @('Edge','Api') $true $false $false $true 3
    Run-Case @('Edge','Api') $false $false $false $true 0
    Run-Case @('Edge','Api') $true $true $false $true 0
    Run-Case @('Edge','Api') $true $false $true $true 0
    Run-Case @('Edge','Api') $true $false $false $false 0
    Run-Case @('Edge','Api','Dashboard') $true $false $false $true 0
    Run-Case @('Edge','Dashboard') $true $false $false $true 0
    Run-Case @('Edge') $true $false $false $true 0
    Write-Host 'Startup Dashboard recovery conformance PASS'
} finally { $env:SystemRoot=$oldSystemRoot; Remove-Item -LiteralPath $root -Recurse -Force }
