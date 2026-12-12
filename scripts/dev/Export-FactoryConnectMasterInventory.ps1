#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EdgeConfigurationPath,
    [Parameter(Mandatory)][string]$OutputPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputPath) { throw 'Refusing to overwrite an existing inventory.' }
$source = Get-Item -LiteralPath $EdgeConfigurationPath
$hash = (Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash
$config = Get-Content -LiteralPath $source.FullName -Raw | ConvertFrom-Json
function Get-PropertyValue($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -ne $property) { return $property.Value }
    return $null
}
function Select-Fields($Object, [string[]]$Names) {
    $result = [ordered]@{}
    foreach ($name in $Names) {
        $value = Get-PropertyValue $Object $name
        if ($null -ne $value) { $result[$name] = $value }
    }
    return $result
}
$mt = Get-PropertyValue $config 'MTConnect'
$production = Get-PropertyValue $config 'ProductionProcessing'
$machines = Get-PropertyValue $mt 'Machines'
if ($null -eq $machines -and $null -ne (Get-PropertyValue $mt 'MachineId')) { $machines = @($mt) }
$acquisition = @(
    foreach ($machine in @($machines)) {
        if ($null -eq $machine) { continue }
        $item = Select-Fields $machine @('MachineId','DeviceKey','FromSequence')
        $endpoint = Get-PropertyValue $machine 'BaseUri'
        if ($endpoint) {
            $uri = [uri]$endpoint
            if (-not $uri.IsAbsoluteUri -or $uri.Scheme -notin @('http','https') -or $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
                throw 'Endpoint requires manual review; refusing to export potentially sensitive URI.'
            }
            $item['BaseUri'] = $endpoint
        }
        $item
    }
)
$shifts = @(
    foreach ($shift in @(Get-PropertyValue $production 'ShiftSchedules')) {
        if ($null -eq $shift) { continue }
        Select-Fields $shift @('AssignmentId','CompanyId','SiteId','ProductionLineId','TimeZoneId','ShiftId','Name','StartsAtLocal','EndsAtLocal','StartDayOffset','ActiveDays','EffectiveFrom','EffectiveTo')
    }
)
$productionMachines = @(Get-PropertyValue $production 'Machines')
if ($null -eq (Get-PropertyValue $production 'Machines') -and $null -ne $production) { $productionMachines = @($production) }
$contexts = @(
    foreach ($machine in $productionMachines) {
        if ($null -eq $machine) { continue }
        $item = Select-Fields $machine @('MachineId','CompanyId','SiteId','ProductionLineId','ActivityStreamKey','ProductionStartsAt','QuantityStreamKey')
        $item['Contexts'] = @(
            foreach ($context in @(Get-PropertyValue $machine 'Contexts')) {
                if ($null -eq $context) { continue }
                Select-Fields $context @('AssignmentId','ProductionOrderId','OperationId','PartId','OperatorId','EffectiveFrom','EffectiveTo')
            }
        )
        foreach ($key in @('PlannedProduction','PlannedProductionAssignments')) {
            $configured = Get-PropertyValue $machine $key
            if ($null -eq $configured) { continue }
            $assignments = @(
                foreach ($assignment in @($configured)) {
                    $planned = Select-Fields $assignment @('AssignmentId','TimeZoneId','EffectiveFrom','EffectiveTo','ActiveDays','StartsAtLocal','EndsAtLocal','StartDayOffset')
                    foreach ($windowKey in @('PlannedWindows','BreakWindows')) {
                        $windows = Get-PropertyValue $assignment $windowKey
                        if ($null -eq $windows) { continue }
                        $planned[$windowKey] = @(
                            foreach ($window in @($windows)) {
                                Select-Fields $window @('StartsAtLocal','EndsAtLocal','StartDayOffset')
                            }
                        )
                    }
                    $planned
                }
            )
            if ($key -eq 'PlannedProduction') { $item[$key] = $assignments[0] }
            else { $item[$key] = $assignments }
        }
        $item
    }
)
$observation = Get-PropertyValue $config 'ObservationProcessing'
$owners = Get-PropertyValue $observation 'Streams'
if ($null -eq $owners -and $null -ne $observation) { $owners = @($observation) }
$signals = @(
    foreach ($owner in @($owners)) {
        if ($null -eq $owner) { continue }
        $item = Select-Fields $owner @('MachineId','StreamKey')
        $item['Mappings'] = @(
            foreach ($mapping in @(Get-PropertyValue $owner 'Mappings')) {
                if ($null -eq $mapping) { continue }
                Select-Fields $mapping @('Source','Address','SignalKey','Type','Invert')
            }
        )
        foreach ($key in @('ExecutionNormalization','MoxaStatusNormalization')) {
            $normalization = Get-PropertyValue $owner $key
            if ($null -ne $normalization) {
                $item[$key] = Select-Fields $normalization @('Source','Address')
            }
        }
        $item
    }
)
$quantityEvidence = [ordered]@{
    supervisor = Select-Fields (Get-PropertyValue $config 'SupervisorAuthoritativeProduction') @('EnableQuantityProcessing','EnableWrites')
    demo = Select-Fields (Get-PropertyValue $config 'DemoCanonicalInputs') @('Enabled','SyntheticGoodQuantity')
}
$inventory = [ordered]@{
    version = 1
    sourceSha256 = $hash
    acquisition = $acquisition
    signalConfiguration = $signals
    quantityConfigurationEvidence = $quantityEvidence
    shiftSchedules = $shifts
    productionMachineIdentities = $contexts
    unresolved = @('Organization GUID mapping','Signal mapping qualification','Quantity authority and counter binding qualification','Effective configuration overrides')
    importReady = $false
}
$json = ConvertTo-Json -InputObject $inventory -Depth 100
$fullPath = [System.IO.Path]::GetFullPath($OutputPath)
$bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
$stream = [System.IO.File]::Open($fullPath, [System.IO.FileMode]::CreateNew)
try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
Write-Host "Review inventory created: $fullPath"
Write-Host 'Not an import bundle. Resolve all outstanding mappings before commissioning.'
