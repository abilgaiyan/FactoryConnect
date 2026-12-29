[CmdletBinding()]
param(
    [string]$SqlInstance,
    [string]$Database,
    [switch]$Dashboard,
    [switch]$ApiOnly,
    [switch]$DevUi,
    [switch]$ApplyPendingMigrations = $true,
    [bool]$SeparateServiceWindows = $true,
    [switch]$EnableSupervisorEntries = $true,
    [switch]$EnableSupervisorAuthoritativeProduction = $true,
    [switch]$EnableSupervisorShiftTargets = $true,
    [switch]$EnableSupervisorIdealCycles = $true,
    [switch]$EnablePartMaster = $true,
    [switch]$EnableOperationMaster = $true,
    [switch]$EnableSupervisorReviews = $true,
    [switch]$EnableCncShiftPreview = $true,
    [switch]$EnableDowntimeReasonAdministration = $true,
    [ValidateRange(1024,65535)][int]$UiPort = 5173,
    [string]$Gg003DeviceKey = 'DEWAS-SR-GG-003',
    [string]$MoxaDeviceKey = 'MOXA-001',
    [ValidateRange(1024,65535)][int]$ApiPort = 5080,
    [ValidateRange(1024,65535)][int]$DashboardPort = 5090,
    [string]$ConnectionStringEnvironmentVariable,
    [string]$OeeProcessingSettingsPath,
    [switch]$SqlOeeProcessing,
    [switch]$ReportingOnly,
    [guid]$OrganizationSiteId = [guid]::Empty,
    [string]$PlanningBusinessDate
)

$ErrorActionPreference = 'Stop'
# Local configuration is optional; explicit command-line parameters take precedence.
# Keep credentials out of this file and out of source control.
$settingsPath = Join-Path $PSScriptRoot 'development.settings.json'
if (Test-Path -LiteralPath $settingsPath) {
    $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    $settingsMap = @{
        SqlInstance = 'SqlInstance'; Database = 'Database';
        UiPort = 'UiPort'; ApiPort = 'ApiPort'; DashboardPort = 'DashboardPort';
        Gg003DeviceKey = 'Gg003DeviceKey'; MoxaDeviceKey = 'MoxaDeviceKey';
        ConnectionStringEnvironmentVariable = 'ConnectionStringEnvironmentVariable'; OeeProcessingSettingsPath = 'OeeProcessingSettingsPath';
        OrganizationSiteId = 'OrganizationSiteId'; PlanningBusinessDate = 'PlanningBusinessDate'
    }
    foreach ($name in $settingsMap.Keys) {
        if (-not $PSBoundParameters.ContainsKey($name)) {
            $property = $settings.PSObject.Properties[$settingsMap[$name]]
            if ($null -ne $property -and $null -ne $property.Value) {
                Set-Variable -Name $name -Value $property.Value
            }
        }
    }
    foreach ($name in @('SqlOeeProcessing','ReportingOnly','Dashboard','ApiOnly','DevUi','ApplyPendingMigrations','SeparateServiceWindows','EnableSupervisorEntries','EnableSupervisorAuthoritativeProduction','EnableSupervisorShiftTargets','EnableSupervisorIdealCycles','EnablePartMaster','EnableOperationMaster','EnableSupervisorReviews','EnableCncShiftPreview','EnableDowntimeReasonAdministration')) {
        if (-not $PSBoundParameters.ContainsKey($name)) {
            $property = $settings.PSObject.Properties[$name]
            if ($null -ne $property -and $null -ne $property.Value) {
                if ($property.Value -isnot [bool]) { throw "Development setting '$name' must be a JSON boolean." }
                Set-Variable -Name $name -Value ([bool]$property.Value)
            }
        }
    }
}

Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$apiProject = Join-Path $root 'src/FactoryConnect.Api/FactoryConnect.Api.csproj'
$dashboardProject = Join-Path $root 'src/FactoryConnect.Dashboard/FactoryConnect.Dashboard.csproj'
$edgeProject = Join-Path $root 'src/FactoryConnect.Edge/FactoryConnect.Edge.csproj'
$owned = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()

