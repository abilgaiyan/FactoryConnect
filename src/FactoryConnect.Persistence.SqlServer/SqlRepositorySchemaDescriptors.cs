using System.Collections.Immutable;

namespace FactoryConnect.Persistence.SqlServer;

internal static class SqlRepositorySchemaDescriptors
{
    private const string BinaryCollation = "Latin1_General_100_BIN2";

    public static SqlSchemaDescriptor LegacyPost004 { get; } = CreatePost004();

    public static SqlSchemaDescriptor Post005 { get; } =
        SqlRepositoryPost005SchemaDescriptor.Create(LegacyPost004);

    public static SqlSchemaDescriptor Post006 { get; } =
        SqlRepositoryPost006SchemaDescriptor.Create(Post005);

    public static SqlSchemaDescriptor Post007 { get; } =
        SqlRepositoryPost007SchemaDescriptor.Create(Post006);

    public static SqlSchemaDescriptor Post008 { get; } =
        SqlRepositoryPost008SchemaDescriptor.Create(Post007);

    public static SqlSchemaDescriptor Post009 { get; } =
        SqlRepositoryPost009SchemaDescriptor.Create(Post008);

    public static SqlSchemaDescriptor Post010 { get; } =
        SqlRepositoryPost010SchemaDescriptor.Create(Post009);

    public static SqlSchemaDescriptor Post011 { get; } =
        SqlRepositoryPost011SchemaDescriptor.Create(Post010);

    public static SqlSchemaDescriptor Post012 { get; } =
        SqlRepositoryPost012SchemaDescriptor.Create(Post011);

    public static SqlSchemaDescriptor Post013 { get; } =
        SqlRepositoryPost013SchemaDescriptor.Create(Post012);

    public static SqlSchemaDescriptor Post014 { get; } =
        SqlRepositoryPost014SchemaDescriptor.Create(Post013);

    public static SqlSchemaDescriptor Post015 { get; } =
        SqlRepositoryPost015SchemaDescriptor.Create(Post014);

    public static SqlSchemaDescriptor Post016 { get; } = SqlRepositoryPost016SchemaDescriptor.Create(Post015);

    public static SqlSchemaDescriptor Post017 { get; } = SqlRepositoryPost017SchemaDescriptor.Create(Post016);

    public static SqlSchemaDescriptor Post018 { get; } = SqlRepositoryPost018SchemaDescriptor.Create(Post017);

    public static SqlSchemaDescriptor Post019 { get; } = SqlRepositoryPost019SchemaDescriptor.Create(Post018);

    public static SqlSchemaDescriptor Post020 { get; } = SqlRepositoryPost020SchemaDescriptor.Create(Post019);

    public static SqlSchemaDescriptor Post021 { get; } = SqlRepositoryPost021SchemaDescriptor.Create(Post020);

    public static SqlSchemaDescriptor Post022 { get; } = SqlRepositoryPost022SchemaDescriptor.Create(Post021);

    public static SqlSchemaDescriptor Post023 { get; } = SqlRepositoryPost023SchemaDescriptor.Create(Post022);

    public static SqlSchemaDescriptor Post024 { get; } = SqlRepositoryPost024SchemaDescriptor.Create(Post023);

    public static SqlSchemaDescriptor Post025 { get; } = SqlRepositoryPost025SchemaDescriptor.Create(Post024);

    public static SqlSchemaDescriptor Post026 { get; } = SqlRepositoryPost026SchemaDescriptor.Create(Post025);

    public static SqlSchemaDescriptor Post027 { get; } = SqlRepositoryPost027SchemaDescriptor.Create(Post026);

    public static SqlSchemaDescriptor Post028 { get; } = SqlRepositoryPost028SchemaDescriptor.Create(Post027);

    public static SqlSchemaDescriptor Post030 { get; } = SqlRepositoryPost030SchemaDescriptor.Create(Post028);

    public static SqlSchemaDescriptor Post031 { get; } = SqlRepositoryPost031SchemaDescriptor.Create(Post030);

    public static SqlSchemaDescriptor Post040 { get; } = SqlRepositoryPost040SchemaDescriptor.Create(Post031);

    public static SqlSchemaDescriptor Post041 { get; } = new(
        Post040.Tables.Select(table => table.Name == new SqlObjectName("dbo", "MachineObservation")
            ? table with { Indexes = [.. table.Indexes,
                Index("IX_MachineObservation_CncEvidence",
                    ["MachineId", "StreamKeyBinary", "Address", "ObservedAt", "Position"],
                    ["InstanceId", "Quality"])] }
            : table).ToImmutableArray());

    private static SqlSchemaDescriptor Post062 { get; } = new([.. Post041.Tables.Select(table =>
        table.Name == new SqlObjectName("dbo", "MachineObservation")
            ? table with { Indexes = [.. table.Indexes,
                Index("IX_MachineObservation_CounterPeriod",
                    ["MachineId", "StreamKeyBinary", "ObservedAt", "Position"],
                    ["Source", "Address"])] }
            : table), LocalUser(), PartMaster(), OperationMaster(), SupervisorCycleReview(), SupervisorCycleDefaultSnapshot(), SupervisorCompletionEvidence(), AdministrationRole(), AdministrationPermission(), AdministrationRolePermission(), AdministrationUserRole(), AdministrationAudit(), AdministrationUserMachine(), OrganizationCompany(), OrganizationSite(), OrganizationDepartment(), OrganizationProductionLine(), OrganizationMachine(), OrganizationAudit(), AdministrationMachineAudit(), PlanningScheduleRevision()]);

    private static SqlSchemaDescriptor Post063 { get; } = new(
        Post062.Tables.Select(table => (table.Name == new SqlObjectName("dbo", "OperationalMetricProjection") || table.Name == new SqlObjectName("dbo", "OperationalMetricPublicationResultArchive"))
            ? table with { CheckConstraints = [.. table.CheckConstraints.Select(check => check.Name switch
                {
                    "CK_OMP_FormatPolicy" => check with { CanonicalDefinition = check.CanonicalDefinition.Replace("([ReasonCode]=(5)", "([ReasonCode]=(7) OR [ReasonCode]=(5)", StringComparison.Ordinal) },
                    "CK_OperationalMetricProjection_ReasonCode" => check with { CanonicalDefinition = check.CanonicalDefinition.Replace("([ReasonCode]=(6)", "([ReasonCode]=(7) OR [ReasonCode]=(6)", StringComparison.Ordinal) },
                    "CK_OperationalMetricProjection_StatusShape" => check with { CanonicalDefinition = "([Status]=(0) AND [MetricValue] IS NOT NULL AND datalength([MetricValue])>(0) AND [ReasonCode] IS NULL AND [ReasonOperandName] IS NULL OR ([Status]=(2) OR [Status]=(1)) AND [MetricValue] IS NULL AND [ReasonCode] IS NOT NULL AND ([ReasonCode]=(7) OR [ReasonCode]=(6) OR [ReasonCode]=(5) OR [ReasonCode]=(4) OR [ReasonCode]=(3) OR [ReasonCode]=(2) OR [ReasonCode]=(1) OR [ReasonCode]=(0)) AND ([ReasonOperandName] IS NULL OR datalength([ReasonOperandName])>(0)) AND ([ReasonCode]<>(7) OR [Status]=(1) AND [MetricKey]=N'oee' AND [ReasonOperandName] IS NULL))" },
                    "CK_OMPRA_StatusReason" => check with { CanonicalDefinition = check.CanonicalDefinition.Replace("([ReasonCode]=(6)", "([ReasonCode]=(7) OR [ReasonCode]=(6)", StringComparison.Ordinal) },
                    _ => check
                })] }
            : table).ToImmutableArray());

    private static SqlSchemaDescriptor Post068 { get; } = new([.. Post063.Tables, AdministrationUserAudit(), SupervisorPublicationReplacement(), SupervisorReplacementPreparation(), OperationalMetricVerificationAttempt()]);

    private static SqlSchemaDescriptor Post069 { get; } = new(
        Post068.Tables.Select(table => table.Name == new SqlObjectName("dbo", "OperationalMetricPublicationResultArchive")
            ? table with { Indexes = [.. table.Indexes,
                Index("IX_OMPRA_VerificationDiscovery",
                    ["OperationalMetricProjectionProcessorRowId", "SourceRevisionPosition", "ResultId"], [])] }
            : table).ToImmutableArray());

    public static SqlSchemaDescriptor Current { get; } = new(
        [.. Post069.Tables, HistoricalVerificationRequest(), HistoricalVerificationTarget(),
            HistoricalVerificationLifecycle(), HistoricalVerificationRequestAttempt()]);

