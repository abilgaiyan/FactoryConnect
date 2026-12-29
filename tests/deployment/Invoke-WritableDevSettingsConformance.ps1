# Exercises the launcher's actual settings and Edge selection logic without
# connecting to SQL Server, applying migrations, building or starting services.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$launcher = Join-Path $root 'scripts/dev/Start-FactoryConnectWritableDev.ps1'
$example = Join-Path $root 'scripts/dev/development.settings.example.json'
$tokens = $null
$errors = $null
$null = [System.Management.Automation.Language.Parser]::ParseFile($launcher, [ref]$tokens, [ref]$errors)
if ($errors.Count -ne 0) { throw "Launcher syntax invalid: $errors" }

# Execute only the parameter/settings and processing-selection sections.
# The sentinel connection string is never opened by either section.
$source = Get-Content -LiteralPath $launcher -Raw
$settingsEnd = $source.IndexOf('Set-StrictMode -Version Latest', [StringComparison]::Ordinal)
$processingStart = $source.IndexOf('# SQL-backed offline processing', [StringComparison]::Ordinal)
$processingEnd = $source.IndexOf('if ($ApplyPendingMigrations -and', [StringComparison]::Ordinal)
if ($settingsEnd -lt 0 -or $processingStart -le $settingsEnd -or $processingEnd -le $processingStart) {
    throw 'Launcher settings/processing boundaries changed; review this test before executing it.'
}
$directory = Join-Path ([IO.Path]::GetTempPath()) ('FCWritableDevSettings-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $directory
try {
    $probe = Join-Path $directory 'Probe.ps1'
    $settings = Join-Path $directory 'development.settings.json'
    $sentinel = @'

$connectionString = 'test-only'
'@
    $resultProjection = @'

[pscustomobject]@{
    SqlMode = [bool]$SqlOeeProcessing
    ReportingOnly = [bool]$ReportingOnly
    StartEdge = $startOeeProcessing
    StartVite = [bool]$DevUi
    ApiPort = $ApiPort
    DashboardPort = $DashboardPort
    Entries = [bool]$EnableSupervisorEntries
    Authority = [bool]$EnableSupervisorAuthoritativeProduction
    Migrate = [bool]$ApplyPendingMigrations
    EdgeEnvironmentCount = $edgeEnvironment.Count
}
'@
    $body = @($source.Substring(0, $settingsEnd), $sentinel,
        $source.Substring($processingStart, $processingEnd - $processingStart), $resultProjection) -join [Environment]::NewLine
    Set-Content -LiteralPath $probe -Value $body -Encoding UTF8

    function Assert-True([bool]$condition, [string]$message) {
        if (-not $condition) { throw $message }
    }
    function Assert-Rejected([scriptblock]$action, [string]$message) {
        try { & $action | Out-Null } catch {
            if ($_.Exception.Message -notlike "*$message*") { throw }
            return
        }
        throw "Expected rejection: $message"
    }

    $result = & $probe
    Assert-True (-not $result.SqlMode -and -not $result.ReportingOnly -and -not $result.StartEdge) 'Existing no-settings defaults changed.'

    Copy-Item -LiteralPath $example -Destination $settings
    $result = & $probe
    Assert-True ($result.SqlMode -and $result.ReportingOnly -and -not $result.StartEdge -and $result.EdgeEnvironmentCount -eq 0) 'Example must start SQL reporting without Edge.'
    Assert-True (-not $result.StartVite -and $result.ApiPort -eq 5080 -and $result.DashboardPort -eq 5090 -and $result.Entries -and $result.Authority -and $result.Migrate) 'Example must use existing launcher defaults.'

    $result = & $probe -ReportingOnly:$false
    Assert-True ($result.SqlMode -and -not $result.ReportingOnly -and $result.StartEdge) 'Explicit false must enable commissioned SQL processing.'
    $result = & $probe -ReportingOnly:$false -SqlOeeProcessing:$false
    Assert-True (-not $result.SqlMode -and -not $result.ReportingOnly -and -not $result.StartEdge) 'Explicit false must override SQL mode as well.'

    # SQL reporting must not validate/read unused legacy Edge configuration.
    $result = & $probe -OeeProcessingSettingsPath 'missing.json' -PlanningBusinessDate 'invalid'
    Assert-True ($result.SqlMode -and -not $result.StartEdge -and $result.EdgeEnvironmentCount -eq 0) 'Unused Edge configuration blocked reporting.'
    Assert-Rejected { & $probe -ReportingOnly:$false -OeeProcessingSettingsPath 'missing.json' } 'cannot be combined with legacy OEE settings'
    Assert-Rejected { & $probe -ApiOnly } 'cannot be combined with ApiOnly'

    Set-Content -LiteralPath $settings -Value '{"SqlOeeProcessing":true,"ReportingOnly":"false"}'
    Assert-Rejected { & $probe } "Development setting 'ReportingOnly' must be a JSON boolean."
    $result = & $probe -ReportingOnly
    Assert-True ($result.ReportingOnly -and -not $result.StartEdge) 'Explicit reporting-only switch must take precedence.'

    # Legacy settings continue to suppress or enable the same processing path.
    Set-Content -LiteralPath $settings -Value '{"SqlOeeProcessing":false,"OeeProcessingSettingsPath":"missing.json","ReportingOnly":true}'
    $result = & $probe
    Assert-True (-not $result.SqlMode -and -not $result.StartEdge -and $result.EdgeEnvironmentCount -eq 0) 'Legacy reporting-only settings attempted to read the Edge file.'
    Set-Content -LiteralPath $settings -Value '{"SqlOeeProcessing":true}'
    $result = & $probe
    Assert-True ($result.SqlMode -and -not $result.ReportingOnly -and $result.StartEdge) 'Existing SQL processing settings changed behavior.'

    Write-Host 'Writable development settings conformance PASSED.'
} finally {
    Remove-Item -LiteralPath $directory -Recurse -Force
}
