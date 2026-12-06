[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallRoot = 'D:\FactoryConnect',
    [Parameter(Mandatory=$true)][string]$BackupDirectory,
    [Parameter(Mandatory=$true)][string]$CandidateDirectory,
    [switch]$Activate,
    [switch]$RequireLanAccess
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($InstallRoot).TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar)
$deployment = Join-Path $root 'deployment'
$preflight = Join-Path $PSScriptRoot 'Test-FactoryConnectSupervisorActivation.ps1'
if (-not $Activate) {
    & $preflight -InstallRoot $root -BackupDirectory $BackupDirectory -CandidateDirectory $CandidateDirectory -RequireLanAccess:$RequireLanAccess
    return
}
if (-not $PSCmdlet.ShouldProcess($root,'Replace Supervisor configuration pair without restarting runtime')) { return }
$lock = [IO.File]::Open((Join-Path $deployment 'deployment.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
$intent = Join-Path $deployment 'supervisor-configuration.intent.json'
$stage = $null
$changed = [Collections.Generic.List[string]]::new()
$published = $false
try {
    foreach ($name in @('runtime-start.intent.json','moxa-maintenance.intent.json','supervisor-configuration.intent.json')) {
        if (Test-Path -LiteralPath (Join-Path $deployment $name)) { throw 'Unresolved deployment intent; reconcile before activation.' }
    }
    $stage = Join-Path $deployment ('supervisor-stage-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $names = @('api.production.json','dashboard.production.json')
    foreach ($name in $names) {
        [IO.File]::Copy((Join-Path $CandidateDirectory $name),(Join-Path $stage $name),$false)
    }
    & $preflight -InstallRoot $root -BackupDirectory $BackupDirectory -CandidateDirectory $stage -RequireLanAccess:$RequireLanAccess
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $BackupDirectory 'backup-manifest.json') | ConvertFrom-Json
    $candidateHashes = [ordered]@{}
    foreach ($name in $names) {
        $candidateHashes[$name] = (Get-FileHash -LiteralPath (Join-Path $stage $name)).Hash
        $live = Join-Path $root "config/$name"
        if ((Get-Item -LiteralPath $live -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Live configuration is a reparse point.' }
    }
    $record = [ordered]@{schemaVersion=1;installRoot=$root;backupDirectory=[IO.Path]::GetFullPath($BackupDirectory);stageDirectory=$stage;originalHashes=$manifest.sha256;candidateHashes=$candidateHashes;createdAtUtc=[DateTime]::UtcNow.ToString('o')}
    $stream = [IO.File]::Open($intent,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    $published = $true
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($record | ConvertTo-Json -Depth 10))
        $stream.Write($bytes,0,$bytes.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
    foreach ($name in $names) {
        $live = Join-Path $root "config/$name"
        if ((Get-FileHash -LiteralPath $live).Hash -ne $manifest.sha256.$name) { throw 'Live configuration changed before replacement.' }
        [IO.File]::Replace((Join-Path $stage $name),$live,(Join-Path $stage "$name.original"))
        $changed.Add($name)
        if ((Get-FileHash -LiteralPath $live).Hash -ne $candidateHashes[$name]) { throw 'Replacement hash mismatch.' }
    }
    Remove-Item -LiteralPath $intent -Force
    $published = $false
    Write-Host 'Configuration files activated. Runtime restart and authenticated acceptance are still required.'
} catch {
    if ($published) {
        foreach ($name in $changed) {
            $live = Join-Path $root "config/$name"
            if ((Get-FileHash -LiteralPath $live).Hash -ne $candidateHashes[$name]) { throw 'Unexpected live configuration; recovery intent retained.' }
            $original = Join-Path $stage "$name.original"
            if ((Get-FileHash -LiteralPath $original).Hash -ne $manifest.sha256.$name) { throw 'Rollback source mismatch; recovery intent retained.' }
            [IO.File]::Replace($original,$live,(Join-Path $stage "$name.failed-candidate"))
            if ((Get-FileHash -LiteralPath $live).Hash -ne $manifest.sha256.$name) { throw 'Rollback verification failed; recovery intent retained.' }
        }
        foreach ($name in $names) {
            if ((Get-FileHash -LiteralPath (Join-Path $root "config/$name")).Hash -ne $manifest.sha256.$name) { throw 'Original configuration not restored; recovery intent retained.' }
        }
        Remove-Item -LiteralPath $intent -Force
        $published = $false
    }
    throw
} finally {
    try {
        if (-not $published -and $null -ne $stage -and (Test-Path -LiteralPath $stage)) { Remove-Item -LiteralPath $stage -Recurse -Force }
    } finally { $lock.Dispose() }
}