    private static SqlTableDescriptor HistoricalVerificationRequestAttempt() => new(
        new SqlObjectName("dbo", "HistoricalVerificationRequestAttempt"),
        [Column("RequestId", "uniqueidentifier"), Column("ResultId", "binary", 32),
            Column("ClaimNumber", "int"), Column("AttemptId", "uniqueidentifier")],
        PrimaryKey("PK_HVRA", "RequestId", "ResultId", "ClaimNumber"), [Unique("UQ_HVRA_Attempt", "AttemptId")],
        [ForeignKey("FK_HVRA_Target", ["RequestId", "ResultId"], "HistoricalVerificationTarget", ["RequestId", "ResultId"]),
            ForeignKey("FK_HVRA_Claim", ["RequestId", "ClaimNumber"], "HistoricalVerificationLifecycle", ["RequestId", "EventNumber"]),
            ForeignKey("FK_HVRA_Attempt", ["AttemptId"], "OperationalMetricVerificationAttempt", ["AttemptId"])],
        [], [],
        [new SqlTriggerDescriptor("TR_HVRA_Immutable", """
            CREATE TRIGGER dbo.TR_HVRA_Immutable
            ON dbo.HistoricalVerificationRequestAttempt
            AFTER INSERT, UPDATE, DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51025, 'Verification request attempt links are immutable.', 1;
                IF EXISTS (
                    SELECT 1 FROM inserted i
                    JOIN dbo.HistoricalVerificationRequest h ON h.RequestId=i.RequestId
                    JOIN dbo.HistoricalVerificationLifecycle c ON c.RequestId=i.RequestId AND c.EventNumber=i.ClaimNumber
                    JOIN dbo.OperationalMetricVerificationAttempt a ON a.AttemptId=i.AttemptId
                    WHERE c.ExecutionState<>1 OR a.ResultId<>i.ResultId
                       OR a.VerificationContractKey<>h.VerificationContractKey
                       OR DATALENGTH(a.VerificationContractKey)<>DATALENGTH(h.VerificationContractKey))
                    THROW 51026, 'Verification request attempt identity mismatch.', 1;
            END;
            """, true, false, false)]);

    private static SqlTableDescriptor HistoricalVerificationLifecycle() => new(
        new SqlObjectName("dbo", "HistoricalVerificationLifecycle"),
        [Column("RequestId", "uniqueidentifier"), Column("EventNumber", "int"),
            Column("ExecutionState", "tinyint"), DateTimeOffset("RecordedAtUtc", 7),
            Column("CancellationUserId", "uniqueidentifier", isNullable: true)],
        PrimaryKey("PK_HVL", "RequestId", "EventNumber"), [],
        [ForeignKey("FK_HVL_Request", ["RequestId"], "HistoricalVerificationRequest", ["RequestId"]),
            ForeignKey("FK_HVL_User", ["CancellationUserId"], "LocalUser", ["UserId"])],
        [Check("CK_HVL_Number", "([EventNumber]>(0))"),
            Check("CK_HVL_State", "([ExecutionState]=(5) OR [ExecutionState]=(4) OR [ExecutionState]=(3) OR [ExecutionState]=(2) OR [ExecutionState]=(1))"),
            Check("CK_HVL_Time", "(datepart(tzoffset,[RecordedAtUtc])=(0))")], [],
        [new SqlTriggerDescriptor("TR_HVL_Immutable", """
            CREATE TRIGGER dbo.TR_HVL_Immutable
            ON dbo.HistoricalVerificationLifecycle
            AFTER UPDATE, DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51024, 'Verification lifecycle events cannot be updated or deleted.', 1;
            END;
            """, true, false, false)]);

    private static SqlTableDescriptor HistoricalVerificationRequest() => new(
        new SqlObjectName("dbo", "HistoricalVerificationRequest"),
        [Column("RequestId", "uniqueidentifier"), Column("RequestedByUserId", "uniqueidentifier"),
            DateTimeOffset("RequestedAtUtc", 7), Column("RequestMode", "tinyint"),
            Column("VerificationContractKey", "varbinary", 512), Column("TargetCount", "int")],
        PrimaryKey("PK_HVR", "RequestId"), [Unique("UQ_HVR_Count", "RequestId", "TargetCount")],
        [ForeignKey("FK_HVR_User", ["RequestedByUserId"], "LocalUser", ["UserId"])],
        [Check("CK_HVR_Id", "([RequestId]<>'00000000-0000-0000-0000-000000000000')"),
            Check("CK_HVR_Time", "(datepart(tzoffset,[RequestedAtUtc])=(0))"),
            Check("CK_HVR_Mode", "([RequestMode]=(2) OR [RequestMode]=(1))"),
            Check("CK_HVR_Contract", "(datalength([VerificationContractKey])>=(2) AND datalength([VerificationContractKey])<=(512) AND datalength([VerificationContractKey])%(2)=(0))"),
            Check("CK_HVR_Count", "([TargetCount]>(0))")], [],
        [new SqlTriggerDescriptor("TR_HVR_Immutable", """
            CREATE TRIGGER dbo.TR_HVR_Immutable
            ON dbo.HistoricalVerificationRequest
            AFTER UPDATE, DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51022, 'Verification requests cannot be updated or deleted.', 1;
            END;
            """, true, false, false)]);

    private static SqlTableDescriptor HistoricalVerificationTarget() => new(
        new SqlObjectName("dbo", "HistoricalVerificationTarget"),
        [Column("RequestId", "uniqueidentifier"), Column("TargetCount", "int"), Column("TargetOrdinal", "int"),
            Column("BatchOrdinal", "int"), Column("ResultId", "binary", 32)],
        PrimaryKey("PK_HVT", "RequestId", "TargetOrdinal"), [Unique("UQ_HVT_Result", "RequestId", "ResultId")],
        [ForeignKey("FK_HVT_Request", ["RequestId", "TargetCount"], "HistoricalVerificationRequest", ["RequestId", "TargetCount"]),
            ForeignKey("FK_HVT_Result", ["ResultId"], "OperationalMetricPublicationResultArchive", ["ResultId"])],
        [Check("CK_HVT_Target", "([TargetOrdinal]>=(0) AND [TargetOrdinal]<[TargetCount])"),
            Check("CK_HVT_Batch", "([BatchOrdinal]>=(0) AND [BatchOrdinal]<=[TargetOrdinal])")], [],
        [new SqlTriggerDescriptor("TR_HVT_Immutable", """
            CREATE TRIGGER dbo.TR_HVT_Immutable
            ON dbo.HistoricalVerificationTarget
            AFTER UPDATE, DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51023, 'Verification targets cannot be updated or deleted.', 1;
            END;
            """, true, false, false)]);

    private static SqlTableDescriptor OperationalMetricVerificationAttempt() => new(
        new SqlObjectName("dbo", "OperationalMetricVerificationAttempt"),
        [Column("AttemptId", "uniqueidentifier"), Column("ResultId", "binary", 32),
            Column("VerificationContractKey", "varbinary", 512), DateTimeOffset("StartedAtUtc", 7),
            DateTimeOffset("CompletedAtUtc", 7), Column("Outcome", "tinyint")],
        PrimaryKey("PK_OMVA", "AttemptId"), [],
        [ForeignKey("FK_OMVA_Result", ["ResultId"], "OperationalMetricPublicationResultArchive", ["ResultId"])],
        [Check("CK_OMVA_AttemptId", "([AttemptId]<>'00000000-0000-0000-0000-000000000000')"),
            Check("CK_OMVA_Contract", "(datalength([VerificationContractKey])>=(2) AND datalength([VerificationContractKey])<=(512) AND datalength([VerificationContractKey])%(2)=(0))"),
            Check("CK_OMVA_Outcome", "([Outcome]=(6) OR [Outcome]=(5) OR [Outcome]=(4) OR [Outcome]=(3) OR [Outcome]=(2) OR [Outcome]=(1))"),
            Check("CK_OMVA_Time", "(datepart(tzoffset,[StartedAtUtc])=(0) AND datepart(tzoffset,[CompletedAtUtc])=(0) AND [CompletedAtUtc]>=[StartedAtUtc])")],
        [Index("IX_OMVA_ResultContract", ["ResultId", "VerificationContractKey", "Outcome"], [])],
        [new SqlTriggerDescriptor("TR_OMVA_Immutable", """
            CREATE TRIGGER dbo.TR_OMVA_Immutable
            ON dbo.OperationalMetricVerificationAttempt
            AFTER UPDATE, DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                    THROW 51021, 'Completed verification attempts cannot be updated or deleted.', 1;
            END;
            """, true, false, false)]);

