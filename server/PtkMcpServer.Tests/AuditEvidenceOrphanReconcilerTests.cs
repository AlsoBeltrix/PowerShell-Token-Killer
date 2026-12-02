using System.Text.Json;
using PtkMcpServer.Audit;

namespace PtkMcpServer.Tests;

public sealed class AuditEvidenceOrphanReconcilerTests : IDisposable
{
    private const string ConfigurationIdentity =
        "abababababababababababababababababababababababababababababababab";
    private readonly List<string> _roots = [];

    [Fact]
    public void Referenced_evidence_in_rotated_segment_remains_pinned()
    {
        using var fixture = CreateFixture();
        using (var publication = fixture.Evidence.Publish("rotated reference"))
        {
            AppendRecord(fixture, publication.Reference);
            publication.CompleteAfterAuditAppend();
        }

        for (var attempt = 0;
             attempt < 64 && SegmentCount(fixture.Options) < 2;
             attempt++)
        {
            AppendRecord(fixture, evidence: null);
        }
        Assert.True(SegmentCount(fixture.Options) >= 2, "test did not force rotation");

        var reconciler = new AuditEvidenceOrphanReconciler(
            fixture.Journal,
            fixture.Evidence);
        Assert.True(reconciler.ReconcileNow());

        Assert.Single(AwaitingPaths(fixture.Options));
        Assert.Empty(Directory.GetFiles(
            fixture.Options.EvidenceDirectory,
            "*.unreferenced.script"));
    }