function Assert-PortAvailable([int]$port) {
    $tcp = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $port)
    try { $tcp.Start() } finally { $tcp.Stop() }
}
function Wait-Health([string]$url,[System.Diagnostics.Process]$process,[int]$seconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) { throw "Service exited before healthy: $url (exit $($process.ExitCode))." }
        try {
            $response = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 2
            if ($response.StatusCode -eq 200) { return }
        } catch { Start-Sleep -Milliseconds 500 }
    }
    throw "Health check timed out: $url"
}
# Start-Process opens an independent console on Windows. Temporarily setting process
# environment variables allows children to inherit secrets without placing them in
# command-line arguments or writing them to temporary files.
function Start-DebugWindow([string]$workingDirectory,[string]$command,[hashtable]$envOverrides) {
    $previous = @{}
    try {
        foreach ($name in $envOverrides.Keys) {
            $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, [string]$envOverrides[$name], 'Process')
        }
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
        $process = Start-Process -FilePath 'powershell.exe' -ArgumentList "-NoProfile -NoExit -EncodedCommand $encoded" -WorkingDirectory $workingDirectory -PassThru
        if ($null -eq $process) { throw 'Could not open debug console.' }
        $owned.Add($process)
        return $process
    } finally {
        foreach ($name in $previous.Keys) {
            [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
        }
    }
}
function Start-Service([string]$project,[string]$url,[hashtable]$envOverrides,[bool]$skipClientBuild) {
    if ($SeparateServiceWindows) {
        $arguments = 'run --no-build --no-launch-profile --project "' + $project + '"'
        if ($skipClientBuild) { $arguments += ' -p:BuildDashboardClient=false' }
        if ($url) { $arguments += ' -- --urls ' + $url }
        $command = '& dotnet ' + $arguments + '; Write-Host "Service stopped. Exit code: $LASTEXITCODE"'
        $windowEnvironment = @{ 'ASPNETCORE_ENVIRONMENT' = 'Development'; 'DOTNET_ENVIRONMENT' = 'Development' }
        foreach ($name in $envOverrides.Keys) { $windowEnvironment[$name] = $envOverrides[$name] }
        return Start-DebugWindow $root $command $windowEnvironment
    }
    $info = [System.Diagnostics.ProcessStartInfo]::new()
    $info.FileName = 'dotnet'
    $info.WorkingDirectory = $root
    $info.UseShellExecute = $false
    # ProcessStartInfo.ArgumentList and .Environment are unavailable in Windows PowerShell 5.1.
    # Only trusted repository paths and locally constructed URLs are placed in arguments.
    $quotedProject = '"' + $project.Replace('"', '\\"') + '"'
    $info.Arguments = "run --no-build --no-launch-profile --project $quotedProject"
    if ($skipClientBuild) { $info.Arguments += ' -p:BuildDashboardClient=false' }
    if ($url) { $info.Arguments += " -- --urls $url" }
    $info.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = 'Development'
    $info.EnvironmentVariables['DOTNET_ENVIRONMENT'] = 'Development'
    foreach ($name in $envOverrides.Keys) { $info.EnvironmentVariables[$name] = [string]$envOverrides[$name] }
    $process = [System.Diagnostics.Process]::Start($info)
    if ($null -eq $process) { throw "Could not start $project" }
    $owned.Add($process)
    return $process
}
if ([string]::IsNullOrWhiteSpace($SqlInstance) -or [string]::IsNullOrWhiteSpace($Database)) {
    throw 'Set SqlInstance and Database in development.settings.json or supply both explicitly. No implicit database target is selected.'
}
if ($ApiOnly -and -not $PSBoundParameters.ContainsKey('EnableCncShiftPreview')) {
    $EnableCncShiftPreview = $false
}
if ($EnableCncShiftPreview -and $ApiOnly) {
    throw 'CNC preview requires the Dashboard gateway; remove -ApiOnly.'
}
if ($DevUi -and $ApiOnly) { throw '-DevUi requires the Dashboard gateway; remove -ApiOnly.' }
if ($Dashboard -and $ApiOnly) { throw 'Use either -Dashboard or -ApiOnly, not both.' }
$startDashboard = -not $ApiOnly
if ($DevUi -and ($UiPort -eq $ApiPort -or $UiPort -eq $DashboardPort)) { throw 'Vite, API and Dashboard ports must differ.' }
if ($startDashboard -and $ApiPort -eq $DashboardPort) { throw 'API and Dashboard ports must differ.' }