    private static SqlTableDescriptor SupervisorReplacementPreparation() => Table("SupervisorReplacementPreparation",
        columns: [Column("PreparationId", "uniqueidentifier"),
            Column("OriginalPublicationId", "uniqueidentifier"), Column("CandidateId", "uniqueidentifier"),
            Column("PreviousPreparationId", "uniqueidentifier", isNullable: true), Column("RevisionNumber", "int"),
            Column("MetricAggregationProcessorRowId", "bigint"), Decimal("AggregationPosition", 20, 0),
            Column("SiteId", "nvarchar", 256, collation: BinaryCollation),
            Column("OriginalGood", "bigint"), Column("OriginalRejected", "bigint"),
            Decimal("OriginalIdealCycleSeconds", 38, 12),
            Column("ReplacementGood", "bigint"), Column("ReplacementRejected", "bigint"),
            Decimal("ReplacementIdealCycleSeconds", 38, 12), Column("ReviewerUserId", "uniqueidentifier"),
            Column("ReviewReason", "nvarchar", 2000, collation: BinaryCollation), DateTimeOffset("ReviewedAtUtc", 7)],
        primaryKey: PrimaryKey("PK_SupervisorReplacementPreparation", "PreparationId"),
        uniques: [Unique("UQ_SRP_RootPreparation", "OriginalPublicationId", "PreparationId"),
            Unique("UQ_SRP_RootRevision", "OriginalPublicationId", "RevisionNumber"),
            Unique("UQ_SRP_Predecessor", "OriginalPublicationId", "PreviousPreparationId"),
            Unique("UQ_SRP_Candidate", "CandidateId")],
        foreignKeys: [ForeignKey("FK_SRP_Candidate", ["OriginalPublicationId", "CandidateId"],
                "SupervisorPublicationReplacement", ["OriginalPublicationId", "CandidateId"]),
            ForeignKey("FK_SRP_Predecessor", ["OriginalPublicationId", "PreviousPreparationId"],
                "SupervisorReplacementPreparation", ["OriginalPublicationId", "PreparationId"]),
            ForeignKey("FK_SRP_Cut", ["MetricAggregationProcessorRowId", "AggregationPosition"],
                "MetricAggregationRevision", ["MetricAggregationProcessorRowId", "Position"]),
            ForeignKey("FK_SRP_Reviewer", ["ReviewerUserId"], "LocalUser", ["UserId"])],
        checks: [Check("CK_SRP_Revision", "([RevisionNumber]>(0))"),
            Check("CK_SRP_OriginalQuantity", "([OriginalGood]>=(0) AND [OriginalRejected]>=(0) AND [OriginalGood]<=((2147483647)-[OriginalRejected]))"),
            Check("CK_SRP_ReplacementQuantity", "([ReplacementGood]>=(0) AND [ReplacementRejected]>=(0) AND [ReplacementGood]<=((2147483647)-[ReplacementRejected]))"),
            Check("CK_SRP_Cycles", "([OriginalIdealCycleSeconds]>(0) AND [ReplacementIdealCycleSeconds]>(0))"),
            Check("CK_SRP_Reason", "(len(ltrim(rtrim([ReviewReason])))>(0))"),
            Check("CK_SRP_Utc", "(datepart(tzoffset,[ReviewedAtUtc])=(0))")]);

    private static SqlTableDescriptor SupervisorPublicationReplacement() => Table("SupervisorPublicationReplacement",
        columns: [Column("CandidateId", "uniqueidentifier"),
            Column("OriginalPublicationId", "uniqueidentifier"),
            Column("PreviousCandidateId", "uniqueidentifier", isNullable: true),
            Column("RevisionNumber", "int"),
            Column("GoodQuantity", "bigint"),
            Column("RejectedQuantity", "bigint"),
            Decimal("IdealCycleSeconds", 38, 12),
            Column("ActorUserId", "uniqueidentifier"),
            Column("Reason", "nvarchar", 2000, collation: BinaryCollation),
            DateTimeOffset("RecordedAtUtc", 7)],
        primaryKey: PrimaryKey("PK_SupervisorPublicationReplacement", "CandidateId"),
        uniques: [Unique("UQ_SPR_RootCandidate", "OriginalPublicationId", "CandidateId"),
            Unique("UQ_SPR_RootRevision", "OriginalPublicationId", "RevisionNumber"),
            Unique("UQ_SPR_Predecessor", "OriginalPublicationId", "PreviousCandidateId")],
        foreignKeys: [ForeignKey("FK_SPR_Original", ["OriginalPublicationId"], "SupervisorAcceptedShiftProduction", ["PublicationId"]),
            ForeignKey("FK_SPR_Actor", ["ActorUserId"], "LocalUser", ["UserId"]),
            ForeignKey("FK_SPR_Predecessor", ["OriginalPublicationId", "PreviousCandidateId"],
                "SupervisorPublicationReplacement", ["OriginalPublicationId", "CandidateId"])],
        checks: [Check("CK_SPR_Revision", "([RevisionNumber]>(0))"),
            Check("CK_SPR_Quantity", "([GoodQuantity]>=(0) AND [RejectedQuantity]>=(0) AND [GoodQuantity]<=((2147483647)-[RejectedQuantity]))"),
            Check("CK_SPR_Cycle", "([IdealCycleSeconds]>(0))"),
            Check("CK_SPR_Reason", "(len(ltrim(rtrim([Reason])))>(0))"),
            Check("CK_SPR_Utc", "(datepart(tzoffset,[RecordedAtUtc])=(0))")]);

    private static SqlTableDescriptor AdministrationUserAudit() => Table("AdministrationUserAudit",
        columns: [IdentityBigInt("AuditId"),
            new("OccurredAtUtc", "datetime2", null, null, 7, false, null, null),
            Column("ActorUserId", "uniqueidentifier"),
            Column("TargetUserId", "uniqueidentifier"),
            Column("ActionCode", "nvarchar", 32, collation: BinaryCollation),
            Column("PreviousRole", "nvarchar", 32, isNullable: true, collation: BinaryCollation),
            Column("NewRole", "nvarchar", 32, isNullable: true, collation: BinaryCollation),
            Column("PreviousIsActive", "bit", isNullable: true),
            Column("NewIsActive", "bit", isNullable: true)],
        primaryKey: PrimaryKey("PK_AdministrationUserAudit", "AuditId"),
        foreignKeys: [ForeignKey("FK_AdministrationUserAudit_Actor", ["ActorUserId"], "LocalUser", ["UserId"]),
            ForeignKey("FK_AdministrationUserAudit_Target", ["TargetUserId"], "LocalUser", ["UserId"])],
        checks: [Check("CK_AdministrationUserAudit_Action", "([ActionCode]=N'UserCreated' AND [PreviousRole] IS NULL AND [PreviousIsActive] IS NULL AND [NewRole] IS NOT NULL AND [NewIsActive] IS NOT NULL OR [ActionCode]=N'AccessChanged' AND [PreviousRole] IS NOT NULL AND [PreviousIsActive] IS NOT NULL AND [NewRole] IS NOT NULL AND [NewIsActive] IS NOT NULL OR [ActionCode]=N'PasswordReset' AND [PreviousRole] IS NULL AND [PreviousIsActive] IS NULL AND [NewRole] IS NULL AND [NewIsActive] IS NULL)")],
        indexes: [DescendingAuditIndex("IX_AdministrationUserAudit_Target", ["TargetUserId", "AuditId"])]);

    private static SqlTableDescriptor PlanningScheduleRevision() => Table("PlanningScheduleRevision",
        columns: [Column("RevisionId", "uniqueidentifier"),
            Column("SiteId", "uniqueidentifier"),
            Column("EffectiveFrom", "date"),
            Column("RevisionNumber", "bigint"),
            ColumnMax("SchedulePayload", "nvarchar", collation: BinaryCollation),
            ColumnMax("RuntimeSnapshotPayload", "nvarchar", isNullable: true, collation: BinaryCollation),
            Column("CreatedByUserId", "uniqueidentifier"),
            Column("BootstrapSourceSha256", "binary", 32, isNullable: true),
            new("CreatedAtUtc", "datetime2", null, null, 7, false, null, null)],
        primaryKey: PrimaryKey("PK_PlanningScheduleRevision", "RevisionId"),
        uniques: [Unique("UQ_PlanningScheduleRevision_SiteNumber", "SiteId", "RevisionNumber")],
        checks: [Check("CK_PlanningScheduleRevision_Number", "([RevisionNumber]>(0))")],
        foreignKeys: [ForeignKey("FK_PlanningScheduleRevision_Site", ["SiteId"], "OrganizationSite", ["SiteId"]),
            ForeignKey("FK_PlanningScheduleRevision_User", ["CreatedByUserId"], "LocalUser", ["UserId"])],
        indexes: [Index("IX_PlanningScheduleRevision_SiteDate", ["SiteId", "EffectiveFrom", "RevisionNumber"], []),
            new SqlIndexDescriptor("UX_PlanningScheduleRevision_BootstrapSite", IsUnique: true, IsEnabled: true,
                new SqlIndexStructureDescriptor(IsClustered: false, KeyColumns: IndexColumns(["SiteId"]),
                    IncludedColumns: [], CanonicalFilterDefinition: "([BootstrapSourceSha256] IS NOT NULL)"))]);

    private static SqlTableDescriptor AdministrationRole() => Table("AdministrationRole",
        columns: [Column("RoleId", "uniqueidentifier"),
            Column("RoleName", "nvarchar", 64, collation: "Latin1_General_100_CI_AS"),
            Column("IsSystem", "bit"),
            Column("IsActive", "bit")],
        primaryKey: PrimaryKey("PK_AdministrationRole", "RoleId"),
        uniques: [Unique("UQ_AdministrationRole_Name", "RoleName")],
        checks: [Check("CK_AdministrationRole_Name", "(len(ltrim(rtrim([RoleName])))>(0))")]);

    private static SqlTableDescriptor AdministrationPermission() => Table("AdministrationPermission",
        columns: [Column("PermissionCode", "nvarchar", 64, collation: "Latin1_General_100_BIN2")],
        primaryKey: PrimaryKey("PK_AdministrationPermission", "PermissionCode"));

