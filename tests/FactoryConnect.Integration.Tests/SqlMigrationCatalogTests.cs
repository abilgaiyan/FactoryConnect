using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class SqlMigrationCatalogTests
{
    private static readonly int[] ExpectedMigrationIds = [1, 2, 3, 4, 5, 6];

    [Fact]
    public void LoadExistingResourcesReturnsDeterministicCurrentCatalog()
    {
        var catalog = SqlMigrationCatalog.Load();

        Assert.Collection(
            catalog.Migrations,
            migration => AssertMigration(migration, 1, "InitialObservationIngestion", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 2, "DurableMetricAggregation", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 3, "BindMetricInputFactMachine", SqlMigrationTransactionPolicy.LegacyMigration003Embedded),
            migration => AssertMigration(migration, 4, "ProductionContextMetricInputHandoff", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 5, "OperationalMetricReportingPersistence", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 6, "CorrectOperationalMetricProjectionManifestParent", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 7, "AcquisitionContactAuthority", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 8, "CurrentStateAuthorityPersistence", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 9, "CorrectCurrentStateDurableOutputIdentity", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 10, "DurableObservationProcessingCheckpoint", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 11, "DurableMetricAggregationRevisionLedger", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 12, "DurableProductionReferenceTimeAuthority", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 13, "DurableProductionStandardAuthority", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 14, "DurableProductionReferenceTimePublicationTransition", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 15, "DurableOperationalMetricCoverageAssessment", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 16, "ImmutableQualityAssessment", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 17, "ImmutableDerivedOeeAssessment", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 18, "ImmutableAssumedBreakAssessment", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 19, "ImmutableAssumedBreakAuthority", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 20, "DurableAcquisitionEvidence", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 21, "DurableOperationalMetricContainment", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 22, "ProductionAdmissionBoundary", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 23, "ProductionAdmissionRecoveryAudit", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 24, "SupervisorProductionEntry", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 25, "SupervisorProductionQuantity", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 26, "SupervisorProductionEntryReview", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 27, "SupervisorProductionEntryRevision", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 28, "SupervisorProductionEntryRevisionReview", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 29, "SupervisorDowntimeExplanation", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 30, "SupervisorDowntimeExplanationReview", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 31, "SupervisorDowntimeReason", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 32, "SupervisorShiftTarget", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 33, "SupervisorAcceptedShiftProduction", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 34, "SupervisorProductionQualificationReceipt", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 35, "SupervisorAcceptedShiftProductionSource", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 36, "InspectSupervisorAcceptedProductionReceipt", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 37, "GuardAcceptedProductionSourceIntegrity", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 38, "PublishSupervisorAcceptedProduction", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 39, "InspectSupervisorProductionEntryReadiness", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 40, "MachineProductionEvidenceProfile", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 41, "MachineObservationCncEvidenceIndex", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 42, "LocalUser", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 43, "SupervisorShiftIdealCycle", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 44, "PartMaster", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 45, "OperationMaster", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 46, "SupervisorCycleContextRevisions", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 47, "SupervisorCycleReview", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 48, "SupervisorCycleDefaultSnapshot", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 49, "PreserveAcceptedProductionContext", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 50, "RequireIndependentPublicationAuthority", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 51, "SupervisorShiftCompletion", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 52, "OriginalSupervisorQualification", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 53, "SupervisorCompletionEvidence", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 54, "SupervisorPublicationPosition", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 55, "MachineObservationCounterPeriodIndex", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 56, "AdministrationAuthorizationCatalog", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 57, "AdministrationAudit", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 58, "AdministrationMachineAccess", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 59, "OrganizationMasters", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 60, "OrganizationAudit", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 61, "AdministrationMachineAudit", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 62, "PlanningScheduleRevision", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 63, "OperationalMetricDomainOutcome", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 64, "AdministrationUserAudit", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 65, "SupervisorPublicationReplacement", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 66, "SupervisorReplacementPreparation", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 67, "ReadHistoricalShiftEvidence", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 68, "HistoricalVerificationAttempts", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 69, "HistoricalVerificationDiscoveryIndex", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 70, "HistoricalVerificationRequests", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 71, "HistoricalVerificationLifecycle", SqlMigrationTransactionPolicy.EngineOwned),
            migration => AssertMigration(migration, 72, "HistoricalVerificationRequestAttempts", SqlMigrationTransactionPolicy.EngineOwned));
    }

    [Fact]
    public void Migration072RequiresReviewedRequestAttemptTrigger()
    {
        var migration = SqlMigrationCatalog.Load().Migrations.Single(m => m.MigrationId == 72);
        var parts = SqlMigrationExecutionBatches.For(migration);
        Assert.Equal(2, parts.Length);
        Assert.StartsWith("CREATE TRIGGER dbo.TR_HVRA_Immutable", parts[1]);
        Assert.Throws<InvalidDataException>(() => SqlMigrationExecutionBatches.For(migration with { Name = "Other" }));
        Assert.Throws<InvalidDataException>(() => SqlMigrationExecutionBatches.For(migration with
        {
            CanonicalSql = migration.CanonicalSql.Replace(SqlMigrationExecutionBatches.Marker, "", StringComparison.Ordinal)
        }));
    }

    [Fact]
    public void Migration071RequiresReviewedLifecycleTrigger()
    {
        var migration = SqlMigrationCatalog.Load().Migrations.Single(m => m.MigrationId == 71);
        var parts = SqlMigrationExecutionBatches.For(migration);
        Assert.Equal(2, parts.Length);
        Assert.StartsWith("CREATE TRIGGER dbo.TR_HVL_Immutable", parts[1]);
        Assert.Throws<InvalidDataException>(() => SqlMigrationExecutionBatches.For(migration with { Name = "Other" }));
        Assert.Throws<InvalidDataException>(() => SqlMigrationExecutionBatches.For(migration with
        {
            CanonicalSql = migration.CanonicalSql.Replace(SqlMigrationExecutionBatches.Marker, "", StringComparison.Ordinal)
        }));
    }

    [Fact]
    public void Migration070RequiresBothImmutableTriggerBatchesInOrder()
    {
        var migration = SqlMigrationCatalog.Load().Migrations.Single(m => m.MigrationId == 70);
        var parts = SqlMigrationExecutionBatches.For(migration);
        Assert.Equal(3, parts.Length);
        Assert.StartsWith("CREATE TRIGGER dbo.TR_HVR_Immutable", parts[1]);
        Assert.StartsWith("CREATE TRIGGER dbo.TR_HVT_Immutable", parts[2]);
        Assert.Throws<InvalidDataException>(() => SqlMigrationExecutionBatches.For(migration with { Name = "Other" }));
        Assert.Throws<InvalidDataException>(() => SqlMigrationExecutionBatches.For(migration with
        {
            CanonicalSql = migration.CanonicalSql.Replace(SqlMigrationExecutionBatches.Marker, "", StringComparison.Ordinal)
        }));
    }

    [Fact]
    public void LoadExistingResourcesMatchesFrozenCanonicalChecksumsThroughMigration007()
    {
        var catalog = SqlMigrationCatalog.Load();

        Assert.Collection(
            catalog.Migrations.Take(7),
            migration => Assert.Equal("E1C14282B7A246BBD9D5734370498695721D3F0A78D60F74531E35D5FEDC9057", migration.Sha256Checksum),
            migration => Assert.Equal("F8DA0AFF348E3ED8964D5ED03042581A55D7C94898AAC739B81E60CA7F5E5113", migration.Sha256Checksum),
            migration => Assert.Equal("98A9635782C4D822441269ECEE8E13BBCDC5A61C07B64608F81A0107133535C6", migration.Sha256Checksum),
            migration => Assert.Equal("786CDD68F66E222A4E4EFB8220595E46390A0F81880D0D45A54FA22DD7A498D5", migration.Sha256Checksum),
            migration => Assert.Equal("53F337BB5B3294D331AB6E363C7301A88D0A4CD090762151CFD1508405DEDFC7", migration.Sha256Checksum),
            migration => Assert.Equal("DDFD8C6CC1FADE9D7486EB5D3D915881A2538E2724A6B57EDA7E6D7C16EB6EEE", migration.Sha256Checksum),
            migration => Assert.Equal("5844FDD5B3866755BB5F2A36738DCFC13064D358F0C16D4CCAC3FE5B95EC00FD", migration.Sha256Checksum));
    }

    [Fact]
    public void LoadEachDescriptorHashesExactCanonicalExecutionBytes()
    {
        var catalog = SqlMigrationCatalog.Load();

        foreach (var migration in catalog.Migrations)
        {
            var bytesFromText = Encoding.UTF8.GetBytes(migration.CanonicalSql);
            Assert.Equal(bytesFromText, migration.CanonicalBytes.ToArray());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytesFromText)), migration.Sha256Checksum);
        }
    }

    [Fact]
    public void DescriptorCanonicalBytesCannotBeChangedThroughCallerOwnedCopy()
    {
        var migration = SqlMigrationCatalog.Load().Migrations[0];
        var originalFirstByte = migration.CanonicalBytes[0];
        var callerOwnedCopy = migration.CanonicalBytes.ToArray();

        callerOwnedCopy[0] ^= 0xFF;

        Assert.Equal(originalFirstByte, migration.CanonicalBytes[0]);
        Assert.NotEqual(callerOwnedCopy[0], migration.CanonicalBytes[0]);
        Assert.Equal(
            migration.Sha256Checksum,
            Convert.ToHexString(SHA256.HashData(migration.CanonicalBytes.AsSpan())));
    }

    [Theory]
    [InlineData("FactoryConnect.Persistence.SqlServer.Sql.01_Bad.sql")]
    [InlineData("FactoryConnect.Persistence.SqlServer.Sql.0001_Bad.sql")]
    [InlineData("FactoryConnect.Persistence.SqlServer.Sql.A01_Bad.sql")]
    [InlineData("FactoryConnect.Persistence.SqlServer.Sql.001_.sql")]
    [InlineData("FactoryConnect.Persistence.SqlServer.Sql.001_Bad.Name.sql")]
    [InlineData("FactoryConnect.Persistence.SqlServer.Other.001_Name.sql")]
    [InlineData("FactoryConnect.Persistence.SqlServer.Sql.001_Name.SQL")]
    public void ParseResourceIdentityInvalidGrammarThrows(string resourceName)
    {
        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.ParseResourceIdentity(resourceName));
    }

    [Fact]
    public void ParseResourceIdentityValidGrammarReturnsIdentity()
    {
        var identity = SqlMigrationCatalog.ParseResourceIdentity(
            "FactoryConnect.Persistence.SqlServer.Sql.017_Add-Reporting_Index.sql");

        Assert.Equal(17, identity.MigrationId);
        Assert.Equal("Add-Reporting_Index", identity.Name);
    }

    [Theory]
    [InlineData("SELECT 1;\r\nSELECT 2;\r\n")]
    [InlineData("SELECT 1;\rSELECT 2;\r")]
    public void CanonicalizeNewlinesNormalizesToLfAndPreservesFinalNewline(string source)
    {
        var canonical = SqlMigrationCanonicalizer.Canonicalize(Encoding.UTF8.GetBytes(source));

        Assert.Equal("SELECT 1;\nSELECT 2;\n", canonical.Text);
        Assert.Equal(Encoding.UTF8.GetBytes(canonical.Text), canonical.Bytes.ToArray());
    }

    [Fact]
    public void CanonicalizeNoFinalNewlineDoesNotAddOne()
    {
        var canonical = SqlMigrationCanonicalizer.Canonicalize(Encoding.UTF8.GetBytes("SELECT 1;\r\nSELECT 2;"));

        Assert.Equal("SELECT 1;\nSELECT 2;", canonical.Text);
    }

    [Fact]
    public void CanonicalizeOneLeadingBomRemovesOnlyLeadingBom()
    {
        var payload = Encoding.UTF8.GetBytes("\uFEFFSELECT N'\uFEFF';");
        var source = new byte[payload.Length + 3];
        source[0] = 0xEF;
        source[1] = 0xBB;
        source[2] = 0xBF;
        payload.CopyTo(source, 3);

        var canonical = SqlMigrationCanonicalizer.Canonicalize(source);

        Assert.Equal("\uFEFFSELECT N'\uFEFF';", canonical.Text);
        Assert.Equal(0xEF, canonical.Bytes[0]);
        Assert.Equal(0xBB, canonical.Bytes[1]);
        Assert.Equal(0xBF, canonical.Bytes[2]);
    }

    [Fact]
    public void CanonicalizeInvalidUtf8Throws()
    {
        Assert.Throws<DecoderFallbackException>(() =>
            SqlMigrationCanonicalizer.Canonicalize(new byte[] { 0xC3, 0x28 }));
    }

    [Theory]
    [InlineData("GO")]
    [InlineData("  go")]
    [InlineData("GO 2")]
    [InlineData("GO -- comment")]
    [InlineData("GO;")]
    [InlineData("GO 2;")]
    public void ValidateExecutableGoThrows(string sql)
    {
        Assert.Throws<InvalidOperationException>(() =>
            SqlMigrationLexicalPolicy.Validate(sql, SqlMigrationTransactionPolicy.EngineOwned));
    }

    [Theory]
    [InlineData("SELECT GO FROM Example;")]
    [InlineData("SELECT [GO];")]
    [InlineData("SELECT 'GO';")]
    [InlineData("SELECT \"GO\";")]
    [InlineData("-- GO")]
    [InlineData("/* GO */")]
    [InlineData("SELECT 'it''s GO';")]
    [InlineData("SELECT \"a\"\"GO\";")]
    [InlineData("SELECT [a]]GO];")]
    [InlineData("/* outer /* GO */ still comment */ SELECT 1;")]
    public void ValidateGoInNonDirectiveContextIsAllowed(string sql)
    {
        SqlMigrationLexicalPolicy.Validate(sql, SqlMigrationTransactionPolicy.EngineOwned);
    }

    [Theory]
    [InlineData("'unterminated")]
    [InlineData("\"unterminated")]
    [InlineData("[unterminated")]
    [InlineData("/* unterminated")]
    public void ValidateUnterminatedLexicalRegionThrows(string sql)
    {
        Assert.Throws<InvalidOperationException>(() =>
            SqlMigrationLexicalPolicy.Validate(sql, SqlMigrationTransactionPolicy.EngineOwned));
    }

    [Fact]
    public void ValidateLineCommentAtEofIsAllowed()
    {
        SqlMigrationLexicalPolicy.Validate("SELECT 1; -- comment", SqlMigrationTransactionPolicy.EngineOwned);
    }

    [Theory]
    [InlineData("BEGIN TRANSACTION;")]
    [InlineData("begin tran;")]
    [InlineData("BEGIN\nTRANSACTION;")]
    [InlineData("BEGIN /* comment */ TRAN;")]
    [InlineData("COMMIT;")]
    [InlineData("COMMIT TRAN;")]
    [InlineData("COMMIT TRANSACTION;")]
    [InlineData("ROLLBACK;")]
    [InlineData("ROLLBACK TRAN;")]
    [InlineData("ROLLBACK TRANSACTION;")]
    [InlineData("SAVE TRAN savepoint;")]
    [InlineData("SAVE /* comment */ TRANSACTION savepoint;")]
    public void ValidateTransactionControlForEngineOwnedMigrationThrows(string sql)
    {
        Assert.Throws<InvalidOperationException>(() =>
            SqlMigrationLexicalPolicy.Validate(sql, SqlMigrationTransactionPolicy.EngineOwned));
    }

    [Theory]
    [InlineData("SELECT 'BEGIN TRANSACTION';")]
    [InlineData("SELECT [COMMIT];")]
    [InlineData("SELECT \"ROLLBACK\";")]
    [InlineData("-- SAVE TRAN\nSELECT 1;")]
    [InlineData("/* BEGIN TRAN */ SELECT 1;")]
    public void ValidateTransactionWordsInNonExecutableRegionsAreAllowed(string sql)
    {
        SqlMigrationLexicalPolicy.Validate(sql, SqlMigrationTransactionPolicy.EngineOwned);
    }

    [Fact]
    public void ValidateLegacyMigration003PolicyAllowsEmbeddedTransactionControl()
    {
        SqlMigrationLexicalPolicy.Validate(
            "BEGIN TRANSACTION; UPDATE Example SET Value = 1; COMMIT TRANSACTION;",
            SqlMigrationTransactionPolicy.LegacyMigration003Embedded);
    }

    [Fact]
    public void CreateWithZeroDescriptorsThrows()
    {
        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.Create(Array.Empty<SqlMigrationDescriptor>()));
    }

    [Fact]
    public void CreateWithDuplicateMigrationIdThrows()
    {
        var descriptors = CreateValidDescriptors().Add(CreateDescriptor(2, "OtherMigration"));

        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.Create(descriptors));
    }

    [Fact]
    public void CreateWithDuplicateMigrationNameThrows()
    {
        var descriptors = CreateValidDescriptors().Add(CreateDescriptor(7, "DurableMetricAggregation"));

        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.Create(descriptors));
    }

    [Fact]
    public void CreateWithDuplicateResourceThrows()
    {
        var duplicateResource = CreateDescriptor(7, "OtherMigration") with
        {
            ResourceName = $"{SqlMigrationCatalog.ResourcePrefix}005_OperationalMetricReportingPersistence.sql"
        };
        var descriptors = CreateValidDescriptors().Add(duplicateResource);

        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.Create(descriptors));
    }

    [Fact]
    public void CreateWithoutMigration003Throws()
    {
        var descriptors = CreateValidDescriptors().Where(static descriptor => descriptor.MigrationId != 3);

        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.Create(descriptors));
    }

    [Fact]
    public void CreateWithIncorrectMigration003NameThrows()
    {
        var descriptors = CreateValidDescriptors()
            .Select(static descriptor => descriptor.MigrationId == 3
                ? descriptor with
                {
                    Name = "IncorrectMigration003",
                    ResourceName = $"{SqlMigrationCatalog.ResourcePrefix}003_IncorrectMigration003.sql"
                }
                : descriptor);

        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.Create(descriptors));
    }

    [Fact]
    public void CreateWithLegacyPolicyOnNon003MigrationThrows()
    {
        var descriptors = CreateValidDescriptors()
            .Select(static descriptor => descriptor.MigrationId == 4
                ? descriptor with { TransactionPolicy = SqlMigrationTransactionPolicy.LegacyMigration003Embedded }
                : descriptor);

        Assert.Throws<InvalidOperationException>(() => SqlMigrationCatalog.Create(descriptors));
    }

    [Fact]
    public void CreateOrdersShuffledDescriptorsDeterministically()
    {
        var valid = CreateValidDescriptors();
        var shuffled = new[] { valid[5], valid[4], valid[3], valid[1], valid[2], valid[0] };

        var catalog = SqlMigrationCatalog.Create(shuffled);

        Assert.Equal(ExpectedMigrationIds, catalog.Migrations.Select(static migration => migration.MigrationId));
    }

    private static ImmutableArray<SqlMigrationDescriptor> CreateValidDescriptors() =>
        ImmutableArray.Create(
            CreateDescriptor(1, "InitialObservationIngestion"),
            CreateDescriptor(2, "DurableMetricAggregation"),
            CreateDescriptor(3, "BindMetricInputFactMachine", SqlMigrationTransactionPolicy.LegacyMigration003Embedded),
            CreateDescriptor(4, "ProductionContextMetricInputHandoff"),
            CreateDescriptor(5, "OperationalMetricReportingPersistence"),
            CreateDescriptor(6, "CorrectOperationalMetricProjectionManifestParent"));

    private static SqlMigrationDescriptor CreateDescriptor(
        int id,
        string name,
        SqlMigrationTransactionPolicy policy = SqlMigrationTransactionPolicy.EngineOwned)
    {
        var canonical = SqlMigrationCanonicalizer.Canonicalize(Encoding.UTF8.GetBytes($"SELECT {id};"));
        return new SqlMigrationDescriptor(
            id,
            name,
            $"{SqlMigrationCatalog.ResourcePrefix}{id:000}_{name}.sql",
            policy,
            canonical.Text,
            canonical.Bytes,
            canonical.Sha256Checksum);
    }

    private static void AssertMigration(
        SqlMigrationDescriptor migration,
        int id,
        string name,
        SqlMigrationTransactionPolicy policy)
    {
        Assert.Equal(id, migration.MigrationId);
        Assert.Equal(name, migration.Name);
        Assert.Equal($"{SqlMigrationCatalog.ResourcePrefix}{id:000}_{name}.sql", migration.ResourceName);
        Assert.Equal(policy, migration.TransactionPolicy);
        Assert.False(string.IsNullOrEmpty(migration.CanonicalSql));
        Assert.False(migration.CanonicalBytes.IsDefaultOrEmpty);
        Assert.Equal(64, migration.Sha256Checksum.Length);
    }
}