Add-Type -AssemblyName System.Data
if ($ConnectionStringEnvironmentVariable) {
    $connectionString = [Environment]::GetEnvironmentVariable($ConnectionStringEnvironmentVariable,'Process')
    if ([string]::IsNullOrWhiteSpace($connectionString)) { throw 'Named connection-string environment variable is missing.' }
    $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($connectionString)
    if ($builder['Data Source'] -cne $SqlInstance -or $builder['Initial Catalog'] -cne $Database) {
        throw 'Connection string target differs from supplied SqlInstance/Database.'
    }
} else {
    $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
    $builder['Data Source'] = $SqlInstance
    $builder['Initial Catalog'] = $Database
    $builder['Integrated Security'] = $true
    $builder['Encrypt'] = $true
    $builder['TrustServerCertificate'] = $true
}
$connectionString = $builder.ConnectionString
$connection = [System.Data.SqlClient.SqlConnection]::new($connectionString)
try {
    $connection.Open()
    $command = $connection.CreateCommand()
    $command.CommandText = "SELECT DB_NAME(), CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')), CONVERT(nvarchar(128),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))"
    $reader = $command.ExecuteReader()
    if (-not $reader.Read()) { throw 'Database identity query returned no result.' }
    $actualDb = [string]$reader.GetString(0)
    $actualServer = [string]$reader.GetString(1)
    $updateability = [string]$reader.GetString(2)
    $reader.Close()
    if ($actualDb -cne $Database) { throw 'SQL database identity mismatch.' }
    # The explicitly supplied SQL instance and database are authoritative.
    # Read-only databases can serve diagnostic previews; write operations
    # report their own SQL errors when the selected database disallows writes.
} finally { $connection.Dispose() }

# Default to the normal supervisor workflow for writable development.
# Preserve diagnostic/read-only startup and explicitly disabled entry/review modes.
if (-not $PSBoundParameters.ContainsKey('EnableSupervisorAuthoritativeProduction') -and
    (-not $EnableSupervisorEntries -or -not $EnableSupervisorReviews -or $updateability -ne 'READ_WRITE')) {
    $configuredAuthority = $null
    if ($null -ne (Get-Variable -Name settings -ErrorAction SilentlyContinue)) {
        $configuredAuthority = $settings.PSObject.Properties['EnableSupervisorAuthoritativeProduction']
    }
    if ($null -eq $configuredAuthority -or $null -eq $configuredAuthority.Value) {
        $EnableSupervisorAuthoritativeProduction = $false
    }
}
if ($EnableSupervisorAuthoritativeProduction -and (-not $EnableSupervisorEntries -or -not $EnableSupervisorReviews -or $updateability -ne 'READ_WRITE')) {
    throw 'Supervisor authoritative production requires writable SQL, supervisor entries and reviews.'
}

