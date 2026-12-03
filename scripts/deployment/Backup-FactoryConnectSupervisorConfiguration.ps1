[CmdletBinding()]
param(
    [string]$InstallRoot = 'D:\FactoryConnect',
    [Parameter(Mandatory=$true)][string]$BackupDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($InstallRoot).TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar)
$backup = [IO.Path]::GetFullPath($BackupDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar)
if ($backup.Equals($root,[StringComparison]::OrdinalIgnoreCase) -or
    $backup.StartsWith($root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Backup directory must be outside the installation root.'
}
if (-not (Test-Path -LiteralPath $backup -PathType Container)) { throw 'Create a private backup directory first.' }
$directory = Get-Item -LiteralPath $backup -Force
while ($null -ne $directory) {
    if (($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Backup directory ancestry must not contain reparse points.' }
    $directory = $directory.Parent
}
if (@(Get-ChildItem -LiteralPath $backup -Force).Count -ne 0) { throw 'Backup directory must be empty.' }
$names = @('api.production.json','dashboard.production.json')
$lock = [IO.File]::Open((Join-Path $root 'deployment/deployment.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
$created = [Collections.Generic.List[string]]::new()
try {
    $hashes = [ordered]@{}
    foreach ($name in $names) {
        $source = Join-Path $root "config/$name"
        $item = Get-Item -LiteralPath $source -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Configuration must be a regular file.' }
        $hashes[$name] = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        $target = Join-Path $backup $name
        [IO.File]::Copy($source,$target,$false)
        $created.Add($target)
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hashes[$name]) { throw 'Backup hash mismatch.' }
    }
    foreach ($name in $names) {
        if ((Get-FileHash -LiteralPath (Join-Path $root "config/$name") -Algorithm SHA256).Hash -ne $hashes[$name]) { throw 'Live configuration changed during backup.' }
    }
    $manifest = Join-Path $backup 'backup-manifest.json'
    $stream = [IO.File]::Open($manifest,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    $created.Add($manifest)
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(([ordered]@{schemaVersion=1;installRoot=$root;createdAtUtc=[DateTime]::UtcNow.ToString('o');sha256=$hashes} | ConvertTo-Json -Depth 5))
        $stream.Write($bytes,0,$bytes.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
    Write-Host 'Verified configuration backup created. Protect its credentials. No live configuration or runtime was changed.'
} catch {
    foreach ($file in $created) { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
    throw
} finally { $lock.Dispose() }