    [Fact]
    public async Task Publication_quota_blocks_reconciliation_until_durable_reference_is_visible()
    {
        using var fixture = CreateFixture();
        using var publication = fixture.Evidence.Publish("concurrent reference");
        var reconciler = new AuditEvidenceOrphanReconciler(
            fixture.Journal,
            fixture.Evidence,
            interval: TimeSpan.FromMilliseconds(1));
        var reconcile = Task.Run(reconciler.ReconcileNow);

        await Task.Delay(150);
        Assert.False(reconcile.IsCompleted, "reconciliation bypassed publication quota");

        AppendRecord(fixture, publication.Reference);
        publication.CompleteAfterAuditAppend();

        Assert.True(await reconcile.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Single(AwaitingPaths(fixture.Options));
        Assert.Empty(Directory.GetFiles(
            fixture.Options.EvidenceDirectory,
            "*.unreferenced.script"));
    }

    [Fact]
    public void Unknown_spool_entry_makes_absence_proof_indeterminate()
    {
        using var fixture = CreateFixture();
        using (var publication = fixture.Evidence.Publish("fault-pinned"))
        {
            publication.Dispose();
        }
        File.WriteAllText(Path.Combine(fixture.Options.SpoolDirectory, "unknown.entry"), "x");

        var reconciler = new AuditEvidenceOrphanReconciler(
            fixture.Journal,
            fixture.Evidence);
        Assert.False(reconciler.ReconcileNow());

        Assert.Single(AwaitingPaths(fixture.Options));
        Assert.Empty(Directory.GetFiles(
            fixture.Options.EvidenceDirectory,
            "*.unreferenced.script"));
    }

    [Fact]
    public void Retained_nonzero_segment_floor_cannot_prove_absence()
    {
        using var fixture = CreateFixture();
        using (var publication = fixture.Evidence.Publish("floor-pinned"))
        {
            publication.Dispose();
        }
        var priorBoot = Guid.NewGuid();
        var floor = Path.Combine(
            fixture.Options.SpoolDirectory,
            AuditSpoolSegmentIdentity.Create(priorBoot, 1).FileName);
        using (SecureAuditStorage.CreateExclusiveFile(floor))
        {
        }

        var reconciler = new AuditEvidenceOrphanReconciler(
            fixture.Journal,
            fixture.Evidence);
        Assert.False(reconciler.ReconcileNow());

        Assert.Single(AwaitingPaths(fixture.Options));
        Assert.Empty(Directory.GetFiles(
            fixture.Options.EvidenceDirectory,
            "*.unreferenced.script"));
    }

    [Fact]
    public void Local_admin_startup_reconciles_before_age_eligible_spool_retention()
    {
        var options = CreateLocalOptions(NewRoot());
        SeedAwaitingLocalDurableReference(options);

        using var session = AuditAdminJournalSession.Open(
            options,
            "local-admin-reconcile-test");

        Assert.NotEqual(
            AuditHealthState.Unavailable,
            session.Journal.Health.Snapshot().State);
        Assert.Empty(AwaitingPaths(options));
        Assert.Single(Directory.GetFiles(
            options.EvidenceDirectory,
            "*.local-committed.script"));
    }

    [Fact]
    public void Anchored_admin_refuses_incomplete_startup_without_creating_a_boot()
    {
        var options = CreateOptions(NewRoot());
        var evidence = new ScriptEvidenceStoreProvider(options);
        using (var publication = evidence.Publish("anchored admin pinned evidence"))
        {
        }
        var foreignBoot = Guid.NewGuid();
        using var preparation = FileAuditJournalSink.PrepareAnchored(options, foreignBoot);
        using var checkpoint = preparation.CreateCheckpointStore();
        var foreignSink = preparation.Activate(checkpoint);
        using var foreignJournal = new AuditJournal(
            options,
            new AuditHealth(options),
            foreignSink,
            "anchored-admin-foreign-writer-test",
            binaryDigest: null,
            Guid.NewGuid(),
            foreignBoot);
        AppendRecord(
            foreignJournal,
            evidence: null,
            protectionMode: "anchored",
            configurationIdentity: ConfigurationIdentity);

        Assert.Throws<AuditUnavailableException>(() =>
            AuditAdminJournalSession.Open(options, "anchored-admin-barrier-test"));

        Assert.Single(AwaitingPaths(options));
        Assert.Single(Directory.GetFiles(options.SpoolDirectory, "ptk-audit-*.jsonl"));

        foreignJournal.Dispose();
        checkpoint.Dispose();
        preparation.Dispose();
        using var recovered = AuditAdminJournalSession.Open(
            options,
            "anchored-admin-barrier-test");
        Assert.Empty(AwaitingPaths(options));
        Assert.Single(Directory.GetFiles(
            options.EvidenceDirectory,
            "*.unreferenced.script"));
        Assert.Equal(
            2,
            Directory.GetFiles(options.SpoolDirectory, "ptk-audit-*.jsonl").Length);
    }

    [Fact]
    public void Startup_reconciliation_opens_evidence_without_holding_global_quota()
    {
        var options = CreateOptions(NewRoot());
        using (var publication = new ScriptEvidenceStore(options).Publish("startup orphan"))
        {
            publication.Dispose();
        }

        var observedReleasedQuota = false;
        var evidence = new ScriptEvidenceStoreProvider(options, () =>
        {
            observedReleasedQuota = AuditSpoolQuotaLease.TryAcquireExisting(
                options.SpoolDirectory,
                out var quota);
            quota?.Dispose();
            return new ScriptEvidenceStore(options);
        });
        AuditEvidenceOrphanReconciler.RequireCompleteBeforeWriter(
            options,
            new AuditHealth(options),
            evidence);

        Assert.True(observedReleasedQuota);
        Assert.Single(Directory.GetFiles(
            options.EvidenceDirectory,
            "*.unreferenced.script"));
    }

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try { Directory.Delete(root, recursive: true); }
            catch { /* Preserve the assertion that prevented cleanup. */ }
        }
    }

    private AnchoredFixture CreateFixture()
    {
        var options = CreateOptions(NewRoot());
        var supervisorBootId = Guid.NewGuid();
        using var preparation = FileAuditJournalSink.PrepareAnchored(
            options,
            supervisorBootId,
            faultInjector: null);
        var checkpoint = preparation.CreateCheckpointStore();
        var fileSink = preparation.Activate(checkpoint);

        var health = new AuditHealth(options);
        var journal = new AuditJournal(
            options,
            health,
            fileSink,
            "evidence-reconcile-test",
            binaryDigest: null,
            Guid.NewGuid(),
            supervisorBootId);
        var evidence = new ScriptEvidenceStoreProvider(
            new ScriptEvidenceStore(options));
        return new AnchoredFixture(options, journal, checkpoint, evidence);
    }

    private AuditOptions CreateOptions(string root) => AuditOptions.Create(
        root,
        AuditProtectionMode.Anchored,
        ConfigurationIdentity,
        maxRecordBytes: 4096,
        segmentBytes: 65_536,
        aggregateBytes: 262_144,
        emergencyReserveBytes: 8192,
        retentionAge: TimeSpan.FromMinutes(10),
        maxEvidenceBytes: 4096,
        evidenceAggregateBytes: 32_768,
        evidenceRetentionAge: TimeSpan.FromMinutes(10));

    private AuditOptions CreateLocalOptions(string root) => AuditOptions.Create(
        root,
        maxRecordBytes: 4096,
        segmentBytes: 65_536,
        aggregateBytes: 262_144,
        emergencyReserveBytes: 8192,
        retentionAge: TimeSpan.FromMinutes(10),
        maxEvidenceBytes: 4096,
        evidenceAggregateBytes: 32_768,
        evidenceRetentionAge: TimeSpan.FromMinutes(10));

    private string NewRoot()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".ptk-evidence-reconcile-tests-" + Guid.NewGuid().ToString("N"));
        _roots.Add(root);
        return root;
    }

    private static void SeedAwaitingLocalDurableReference(AuditOptions options)
    {
        var supervisorBootId = Guid.NewGuid();
        var sink = new FileAuditJournalSink(options, supervisorBootId);
        var journal = new AuditJournal(
            options,
            new AuditHealth(options),
            sink,
            "local-startup-reconcile-test",
            binaryDigest: null,
            Guid.NewGuid(),
            supervisorBootId);
        var firstEvidence = new ScriptEvidenceStoreProvider(
            new ScriptEvidenceStore(options));
        using (var publication = firstEvidence.Publish("local prior durable reference"))
        {
            AppendRecord(
                journal,
                publication.Reference,
                protectionMode: "local-only",
                configurationIdentity: null);
            // Simulate process loss after the durable append but before the
            // evidence publication state was finalized.
            publication.Dispose();
        }
        journal.Dispose();
        foreach (var path in Directory.GetFiles(
                     options.SpoolDirectory,
                     "ptk-audit-*.jsonl"))
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-20));
        }
    }

    private static string SeedIncompleteStartupTopology(
        AuditOptions options,
        ScriptEvidenceStoreProvider evidence,
        string script)
    {
        using (var publication = evidence.Publish(script))
        {
            // Simulate process loss before the audit append outcome became
            // knowable. The nonzero retained floor below makes absence
            // impossible to prove and must therefore pin this artifact.
        }

        var spool = SecureAuditStorage.PrepareRoot(options.SpoolDirectory);
        using (AuditSpoolQuotaLease.CreateControlAndAcquire(spool))
        {
            var retainedFloor = Path.Combine(
                spool,
                AuditSpoolSegmentIdentity.Create(Guid.NewGuid(), 1).FileName);
            using (SecureAuditStorage.CreateExclusiveFile(retainedFloor))
            {
            }
            File.SetLastWriteTimeUtc(retainedFloor, DateTime.UtcNow.AddHours(-1));
            return retainedFloor;
        }
    }

    private static void AppendRecord(
        AnchoredFixture fixture,
        ScriptEvidenceReference? evidence) => AppendRecord(
            fixture.Journal,
            evidence,
            "anchored",
            ConfigurationIdentity);

    private static void AppendRecord(
        AuditJournal journal,
        ScriptEvidenceReference? evidence,
        string protectionMode,
        string? configurationIdentity)
    {
        Assert.True(journal.TryReserve(
            1,
            out var reservation,
            out var failure),
            failure);
        using (reservation)
        {
            _ = journal.Append(
                reservation!,
                new AuditEventInput
                {
                    EventType = "test.record",
                    Session = new AuditSession(),
                    Actor = new AuditActor { AttributionStrength = "unknown" },
                    Correlation = new AuditCorrelation(),
                    Request = new AuditRequest
                    {
                        OriginalScriptDigest = evidence?.ScriptDigest,
                        ScriptEvidenceId = evidence is null
                            ? null
                            : Guid.Parse(evidence.EvidenceId),
                    },
                    Routing = new AuditRouting(),
                    Outcome = new AuditOutcome
                    {
                        State = "completed",
                        TerminationCertainty = "not_applicable",
                    },
                    Coverage = new AuditCoverage
                    {
                        PtkRequest = false,
                        RootProcessObserved = "not_applicable",
                        DescendantsObserved = "not_applicable",
                        RemoteEffectObserved = "not_applicable",
                    },
                    Audit = new AuditEventHealth
                    {
                        ProtectionMode = protectionMode,
                        ExportConfigurationIdentity = configurationIdentity,
                        HealthState = "healthy",
                    },
                });
        }
    }

    private static int SegmentCount(AuditOptions options) =>
        Directory.GetFiles(options.SpoolDirectory, "ptk-audit-*.jsonl").Length;

    private static string[] AwaitingPaths(AuditOptions options) =>
        Directory.GetFiles(options.EvidenceDirectory, "*.script")
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                return !name.EndsWith(".unreferenced.script", StringComparison.Ordinal) &&
                       !name.EndsWith(".local-committed.script", StringComparison.Ordinal) &&
                       !name.EndsWith(".anchored.script", StringComparison.Ordinal) &&
                       !name.Contains(".anchoring.", StringComparison.Ordinal);
            })
            .ToArray();

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
                throw new TimeoutException("Evidence reconciliation did not complete.");
            await Task.Delay(10);
        }
    }

    private sealed record AnchoredFixture(
        AuditOptions Options,
        AuditJournal Journal,
        AuditExportCheckpointStore Checkpoint,
        ScriptEvidenceStoreProvider Evidence) : IDisposable
    {
        public void Dispose()
        {
            Journal.Dispose();
            Checkpoint.Dispose();
        }
    }
}
