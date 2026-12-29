[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$MachineId = [guid]'677b030b-1ede-4a67-82ae-6a494791357f'
$ExpectedProcessorId = "operational-metrics:$MachineId`:builtins-v1"
$cases = @(
    @{ Script='Deploy-FactoryConnect'; Function='Assert-SiteConfiguration'; Roles=@('edge','api','dashboard') },
    @{ Script='Start-FactoryConnectRuntime'; Function='Assert-SiteConfiguration'; Roles=@('edge','api','dashboard') },
    @{ Script='Restart-FactoryConnectEdge'; Function='Assert-SiteConfiguration'; Roles=@('edge','api','dashboard') },
    @{ Script='Restart-FactoryConnectApi'; Function='Assert-ApiConfiguration'; Roles=@('api') },
    @{ Script='Restart-FactoryConnectDashboard'; Function='Assert-DashboardConfiguration'; Roles=@('dashboard') }
)
$sqlInventoryExamples = 'config/examples/sql-authoritative-inventory'
function New-Fixture {
    param([string]$TemplateDirectory='config/templates')
    $fixture = @{}
    foreach ($role in @('edge','api','dashboard')) {
        $json = Get-Content -LiteralPath (Join-Path $root "$TemplateDirectory/$role.production.template.json") -Raw
        $json = $json.Replace('__MACHINE_ID__',[string]$MachineId).Replace('__PROCESSOR_ID__',$ExpectedProcessorId)
        $json = $json.Replace('__API_URLS__','http://192.0.2.1:5080').Replace('__DASHBOARD_URLS__','http://192.0.2.1:5090')
        $json = $json.Replace('__REPORTING_API_BASE_ADDRESS__','http://192.0.2.1:5080').Replace('__MTCONNECT_BASE_URI__','http://192.0.2.1:5000')
        $json = $json.Replace('__PROTECTED_SQLSERVER_CONNECTION_STRING__','Server=unused;Database=unused;Integrated Security=True')
        $json = $json.Replace('__ORGANIZATION_SITE_ID__','c697c1a0-43b1-4aa7-9233-64344788cdf7')
        $fixture[$role] = ($json -replace '__[A-Z_]+__','fixture') | ConvertFrom-Json
    }
    return $fixture
}
# Exercise the actual combined examples, not only independently assembled
# test fixtures. This is configuration validation, not SQL/runtime acceptance.
function Assert-MinimumInventoryExample($fixture,$legacy) {
    if ($fixture.api.Api.SqlAcquisitionInventoryEnabled -isnot [bool] -or -not $fixture.api.Api.SqlAcquisitionInventoryEnabled -or
        $fixture.edge.Edge.SqlAcquisitionInventoryEnabled -isnot [bool] -or -not $fixture.edge.Edge.SqlAcquisitionInventoryEnabled -or
        $fixture.dashboard.Dashboard.SqlReportingSourcesEnabled -isnot [bool] -or -not $fixture.dashboard.Dashboard.SqlReportingSourcesEnabled) {
        throw 'The SQL-authoritative example must select all three modes explicitly.'
    }
    if ($fixture.api.Administration.EnforceMachineAccess -isnot [bool] -or -not $fixture.api.Administration.EnforceMachineAccess -or
        $fixture.dashboard.Administration.EnforceMachineAccess -isnot [bool] -or -not $fixture.dashboard.Administration.EnforceMachineAccess) {
        throw 'The SQL-authoritative example must explicitly enforce machine access.'
    }
    if ($fixture.api.Api.OrganizationSiteId -cne $fixture.edge.Edge.OrganizationSiteId) { throw 'The example must commission a common organization site.' }
    if ($null -ne $fixture.api.MTConnect.PSObject.Properties['Machines'] -or
        $null -ne $fixture.edge.MTConnect.PSObject.Properties['Machines'] -or
        $null -ne $fixture.dashboard.Dashboard.PSObject.Properties['Sources']) {
        throw 'Redundant static discovery inventories must not appear in the SQL-authoritative example.'
    }
    if (($fixture.edge.ProductionProcessing | ConvertTo-Json -Depth 30 -Compress) -cne
        ($legacy.edge.ProductionProcessing | ConvertTo-Json -Depth 30 -Compress)) {
        throw 'The example must retain the legacy production-processing commissioning contract.'
    }
    if ($fixture.dashboard.Dashboard.ReportingApiBaseAddress -cne $fixture.api.Urls) { throw 'Example reporting origin must match API origin.' }
    foreach ($role in @('api','edge')) {
        if ($null -ne $fixture[$role].PSObject.Properties['CurrentState']) { throw 'Do not repeat release freshness defaults in the example.' }
        $sql = $fixture[$role].PersistenceProviders.SqlServer
        foreach ($key in @('ReportingMode','ReportingPublishedCandidate','ReportingStatusAwareDowntime','ReportingShadowVerification')) {
            if ($null -ne $sql.PSObject.Properties[$key]) { throw 'Do not pin reporting defaults in the example.' }
        }
    }
    if ($null -ne $fixture.dashboard.Dashboard.PSObject.Properties['RequestTimeout'] -or
        $null -ne $fixture.dashboard.Dashboard.PSObject.Properties['MachineProfiles']) {
        throw 'Do not repeat timeout defaults or introduce machine profiles in the source-less example.'
    }
    foreach ($role in @('api','edge','dashboard')) {
        foreach ($section in @('HistoricalVerification','ReportingDiagnostics','AcquisitionDiagnostics','Commissioning','SupervisorLocal','SupervisorOperationalAccess')) {
            if ($null -ne $fixture[$role].PSObject.Properties[$section]) { throw 'Keep optional diagnostics and privileged activation outside the minimum example.' }
        }
    }
}
function New-SqlApiFixture {
    $fixture = New-Fixture
    $fixture.api | Add-Member -NotePropertyName Api -NotePropertyValue ([pscustomobject]@{
        SqlAcquisitionInventoryEnabled = $true
        OrganizationSiteId = 'c697c1a0-43b1-4aa7-9233-64344788cdf7'
    })
    $fixture.api.MTConnect = [pscustomobject]@{PollingInterval='00:00:01'}
    return $fixture
}
function New-SqlEdgeFixture {
    $fixture = New-Fixture
    $fixture.edge | Add-Member -NotePropertyName Edge -NotePropertyValue ([pscustomobject]@{
        SqlAcquisitionInventoryEnabled = $true
        OrganizationSiteId = 'c697c1a0-43b1-4aa7-9233-64344788cdf7'
    })
    $fixture.edge.MTConnect = [pscustomobject]@{PollingInterval='00:00:01'}
    return $fixture
}
function New-SqlDashboardFixture {
    $fixture = New-SqlApiFixture
    $fixture.api | Add-Member -NotePropertyName Administration -NotePropertyValue ([pscustomobject]@{EnforceMachineAccess=$true}) -Force
    $fixture.dashboard.Dashboard | Add-Member -NotePropertyName SqlReportingSourcesEnabled -NotePropertyValue $true -Force
    $fixture.dashboard.Dashboard.PSObject.Properties.Remove('Sources')
    return $fixture
}
function Invoke-Validation($case,$fixture) {
    $arguments = @($case.Roles | ForEach-Object { $fixture[$_] })
    & $case.Function @arguments
}
function Assert-Rejected([scriptblock]$action,[string]$message) {
    try { & $action | Out-Null } catch {
        if ($_.Exception.Message -notlike "*$message*") { throw }
        return
    }
    throw "Expected rejection containing: $message"
}
function Set-Timing($fixture,[string]$role,$value) {
    if ($role -eq 'dashboard') {
        $fixture.dashboard.Dashboard | Add-Member -NotePropertyName RequestTimeout -NotePropertyValue $value -Force
    } else {
        $fixture[$role] | Add-Member -NotePropertyName CurrentState -NotePropertyValue ([pscustomobject]@{
            Freshness=[pscustomobject]@{MaximumCurrentAge=$value}
        }) -Force
    }
}
# Verify the actual release-owned defaults, not test-only substitutes.
$apiDefaults = Get-Content -Raw -LiteralPath (Join-Path $root 'src/FactoryConnect.Api/appsettings.json') | ConvertFrom-Json
$edgeDefaults = Get-Content -Raw -LiteralPath (Join-Path $root 'src/FactoryConnect.Edge/appsettings.json') | ConvertFrom-Json
foreach ($name in @('appsettings.json','appsettings.Production.json')) {
    $dashboardDefaults = Get-Content -Raw -LiteralPath (Join-Path $root "src/FactoryConnect.Dashboard/$name") | ConvertFrom-Json
    if ($dashboardDefaults.Dashboard.RequestTimeout -cne '00:00:30') { throw 'Review changed Dashboard default.' }
}
if ($apiDefaults.CurrentState.Freshness.MaximumCurrentAge -cne '00:00:30' -or
    $edgeDefaults.CurrentState.Freshness.MaximumCurrentAge -cne '00:00:10') { throw 'Review changed freshness defaults.' }

# Isolate timing and acquisition inventory aliases; restore the caller's values.
$inventoryAliases = @('Api:SqlAcquisitionInventoryEnabled','Api:OrganizationSiteId','MTConnect:PollingInterval','PersistenceProviders:SqlServer:ConnectionString')
$edgeInventoryAliases = @('Edge:SqlAcquisitionInventoryEnabled','Edge:OrganizationSiteId','MTConnect:PollingInterval','PersistenceProviders:SqlServer:ConnectionString')
$names = @('CurrentState__Freshness__MaximumCurrentAge','CurrentState:Freshness:MaximumCurrentAge',
    'Dashboard__RequestTimeout','Dashboard:RequestTimeout') + $inventoryAliases + @('Edge:SqlAcquisitionInventoryEnabled','Edge:OrganizationSiteId')
$dashboardAliases = @('Dashboard:SqlReportingSourcesEnabled','Dashboard:ReportingApiBaseAddress')
$names += $dashboardAliases + @('Administration:EnforceMachineAccess')
$previous = @{}
try {
    foreach ($name in $names) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,$null,'Process')
    }
    foreach ($case in $cases) {
        $scriptPath = Join-Path $root "scripts/deployment/$($case.Script).ps1"
        $tokens=$null; $errors=$null
        $ast = [Management.Automation.Language.Parser]::ParseFile($scriptPath,[ref]$tokens,[ref]$errors)
        if ($errors.Count) { throw ($errors | Out-String) }
        # Load only pure validation functions. Never invoke the deployment or restart script.
        foreach ($name in @('Assert-NoPlaceholders','Assert-NonEmpty','Assert-AbsoluteHttpUri','Assert-PositiveDuration','Assert-OptionalPositiveDuration','Assert-SingleHostUrl',$case.Function)) {
            $definitions = @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name },$false))
            if ($definitions.Count -ne 1) { throw "Missing or ambiguous validator: $name in $($case.Script)" }
            . ([scriptblock]::Create($definitions[0].Extent.Text))
        }
        $fixture = New-Fixture
        $before = $fixture | ConvertTo-Json -Depth 30 -Compress
        Invoke-Validation $case $fixture
        if (($fixture | ConvertTo-Json -Depth 30 -Compress) -cne $before) { throw 'Validation mutated commissioned settings.' }
        $example = New-Fixture -TemplateDirectory $sqlInventoryExamples
        Assert-MinimumInventoryExample $example $fixture
        $before = $example | ConvertTo-Json -Depth 30 -Compress
        Invoke-Validation $case $example
        if (($example | ConvertTo-Json -Depth 30 -Compress) -cne $before) { throw 'Validation mutated the combined example.' }
        foreach ($role in $case.Roles) {
            $rawExample = Join-Path $root "$sqlInventoryExamples/$role.production.template.json"
            Assert-Rejected { Assert-NoPlaceholders $rawExample $role } 'not commissioned'
        }
        Write-Host "$($case.Script): combined minimum SQL inventory example conformance PASSED."
        foreach ($role in $case.Roles) {
            $label = if ($role -eq 'dashboard') { 'Dashboard.RequestTimeout' } else { 'CurrentState.Freshness.MaximumCurrentAge' }
            $environmentKey = if ($role -eq 'dashboard') { $names[2] } else { $names[0] }
            $fixture = New-Fixture
            Set-Timing $fixture $role '00:01:45'
            Invoke-Validation $case $fixture
            foreach ($bad in @($null,'','not-a-duration','00:00:00','-00:00:01')) {
                $fixture = New-Fixture
                Set-Timing $fixture $role $bad
                Assert-Rejected { Invoke-Validation $case $fixture } $label
            }
            if ($role -ne 'dashboard') {
                $fixture = New-Fixture
                $fixture[$role] | Add-Member -NotePropertyName CurrentState -NotePropertyValue $null
                Assert-Rejected { Invoke-Validation $case $fixture } $label
                $fixture = New-Fixture
                $fixture[$role] | Add-Member -NotePropertyName CurrentState -NotePropertyValue ([pscustomobject]@{})
                Invoke-Validation $case $fixture
            }
            $fixture = New-Fixture
            foreach ($key in @($environmentKey, $environmentKey.Replace('__',':'))) {
                [Environment]::SetEnvironmentVariable($key,'00:00:45','Process')
                try {
                    Invoke-Validation $case $fixture
                    [Environment]::SetEnvironmentVariable($key,'not-a-duration','Process')
                    Assert-Rejected { Invoke-Validation $case $fixture } $label
                } finally { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
            }
        }
        # Other required site settings cannot silently disappear.
        $fixture = New-Fixture
        if ($case.Roles -contains 'api') {
            $fixture.api.PersistenceProviders.SqlServer.ConnectionString = ''
            Assert-Rejected { Invoke-Validation $case $fixture } 'API SQL connection string'
        } else {
            $fixture.dashboard.Dashboard.ReportingApiBaseAddress = ''
            Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard.ReportingApiBaseAddress'
        }
        if ($case.Roles -contains 'api') {
            $fixture = New-SqlApiFixture
            $before = $fixture | ConvertTo-Json -Depth 30 -Compress
            Invoke-Validation $case $fixture
            if (($fixture | ConvertTo-Json -Depth 30 -Compress) -cne $before) { throw 'SQL inventory validation mutated configuration.' }
            # Explicit SQL mode also tolerates an existing redundant legacy list.
            $legacyFixture = New-Fixture
            $fixture.api.MTConnect | Add-Member -NotePropertyName Machines -NotePropertyValue $legacyFixture.api.MTConnect.Machines
            Invoke-Validation $case $fixture

            $fixture = New-SqlApiFixture
            $fixture.api.PSObject.Properties.Remove('Api')
            Assert-Rejected { Invoke-Validation $case $fixture } 'API must configure at least one MTConnect machine'
            $fixture = New-SqlApiFixture
            $fixture.api.Api.SqlAcquisitionInventoryEnabled = $false
            Assert-Rejected { Invoke-Validation $case $fixture } 'API must configure at least one MTConnect machine'
            foreach ($bad in @($null,'true','false',1)) {
                $fixture = New-SqlApiFixture
                $fixture.api.Api.SqlAcquisitionInventoryEnabled = $bad
                Assert-Rejected { Invoke-Validation $case $fixture } 'must be a JSON boolean'
            }
            foreach ($bad in @($null,'','invalid',([guid]::Empty).ToString())) {
                $fixture = New-SqlApiFixture
                $fixture.api.Api.OrganizationSiteId = $bad
                Assert-Rejected { Invoke-Validation $case $fixture } 'OrganizationSiteId'
            }
            $fixture = New-SqlApiFixture
            $fixture.api.Api.PSObject.Properties.Remove('OrganizationSiteId')
            Assert-Rejected { Invoke-Validation $case $fixture } 'OrganizationSiteId'
            foreach ($bad in @($null,'','invalid','00:00:00','-00:00:01')) {
                $fixture = New-SqlApiFixture
                $fixture.api.MTConnect.PollingInterval = $bad
                Assert-Rejected { Invoke-Validation $case $fixture } 'MTConnect.PollingInterval'
            }
            $fixture = New-SqlApiFixture
            $fixture.api.PSObject.Properties.Remove('MTConnect')
            Assert-Rejected { Invoke-Validation $case $fixture } 'MTConnect.PollingInterval'
            $fixture = New-SqlApiFixture
            $fixture.api.PersistenceProviders.SqlServer.ConnectionString = ''
            Assert-Rejected { Invoke-Validation $case $fixture } 'API SQL connection string'
            foreach ($key in $inventoryAliases) {
                $fixture = New-SqlApiFixture
                [Environment]::SetEnvironmentVariable($key,'unexpected','Process')
                try { Assert-Rejected { Invoke-Validation $case $fixture } 'Remove inherited API SQL inventory configuration alias' }
                finally { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
            }
            if ($case.Roles -contains 'edge') {
                $fixture = New-SqlApiFixture
                $fixture.edge.MTConnect.Machines = @()
                Assert-Rejected { Invoke-Validation $case $fixture } 'Edge must configure at least one MTConnect machine'
                $fixture = New-SqlApiFixture
                $fixture.dashboard.Dashboard.Sources = @()
                Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard must configure at least one source'
            }
            Write-Host "$($case.Script): SQL API inventory configuration conformance PASSED."
        }
        if ($case.Roles -contains 'edge') {
            $fixture = New-SqlEdgeFixture
            $before = $fixture | ConvertTo-Json -Depth 30 -Compress
            Invoke-Validation $case $fixture
            if (($fixture | ConvertTo-Json -Depth 30 -Compress) -cne $before) { throw 'Edge SQL inventory validation mutated configuration.' }

            # Existing redundant acquisition list is not the SQL inventory authority.
            $legacyFixture = New-Fixture
            $fixture.edge.MTConnect | Add-Member -NotePropertyName Machines -NotePropertyValue $legacyFixture.edge.MTConnect.Machines
            Invoke-Validation $case $fixture

            # Both components can explicitly select their independent SQL modes.
            $fixture = New-SqlApiFixture
            $sqlEdgeFixture = New-SqlEdgeFixture
            $fixture.edge = $sqlEdgeFixture.edge
            Invoke-Validation $case $fixture

            $fixture = New-SqlEdgeFixture
            $fixture.edge.PSObject.Properties.Remove('Edge')
            Assert-Rejected { Invoke-Validation $case $fixture } 'Edge must configure at least one MTConnect machine'
            $fixture = New-SqlEdgeFixture
            $fixture.edge.Edge.SqlAcquisitionInventoryEnabled = $false
            Assert-Rejected { Invoke-Validation $case $fixture } 'Edge must configure at least one MTConnect machine'
            foreach ($bad in @($null,'true','false',1)) {
                $fixture = New-SqlEdgeFixture
                $fixture.edge.Edge.SqlAcquisitionInventoryEnabled = $bad
                Assert-Rejected { Invoke-Validation $case $fixture } 'Edge SqlAcquisitionInventoryEnabled must be a JSON boolean'
            }
            foreach ($bad in @($null,'','invalid',([guid]::Empty).ToString())) {
                $fixture = New-SqlEdgeFixture
                $fixture.edge.Edge.OrganizationSiteId = $bad
                Assert-Rejected { Invoke-Validation $case $fixture } 'Edge SQL acquisition inventory requires a non-empty OrganizationSiteId'
            }
            $fixture = New-SqlEdgeFixture
            $fixture.edge.Edge.PSObject.Properties.Remove('OrganizationSiteId')
            Assert-Rejected { Invoke-Validation $case $fixture } 'Edge SQL acquisition inventory requires a non-empty OrganizationSiteId'
            foreach ($bad in @($null,'','invalid','00:00:00','-00:00:01')) {
                $fixture = New-SqlEdgeFixture
                $fixture.edge.MTConnect.PollingInterval = $bad
                Assert-Rejected { Invoke-Validation $case $fixture } 'Edge SQL acquisition inventory requires a positive MTConnect.PollingInterval'
            }
            $fixture = New-SqlEdgeFixture
            $fixture.edge.PSObject.Properties.Remove('MTConnect')
            Assert-Rejected { Invoke-Validation $case $fixture } 'Edge SQL acquisition inventory requires a positive MTConnect.PollingInterval'
            $fixture = New-SqlEdgeFixture
            $fixture.edge.PersistenceProviders.SqlServer.ConnectionString = ''
            Assert-Rejected { Invoke-Validation $case $fixture } 'Edge SQL connection string'
            foreach ($key in $edgeInventoryAliases) {
                $fixture = New-SqlEdgeFixture
                [Environment]::SetEnvironmentVariable($key,'unexpected','Process')
                try { Assert-Rejected { Invoke-Validation $case $fixture } 'Remove inherited Edge SQL inventory configuration alias' }
                finally { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
            }

            # Other commissioning contracts remain mandatory.
            $fixture = New-SqlEdgeFixture
            $fixture.edge.ProductionProcessing.Machines = @()
            Assert-Rejected { Invoke-Validation $case $fixture } 'Edge ProductionProcessing.Machines must contain at least one machine'
            $fixture = New-SqlEdgeFixture
            $fixture.api.MTConnect.Machines = @()
            Assert-Rejected { Invoke-Validation $case $fixture } 'API must configure at least one MTConnect machine'
            $fixture = New-SqlEdgeFixture
            $fixture.dashboard.Dashboard.Sources = @()
            Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard must configure at least one source'
            $fixture = New-Fixture
            $fixture.edge.MTConnect.Machines[0].PollingInterval = '00:00:00'
            Assert-Rejected { Invoke-Validation $case $fixture } 'Edge MTConnect machine PollingInterval'
            Write-Host "$($case.Script): SQL Edge inventory configuration conformance PASSED."
        }
        if ($case.Roles -contains 'dashboard') {
            $fixture = New-SqlDashboardFixture
            $before = $fixture | ConvertTo-Json -Depth 30 -Compress
            Invoke-Validation $case $fixture
            if (($fixture | ConvertTo-Json -Depth 30 -Compress) -cne $before) { throw 'SQL Dashboard validation mutated configuration.' }
            $legacy = New-Fixture
            $fixture.dashboard.Dashboard | Add-Member -NotePropertyName Sources -NotePropertyValue $legacy.dashboard.Dashboard.Sources
            Invoke-Validation $case $fixture
            $fixture.dashboard.Dashboard.Sources = @()
            Invoke-Validation $case $fixture
            $fixture = New-SqlDashboardFixture
            $fixture.dashboard.Dashboard.PSObject.Properties.Remove('SqlReportingSourcesEnabled')
            Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard must configure at least one source'
            $fixture = New-SqlDashboardFixture
            $fixture.dashboard.Dashboard.SqlReportingSourcesEnabled = $false
            Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard must configure at least one source'
            foreach ($bad in @($null,'true','false',1)) {
                $fixture = New-SqlDashboardFixture
                $fixture.dashboard.Dashboard.SqlReportingSourcesEnabled = $bad
                Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard SqlReportingSourcesEnabled must be a JSON boolean'
            }
            $fixture = New-SqlDashboardFixture
            $fixture.dashboard.Dashboard | Add-Member -NotePropertyName MachineProfiles -NotePropertyValue @([pscustomobject]@{MachineId=[string]$MachineId}) -Force
            Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard machine profiles still require static source bindings'
            foreach ($key in $dashboardAliases) {
                $fixture = New-SqlDashboardFixture
                [Environment]::SetEnvironmentVariable($key,'unexpected','Process')
                try { Assert-Rejected { Invoke-Validation $case $fixture } 'Remove inherited Dashboard SQL source configuration alias' }
                finally { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
            }
            if ($case.Roles -contains 'api') {
                $fixture = New-SqlDashboardFixture
                $fixture.api = (New-Fixture).api
                Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard SQL reporting sources require explicit API SQL acquisition inventory'
                foreach ($bad in @($null,$false,'true')) {
                    $fixture = New-SqlDashboardFixture
                    $fixture.api.Administration.EnforceMachineAccess = $bad
                    Assert-Rejected { Invoke-Validation $case $fixture } 'Dashboard SQL reporting sources require explicit API machine access enforcement'
                }
                $fixture = New-SqlDashboardFixture
                [Environment]::SetEnvironmentVariable('Administration:EnforceMachineAccess','false','Process')
                try { Assert-Rejected { Invoke-Validation $case $fixture } 'Remove inherited API machine access configuration alias' }
                finally { [Environment]::SetEnvironmentVariable('Administration:EnforceMachineAccess',$null,'Process') }
            }
            Write-Host "$($case.Script): SQL Dashboard source configuration conformance PASSED."
        }
        Write-Host "$($case.Script): timing defaults conformance PASSED."
    }
} finally {
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')
    }
}
Write-Host 'Production timing defaults conformance PASSED.'