    private static SqlTableDescriptor AdministrationRolePermission() => Table("AdministrationRolePermission",
        columns: [Column("RoleId", "uniqueidentifier"),
            Column("PermissionCode", "nvarchar", 64, collation: "Latin1_General_100_BIN2")],
        primaryKey: PrimaryKey("PK_AdministrationRolePermission", "RoleId", "PermissionCode"),
        foreignKeys: [ForeignKey("FK_AdministrationRolePermission_RoleId", ["RoleId"], "AdministrationRole", ["RoleId"]), ForeignKey("FK_AdministrationRolePermission_PermissionCode", ["PermissionCode"], "AdministrationPermission", ["PermissionCode"])]);

    private static SqlTableDescriptor AdministrationUserRole() => Table("AdministrationUserRole",
        columns: [Column("UserId", "uniqueidentifier"),
            Column("RoleId", "uniqueidentifier")],
        primaryKey: PrimaryKey("PK_AdministrationUserRole", "UserId", "RoleId"),
        foreignKeys: [ForeignKey("FK_AdministrationUserRole_UserId", ["UserId"], "LocalUser", ["UserId"]), ForeignKey("FK_AdministrationUserRole_RoleId", ["RoleId"], "AdministrationRole", ["RoleId"])]);

    private static SqlTableDescriptor AdministrationAudit() => Table("AdministrationAudit",
        columns: [IdentityBigInt("AuditId"),
            new("OccurredAtUtc", "datetime2", null, null, 7, false, null, null),
            Column("ActorUserId", "uniqueidentifier"),
            Column("ActionCode", "nvarchar", 32, collation: "Latin1_General_100_BIN2"),
            Column("RoleId", "uniqueidentifier"),
            Column("TargetUserId", "uniqueidentifier", isNullable: true),
            Column("Details", "nvarchar", 512, collation: "Latin1_General_100_BIN2")],
        primaryKey: PrimaryKey("PK_AdministrationAudit", "AuditId"),
        foreignKeys: [ForeignKey("FK_AdministrationAudit_ActorUserId", ["ActorUserId"], "LocalUser", ["UserId"]), ForeignKey("FK_AdministrationAudit_RoleId", ["RoleId"], "AdministrationRole", ["RoleId"]), ForeignKey("FK_AdministrationAudit_TargetUserId", ["TargetUserId"], "LocalUser", ["UserId"])]);

    private static SqlTableDescriptor AdministrationUserMachine() => Table("AdministrationUserMachine",
        columns: [Column("UserId", "uniqueidentifier"),
            Column("MachineId", "uniqueidentifier"),
            Column("GrantedByUserId", "uniqueidentifier"),
            new("GrantedAtUtc", "datetime2", null, null, 7, false, null, null)],
        primaryKey: PrimaryKey("PK_AdministrationUserMachine", "UserId", "MachineId"),
        foreignKeys: [ForeignKey("FK_AdministrationUserMachine_UserId", ["UserId"], "LocalUser", ["UserId"]), ForeignKey("FK_AdministrationUserMachine_GrantedByUserId", ["GrantedByUserId"], "LocalUser", ["UserId"]), ForeignKey("FK_AdministrationUserMachine_OrganizationMachine", ["MachineId"], "OrganizationMachine", ["MachineId"])],
        checks: [Check("CK_AdministrationUserMachine_Machine", "([MachineId]<>'00000000-0000-0000-0000-000000000000')")],
        indexes: [Index("IX_AdministrationUserMachine_Machine", ["MachineId", "UserId"], [])]);

    private static SqlTableDescriptor OrganizationCompany() => Table("OrganizationCompany",
        columns: [Column("CompanyId", "uniqueidentifier"),
            Column("Code", "nvarchar", 64, collation: "Latin1_General_100_CI_AS"),
            Column("DisplayName", "nvarchar", 200, collation: "Latin1_General_100_BIN2"),
            Column("IsActive", "bit")],
        primaryKey: PrimaryKey("PK_OrganizationCompany", "CompanyId"),
        uniques: [Unique("UQ_OrganizationCompany_Code", "Code")],
        checks: [Check("CK_OrganizationCompany_Values", "(len(ltrim(rtrim([Code])))>(0) AND len(ltrim(rtrim([DisplayName])))>(0))")]);

    private static SqlTableDescriptor OrganizationSite() => Table("OrganizationSite",
        columns: [Column("SiteId", "uniqueidentifier"),
            Column("CompanyId", "uniqueidentifier"),
            Column("Code", "nvarchar", 64, collation: "Latin1_General_100_CI_AS"),
            Column("DisplayName", "nvarchar", 200, collation: "Latin1_General_100_BIN2"),
            Column("IsActive", "bit")],
        primaryKey: PrimaryKey("PK_OrganizationSite", "SiteId"),
        uniques: [Unique("UQ_OrganizationSite_Code", "CompanyId", "Code")],
        foreignKeys: [ForeignKey("FK_OrganizationSite_CompanyId", ["CompanyId"], "OrganizationCompany", ["CompanyId"])],
        checks: [Check("CK_OrganizationSite_Values", "(len(ltrim(rtrim([Code])))>(0) AND len(ltrim(rtrim([DisplayName])))>(0))")]);

    private static SqlTableDescriptor OrganizationDepartment() => Table("OrganizationDepartment",
        columns: [Column("DepartmentId", "uniqueidentifier"),
            Column("SiteId", "uniqueidentifier"),
            Column("Code", "nvarchar", 64, collation: "Latin1_General_100_CI_AS"),
            Column("DisplayName", "nvarchar", 200, collation: "Latin1_General_100_BIN2"),
            Column("IsActive", "bit")],
        primaryKey: PrimaryKey("PK_OrganizationDepartment", "DepartmentId"),
        uniques: [Unique("UQ_OrganizationDepartment_Code", "SiteId", "Code")],
        foreignKeys: [ForeignKey("FK_OrganizationDepartment_SiteId", ["SiteId"], "OrganizationSite", ["SiteId"])],
        checks: [Check("CK_OrganizationDepartment_Values", "(len(ltrim(rtrim([Code])))>(0) AND len(ltrim(rtrim([DisplayName])))>(0))")]);

    private static SqlTableDescriptor OrganizationProductionLine() => Table("OrganizationProductionLine",
        columns: [Column("ProductionLineId", "uniqueidentifier"),
            Column("DepartmentId", "uniqueidentifier"),
            Column("Code", "nvarchar", 64, collation: "Latin1_General_100_CI_AS"),
            Column("DisplayName", "nvarchar", 200, collation: "Latin1_General_100_BIN2"),
            Column("IsActive", "bit")],
        primaryKey: PrimaryKey("PK_OrganizationProductionLine", "ProductionLineId"),
        uniques: [Unique("UQ_OrganizationProductionLine_Code", "DepartmentId", "Code")],
        foreignKeys: [ForeignKey("FK_OrganizationProductionLine_DepartmentId", ["DepartmentId"], "OrganizationDepartment", ["DepartmentId"])],
        checks: [Check("CK_OrganizationProductionLine_Values", "(len(ltrim(rtrim([Code])))>(0) AND len(ltrim(rtrim([DisplayName])))>(0))")]);

    private static SqlTableDescriptor OrganizationMachine() => Table("OrganizationMachine",
        columns: [Column("MachineId", "uniqueidentifier"),
            Column("ProductionLineId", "uniqueidentifier"),
            Column("Code", "nvarchar", 64, collation: "Latin1_General_100_CI_AS"),
            Column("DisplayName", "nvarchar", 200, collation: "Latin1_General_100_BIN2"),
            Column("IsActive", "bit"),
            ColumnMax("AcquisitionMasterPayload", "nvarchar", isNullable: true, collation: BinaryCollation),
            Column("AcquisitionCommissionedByUserId", "uniqueidentifier", isNullable: true),
            new("AcquisitionCommissionedAtUtc", "datetime2", null, null, 7, true, null, null),
            ColumnMax("SignalMasterPayload", "nvarchar", isNullable: true, collation: BinaryCollation),
            Column("SignalCommissionedByUserId", "uniqueidentifier", isNullable: true),
            new("SignalCommissionedAtUtc", "datetime2", null, null, 7, true, null, null),
            ColumnMax("QuantityMasterPayload", "nvarchar", isNullable: true, collation: BinaryCollation),
            Column("QuantityCommissionedByUserId", "uniqueidentifier", isNullable: true),
            new("QuantityCommissionedAtUtc", "datetime2", null, null, 7, true, null, null),
            ColumnMax("CncCounterBindingPayload", "nvarchar", isNullable: true, collation: BinaryCollation),
            Column("CncCounterCommissionedByUserId", "uniqueidentifier", isNullable: true),
            new("CncCounterCommissionedAtUtc", "datetime2", null, null, 7, true, null, null),
            ColumnMax("ProductionContextPayload", "nvarchar", isNullable: true, collation: BinaryCollation),
            Column("ProductionContextCommissionedByUserId", "uniqueidentifier", isNullable: true),
            new("ProductionContextCommissionedAtUtc", "datetime2", null, null, 7, true, null, null)],
        primaryKey: PrimaryKey("PK_OrganizationMachine", "MachineId"),
        uniques: [Unique("UQ_OrganizationMachine_Code", "ProductionLineId", "Code")],
        foreignKeys: [ForeignKey("FK_OrganizationMachine_ProductionLineId", ["ProductionLineId"], "OrganizationProductionLine", ["ProductionLineId"]),
            ForeignKey("FK_OrganizationMachine_AcquisitionActor", ["AcquisitionCommissionedByUserId"], "LocalUser", ["UserId"]),
            ForeignKey("FK_OrganizationMachine_SignalActor", ["SignalCommissionedByUserId"], "LocalUser", ["UserId"]),
            ForeignKey("FK_OrganizationMachine_QuantityActor", ["QuantityCommissionedByUserId"], "LocalUser", ["UserId"]),
            ForeignKey("FK_OrganizationMachine_CncCounterActor", ["CncCounterCommissionedByUserId"], "LocalUser", ["UserId"]),
            ForeignKey("FK_OrganizationMachine_ContextActor", ["ProductionContextCommissionedByUserId"], "LocalUser", ["UserId"])],
        checks: [Check("CK_OrganizationMachine_Values", "([MachineId]<>'00000000-0000-0000-0000-000000000000' AND len(ltrim(rtrim([Code])))>(0) AND len(ltrim(rtrim([DisplayName])))>(0))")]);

