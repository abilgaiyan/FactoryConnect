using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using FactoryConnect.Edge;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerAcquisitionEvidenceIntegrationTests
{
    [Fact]
    public async Task HistoricalReplayAfterNewerContactAndRestartReturnsOriginalIdentityWithoutMutation()
    {
        await using var f=await Fixture.CreateAsync(); var first=AcquisitionEvidenceCodecTests.Batch(); await f.Store.CommitAsync(first);
        var original=await f.Read(first); Assert.Equal(AcquisitionEvidenceReadStatus.Found,original.Status);
        var next=new ObservationIngestionBatch(first.Checkpoint,first.Checkpoint,[],first.SuccessfulContactTime.AddSeconds(1),
            new(Guid.NewGuid(),first.Checkpoint.NextSequence,1,10,[]));
        await f.Store.CommitAsync(next); await f.Store.CommitAsync(first);
        var replay=await new SqlServerAcquisitionEvidenceReader(f.Database.ConnectionString).ReadExactAsync(first.Checkpoint.StreamId,original.Record!.Identity);
        Assert.Equal(original.Record.Identity,replay.Record!.Identity); Assert.Equal(1,replay.Record.PublicationOrdinal);
        Assert.Equal(2,(await f.Read(next)).Record!.PublicationOrdinal);
        Assert.Equal(next.SuccessfulContactTime,(await f.Store.ReadAcquisitionContactAuthorityAsync(first.Checkpoint.StreamId))!.SuccessfulContactTime);
        Assert.Equal(2L,await f.Count());
    }
    [Fact]
    public async Task SamePublicationChangedTimestampCursorOrPayloadFailsWithoutMutation()
    {
        await using var f=await Fixture.CreateAsync(); var first=AcquisitionEvidenceCodecTests.Batch(); await f.Store.CommitAsync(first);
        var changed=new ObservationIngestionBatch(first.ExpectedCheckpoint,first.Checkpoint,first.Observations,first.SuccessfulContactTime.AddSeconds(1),first.AcquisitionEvidence);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Store.CommitAsync(changed).AsTask());
        var cursor=new ObservationIngestionBatch(null,new(first.Checkpoint.StreamId,1,11),first.Observations,first.SuccessfulContactTime,
            first.AcquisitionEvidence! with { LastSequence=11 });
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Store.CommitAsync(cursor).AsTask());
        var payload=new ObservationIngestionBatch(null,first.Checkpoint,[],first.SuccessfulContactTime,first.AcquisitionEvidence);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Store.CommitAsync(payload).AsTask());
        var identity=new ObservationIngestionBatch(null,first.Checkpoint,first.Observations,first.SuccessfulContactTime,
            first.AcquisitionEvidence! with { PublicationId=Guid.NewGuid() });
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Store.CommitAsync(identity).AsTask());
        Assert.Equal(1L,await f.Count()); Assert.Equal(first.Checkpoint,await f.Store.ReadCheckpointAsync(first.Checkpoint.StreamId));
    }
    [Theory]
    [InlineData("ObservationStreamCheckpoint")]
    [InlineData("MachineObservation")]
    [InlineData("AcquisitionContactAuthority")]
    [InlineData("AcquisitionEvidencePublication")]
    [InlineData("AcquisitionEvidenceHead")]
    public async Task FailureAtEachInsertStageRollsBackObservationsCheckpointAndContact(string table)
    {
        await using var f=await Fixture.CreateAsync();
        await f.Execute($"CREATE TRIGGER dbo.FailEvidence ON dbo.{table} AFTER INSERT AS THROW 51000, 'injected failure', 1;");
        var batch=AcquisitionEvidenceCodecTests.Batch(); await Assert.ThrowsAsync<SqlException>(()=>f.Store.CommitAsync(batch).AsTask());
        Assert.Null(await f.Store.ReadCheckpointAsync(batch.Checkpoint.StreamId));
        Assert.Null(await f.Store.ReadAcquisitionContactAuthorityAsync(batch.Checkpoint.StreamId));
        Assert.Equal(0L,await f.Count());
        Assert.Empty((await f.Store.ReadAsync(new(batch.Checkpoint.StreamId,null,10))).Observations);
    }
    [Fact]
    public async Task RecoveryEventsRemainOrderedInsideClosedPublicationAndCannotBeOmitted()
    {
        await using var f=await Fixture.CreateAsync(); var first=AcquisitionEvidenceCodecTests.Batch(); await f.Store.CommitAsync(first);
        var losses=new[] {
            new AcquisitionRecoveryEvidence(AcquisitionRecoveryReason.OutOfRange,1,1,10,20,"out-of-range-header","v1"),
            new AcquisitionRecoveryEvidence(AcquisitionRecoveryReason.InstanceChanged,1,2,20,30,"instance-header","v1") };
        var recovered=AcquisitionEvidenceCodecTests.Batch(first.Checkpoint.StreamId,expected:first.Checkpoint,instance:2,requested:30,next:40,recoveries:[..losses]);
        await f.Store.CommitAsync(recovered); var record=(await f.Read(recovered)).Record!;
        Assert.Equal(2,record.RecoveryIdentities.Length); Assert.NotEqual(record.RecoveryIdentities[0],record.RecoveryIdentities[1]);
        Assert.Equal((await f.Read(first)).Record!.Identity,record.PreviousIdentity);
        Assert.Equal(losses,record.Batch.AcquisitionEvidence!.Recoveries);
        var eventRead=await f.Store.ReadRecoveryExactAsync(first.Checkpoint.StreamId,record.Identity,record.RecoveryIdentities[1]);
        Assert.Equal(losses[1],eventRead.Evidence); Assert.Equal(1,eventRead.EventOrdinal);
        var omitted=new ObservationIngestionBatch(recovered.ExpectedCheckpoint,recovered.Checkpoint,recovered.Observations,recovered.SuccessfulContactTime,
            recovered.AcquisitionEvidence! with { Recoveries=[] });
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Store.CommitAsync(omitted).AsTask());
        await Assert.ThrowsAsync<SqlException>(()=>f.Execute("DELETE dbo.AcquisitionEvidencePublication WHERE PublicationOrdinal=1;"));
        await f.Execute("ALTER TABLE dbo.AcquisitionEvidencePublication NOCHECK CONSTRAINT FK_AcquisitionEvidencePublication_Previous; DELETE dbo.AcquisitionEvidencePublication WHERE PublicationOrdinal=1;");
        Assert.Equal(AcquisitionEvidenceReadStatus.Corrupt,(await f.Read(recovered)).Status);
    }
    [Fact]
    public async Task ConcurrentIdenticalReplayIsIdempotentAndCompetingPublicationLosesCas()
    {
        await using var f=await Fixture.CreateAsync(); var batch=AcquisitionEvidenceCodecTests.Batch();
        await Task.WhenAll(f.Store.CommitAsync(batch).AsTask(),f.Store.CommitAsync(batch).AsTask()); Assert.Equal(1L,await f.Count());
        var a=AcquisitionEvidenceCodecTests.Batch(batch.Checkpoint.StreamId,expected:batch.Checkpoint,requested:10,next:20);
        var b=AcquisitionEvidenceCodecTests.Batch(batch.Checkpoint.StreamId,expected:batch.Checkpoint,requested:10,next:21);
        async Task<bool> Attempt(ObservationIngestionBatch item) { try { await f.Store.CommitAsync(item); return true; } catch(InvalidOperationException) { return false; } }
        var results=await Task.WhenAll(Attempt(a),Attempt(b)); Assert.Single(results,x=>x); Assert.Equal(2L,await f.Count());
    }
    [Theory]
    [InlineData("UPDATE dbo.AcquisitionEvidencePublication SET ContentHash=0x01;",AcquisitionEvidenceReadStatus.Corrupt)]
    [InlineData("UPDATE dbo.AcquisitionEvidencePublication SET PayloadVersion=2;",AcquisitionEvidenceReadStatus.UnsupportedEncoding)]
    public async Task CorruptionAndUnsupportedEncodingHaveExplicitResults(string sql,AcquisitionEvidenceReadStatus expected)
    {
        await using var f=await Fixture.CreateAsync(); var batch=AcquisitionEvidenceCodecTests.Batch(); await f.Store.CommitAsync(batch);
        await f.Execute(sql); Assert.Equal(expected,(await f.Read(batch)).Status);
    }
    [Theory]
    [InlineData("DELETE dbo.MachineObservation WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET ObservationValue=N'READY' WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET Source=N'other' WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET Address=N'other' WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET Quality=2 WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET ObservedAt=DATEADD(second,1,ObservedAt) WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET Sequence=2 WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET InstanceId=2 WHERE Position=1;")]
    [InlineData("UPDATE dbo.MachineObservation SET Position=100 WHERE Position=1; UPDATE dbo.MachineObservation SET Position=1 WHERE Position=2; UPDATE dbo.MachineObservation SET Position=2 WHERE Position=100;")]
    public async Task DeletedOrAlteredPredecessorObservationsInvalidateHistoricalPublicationAndReplay(string sql)
    {
        await using var f=await Fixture.CreateAsync(); var first=AcquisitionEvidenceCodecTests.Batch(); await f.Store.CommitAsync(first);
        var later=AcquisitionEvidenceCodecTests.Batch(first.Checkpoint.StreamId,expected:first.Checkpoint,requested:10,next:20);
        await f.Store.CommitAsync(later);
        await f.Execute(sql);
        Assert.Equal(AcquisitionEvidenceReadStatus.Corrupt,(await f.Read(first)).Status);
        Assert.Equal(AcquisitionEvidenceReadStatus.Corrupt,(await f.Read(later)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Store.CommitAsync(first).AsTask());
        Assert.Equal(later.Checkpoint,await f.Store.ReadCheckpointAsync(first.Checkpoint.StreamId));
    }

    [Fact]
    public async Task ContactOnlyUpgradeRetainsExplicitUnverifiedLegacyOpeningAfterRestartAndLaterPublication()
    {
        await using var database=await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection=new SqlConnection(database.ConnectionString); await connection.OpenAsync();
        var catalog=SqlMigrationCatalog.Load();
        // Construct the historical schema with the migration executor. The runtime engine always validates Current.
        await using (var transaction=connection.BeginTransaction())
        {
            await SqlServerMigrationLedgerCreator.CreateAsync(connection,transaction,CancellationToken.None);
            var history=new SqlServerMigrationHistoryStore(new Fixture.Clock());
            foreach (var migration in catalog.Migrations.Take(19))
            {
                await SqlServerMigrationExecutor.ExecuteAsync(connection,transaction,migration,CancellationToken.None);
                await history.InsertAsync(connection,transaction,migration,CancellationToken.None);
            }
            await transaction.CommitAsync();
        }
        var stream=new ObservationStreamId(MachineId.New(),"legacy-stream"); var checkpoint=new ObservationCheckpoint(stream,1,10);
        await using (var seed=connection.CreateCommand())
        {
            seed.CommandText="""
                INSERT dbo.ObservationStreamCheckpoint (MachineId,StreamKeyBinary,StreamKey,InstanceId,NextSequence)
                VALUES (@Machine,@Key,N'legacy-stream',1,10);
                INSERT dbo.MachineObservation (MachineId,StreamKeyBinary,InstanceId,Sequence,Position,Source,Address,SignalType,ObservationValue,Quality,ObservedAt)
                VALUES (@Machine,@Key,1,1,1,N'mtconnect',N'execution',@Type,N'ACTIVE',@Quality,@Time);
                """;
            seed.Parameters.Add("@Machine",System.Data.SqlDbType.UniqueIdentifier).Value=stream.MachineId.Value;
            seed.Parameters.Add("@Key",System.Data.SqlDbType.VarBinary,512).Value=OrdinalStringKeyCodec.Encode(stream.StreamKey);
            seed.Parameters.Add("@Type",System.Data.SqlDbType.TinyInt).Value=(byte)SignalType.Enumeration;
            seed.Parameters.Add("@Quality",System.Data.SqlDbType.TinyInt).Value=(byte)ObservationQuality.Good;
            seed.Parameters.Add("@Time",System.Data.SqlDbType.DateTimeOffset).Value=DateTimeOffset.UnixEpoch;
            await seed.ExecuteNonQueryAsync();
        }
        await new SqlServerMigrationEngine(catalog,new Fixture.Clock()).ApplyAsync(connection,TimeSpan.FromMinutes(2),CancellationToken.None);
        var contact=new ObservationIngestionBatch(checkpoint,checkpoint,[],DateTimeOffset.UnixEpoch.AddSeconds(1),new(Guid.NewGuid(),10,1,10,[]));
        var store=new SqlServerObservationIngestionStore(database.ConnectionString); await store.CommitAsync(contact);
        var identity=AcquisitionPublicationIdentity.Create(stream,contact.AcquisitionEvidence!.PublicationId);
        var reader=new SqlServerAcquisitionEvidenceReader(database.ConnectionString);
        var opening=(await reader.ReadExactAsync(stream,identity)).Record!.OpeningBoundary;
        Assert.Equal(AcquisitionOpeningBoundaryKind.UnverifiedLegacyPrefix,opening.Kind);
        Assert.Equal(new ObservationPosition(1),opening.LegacyAcceptedThrough); Assert.Equal(checkpoint,opening.LegacyCheckpoint);
        var later=AcquisitionEvidenceCodecTests.Batch(stream,expected:checkpoint,requested:10,next:20); await store.CommitAsync(later);
        var restarted=new SqlServerAcquisitionEvidenceReader(database.ConnectionString);
        Assert.Equal(opening,(await restarted.ReadExactAsync(stream,identity)).Record!.OpeningBoundary);
        var laterId=AcquisitionPublicationIdentity.Create(stream,later.AcquisitionEvidence!.PublicationId);
        Assert.Equal(opening,(await restarted.ReadExactAsync(stream,laterId)).Record!.OpeningBoundary);
    }

    [Fact]
    public async Task FreshStreamOpeningDescribesDurableHistoryWithoutClaimingAcquisitionCompleteness()
    {
        await using var f=await Fixture.CreateAsync(); var first=AcquisitionEvidenceCodecTests.Batch(); await f.Store.CommitAsync(first);
        var opening=(await f.Read(first)).Record!.OpeningBoundary;
        Assert.Equal(AcquisitionOpeningBoundaryKind.NoPriorDurablePrefix,opening.Kind);
        Assert.Null(opening.LegacyAcceptedThrough); Assert.Null(opening.LegacyCheckpoint);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedReplayedAndNewObservationsKeepOriginalPositionsAndAssignOnlyNewSuffix(bool explicitRecovery)
    {
        await using var f=await Fixture.CreateAsync();
        var first=AcquisitionEvidenceCodecTests.Batch(); await f.Store.CommitAsync(first);
        var candidate=AcquisitionEvidenceCodecTests.Batch(first.Checkpoint.StreamId,expected:first.Checkpoint,requested:10,next:20);
        AcquisitionResponseEvidence? evidence=explicitRecovery
            ? new(Guid.NewGuid(),1,1,20,[new(AcquisitionRecoveryReason.OutOfRange,1,1,10,1,"overlapping-recovery-response","v1")]) : null;
        var mixed=new ObservationIngestionBatch(first.Checkpoint,candidate.Checkpoint,
            [..first.Observations,candidate.Observations[1]],DateTimeOffset.UnixEpoch.AddSeconds(1),evidence);
        await f.Store.CommitAsync(mixed);
        var read=(await f.Read(mixed)).Record!;
        Assert.Equal(new ObservationPosition(2),read.AcceptedBefore);
        Assert.Equal(new ObservationPosition(3),read.AcceptedThrough);
        var rows=await f.Store.ReadAsync(new(first.Checkpoint.StreamId,null,10));
        Assert.Equal(new ulong[] {1,9,19},rows.Observations.Select(x=>x.Sequence));
        Assert.Equal(new ulong[] {1,2,3},rows.Observations.Select(x=>x.Position.Value));
        await f.Store.CommitAsync(mixed);
        var replay=await new SqlServerAcquisitionEvidenceReader(f.Database.ConnectionString)
            .ReadExactAsync(first.Checkpoint.StreamId,read.Identity);
        Assert.Equal(AcquisitionEvidenceReadStatus.Found,replay.Status);
        Assert.Equal(read.AcceptedBefore,replay.Record!.AcceptedBefore);
        Assert.Equal(read.AcceptedThrough,replay.Record.AcceptedThrough);
        Assert.Equal(2L,await f.Count());
    }

    [Fact]
    public async Task CncDiscoveryReturnsExactBoundedChainIncludingEmptyPublication()
    {
        await using var f = await Fixture.CreateAsync();
        var first = AcquisitionEvidenceCodecTests.Batch();
        await f.Store.CommitAsync(first);
        var stream = first.Checkpoint.StreamId;
        var empty = new ObservationIngestionBatch(first.Checkpoint, first.Checkpoint, [],
            first.SuccessfulContactTime.AddSeconds(1), new(Guid.NewGuid(), first.Checkpoint.NextSequence, 1, 10, []));
        await f.Store.CommitAsync(empty);
        var last = AcquisitionEvidenceCodecTests.Batch(stream, expected: first.Checkpoint, requested: 10, next: 20);
        await f.Store.CommitAsync(last);
        var firstId = (await f.Read(first)).Record!.Identity;
        var emptyId = (await f.Read(empty)).Record!.Identity;
        var lastId = (await f.Read(last)).Record!.Identity;
        var discovery = new SqlServerCncPublicationDiscovery(f.Database.ConnectionString);
        Assert.Equal(new[] { firstId }, await discovery.FindAsync(stream, new(1), new(2), 1));
        Assert.Equal(new[] { lastId }, await discovery.FindAsync(stream, new(3), new(4), 1));
        Assert.Equal(new[] { firstId, emptyId, lastId }, await discovery.FindAsync(stream, new(2), new(3), 3));
        Assert.Empty(await discovery.FindAsync(stream, new(2), new(3), 2));
        Assert.Empty(await discovery.FindAsync(stream, new(1), new(5), 3));
        Assert.Empty(await discovery.FindAsync(new ObservationStreamId(MachineId.New(), stream.StreamKey), new(1), new(2), 3));
        Assert.Empty(await discovery.FindAsync(new ObservationStreamId(stream.MachineId, "foreign"), new(1), new(2), 3));
        await Assert.ThrowsAsync<ArgumentException>(() => discovery.FindAsync(stream, new(3), new(2), 3));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => discovery.FindAsync(stream, new(1), new(2), 0));
        Assert.Equal(3L, await f.Count());
        Assert.Equal(last.Checkpoint, await f.Store.ReadCheckpointAsync(stream));

        // Deliberately corrupt only the isolated test database to exercise ambiguous coverage.
        await f.Execute("UPDATE dbo.AcquisitionEvidencePublication SET AcceptedBefore=1 WHERE PublicationOrdinal=3;");
        Assert.Empty(await discovery.FindAsync(stream, new(2), new(3), 3));
    }

    [Fact]
    public async Task CncQualifierChecksRetainedEndpointsAndRejectsRecoveryAndCorruption()
    {
        await using var f = await Fixture.CreateAsync();
        var first = AcquisitionEvidenceCodecTests.Batch();
        await f.Store.CommitAsync(first);
        var stream = first.Checkpoint.StreamId;
        var second = AcquisitionEvidenceCodecTests.Batch(stream, expected: first.Checkpoint, requested: 10, next: 20);
        await f.Store.CommitAsync(second);
        var recovery = new AcquisitionRecoveryEvidence(AcquisitionRecoveryReason.OutOfRange, 1, 1, 20, 30, "gap", "v1");
        var third = AcquisitionEvidenceCodecTests.Batch(stream, expected: second.Checkpoint, requested: 30, next: 40, recoveries: [recovery]);
        await f.Store.CommitAsync(third);
        var rows = (await f.Store.ReadAsync(new(stream, null, 10))).Observations;
        Assert.Equal(6, rows.Count);
        var qualifier = new SqlServerCncContinuityQualifier(
            new SqlServerCncPublicationDiscovery(f.Database.ConnectionString),
            new SqlServerAcquisitionEvidenceReader(f.Database.ConnectionString), f.Store);
        Assert.True(await qualifier.VerifyAsync(rows[0], rows[1], 1));
        Assert.True(await qualifier.VerifyAsync(rows[1], rows[2], 2));
        Assert.False(await qualifier.VerifyAsync(rows[1], rows[2], 1));
        Assert.False(await qualifier.VerifyAsync(rows[3], rows[4], 2));
        Assert.False(await qualifier.VerifyAsync(rows[1], rows[0], 2));
        await f.Execute("UPDATE dbo.MachineObservation SET Address=N'changed' WHERE Position=2;");
        Assert.False(await qualifier.VerifyAsync(rows[0], rows[1], 1));
        await f.Execute("DELETE dbo.MachineObservation WHERE Position=3;");
        Assert.False(await qualifier.VerifyAsync(rows[1], rows[2], 2));
        Assert.Equal(3L, await f.Count());
        Assert.Equal(third.Checkpoint, await f.Store.ReadCheckpointAsync(stream));
    }

    [Fact]
    public async Task CncReaderAndSqlRuntimeCommitProgressAndRestartWithoutDuplicateFacts()
    {
        await using var f = await Fixture.CreateAsync();
        var stream = new ObservationStreamId(MachineId.New(), "mtconnect:CNC");
        var quantity = new ObservationStreamId(stream.MachineId, "cnc-quantity");
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var batch = new ObservationIngestionBatch(null, new ObservationCheckpoint(stream, 1, 6),
            [Counter(1, "100"), Counter(2, "103"), Counter(3, "103"), Counter(4, "105"), Counter(5, "105")],
            start.AddSeconds(6), new(Guid.NewGuid(), 1, 1, 5, []));
        await f.Store.CommitAsync(batch);
        var scope = new ProductionContextProcessingScope
        {
            MachineId = stream.MachineId, StreamId = stream, CompanyId = new("company"),
            SiteId = new("site"), ProductionLineId = new("line")
        };
        var contexts = new InMemoryProductionContextReader([new ProductionContextAssignment
        {
            Id = new("context"), MachineId = scope.MachineId, CompanyId = scope.CompanyId,
            SiteId = scope.SiteId, ProductionLineId = scope.ProductionLineId,
            EffectiveFrom = start.AddHours(-1), EffectiveTo = start.AddHours(1)
        }]);
        var shifts = new ShiftOccurrenceResolver(new InMemoryShiftScheduleReader([new ShiftScheduleAssignment
        {
            Id = new("assignment"), CompanyId = scope.CompanyId, SiteId = scope.SiteId,
            ProductionLineId = scope.ProductionLineId, TimeZoneId = new("UTC"), ShiftId = new("shift"),
            Name = "Day", StartsAtLocal = new(8, 0), EndsAtLocal = new(16, 0), EffectiveFrom = new(2026, 1, 1)
        }]));
        var binding = new CncQuantityCounterBinding(stream.MachineId.Value, stream.StreamKey, "mtconnect", "count", "part_count");
        var processor = new ObservationProcessorId("cnc-test");
        var store = new SqlServerProductionContextProcessingStore(f.Database.ConnectionString);
        var first = await Reader().ReadProgressAsync(quantity, null, 3, CancellationToken.None);
        var firstFact = Assert.Single(first.Evidence);
        Assert.Equal(3, firstFact.Evidence.PartCountIncrement);
        Assert.Null(firstFact.Evidence.GoodQuantity);
        Assert.Null(firstFact.Evidence.RejectedQuantity);
        Assert.Equal(firstFact.Evidence.Id, Assert.Single((await Reader().ReadProgressAsync(quantity, null, 3, CancellationToken.None)).Evidence).Evidence.Id);
        Assert.Equal(3, await Runtime().RunCycleAsync());
        Assert.Equal(new ObservationPosition(3), (await store.ReadCheckpointAsync(processor, quantity, CancellationToken.None))!.Position);
        var second = await Reader().ReadProgressAsync(quantity, new(3), 3, CancellationToken.None);
        Assert.Equal(2, Assert.Single(second.Evidence).Evidence.PartCountIncrement);

        await f.Execute("CREATE TRIGGER dbo.FailCncFact ON dbo.MetricInputFact AFTER INSERT AS THROW 51000, 'injected CNC failure', 1;");
        await Assert.ThrowsAsync<SqlException>(() => Runtime().RunCycleAsync());
        Assert.Equal(new ObservationPosition(3), (await store.ReadCheckpointAsync(processor, quantity, CancellationToken.None))!.Position);
        await f.Execute("DROP TRIGGER dbo.FailCncFact;");
        Assert.Equal(2, await Runtime().RunCycleAsync());
        Assert.Equal(new ObservationPosition(5), (await store.ReadCheckpointAsync(processor, quantity, CancellationToken.None))!.Position);
        Assert.Equal(0, await Runtime().RunCycleAsync());
        await using var connection = new SqlConnection(f.Database.ConnectionString);
        await connection.OpenAsync();
        await using var count = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.MetricInputFact;", connection);
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);
        Assert.Equal(batch.Checkpoint, await f.Store.ReadCheckpointAsync(stream));

        SequencedMachineObservation Counter(ulong sequence, string value) => new(sequence, new MachineObservation
        {
            MachineId = stream.MachineId, Source = "mtconnect", Address = "count", Type = SignalType.Enumeration,
            Value = value, Quality = ObservationQuality.Good, Timestamp = start.AddSeconds(sequence)
        });
        CncProductionQuantityEvidenceReader Reader() => new(binding, quantity, scope, f.Store,
            new SqlServerCncBaselineReader(f.Database.ConnectionString, f.Store),
            new SqlServerCncContinuityQualifier(new(f.Database.ConnectionString), new SqlServerAcquisitionEvidenceReader(f.Database.ConnectionString), f.Store),
            contexts, shifts);
        ProductionQuantityFactProcessingRuntime Runtime() => new(processor, Reader(), shifts, store, quantity, 3);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public SqlStartupIsolatedDatabase Database { get; }
        public SqlServerObservationIngestionStore Store { get; }
        private Fixture(SqlStartupIsolatedDatabase db) { Database=db; Store=new(db.ConnectionString); }
        public static async Task<Fixture> CreateAsync()
        {
            var db=await SqlStartupIsolatedDatabase.CreateAsync();
            try { await using var c=new SqlConnection(db.ConnectionString); await c.OpenAsync();
                await new SqlServerMigrationEngine(SqlMigrationCatalog.Load(),new Clock()).ApplyAsync(c,TimeSpan.FromMinutes(2),CancellationToken.None); return new(db); }
            catch { await db.DisposeAsync(); throw; }
        }
        public ValueTask<AcquisitionEvidenceReadResult> Read(ObservationIngestionBatch b) => Store.ReadExactAsync(b.Checkpoint.StreamId,
            Convert.ToHexString(AcquisitionEvidenceCodec.Identity(b,AcquisitionEvidenceCodec.Encode(b))));
        public async Task Execute(string sql) { await using var c=new SqlConnection(Database.ConnectionString); await c.OpenAsync(); await using var cmd=new SqlCommand(sql,c); await cmd.ExecuteNonQueryAsync(); }
        public async Task<long> Count() { await using var c=new SqlConnection(Database.ConnectionString); await c.OpenAsync(); await using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.AcquisitionEvidencePublication;",c); return (long)(await cmd.ExecuteScalarAsync())!; }
        public ValueTask DisposeAsync()=>Database.DisposeAsync();
        public sealed class Clock : ISqlMigrationUtcClock { public DateTimeOffset UtcNow=>DateTimeOffset.UnixEpoch; }
    }
}