# SQL-backed offline processing does not require a legacy machine settings file.
if ($SqlOeeProcessing) {
    if ($ApiOnly) { throw 'SQL OEE processing cannot be combined with ApiOnly.' }
    if (-not $ReportingOnly) {
        if (-not [string]::IsNullOrWhiteSpace($PlanningBusinessDate)) {
            $null = [datetime]::ParseExact($PlanningBusinessDate, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
        }
        if (-not [string]::IsNullOrWhiteSpace($OeeProcessingSettingsPath)) { throw 'SQL OEE processing cannot be combined with legacy OEE settings.' }
    }
}
# Discover the local configuration once; explicit paths remain authoritative.
if (-not $ReportingOnly -and -not $SqlOeeProcessing -and -not $PSBoundParameters.ContainsKey('OeeProcessingSettingsPath') -and
    [string]::IsNullOrWhiteSpace($OeeProcessingSettingsPath) -and $EnableSupervisorAuthoritativeProduction) {
    $defaultOeeSettings = Join-Path $PSScriptRoot 'oee-processing.settings.json'
    if (Test-Path -LiteralPath $defaultOeeSettings -PathType Leaf) {
        $OeeProcessingSettingsPath = $defaultOeeSettings
    }
}
$startOeeProcessing = (-not $ReportingOnly) -and ($SqlOeeProcessing -or -not [string]::IsNullOrWhiteSpace($OeeProcessingSettingsPath))
if ($startOeeProcessing -and -not $SqlOeeProcessing -and -not [IO.Path]::IsPathRooted($OeeProcessingSettingsPath)) {
    $OeeProcessingSettingsPath = Join-Path $PSScriptRoot $OeeProcessingSettingsPath
}
$edgeEnvironment = @{}
if ($startOeeProcessing) {
    if (-not $EnableSupervisorAuthoritativeProduction) { throw 'OEE processing requires supervisor authoritative publication.' }
    if ($SqlOeeProcessing) {
        foreach ($key in @('SqlAcquisitionInventoryEnabled','SqlPlanningEnabled','SqlSignalMastersEnabled','SqlQuantityMastersEnabled','SqlProductionContextsEnabled')) {
            $edgeEnvironment["Edge__$key"] = 'true'
        }
        $edgeEnvironment['Edge__SqlPlanningBusinessDate'] = [string]$PlanningBusinessDate
        $edgeEnvironment['Edge__AcquisitionOnly'] = 'false'
        $edgeEnvironment['MTConnect__PollingInterval'] = '00:00:01'
        $edgeEnvironment['OperationalMetrics__EvaluationPolicyId'] = 'availability-scope-containment/1'
    } else {
    $edgeSettings = Get-Content -LiteralPath $OeeProcessingSettingsPath -Raw | ConvertFrom-Json
    if ($null -eq $edgeSettings -or $edgeSettings -isnot [pscustomobject] -or
        @($edgeSettings.PSObject.Properties).Count -eq 0) {
        throw 'OEE processing settings must be a nonempty JSON object.'
    }
    foreach ($property in $edgeSettings.PSObject.Properties) {
        if ($property.Name -notmatch '^(MTConnect__Machines__|ProductionProcessing__|MetricAggregation__|OperationalMetrics__|ObservationProcessing__|CurrentMachineState__)' -or
            $property.Value -isnot [string]) {
            throw 'OEE processing settings must contain only supported flattened runtime configuration strings.'
        }
        $edgeEnvironment[$property.Name] = $property.Value
    }
    }
    $edgeEnvironment['Persistence__Provider'] = 'SqlServer'
    $edgeEnvironment['PersistenceProviders__SqlServer__ConnectionString'] = $connectionString
    $edgeEnvironment['MTConnect__AcquisitionEnabled'] = 'false'
    $edgeEnvironment['DemoCanonicalInputs__Enabled'] = 'false'
    $edgeEnvironment['SupervisorAuthoritativeProduction__EnableQuantityProcessing'] = 'true'
    $edgeEnvironment['SupervisorAuthoritativeProduction__ReadConnectionString'] = $connectionString
}
if ($ApplyPendingMigrations -and $updateability -eq 'READ_WRITE') {
    $migrationProject = Join-Path $root 'src/FactoryConnect.Migrations/FactoryConnect.Migrations.csproj'
    if (-not (Test-Path -LiteralPath $migrationProject)) { throw 'Repository migration project not found.' }
    Write-Host "Applying repository SQL migrations to $actualServer / $actualDb..."
    $variableName = 'PersistenceProviders__SqlServer__ConnectionString'
    $oldValue = [Environment]::GetEnvironmentVariable($variableName, 'Process')
    try {
        [Environment]::SetEnvironmentVariable($variableName, $connectionString, 'Process')
        & dotnet run --project $migrationProject
        if ($LASTEXITCODE -ne 0) { throw 'SQL migration failed; services were not started.' }
    } finally {
        [Environment]::SetEnvironmentVariable($variableName, $oldValue, 'Process')
    }
} elseif ($ApplyPendingMigrations) {
    Write-Host 'Database is read-only; skipping migrations. API compatibility verification still applies.'
}
# Resolve only a unique active site with a complete acquisition commissioning receipt.
# Runtime loaders still validate every active machine and all required masters.
if ($SqlOeeProcessing -and $OrganizationSiteId -eq [guid]::Empty) {
    $siteConnection = [System.Data.SqlClient.SqlConnection]::new($connectionString)
    try {
        $siteConnection.Open()
        $siteCommand = $siteConnection.CreateCommand()
        $siteCommand.CommandText = @'
SELECT DISTINCT s.SiteId
FROM dbo.OrganizationMachine m
JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
WHERE m.IsActive=1 AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1
AND m.AcquisitionMasterPayload IS NOT NULL
AND m.AcquisitionCommissionedByUserId IS NOT NULL
AND m.AcquisitionCommissionedAtUtc IS NOT NULL;
'@
        $sites = @()
        $siteReader = $siteCommand.ExecuteReader()
        try {
            while ($siteReader.Read()) { $sites += $siteReader.GetGuid(0) }
        } finally { $siteReader.Dispose() }
        if ($sites.Count -ne 1) {
            throw "SQL OEE processing found $($sites.Count) commissioned sites. Commission a site using ApiOnly or explicitly select OrganizationSiteId when multiple sites exist."
        }
        $OrganizationSiteId = $sites[0]
    } finally { $siteConnection.Dispose() }
}
if ($startOeeProcessing -and $SqlOeeProcessing) {
    $edgeEnvironment['Edge__OrganizationSiteId'] = $OrganizationSiteId.ToString()
}
# Authentication requires an explicitly provisioned local user master.
$authConnection = [System.Data.SqlClient.SqlConnection]::new($connectionString)
try {
    $authConnection.Open()
    $authCommand = $authConnection.CreateCommand()
    $authCommand.CommandText = "SELECT COUNT_BIG(*) FROM dbo.LocalUser WHERE IsActive = 1 AND RoleName = N'Administrator'"
    if ([long]$authCommand.ExecuteScalar() -eq 0) {
        Write-Warning 'No active administrator exists. Provision the initial administrator using the API --create-admin command before signing in.'
    }
} finally { $authConnection.Dispose() }
Assert-PortAvailable $ApiPort
if ($startDashboard) { Assert-PortAvailable $DashboardPort }
if ($DevUi) { Assert-PortAvailable $UiPort }
Write-Host "Target: $actualServer / $actualDb ($updateability)"
if ($SqlOeeProcessing) {
    Write-Host "SQL-backed inventory: site $OrganizationSiteId; live acquisition disabled."
} else {
    Write-Host "Current-state inventory: GG-003 ($Gg003DeviceKey), MOXA-001 ($MoxaDeviceKey); no polling enabled."
}
Write-Host 'Building writable local development API (no Edge acquisition host)...'
# OpenAPI generation executes API startup during build; keep SQL inventory and
# historical verification activation runtime-only.
$buildOnlyFlags = @('Api__SqlAcquisitionInventoryEnabled', 'HistoricalVerification__Enabled')
$previousBuildFlags = @{}
try {
    foreach ($flag in $buildOnlyFlags) {
        $previousBuildFlags[$flag] = [Environment]::GetEnvironmentVariable($flag, 'Process')
        [Environment]::SetEnvironmentVariable($flag, 'false', 'Process')
    }
    & dotnet build $apiProject --nologo
    if ($LASTEXITCODE -ne 0) { throw 'API build failed.' }
} finally {
    foreach ($flag in $previousBuildFlags.Keys) {
        [Environment]::SetEnvironmentVariable($flag, $previousBuildFlags[$flag], 'Process')
    }
}
if ($startDashboard) {
    Write-Host 'Building Dashboard and React UI (npm ci + npm run build)...'
    & dotnet build $dashboardProject --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Dashboard build failed.' }
}
if ($startOeeProcessing) {
    & dotnet build $edgeProject --nologo
    if ($LASTEXITCODE -ne 0) { throw 'OEE processing host build failed.' }
}
$apiUrl = "http://127.0.0.1:$ApiPort"
$dashUrl = "http://127.0.0.1:$DashboardPort"
$uiUrl = "http://127.0.0.1:$UiPort"
try {
    $apiEnvironment = @{
        'Persistence__Provider' = 'SqlServer'
        'PersistenceProviders__SqlServer__ConnectionString' = $connectionString
        'Commissioning__Enabled' = 'true' # Local loopback-only API; CommissioningAccess still rejects remote/forwarded requests.
        'Commissioning__ReadOnlyConnectionString' = $connectionString

    }
    if ($SqlOeeProcessing) {
        $apiEnvironment['Api__SqlAcquisitionInventoryEnabled'] = 'true'
        $apiEnvironment['Api__OrganizationSiteId'] = $OrganizationSiteId.ToString()
        $apiEnvironment['MTConnect__PollingInterval'] = '00:00:01'
        $apiEnvironment['Administration__EnforceMachineAccess'] = 'true'
    } else {
        $apiEnvironment['MTConnect__Machines__0__MachineId'] = '677b030b-1ede-4a67-82ae-6a494791357f'
        $apiEnvironment['MTConnect__Machines__0__DeviceKey'] = $Gg003DeviceKey
        $apiEnvironment['MTConnect__Machines__0__BaseUri'] = 'http://127.0.0.1:5000'
        $apiEnvironment['MTConnect__Machines__0__FromSequence'] = '1'
        $apiEnvironment['MTConnect__Machines__0__PollingInterval'] = '00:00:01'
        $apiEnvironment['MTConnect__Machines__1__MachineId'] = 'bfa0dc97-9a68-45ed-b189-1dacb7d863f0'
        $apiEnvironment['MTConnect__Machines__1__DeviceKey'] = $MoxaDeviceKey
        $apiEnvironment['MTConnect__Machines__1__BaseUri'] = 'http://127.0.0.1:5000'
        $apiEnvironment['MTConnect__Machines__1__FromSequence'] = '1'
        $apiEnvironment['MTConnect__Machines__1__PollingInterval'] = '00:00:01'
    }
    $apiEnvironment['SupervisorAuthoritativeProduction__EnableWrites'] = if ($EnableSupervisorAuthoritativeProduction) { 'true' } else { 'false' }
    if ($EnableSupervisorAuthoritativeProduction) {
        Write-Host 'Supervisor authoritative publication enabled.'
        if (-not $startOeeProcessing) {
            Write-Warning 'OEE processing is not configured; accepted publications will not be processed by this launcher.'
        }
    }
    if ($EnableSupervisorEntries) {
        $apiEnvironment['SupervisorLocalEntry__EnableWrites'] = 'true'
        $apiEnvironment['SupervisorLocalEntry__WriteConnectionString'] = $connectionString
        $apiEnvironment['SupervisorLocalRevision__EnableWrites'] = 'true'
        $apiEnvironment['SupervisorLocalRevision__WriteConnectionString'] = $connectionString
        $apiEnvironment['SupervisorLocalDowntime__EnableWrites'] = 'true'
        $apiEnvironment['SupervisorLocalDowntime__WriteConnectionString'] = $connectionString
    }
    if ($EnableSupervisorReviews) {
        $apiEnvironment['SupervisorLocalReview__EnableWrites'] = 'true'
        $apiEnvironment['SupervisorLocalReview__WriteConnectionString'] = $connectionString
    }
    if ($EnableOperationMaster) {
        $apiEnvironment['LocalOperationMaster__EnableWrites'] = 'true'
        $apiEnvironment['LocalOperationMaster__WriteConnectionString'] = $connectionString
    }
    if ($EnablePartMaster) {
        $apiEnvironment['LocalPartMaster__EnableWrites'] = 'true'
        $apiEnvironment['LocalPartMaster__WriteConnectionString'] = $connectionString
    }
    if ($EnableSupervisorIdealCycles) {
        if ($EnableSupervisorReviews) {
            $apiEnvironment['SupervisorLocalCycleReview__EnableWrites'] = 'true'
            $apiEnvironment['SupervisorLocalCycleReview__WriteConnectionString'] = $connectionString
        }
        $apiEnvironment['SupervisorLocalShiftIdealCycle__EnableWrites'] = 'true'
        $apiEnvironment['SupervisorLocalShiftIdealCycle__WriteConnectionString'] = $connectionString
    }
    if ($EnableSupervisorShiftTargets) {
        $apiEnvironment['SupervisorLocalShiftTarget__EnableWrites'] = 'true'
        $apiEnvironment['SupervisorLocalShiftTarget__WriteConnectionString'] = $connectionString
    }
    if ($EnableDowntimeReasonAdministration) {
        $apiEnvironment['SupervisorLocalDowntimeReasons__EnableWrites'] = 'true'
        $apiEnvironment['SupervisorLocalDowntimeReasons__WriteConnectionString'] = $connectionString
    }
    if ($EnableCncShiftPreview) {
        # CNC preview is SELECT-only by implementation; local development
        # can reuse the explicitly selected database connection.
        $apiEnvironment['CncShiftPreview__Enabled'] = 'true'
        $apiEnvironment['CncShiftPreview__ReadOnlyConnectionString'] = $connectionString
    }
    $apiProcess = Start-Service $apiProject $apiUrl $apiEnvironment $false
    Wait-Health "$apiUrl/health" $apiProcess 60
    Write-Host "API ready: $apiUrl"
    if ($startOeeProcessing) {
        $edgeProcess = Start-Service $edgeProject '' $edgeEnvironment $false
        Write-Host "Retained-evidence OEE processing host launched (PID $($edgeProcess.Id)); live acquisition disabled."
    }
    if ($startDashboard) {
        $dashboardEnvironment = @{
            'Dashboard__ReportingApiBaseAddress' = "$apiUrl/"
            'Dashboard__RequestTimeout' = '00:02:00'
        }
        if ($EnableSupervisorEntries) { $dashboardEnvironment['SupervisorLocalEntry__EnableGateway'] = 'true' }
        if ($EnableCncShiftPreview) { $dashboardEnvironment['CncShiftPreview__EnableGateway'] = 'true' }
        if ($EnableOperationMaster) { $dashboardEnvironment['LocalOperationMaster__EnableGateway'] = 'true' }
        if ($EnablePartMaster) { $dashboardEnvironment['LocalPartMaster__EnableGateway'] = 'true' }
        if ($EnableSupervisorIdealCycles) { $dashboardEnvironment['SupervisorLocalShiftIdealCycle__EnableGateway'] = 'true' }
        if ($EnableSupervisorShiftTargets) {
            $dashboardEnvironment['SupervisorLocalShiftTarget__EnableGateway'] = 'true'
        }
        if ($EnableDowntimeReasonAdministration) {
            $dashboardEnvironment['SupervisorLocalDowntimeReasons__EnableGateway'] = 'true'
        }
        # SQL mode discovers authorized reporting sources from the API, never from local JSON.
        $dashboardEnvironment['Dashboard__SqlReportingSourcesEnabled'] = $SqlOeeProcessing.ToString().ToLowerInvariant()
        if ($SqlOeeProcessing) {
            $dashboardEnvironment['Administration__EnforceMachineAccess'] = 'true'
        } elseif ($null -ne (Get-Variable -Name settings -ErrorAction SilentlyContinue)) {
            $sourcesProperty = $settings.PSObject.Properties['ReportingSources']
            if ($null -ne $sourcesProperty -and $null -ne $sourcesProperty.Value) {
                $sourceIndex = 0
                foreach ($source in @($sourcesProperty.Value)) {
                    $machineGuid = [guid]::Empty
                    if (-not [guid]::TryParse([string]$source.MachineId, [ref]$machineGuid) -or
                        $machineGuid -eq [guid]::Empty -or
                        $machineGuid -eq [guid]'00000000-0000-0000-0000-000000000001' -or
                        [string]::IsNullOrWhiteSpace([string]$source.ProcessorId) -or
                        [string]::IsNullOrWhiteSpace([string]$source.SiteId)) {
                        throw 'ReportingSources requires a real machine GUID, processorId and siteId (no development placeholder).'
                    }
                    $prefix = "Dashboard__Sources__${sourceIndex}__"
                    $dashboardEnvironment[$prefix + 'MachineId'] = $machineGuid.ToString('D')
                    foreach ($field in @('ProcessorId','SiteId','ProductionLineId','DisplayName','GroupName')) {
                        $fieldProperty = $source.PSObject.Properties[$field]
                        $dashboardEnvironment[$prefix + $field] = if ($null -eq $fieldProperty) { '' } else { [string]$fieldProperty.Value }
                    }
                    $dashboardEnvironment[$prefix + 'DisplayOrder'] = [string]$sourceIndex
                    $sourceIndex++
                }
            }
        }
        $dashboardProcess = Start-Service $dashboardProject $dashUrl $dashboardEnvironment $true
        Wait-Health "$dashUrl/health/live" $dashboardProcess 30
        Write-Host "Dashboard gateway: $dashUrl (120-second upstream timeout)"
        Write-Host "React UI (built): $dashUrl/"
        if ($DevUi) {
            $clientDirectory = Join-Path $root 'src/FactoryConnect.Dashboard/ClientApp'
            $info = [System.Diagnostics.ProcessStartInfo]::new()
            $info.FileName = 'cmd.exe'
            $info.WorkingDirectory = $clientDirectory
            $info.UseShellExecute = $false
            $info.EnvironmentVariables['FACTORYCONNECT_DASHBOARD_DEV_PROXY'] = $dashUrl
            $info.Arguments = "/d /s /c `"npm.cmd run dev -- --host 127.0.0.1 --port $UiPort --strictPort`""
            if ($SeparateServiceWindows) {
                $vite = Start-DebugWindow $clientDirectory 'npm.cmd run dev -- --host 127.0.0.1 --port $env:FACTORYCONNECT_UI_PORT --strictPort; Write-Host "Vite stopped. Exit code: $LASTEXITCODE"' @{
                    'FACTORYCONNECT_DASHBOARD_DEV_PROXY' = $dashUrl
                    'FACTORYCONNECT_UI_PORT' = [string]$UiPort
                }
            } else {
                $vite = [System.Diagnostics.Process]::Start($info)
                if ($null -eq $vite) { throw 'Could not start Vite.' }
                $owned.Add($vite)
            }
            Wait-Health "$uiUrl/" $vite 45
            Write-Host "Development UI (Supervisor Desk preview): $uiUrl/supervisor-preview"
            Write-Host 'Vite is development-only. The built Dashboard UI remains separate on port 5090.'
        }
    }
    if ($EnableSupervisorEntries) {
        Write-Host 'Local supervisor entry writes enabled; authenticated user identity and API commissioning access rules apply.'
    } else {
        Write-Host 'Supervisor entry writes are explicitly disabled.'
    }
    Write-Host 'Ctrl+C stops the processes started by this launcher.'
    while ($true) {
        foreach ($process in $owned) {
            if ($process.HasExited) { throw "Started service exited (PID $($process.Id))." }
        }
        Start-Sleep -Seconds 1
    }
} finally {
    foreach ($process in $owned) {
        try {
            if (-not $process.HasExited) {
                # taskkill /T terminates only the process tree rooted at the PID we started.
                & taskkill.exe /PID $process.Id /T /F | Out-Null
                [void]$process.WaitForExit(5000)
            }
        } catch { Write-Warning "Cleanup failed for owned process PID $($process.Id)." }
        $process.Dispose()
    }
}