    private static SqlTableDescriptor OrganizationAudit() => Table("OrganizationAudit",
        columns: [IdentityBigInt("AuditId"),
            new("OccurredAtUtc", "datetime2", null, null, 7, false, null, null),
            Column("ActorUserId", "uniqueidentifier"),
            Column("EntityType", "nvarchar", 32, collation: "Latin1_General_100_BIN2"),
            Column("EntityId", "uniqueidentifier"),
            Column("ActionCode", "nvarchar", 16, collation: "Latin1_General_100_BIN2"),
            Column("ParentId", "uniqueidentifier", isNullable: true),
            Column("Code", "nvarchar", 64, collation: "Latin1_General_100_BIN2"),
            Column("DisplayName", "nvarchar", 200, collation: "Latin1_General_100_BIN2"),
            Column("IsActive", "bit")],
        primaryKey: PrimaryKey("PK_OrganizationAudit", "AuditId"),
        foreignKeys: [ForeignKey("FK_OrganizationAudit_ActorUserId", ["ActorUserId"], "LocalUser", ["UserId"])],
        checks: [Check("CK_OrganizationAudit_Type", "([EntityType]=N'Machine' OR [EntityType]=N'ProductionLine' OR [EntityType]=N'Department' OR [EntityType]=N'Site' OR [EntityType]=N'Company')"), Check("CK_OrganizationAudit_Action", "([ActionCode]=N'Update' OR [ActionCode]=N'Create')")],
        indexes: [DescendingAuditIndex("IX_OrganizationAudit_Entity", ["EntityType", "EntityId", "AuditId"])]);

    private static SqlTableDescriptor AdministrationMachineAudit() => Table("AdministrationMachineAudit",
        columns: [IdentityBigInt("AuditId"),
            new("OccurredAtUtc", "datetime2", null, null, 7, false, null, null),
            Column("ActorUserId", "uniqueidentifier"),
            Column("TargetUserId", "uniqueidentifier"),
            Column("MachineId", "uniqueidentifier"),
            Column("IsAssigned", "bit")],
        primaryKey: PrimaryKey("PK_AdministrationMachineAudit", "AuditId"),
        foreignKeys: [ForeignKey("FK_AdministrationMachineAudit_ActorUserId", ["ActorUserId"], "LocalUser", ["UserId"]), ForeignKey("FK_AdministrationMachineAudit_TargetUserId", ["TargetUserId"], "LocalUser", ["UserId"]), ForeignKey("FK_AdministrationMachineAudit_MachineId", ["MachineId"], "OrganizationMachine", ["MachineId"])],
        indexes: [DescendingAuditIndex("IX_AdministrationMachineAudit_Target", ["TargetUserId", "AuditId"])]);
    private static SqlIndexDescriptor DescendingAuditIndex(string name, string[] keys) => new(
        name, false, true, new SqlIndexStructureDescriptor(false,
            keys.Select((key, index) => new SqlIndexColumnDescriptor(key,
                index == keys.Length - 1 ? SqlIndexColumnDirection.Descending : SqlIndexColumnDirection.Ascending,
                index + 1)).ToImmutableArray(), [], null));

    private static SqlTableDescriptor SupervisorCompletionEvidence() => Table(
        "SupervisorCompletionEvidence",
        columns:
        [
            Column("CompletionRevisionId", "uniqueidentifier"),
            Column("EntryId", "uniqueidentifier"),
            Column("EvidenceId", "uniqueidentifier"),
            Column("DecisionId", "uniqueidentifier"),
            Column("GoodQuantity", "bigint"),
            Column("RejectedQuantity", "bigint"),
            Decimal("IdealCycleSeconds", 38, 12)
        ],
        primaryKey: PrimaryKey("PK_SupervisorCompletionEvidence", "CompletionRevisionId"),
        foreignKeys: [ForeignKey("FK_SupervisorCompletionEvidence_Completion", ["CompletionRevisionId"], "SupervisorShiftCompletion", ["CompletionRevisionId"])],
        checks:
        [
            Check("CK_SupervisorCompletionEvidence_Quantity", "([GoodQuantity]>=(0) AND [RejectedQuantity]>=(0) AND [GoodQuantity]<=((9223372036854775807.)-[RejectedQuantity]))"),
            Check("CK_SupervisorCompletionEvidence_Cycle", "([IdealCycleSeconds]>(0))")
        ]);

    private static SqlTableDescriptor SupervisorCycleDefaultSnapshot() => Table(
        "SupervisorCycleDefaultSnapshot",
        columns:
        [
            Column("SnapshotId", "uniqueidentifier"),
            Column("MachineId", "uniqueidentifier"),
            Column("ShiftScheduleAssignmentId", "nvarchar", 200, collation: BinaryCollation),
            Column("ShiftId", "nvarchar", 200, collation: BinaryCollation),
            DateTimeOffset("ShiftStartsAtUtc", 7),
            DateTimeOffset("ShiftEndsAtUtc", 7),
            Column("ProductionOrder", "nvarchar", 200, collation: BinaryCollation) with { IsNullable = true },
            Column("PartNumber", "nvarchar", 200, collation: BinaryCollation),
            Column("Operation", "nvarchar", 200, collation: BinaryCollation) with { IsNullable = true },
            Decimal("PartSeconds", 18, 3),
            Decimal("OperationSeconds", 18, 3) with { IsNullable = true },
            DateTimeOffset("CapturedAtUtc", 7)
        ],
        primaryKey: PrimaryKey("PK_SupervisorCycleDefaultSnapshot", "SnapshotId"),
        checks:
        [
            Check("CK_SupervisorCycleDefaultSnapshot_Part", "([PartSeconds]>(0) AND [PartSeconds]<=(86400))"),
            Check("CK_SupervisorCycleDefaultSnapshot_Operation", "([OperationSeconds] IS NULL OR [Operation] IS NOT NULL AND [OperationSeconds]>(0) AND [OperationSeconds]<=(86400))"),
            Check("CK_SupervisorCycleDefaultSnapshot_Utc", "(datepart(tzoffset,[ShiftStartsAtUtc])=(0) AND datepart(tzoffset,[ShiftEndsAtUtc])=(0) AND datepart(tzoffset,[CapturedAtUtc])=(0))"),
            Check("CK_SupervisorCycleDefaultSnapshot_Interval", "([ShiftEndsAtUtc]>[ShiftStartsAtUtc])"),
            Check("CK_SupervisorCycleDefaultSnapshot_Keys", "(len(ltrim(rtrim([ShiftScheduleAssignmentId])))>(0) AND len(ltrim(rtrim([ShiftId])))>(0) AND len(ltrim(rtrim([PartNumber])))>(0))")
        ]);

    private static SqlTableDescriptor SupervisorCycleReview() => Table(
        "SupervisorCycleReview",
        columns:
        [
            Column("ReviewId", "uniqueidentifier"),
            Column("CycleRevisionId", "uniqueidentifier"),
            Column("IsAccepted", "bit"),
            Column("ReviewedBy", "nvarchar", 200, collation: BinaryCollation),
            DateTimeOffset("ReviewedAtUtc", 7)
        ],
        primaryKey: PrimaryKey("PK_SupervisorCycleReview", "ReviewId"),
        uniques: [Unique("UQ_SupervisorCycleReview_Revision", "CycleRevisionId")],
        foreignKeys: [ForeignKey("FK_SupervisorCycleReview_Revision", ["CycleRevisionId"], "SupervisorShiftIdealCycle", ["CycleRevisionId"])],
        checks:
        [
            Check("CK_SupervisorCycleReview_Actor", "(len(ltrim(rtrim([ReviewedBy])))>(0))"),
            Check("CK_SupervisorCycleReview_Utc", "(datepart(tzoffset,[ReviewedAtUtc])=(0))")
        ]);

