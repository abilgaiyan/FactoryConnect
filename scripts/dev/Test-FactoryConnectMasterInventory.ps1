#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $source = Join-Path $root 'edge.json'
    $output = Join-Path $root 'inventory.json'
    @'
{"MTConnect":{"MachineId":"machine-1","DeviceKey":"device","BaseUri":"http://localhost:5001","FromSequence":12},"ProductionProcessing":{"MachineId":"machine-1","ActivityStreamKey":"mtconnect:DEVICE","Contexts":[{"AssignmentId":"context-1","EffectiveFrom":"2026-01-01T00:00:00Z","PartId":"part-1"}],"PlannedProductionAssignments":[{"AssignmentId":"plan-1","EffectiveFrom":"2026-01-01","TimeZoneId":"India Standard Time","PlannedWindows":[{"StartsAtLocal":"22:00","EndsAtLocal":"06:00"}],"BreakWindows":[{"StartsAtLocal":"02:00","EndsAtLocal":"02:15","StartDayOffset":1}]}]},"ObservationProcessing":{"Streams":[{"MachineId":"machine-1","StreamKey":"mtconnect:DEVICE","Mappings":[{"Source":"mtconnect","Address":"exec","SignalKey":"state.running","Type":"Digital","Invert":false}],"ExecutionNormalization":{"Source":"mtconnect","Address":"exec"}}]},"SupervisorAuthoritativeProduction":{"EnableQuantityProcessing":false,"ReadConnectionString":"must-not-export"},"Password":"must-not-export"}
'@ | Set-Content -LiteralPath $source -Encoding UTF8
    & (Join-Path $PSScriptRoot 'Export-FactoryConnectMasterInventory.ps1') -EdgeConfigurationPath $source -OutputPath $output
    $raw = Get-Content -LiteralPath $output -Raw
    $inventory = $raw | ConvertFrom-Json
    $machine = @($inventory.productionMachineIdentities)[0]
    if ($machine.Contexts[0].AssignmentId -ne 'context-1' -or
        $machine.PlannedProductionAssignments[0].BreakWindows[0].StartDayOffset -ne 1 -or
        $machine.PlannedProductionAssignments[0].PlannedWindows[0].PSObject.Properties['StartDayOffset'] -or
        $inventory.signalConfiguration[0].Mappings[0].Address -ne 'exec' -or
        $inventory.signalConfiguration[0].ExecutionNormalization.Address -ne 'exec' -or
        $inventory.quantityConfigurationEvidence.supervisor.EnableQuantityProcessing -ne $false -or
        $inventory.importReady -or $raw.Contains('must-not-export')) {
        throw 'Inventory extraction regression.'
    }
    Write-Host 'Master inventory extraction smoke test passed.'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
