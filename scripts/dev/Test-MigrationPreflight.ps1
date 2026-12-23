[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"

$root = (Resolve-Path "$PSScriptRoot\..\..").Path

Push-Location $root

try {
    Write-Host "Checking repository whitespace..."

    git diff --check

    if ($LASTEXITCODE -ne 0) {
        throw "Repository whitespace validation failed."
    }

    $filter = @(
        "FullyQualifiedName~SqlMigrationCatalogTests"
        "FullyQualifiedName~SqlMigrationLedgerContractTests"
        "FullyQualifiedName~SqlRepositorySchemaDescriptorTests"
        "FullyQualifiedName~SqlRepositorySchemaAuthorityTests"
        "FullyQualifiedName~SqlMigration021AuthorityTests"
        "FullyQualifiedName~SqlMigration022AuthorityTests"
        "FullyQualifiedName~SqlMigration068ExecutionPlanTests"
    ) -join "|"

    Write-Host "Running migration preflight..."

    dotnet test `
        tests\FactoryConnect.Integration.Tests\FactoryConnect.Integration.Tests.csproj `
        --filter $filter `
        --logger "console;verbosity=normal"

    if ($LASTEXITCODE -ne 0) {
        throw "Migration preflight failed."
    }

    Write-Host "Migration preflight PASSED." -ForegroundColor Green
}
finally {
    Pop-Location
}