    private static SqlTableDescriptor OperationMaster() => Table(
        "OperationMaster",
        columns:
        [
            Column("PartNumber", "nvarchar", 200, collation: BinaryCollation),
            Column("OperationCode", "nvarchar", 200, collation: BinaryCollation),
            Column("DisplayName", "nvarchar", 200, collation: BinaryCollation),
            Decimal("IdealCycleSeconds", 18, 3) with { IsNullable = true },
            Column("IsActive", "bit"),
            Column("UpdatedBy", "nvarchar", 200, collation: BinaryCollation),
            DateTimeOffset("UpdatedAtUtc", 7)
        ],
        primaryKey: PrimaryKey("PK_OperationMaster", "PartNumber", "OperationCode"),
        foreignKeys:
        [
            ForeignKey("FK_OperationMaster_PartMaster", ["PartNumber"], "PartMaster", ["PartNumber"])
        ],
        checks:
        [
            Check("CK_OperationMaster_Cycle", "([IdealCycleSeconds]>(0) AND [IdealCycleSeconds]<=(86400))"),
            Check("CK_OperationMaster_Required", "(len(ltrim(rtrim([OperationCode])))>(0) AND len(ltrim(rtrim([DisplayName])))>(0) AND len(ltrim(rtrim([UpdatedBy])))>(0))"),
            Check("CK_OperationMaster_Utc", "(datepart(tzoffset,[UpdatedAtUtc])=(0))")
        ]);

    private static SqlTableDescriptor PartMaster() => Table(
        "PartMaster",
        columns:
        [
            Column("PartNumber", "nvarchar", 200, collation: BinaryCollation),
            Column("DisplayName", "nvarchar", 200, collation: BinaryCollation),
            Column("Description", "nvarchar", 1000, isNullable: true, collation: BinaryCollation),
            Decimal("IdealCycleSeconds", 18, 3),
            Column("IsActive", "bit"),
            Column("UpdatedBy", "nvarchar", 200, collation: BinaryCollation),
            DateTimeOffset("UpdatedAtUtc", 7)
        ],
        primaryKey: PrimaryKey("PK_PartMaster", "PartNumber"),
        checks:
        [
            Check("CK_PartMaster_Cycle", "([IdealCycleSeconds]>(0) AND [IdealCycleSeconds]<=(86400))"),
            Check("CK_PartMaster_Required", "(len(ltrim(rtrim([PartNumber])))>(0) AND len(ltrim(rtrim([DisplayName])))>(0) AND len(ltrim(rtrim([UpdatedBy])))>(0))"),
            Check("CK_PartMaster_Utc", "(datepart(tzoffset,[UpdatedAtUtc])=(0))")
        ]);

    private static SqlTableDescriptor LocalUser() => Table(
        "LocalUser",
        columns:
        [
            Column("UserId", "uniqueidentifier"),
            Column("Username", "nvarchar", 64, collation: "Latin1_General_100_CI_AS"),
            Column("PasswordSalt", "varbinary", 32),
            Column("PasswordHash", "varbinary", 32),
            Column("Iterations", "int"),
            Column("RoleName", "nvarchar", 32, collation: BinaryCollation),
            Column("IsActive", "bit"),
            Column("SessionVersion", "uniqueidentifier"),
            Column("FailedAttempts", "int"),
            new("LockedUntilUtc", "datetime2", null, null, 7, true, null, null)
        ],
        primaryKey: PrimaryKey("PK_LocalUser", "UserId"),
        uniques: [Unique("UQ_LocalUser_Username", "Username")],
        checks:
        [
            Check("CK_LocalUser_Role", "([RoleName]=N'Manager' OR [RoleName]=N'Supervisor' OR [RoleName]=N'Administrator')"),
            Check("CK_LocalUser_Iterations", "([Iterations]>=(100000) AND [Iterations]<=(1000000))"),
            Check("CK_LocalUser_Credentials", "(datalength([PasswordSalt])=(32) AND datalength([PasswordHash])=(32))"),
            Check("CK_LocalUser_FailedAttempts", "([FailedAttempts]>=(0) AND [FailedAttempts]<=(4))")
        ]);

    private static SqlSchemaDescriptor CreatePost004() => new(
    [
        ObservationStreamCheckpoint(),
        MachineObservation(),
        MetricInputStream(),
        MetricInputFact(),
        MetricAggregationProcessor(),
        MetricAggregationCheckpoint(),
        MetricAggregationContribution(),
        ShiftMetricAggregate(),
        ProductionDayMetricAggregate(),
        ProductionContextProcessor(),
        ProductionContextCheckpoint(),
        ContextualizedActivityOutput(),
        ProductionTimeEligibilityOutput()
    ]);

    private static SqlTableDescriptor ObservationStreamCheckpoint() => Table(
        "ObservationStreamCheckpoint",
        columns:
        [
            Column("MachineId", "uniqueidentifier"),
            Column("StreamKeyBinary", "varbinary", 512),
            Column("StreamKey", "nvarchar", 256, collation: BinaryCollation),
            Decimal("InstanceId", 20, 0),
            Decimal("NextSequence", 20, 0)
        ],
        primaryKey: PrimaryKey("PK_ObservationStreamCheckpoint", "MachineId", "StreamKeyBinary"),
        checks:
        [
            Check("CK_ObservationStreamCheckpoint_InstanceId_UInt64", "([InstanceId]>=(0) AND [InstanceId]<=(18446744073709551615.))"),
            Check("CK_ObservationStreamCheckpoint_NextSequence_UInt64", "([NextSequence]>=(0) AND [NextSequence]<=(18446744073709551615.))")
        ]);

    private static SqlTableDescriptor MachineObservation() => Table(
        "MachineObservation",
        columns:
        [
            Column("MachineId", "uniqueidentifier"),
            Column("StreamKeyBinary", "varbinary", 512),
            Decimal("InstanceId", 20, 0),
            Decimal("Sequence", 20, 0),
            Column("Source", "nvarchar", 256, collation: BinaryCollation),
            Column("Address", "nvarchar", 512, collation: BinaryCollation),
            Column("SignalType", "tinyint"),
            ColumnMax("ObservationValue", "nvarchar", isNullable: true, collation: BinaryCollation),
            Column("Quality", "tinyint"),
            DateTimeOffset("ObservedAt", 7)
        ],
        primaryKey: PrimaryKey("PK_MachineObservation", "MachineId", "StreamKeyBinary", "InstanceId", "Sequence"),
        foreignKeys:
        [
            ForeignKey("FK_MachineObservation_ObservationStreamCheckpoint", ["MachineId", "StreamKeyBinary"], "ObservationStreamCheckpoint", ["MachineId", "StreamKeyBinary"])
        ],
        checks:
        [
            Check("CK_MachineObservation_InstanceId_UInt64", "([InstanceId]>=(0) AND [InstanceId]<=(18446744073709551615.))"),
            Check("CK_MachineObservation_Sequence_UInt64", "([Sequence]>=(0) AND [Sequence]<=(18446744073709551615.))"),
            Check("CK_MachineObservation_SignalType", "([SignalType]>=(0) AND [SignalType]<=(7))"),
            Check("CK_MachineObservation_Quality", "([Quality]>=(0) AND [Quality]<=(2))")
        ]);

    private static SqlTableDescriptor MetricInputStream() => Table(
        "MetricInputStream",
        columns:
        [
            IdentityBigInt("MetricInputStreamRowId"),
            Column("MachineId", "uniqueidentifier"),
            Column("StreamKeyBinary", "varbinary", 512),
            Column("StreamKey", "nvarchar", 256, collation: BinaryCollation)
        ],
        primaryKey: PrimaryKey("PK_MetricInputStream", "MetricInputStreamRowId"),
        uniques:
        [
            Unique("UQ_MetricInputStream_Identity", "MachineId", "StreamKeyBinary"),
            Unique("UQ_MetricInputStream_RowMachine", "MetricInputStreamRowId", "MachineId")
        ]);

