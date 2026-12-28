using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class SqlRepositorySchemaAuthorityTests
{
    private const string CreateTablePrefix = "CREATE TABLE dbo.";

    private static readonly string[] ExpectedOwnedTableNames =
    [
        "AcquisitionContactAuthority",
        "AcquisitionEvidenceHead",
        "AcquisitionEvidencePublication",
        "AdministrationAudit",
        "AdministrationMachineAudit",
        "AdministrationPermission",
        "AdministrationRole",
        "AdministrationRolePermission",
        "AdministrationUserAudit",
        "AdministrationUserMachine",
        "AdministrationUserRole",
        "AssumedBreakAssessment",
        "AssumedBreakConfigurationAdmission",
        "AssumedBreakConfigurationSnapshot",
        "ContextualizedActivityOutput",
        "DerivedOeeAssessment",
        "HistoricalVerificationLifecycle",
        "HistoricalVerificationRequest",
        "HistoricalVerificationRequestAttempt",
        "HistoricalVerificationTarget",
        "LocalUser",
        "MachineActivityPeriodHistory",
        "MachineObservation",
        "MachineProductionEvidenceProfile",
        "MachineShiftOccurrenceRoster",
        "MachineShiftOccurrenceRosterOccurrence",
        "MachineStateActivityAuthority",
        "MachineStateActivitySignal",
        "MachineStateChangeHistory",
        "MappingCoverageAuthority",
        "MetricAggregationCheckpoint",
        "MetricAggregationContribution",
        "MetricAggregationProcessor",
        "MetricAggregationRevision",
        "MetricAggregationRevisionProductionDay",
        "MetricAggregationRevisionShiftOccurrence",
        "MetricInputFact",
        "MetricInputStream",
        "ObservationProcessingCheckpoint",
        "ObservationStreamCheckpoint",
        "OperationMaster",
        "OperationalMetricConflictWitnessArchive",
        "OperationalMetricCoverageHead",
        "OperationalMetricCoverageSubject",
        "OperationalMetricCoverageVersion",
        "OperationalMetricProjection",
        "OperationalMetricProjectionCheckpoint",
        "OperationalMetricProjectionEvidence",
        "OperationalMetricProjectionManifest",
        "OperationalMetricProjectionProcessor",
        "OperationalMetricPublicationResultArchive",
        "OperationalMetricResultWitnessReference",
        "OperationalMetricVerificationAttempt",
        "OrganizationAudit",
        "OrganizationCompany",
        "OrganizationDepartment",
        "OrganizationMachine",
        "OrganizationProductionLine",
        "OrganizationSite",
        "PartMaster",
        "PlanningScheduleRevision",
        "ProductionAdmissionRecoveryAudit",
        "ProductionContextCheckpoint",
        "ProductionContextProcessor",
        "ProductionDayMetricAggregate",
        "ProductionReferenceTimeOutcome",
        "ProductionReferenceTimeOutcomeConflict",
        "ProductionReferenceTimePublicationCut",
        "ProductionReferenceTimePublicationTransition",
        "ProductionReferenceTimeRevision",
        "ProductionStandardAuthorityRevision",
        "ProductionStandardVersion",
        "ProductionTimeEligibilityOutput",
        "QualityAssessment",
        "QualityPolicy",
        "ShiftMetricAggregate",
        "SupervisorCompletionEvidence",
        "SupervisorCycleDefaultSnapshot",
        "SupervisorCycleReview",
        "SupervisorDowntimeExplanation",
        "SupervisorDowntimeExplanationReview",
        "SupervisorDowntimeReason",
        "SupervisorProductionEntry",
        "SupervisorProductionEntryReview",
        "SupervisorProductionEntryRevision",
        "SupervisorProductionEntryRevisionReview",
        "SupervisorPublicationReplacement",
        "SupervisorReplacementPreparation"
    ];

    [Fact]
    public void OwnedObjectsFreezeCurrentRepositoryTableRecognitionAuthority()
    {
        var ownedTables = SqlRepositorySchemaAuthority.OwnedObjects.OwnedTables;

        Assert.Equal(SqlMigrationTestExpectations.CurrentOwnedTableCount, ownedTables.Length);
        Assert.All(ownedTables, static table => Assert.Equal("dbo", table.SchemaName));
        Assert.Equal(ExpectedOwnedTableNames, ownedTables.Select(static table => table.ObjectName));
    }

    [Fact]
    public void OwnedObjectsMatchTablesCreatedByRepositoryMigrations()
    {
        var createdTables = SqlMigrationCatalog.Load().Migrations
            .SelectMany(static migration => ExtractCreatedDboTables(migration.CanonicalSql))
            .Distinct()
            .OrderBy(static table => table.SchemaName, StringComparer.Ordinal)
            .ThenBy(static table => table.ObjectName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(SqlRepositorySchemaAuthority.OwnedObjects.OwnedTables, createdTables);
    }

    [Fact]
    public void OwnedObjectsExposeRepositoryMembershipWithoutCatalogCaseResolution()
    {
        var ownedObjects = SqlRepositorySchemaAuthority.OwnedObjects;

        Assert.True(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "AcquisitionContactAuthority")));
        Assert.True(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "AdministrationUserAudit")));
        Assert.True(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "MappingCoverageAuthority")));
        Assert.True(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "MachineStateActivityAuthority")));
        Assert.True(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "MetricInputFact")));
        Assert.True(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "OperationalMetricProjection")));
        Assert.False(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "acquisitioncontactauthority")));
        Assert.False(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "mappingcoverageauthority")));
        Assert.False(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "metricinputfact")));
        Assert.False(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("dbo", "CustomerOrders")));
        Assert.False(ownedObjects.ContainsRepositoryIdentity(new SqlObjectName("audit", "MetricInputFact")));
    }

    private static IEnumerable<SqlObjectName> ExtractCreatedDboTables(string canonicalSql)
    {
        using var reader = new StringReader(canonicalSql);
        while (reader.ReadLine() is { } line)
        {
            if (!line.StartsWith(CreateTablePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var tableName = line[CreateTablePrefix.Length..].Trim();
            if (tableName.Length == 0)
            {
                throw new InvalidOperationException("Repository migration contains an empty CREATE TABLE identity.");
            }

            yield return new SqlObjectName("dbo", tableName);
        }
    }
}