    private static SqlTableDescriptor MetricInputFact() => Table(
        "MetricInputFact",
        columns:
        [
            IdentityBigInt("MetricInputFactRowId"),
            Column("MetricInputStreamRowId", "bigint"),
            Decimal("Position", 20, 0),
            Column("FactIdBinary", "varbinary", 512),
            Column("FactId", "nvarchar", 256, collation: BinaryCollation),
            Column("MetricInputKey", "nvarchar", 256, collation: BinaryCollation),
            Column("MetricValue", "nvarchar", 64, collation: BinaryCollation),
            Column("Unit", "nvarchar", 128, collation: BinaryCollation),
            DateTimeOffset("StartsAtUtc", 7),
            DateTimeOffset("EndsAtUtc", 7),
            Column("CompanyId", "nvarchar", 256, collation: BinaryCollation),
            Column("SiteId", "nvarchar", 256, collation: BinaryCollation),
            Column("ProductionLineId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("MachineId", "uniqueidentifier"),
            Column("ShiftId", "nvarchar", 256, collation: BinaryCollation),
            Column("ShiftScheduleAssignmentId", "nvarchar", 256, collation: BinaryCollation),
            Column("ProductionContextAssignmentId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("ProductionOrderId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("OperationId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("PartId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("OperatorId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("IsPlannedProductionTime", "bit", isNullable: true),
            Column("PlannedProductionScheduleAssignmentId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("SourceContextualizedActivityIntervalId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("SourceEligibilityIntervalId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("SourceQuantityEvidenceId", "nvarchar", 256, isNullable: true, collation: BinaryCollation),
            Column("OccurrenceSiteId", "nvarchar", 256, collation: BinaryCollation),
            Column("OccurrenceShiftScheduleAssignmentId", "nvarchar", 256, collation: BinaryCollation),
            Column("OccurrenceShiftId", "nvarchar", 256, collation: BinaryCollation),
            DateTimeOffset("OccurrenceStartsAtUtc", 7),
            DateTimeOffset("OccurrenceEndsAtUtc", 7),
            Column("ProductionDaySiteId", "nvarchar", 256, collation: BinaryCollation),
            Column("ProductionBusinessDate", "date")
        ],
        primaryKey: PrimaryKey("PK_MetricInputFact", "MetricInputFactRowId"),
        uniques:
        [
            Unique("UQ_MetricInputFact_StreamPosition", "MetricInputStreamRowId", "Position"),
            Unique("UQ_MetricInputFact_StreamFactIdentity", "MetricInputStreamRowId", "FactIdBinary"),
            Unique("UQ_MetricInputFact_StreamPositionRow", "MetricInputFactRowId", "MetricInputStreamRowId", "Position")
        ],
        foreignKeys:
        [
            ForeignKey("FK_MetricInputFact_StreamMachine", ["MetricInputStreamRowId", "MachineId"], "MetricInputStream", ["MetricInputStreamRowId", "MachineId"])
        ],
        checks:
        [
            Check("CK_MetricInputFact_Position_UInt64", "([Position]>=(1) AND [Position]<=(18446744073709551615.))"),
            Check("CK_MetricInputFact_Interval", "([EndsAtUtc]>=[StartsAtUtc])"),
            Check("CK_MetricInputFact_OccurrenceInterval", "([OccurrenceEndsAtUtc]>[OccurrenceStartsAtUtc])"),
            Check("CK_MetricInputFact_OwnershipContainment", "([StartsAtUtc]>=[OccurrenceStartsAtUtc] AND [EndsAtUtc]<=[OccurrenceEndsAtUtc])"),
            Check("CK_MetricInputFact_SiteOwnership", "([SiteId]=[OccurrenceSiteId] AND [SiteId]=[ProductionDaySiteId])"),
            Check("CK_MetricInputFact_ShiftOwnership", "([ShiftId]=[OccurrenceShiftId])"),
            Check("CK_MetricInputFact_ScheduleOwnership", "([ShiftScheduleAssignmentId]=[OccurrenceShiftScheduleAssignmentId])"),
            Check("CK_MetricInputFact_UtcOffsets", "(datepart(tzoffset,[StartsAtUtc])=(0) AND datepart(tzoffset,[EndsAtUtc])=(0) AND datepart(tzoffset,[OccurrenceStartsAtUtc])=(0) AND datepart(tzoffset,[OccurrenceEndsAtUtc])=(0))")
        ],
        indexes:
        [
            Index("IX_MetricInputFact_OrderedRead", ["MetricInputStreamRowId", "Position"], ["MetricInputFactRowId", "FactId", "MetricInputKey", "MetricValue", "Unit"])
        ]);

    private static SqlTableDescriptor MetricAggregationProcessor() => Table(
        "MetricAggregationProcessor",
        columns:
        [
            IdentityBigInt("MetricAggregationProcessorRowId"),
            Column("ProcessorKeyBinary", "varbinary", 512),
            Column("ProcessorKey", "nvarchar", 256, collation: BinaryCollation),
            Column("MetricInputStreamRowId", "bigint")
        ],
        primaryKey: PrimaryKey("PK_MetricAggregationProcessor", "MetricAggregationProcessorRowId"),
        uniques:
        [
            Unique("UQ_MetricAggregationProcessor_Identity", "ProcessorKeyBinary"),
            Unique("UQ_MetricAggregationProcessor_StreamBinding", "MetricAggregationProcessorRowId", "MetricInputStreamRowId")
        ],
        foreignKeys:
        [
            ForeignKey("FK_MetricAggregationProcessor_MetricInputStream", ["MetricInputStreamRowId"], "MetricInputStream", ["MetricInputStreamRowId"])
        ]);

    private static SqlTableDescriptor MetricAggregationCheckpoint() => Table(
        "MetricAggregationCheckpoint",
        columns:
        [
            Column("MetricAggregationProcessorRowId", "bigint"),
            Decimal("Position", 20, 0)
        ],
        primaryKey: PrimaryKey("PK_MetricAggregationCheckpoint", "MetricAggregationProcessorRowId"),
        foreignKeys:
        [
            ForeignKey("FK_MetricAggregationCheckpoint_Processor", ["MetricAggregationProcessorRowId"], "MetricAggregationProcessor", ["MetricAggregationProcessorRowId"])
        ],
        checks:
        [
            Check("CK_MetricAggregationCheckpoint_Position_UInt64", "([Position]>=(1) AND [Position]<=(18446744073709551615.))")
        ]);

    private static SqlTableDescriptor MetricAggregationContribution() => Table(
        "MetricAggregationContribution",
        columns:
        [
            Column("MetricAggregationProcessorRowId", "bigint"),
            Column("MetricInputStreamRowId", "bigint"),
            Column("MetricInputFactRowId", "bigint"),
            Decimal("Position", 20, 0)
        ],
        primaryKey: PrimaryKey("PK_MetricAggregationContribution", "MetricAggregationProcessorRowId", "MetricInputFactRowId"),
        uniques:
        [
            Unique("UQ_MetricAggregationContribution_Position", "MetricAggregationProcessorRowId", "Position")
        ],
        foreignKeys:
        [
            ForeignKey("FK_MetricAggregationContribution_ProcessorStream", ["MetricAggregationProcessorRowId", "MetricInputStreamRowId"], "MetricAggregationProcessor", ["MetricAggregationProcessorRowId", "MetricInputStreamRowId"]),
            ForeignKey("FK_MetricAggregationContribution_FactStreamPosition", ["MetricInputFactRowId", "MetricInputStreamRowId", "Position"], "MetricInputFact", ["MetricInputFactRowId", "MetricInputStreamRowId", "Position"])
        ],
        checks:
        [
            Check("CK_MetricAggregationContribution_Position_UInt64", "([Position]>=(1) AND [Position]<=(18446744073709551615.))")
        ]);

    private static SqlTableDescriptor ShiftMetricAggregate() => Table(
        "ShiftMetricAggregate",
        columns:
        [
            IdentityBigInt("ShiftMetricAggregateRowId"),
            Column("MetricAggregationProcessorRowId", "bigint"),
            Column("AggregateKeyHash", "binary", 32),
            ColumnMax("AggregateKeyBinary", "varbinary"),
            Column("MachineId", "uniqueidentifier"),
            Column("SiteId", "nvarchar", 256, collation: BinaryCollation),
            Column("ShiftScheduleAssignmentId", "nvarchar", 256, collation: BinaryCollation),
            Column("ShiftId", "nvarchar", 256, collation: BinaryCollation),
            DateTimeOffset("ShiftStartsAtUtc", 7),
            DateTimeOffset("ShiftEndsAtUtc", 7),
            Column("MetricInputKey", "nvarchar", 256, collation: BinaryCollation),
            Column("AggregateValue", "nvarchar", 64, collation: BinaryCollation),
            Column("Unit", "nvarchar", 128, collation: BinaryCollation),
            Column("InputCount", "bigint"),
            DateTimeOffset("FirstInputTimestamp", 7),
            DateTimeOffset("LastInputTimestamp", 7)
        ],
        primaryKey: PrimaryKey("PK_ShiftMetricAggregate", "ShiftMetricAggregateRowId"),
        uniques:
        [
            Unique("UQ_ShiftMetricAggregate_IdentityHash", "MetricAggregationProcessorRowId", "AggregateKeyHash")
        ],
        foreignKeys:
        [
            ForeignKey("FK_ShiftMetricAggregate_Processor", ["MetricAggregationProcessorRowId"], "MetricAggregationProcessor", ["MetricAggregationProcessorRowId"])
        ],
        checks:
        [
            Check("CK_ShiftMetricAggregate_ShiftInterval", "([ShiftEndsAtUtc]>[ShiftStartsAtUtc])"),
            Check("CK_ShiftMetricAggregate_InputCount", "([InputCount]>(0))"),
            Check("CK_ShiftMetricAggregate_InputInterval", "([LastInputTimestamp]>=[FirstInputTimestamp])"),
            Check("CK_ShiftMetricAggregate_UtcOffsets", "(datepart(tzoffset,[ShiftStartsAtUtc])=(0) AND datepart(tzoffset,[ShiftEndsAtUtc])=(0) AND datepart(tzoffset,[FirstInputTimestamp])=(0) AND datepart(tzoffset,[LastInputTimestamp])=(0))")
        ],
        indexes:
        [
            Index("IX_ShiftMetricAggregate_Query", ["MachineId", "ShiftStartsAtUtc", "ShiftEndsAtUtc"], ["MetricInputKey", "AggregateValue", "Unit", "InputCount"])
        ]);

    private static SqlTableDescriptor ProductionDayMetricAggregate() => Table(
        "ProductionDayMetricAggregate",
        columns:
        [
            IdentityBigInt("ProductionDayMetricAggregateRowId"),
            Column("MetricAggregationProcessorRowId", "bigint"),
            Column("AggregateKeyHash", "binary", 32),
            ColumnMax("AggregateKeyBinary", "varbinary"),
            Column("MachineId", "uniqueidentifier"),
            Column("SiteId", "nvarchar", 256, collation: BinaryCollation),
            Column("ProductionBusinessDate", "date"),
            Column("MetricInputKey", "nvarchar", 256, collation: BinaryCollation),
            Column("AggregateValue", "nvarchar", 64, collation: BinaryCollation),
            Column("Unit", "nvarchar", 128, collation: BinaryCollation),
            Column("InputCount", "bigint"),
            DateTimeOffset("FirstInputTimestamp", 7),
            DateTimeOffset("LastInputTimestamp", 7)
        ],
        primaryKey: PrimaryKey("PK_ProductionDayMetricAggregate", "ProductionDayMetricAggregateRowId"),
        uniques:
        [
            Unique("UQ_ProductionDayMetricAggregate_IdentityHash", "MetricAggregationProcessorRowId", "AggregateKeyHash")
        ],
        foreignKeys:
        [
            ForeignKey("FK_ProductionDayMetricAggregate_Processor", ["MetricAggregationProcessorRowId"], "MetricAggregationProcessor", ["MetricAggregationProcessorRowId"])
        ],
        checks:
        [
            Check("CK_ProductionDayMetricAggregate_InputCount", "([InputCount]>(0))"),
            Check("CK_ProductionDayMetricAggregate_InputInterval", "([LastInputTimestamp]>=[FirstInputTimestamp])"),
            Check("CK_ProductionDayMetricAggregate_UtcOffsets", "(datepart(tzoffset,[FirstInputTimestamp])=(0) AND datepart(tzoffset,[LastInputTimestamp])=(0))")
        ],
        indexes:
        [
            Index("IX_ProductionDayMetricAggregate_Query", ["MachineId", "ProductionBusinessDate"], ["MetricInputKey", "AggregateValue", "Unit", "InputCount"])
        ]);

    private static SqlTableDescriptor ProductionContextProcessor() => Table(
        "ProductionContextProcessor",
        columns:
        [
            IdentityBigInt("ProductionContextProcessorRowId"),
            Column("ProcessorKeyHash", "binary", 32),
            Column("ProcessorKeyBinary", "varbinary", 512),
            Column("ProcessorKey", "nvarchar", 256, collation: BinaryCollation),
            Column("MachineId", "uniqueidentifier"),
            Column("ObservationStreamKeyHash", "binary", 32),
            Column("ObservationStreamKeyBinary", "varbinary", 512),
            Column("ObservationStreamKey", "nvarchar", 256, collation: BinaryCollation)
        ],
        primaryKey: PrimaryKey("PK_ProductionContextProcessor", "ProductionContextProcessorRowId"),
        uniques:
        [
            Unique("UQ_ProductionContextProcessor_Identity", "ProcessorKeyHash", "MachineId", "ObservationStreamKeyHash")
        ]);

    private static SqlTableDescriptor ProductionContextCheckpoint() => Table(
        "ProductionContextCheckpoint",
        columns:
        [
            Column("ProductionContextProcessorRowId", "bigint"),
            Decimal("Position", 20, 0)
        ],
        primaryKey: PrimaryKey("PK_ProductionContextCheckpoint", "ProductionContextProcessorRowId"),
        foreignKeys:
        [
            ForeignKey("FK_ProductionContextCheckpoint_Processor", ["ProductionContextProcessorRowId"], "ProductionContextProcessor", ["ProductionContextProcessorRowId"])
        ],
        checks:
        [
            Check("CK_ProductionContextCheckpoint_Position_UInt64", "([Position]>=(1) AND [Position]<=(18446744073709551615.))")
        ]);

    private static SqlTableDescriptor ContextualizedActivityOutput() => OutputTable(
        "ContextualizedActivityOutput",
        "ContextualizedActivityOutputRowId",
        "PK_ContextualizedActivityOutput",
        "UQ_ContextualizedActivityOutput_IdentityHash");

    private static SqlTableDescriptor ProductionTimeEligibilityOutput() => OutputTable(
        "ProductionTimeEligibilityOutput",
        "ProductionTimeEligibilityOutputRowId",
        "PK_ProductionTimeEligibilityOutput",
        "UQ_ProductionTimeEligibilityOutput_IdentityHash");

    private static SqlTableDescriptor OutputTable(string tableName, string rowId, string primaryKeyName, string uniqueName) => Table(
        tableName,
        columns:
        [
            IdentityBigInt(rowId),
            Column("IdentityHash", "binary", 32),
            Column("IdentityBinary", "varbinary", 512),
            Column("IdentityText", "nvarchar", 256, collation: BinaryCollation),
            Column("PayloadHash", "binary", 32),
            ColumnMax("Payload", "nvarchar", collation: BinaryCollation)
        ],
        primaryKey: PrimaryKey(primaryKeyName, rowId),
        uniques: [Unique(uniqueName, "IdentityHash")]);

    private static SqlTableDescriptor Table(
        string name,
        ImmutableArray<SqlColumnDescriptor> columns,
        SqlPrimaryKeyDescriptor? primaryKey = null,
        ImmutableArray<SqlUniqueConstraintDescriptor> uniques = default,
        ImmutableArray<SqlForeignKeyDescriptor> foreignKeys = default,
        ImmutableArray<SqlCheckConstraintDescriptor> checks = default,
        ImmutableArray<SqlIndexDescriptor> indexes = default) => new(
            new SqlObjectName("dbo", name),
            columns,
            primaryKey,
            EmptyIfDefault(uniques),
            EmptyIfDefault(foreignKeys),
            EmptyIfDefault(checks),
            EmptyIfDefault(indexes));

    private static SqlColumnDescriptor IdentityBigInt(string name) => new(
        name,
        "bigint",
        MaxLength: null,
        Precision: null,
        Scale: null,
        IsNullable: false,
        Collation: null,
        Identity: new SqlIdentityDescriptor(1m, 1m, IsNotForReplication: false));

    private static SqlColumnDescriptor Decimal(string name, byte precision, byte scale) => new(
        name,
        "decimal",
        MaxLength: null,
        Precision: precision,
        Scale: scale,
        IsNullable: false,
        Collation: null,
        Identity: null);

    private static SqlColumnDescriptor DateTimeOffset(string name, byte scale) => new(
        name,
        "datetimeoffset",
        MaxLength: null,
        Precision: null,
        Scale: scale,
        IsNullable: false,
        Collation: null,
        Identity: null);

    private static SqlColumnDescriptor Column(
        string name,
        string sqlType,
        int? maxLength = null,
        bool isNullable = false,
        string? collation = null) => new(
            name,
            sqlType,
            maxLength is null ? null : SqlLengthDescriptor.Bounded(maxLength.Value),
            Precision: null,
            Scale: null,
            isNullable,
            collation,
            Identity: null);

    private static SqlColumnDescriptor ColumnMax(
        string name,
        string sqlType,
        bool isNullable = false,
        string? collation = null) => new(
            name,
            sqlType,
            SqlLengthDescriptor.Max,
            Precision: null,
            Scale: null,
            isNullable,
            collation,
            Identity: null);

    private static SqlPrimaryKeyDescriptor PrimaryKey(string name, params string[] columns) => new(
        name,
        IndexStructure(isClustered: true, columns));

    private static SqlUniqueConstraintDescriptor Unique(string name, params string[] columns) => new(
        name,
        IndexStructure(isClustered: false, columns));

    private static SqlIndexDescriptor Index(string name, string[] keys, string[] includes) => new(
        name,
        IsUnique: false,
        IsEnabled: true,
        new SqlIndexStructureDescriptor(
            IsClustered: false,
            KeyColumns: IndexColumns(keys),
            IncludedColumns: includes.ToImmutableArray(),
            CanonicalFilterDefinition: null));

    private static SqlIndexStructureDescriptor IndexStructure(bool isClustered, params string[] columns) => new(
        isClustered,
        IndexColumns(columns),
        IncludedColumns: [],
        CanonicalFilterDefinition: null);

    private static ImmutableArray<SqlIndexColumnDescriptor> IndexColumns(IEnumerable<string> columns) => columns
        .Select(static (column, index) => new SqlIndexColumnDescriptor(column, SqlIndexColumnDirection.Ascending, index + 1))
        .ToImmutableArray();

    private static SqlForeignKeyDescriptor ForeignKey(
        string name,
        string[] columns,
        string referencedTable,
        string[] referencedColumns) => new(
            name,
            columns.ToImmutableArray(),
            new SqlObjectName("dbo", referencedTable),
            referencedColumns.ToImmutableArray(),
            SqlReferentialAction.NoAction,
            SqlReferentialAction.NoAction,
            IsEnabled: true,
            IsTrusted: true,
            IsNotForReplication: false);

    private static SqlCheckConstraintDescriptor Check(string name, string definition) => new(
        name,
        definition,
        IsEnabled: true,
        IsTrusted: true,
        IsNotForReplication: false);

    private static ImmutableArray<T> EmptyIfDefault<T>(ImmutableArray<T> values) =>
        values.IsDefault ? [] : values;
}
