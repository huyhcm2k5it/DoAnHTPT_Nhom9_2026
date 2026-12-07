using De6.Booking.Domain;
using De6.Cluster.Control;
using De6.Cluster.Replication;
using De6.Contracts;

namespace De6.Domain.UnitTests;

internal static partial class Program
{
    private static readonly TimeSpan GenerationTestDeadline = TimeSpan.FromSeconds(5);

    private static async Task RunRecoveryGenerationTests()
    {
        foreach (bool reactivate in new[] { false, true })
        await RunTestAsync($"Late preflight failure preserves the new recovery generation, reactivate={reactivate}", async () =>
        {
            var control = ReviewReadyControl(3);
            var store = new GenerationStore(control);
            var started = GenerationSignal();
            var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store,
                new ReviewReplicaSender { Online = true }, backupPreflight: (_, _, _) =>
                { started.TrySetResult(); return response.Task.WaitAsync(GenerationTestDeadline); });
            var pending = coordinator.SubmitAsync(GenerationHold(1), default);
            await started.Task.WaitAsync(GenerationTestDeadline);
            await control.BeginMaintenanceAsync(0).WaitAsync(GenerationTestDeadline);
            var context = GenerationContext(0);
            control.InstallRecoveryContext(context, DateTimeOffset.UtcNow.AddMinutes(1));
            if (reactivate) GenerationReactivate(control);
            response.SetException(new IOException("Old preflight completed after Freeze"));
            AssertEqual(TransportStatus.Unknown, (await pending.WaitAsync(GenerationTestDeadline)).Status);
            AssertEqual(0, store.Inner.AppliedEvents.Count);
            AssertEqual(0L, control.Snapshot.StableIndex);
            AssertEqual(reactivate ? ServingRole.PrimaryReady : ServingRole.Maintenance, control.Snapshot.Role);
            AssertEqual(reactivate, control.CanServe);
            if (!reactivate) using (control.EnterReplay(new(1, new string('1', 64)), context)) { }
        });

        await RunTestAsync("Freeze after stable publication preserves Maintenance and its exact replay context", async () =>
        {
            var control = ReviewReadyControl(3);
            var store = new GenerationStore(control);
            var context = GenerationContext(1);
            store.AfterStable = async () =>
            {
                await control.BeginMaintenanceAsync(1).WaitAsync(GenerationTestDeadline);
                control.InstallRecoveryContext(context, DateTimeOffset.UtcNow.AddMinutes(1));
            };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store,
                new ReviewReplicaSender { Online = true });
            var reply = await coordinator.SubmitAsync(GenerationHold(1), default).WaitAsync(GenerationTestDeadline);
            AssertEqual(TransportStatus.Unknown, reply.Status);
            AssertEqual(1L, control.Snapshot.StableIndex);
            AssertEqual(1, store.Inner.AppliedEvents.Count);
            AssertEqual(ServingRole.Maintenance, control.Snapshot.Role);
            using (control.EnterReplay(new(1, new string('1', 64)), context)) { }
        });

        await RunTestAsync("Queued requests from before Freeze cannot Apply after same-epoch activation", async () =>
        {
            var control = ReviewReadyControl(3);
            var old = control.CaptureServingAuthority()!.Value;
            var store = new GenerationStore(control);
            var started = GenerationSignal();
            var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int probes = 0;
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store,
                new ReviewReplicaSender { Online = true }, backupPreflight: (_, _, _) =>
                {
                    if (Interlocked.Increment(ref probes) != 1) return Task.FromResult(true);
                    started.TrySetResult(); return response.Task.WaitAsync(GenerationTestDeadline);
                });
            var running = coordinator.SubmitAsync(GenerationHold(1), default);
            await started.Task.WaitAsync(GenerationTestDeadline);
            var queued = coordinator.SubmitAsync(GenerationHold(2), default);
            await control.BeginMaintenanceAsync(0).WaitAsync(GenerationTestDeadline);
            GenerationReactivate(control);
            var current = control.CaptureServingAuthority()!.Value;
            AssertEqual(old.Authority, current.Authority);
            AssertTrue(old.Generation != current.Generation);
            response.SetResult(true);
            AssertEqual(TransportStatus.ClusterNotReady, (await running.WaitAsync(GenerationTestDeadline)).Status);
            AssertEqual(TransportStatus.ClusterNotReady, (await queued.WaitAsync(GenerationTestDeadline)).Status);
            AssertEqual(0, store.Inner.AppliedEvents.Count);
            AssertEqual(TransportStatus.Final,
                (await coordinator.SubmitAsync(GenerationHold(3), default).WaitAsync(GenerationTestDeadline)).Status);
            AssertEqual(1, store.Inner.AppliedEvents.Count);
        });

        await RunTestAsync("Primary lease admission rejects a generation changed after the coordinator precheck", async () =>
        {
            var control = ReviewReadyControl(3);
            var store = new GenerationStore(control)
            {
                BeforeApply = async () =>
                {
                    await control.BeginMaintenanceAsync(0).WaitAsync(GenerationTestDeadline);
                    GenerationReactivate(control);
                }
            };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store,
                new ReviewReplicaSender { Online = true });
            AssertEqual(TransportStatus.Unknown,
                (await coordinator.SubmitAsync(GenerationHold(1), default).WaitAsync(GenerationTestDeadline)).Status);
            AssertEqual(0, store.Inner.AppliedEvents.Count);
            AssertEqual(ServingRole.PrimaryReady, control.Snapshot.Role);
            AssertEqual(0L, control.Snapshot.LastAppliedIndex);
        });

        await RunTestAsync("A current-generation Apply failure still closes the serving gate", async () =>
        {
            var control = ReviewReadyControl(3);
            var store = new GenerationStore(control) { InApply = () => throw new IOException("Current operation failed") };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store,
                new ReviewReplicaSender { Online = true });
            AssertEqual(TransportStatus.Unknown,
                (await coordinator.SubmitAsync(GenerationHold(1), default).WaitAsync(GenerationTestDeadline)).Status);
            AssertEqual(ServingRole.BlockedUncertain, control.Snapshot.Role);
            AssertEqual("UNCERTAIN_OPERATION", control.Snapshot.BlockReason);
            AssertTrue(!control.CanServe);
        });

        await RunTestAsync("A real storage fault under the lease is not hidden by a waiting Freeze", async () =>
        {
            var control = ReviewReadyControl(3);
            var entered = GenerationSignal(); var fail = GenerationSignal();
            var store = new GenerationStore(control)
            {
                InApply = async () =>
                {
                    entered.TrySetResult();
                    await fail.Task.WaitAsync(GenerationTestDeadline);
                    control.Block("STORAGE_FAULT");
                    throw new IOException("Storage failure while SQL lease is active");
                }
            };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store,
                new ReviewReplicaSender { Online = true });
            var running = coordinator.SubmitAsync(GenerationHold(1), default);
            await entered.Task.WaitAsync(GenerationTestDeadline);
            var freeze = control.BeginMaintenanceAsync(0);
            AssertEqual(ServingRole.Maintenance, control.Snapshot.Role);
            AssertTrue(!freeze.IsCompleted);
            fail.TrySetResult();
            AssertEqual(TransportStatus.Unknown, (await running.WaitAsync(GenerationTestDeadline)).Status);
            await GenerationThrowsAsync<InvalidOperationException>(() => freeze);
            AssertEqual(ServingRole.BlockedUncertain, control.Snapshot.Role);
            AssertEqual("STORAGE_FAULT", control.Snapshot.BlockReason);
            AssertEqual(0, store.Inner.AppliedEvents.Count);
        });

        await RunTestAsync("A first fatal replication response cannot clear a newer frozen context", async () =>
        {
            var control = ReviewReadyControl(3); var context = GenerationContext(1);
            var sender = new ReviewReplicaSender
            {
                Override = entry => Task.FromResult(new ReplicationOutcome(new AppliedReceipt(2, entry.Epoch,
                    entry.Epoch, entry.LogIndex, entry.EventId, entry.EventHash, null))
                {
                    PeerResponses = new FreezeBeforeConflict(() =>
                    {
                        control.Block("OPERATOR_FENCED");
                        control.BeginMaintenanceAsync(1).WaitAsync(GenerationTestDeadline).GetAwaiter().GetResult();
                        control.InstallRecoveryContext(context, DateTimeOffset.UtcNow.AddMinutes(1));
                    })
                })
            };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control,
                new GenerationStore(control), sender);
            AssertEqual(TransportStatus.Unknown,
                (await coordinator.SubmitAsync(GenerationHold(1), default).WaitAsync(GenerationTestDeadline)).Status);
            AssertEqual(ServingRole.Maintenance, control.Snapshot.Role);
            AssertEqual(0L, control.Snapshot.StableIndex);
            using (control.EnterReplay(new(1, new string('1', 64)), context)) { }
        });

        foreach (string query in new[] { "seats", "reservations", "page", "result" })
        await RunTestAsync($"Authoritative {query} read rejects a same-epoch generation change before return", async () =>
        {
            var control = ReviewReadyControl(3); var store = new GenerationStore(control);
            async Task ChangeGeneration()
            {
                await control.BeginMaintenanceAsync(0).WaitAsync(GenerationTestDeadline);
                GenerationReactivate(control);
            }
            if (query == "seats") store.AfterSeats = ChangeGeneration;
            else if (query == "result") store.AfterFind = ChangeGeneration;
            else store.AfterReservations = ChangeGeneration;
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store,
                new ReviewReplicaSender { Online = true });
            if (query == "result")
                AssertEqual(TransportStatus.ClusterNotReady,
                    (await coordinator.GetResultAsync(Guid.NewGuid(), "A").WaitAsync(GenerationTestDeadline)).Status);
            else await GenerationThrowsAsync<InvalidOperationException>(async () =>
            {
                if (query == "seats") await coordinator.GetSeatsAsync();
                else if (query == "page") await coordinator.GetMyReservationsPageAsync("A");
                else await coordinator.GetMyReservationsAsync("A");
            });
            AssertTrue(control.CanServe);
            AssertEqual(0, store.Inner.AppliedEvents.Count);
        });

        await RunTestAsync("Stale backup and SQL health probes cannot change a same-epoch activation", async () =>
        {
            var control = ReviewReadyControl(3);
            var old = control.CaptureServingAuthority()!.Value;
            long oldGeneration = control.StateGeneration;
            await control.BeginMaintenanceAsync(0).WaitAsync(GenerationTestDeadline);
            GenerationReactivate(control);
            var current = control.CapturePrimaryAuthority()!.Value;
            AssertEqual(old.Authority, current.Authority);
            control.ReportBackupAvailability(current, 0, false);
            control.ReportBackupAvailability(old, 0, true);
            AssertTrue(!control.CanServe);
            control.ReportBackupAvailability(current, 0, true);
            control.ReportBackupAvailability(old, 0, false);
            AssertTrue(control.CanServe);
            AssertTrue(!control.TryBlockUncertain(old));
            AssertTrue(!control.ReportStorageHealth(oldGeneration, false));
            AssertTrue(control.StorageHealthy && control.CanServe);
            AssertTrue(control.ReportStorageHealth(current.Generation, false));
            AssertTrue(!control.StorageHealthy && !control.CanServe);
            AssertTrue(!control.ReportStorageHealth(oldGeneration, true));
            AssertTrue(!control.StorageHealthy);
            AssertTrue(control.ReportStorageHealth(control.StateGeneration, true));
            AssertTrue(control.StorageHealthy && !control.CanServe);
            AssertEqual("SQL_HEALTH_CHECK_FAILED", control.Snapshot.BlockReason);
        });

        await RunTestAsync("Stable publication atomically rejects the old generation even at the same next index", async () =>
        {
            var control = ReviewReadyControl(3);
            var old = control.CaptureServingAuthority()!.Value;
            await control.BeginMaintenanceAsync(0).WaitAsync(GenerationTestDeadline);
            GenerationReactivate(control);
            var current = control.CaptureServingAuthority()!.Value;
            using (control.EnterAdmittedPrimary(current, 1)) control.RecordLocalAppliedIndex(1);
            GenerationThrows<InvalidOperationException>(() => control.PublishStableIndex(old, 1));
            AssertEqual(0L, control.Snapshot.StableIndex);
            control.PublishStableIndex(current, 1);
            AssertEqual(1L, control.Snapshot.StableIndex);
            AssertTrue(control.CanServe);
        });
    }

    private static TaskCompletionSource GenerationSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static AuthenticatedCommand GenerationHold(int seat) =>
        Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", seat);

    private static void GenerationReactivate(ClusterControl control)
    {
        var authority = new AcceptedAuthority(1, 3);
        var manifest = new RecoveryManifest(Guid.NewGuid(), Fixtures.SampleDatasetId, RecoveryRunKind.Bootstrap,
            null, authority, new[] { 1, 2, 3 }, StorageSchema.CurrentVersion, 0, ClusterRecoveryPlanner.SeedHash(Fixtures.SampleDatasetId), new byte[32]);
        var readbacks = new[] { 1, 2, 3 }.Select(id => new RecoveryManifestReadback(id, manifest,
            authority, StorageSchema.CurrentVersion, 0, manifest.HeadHash, manifest.BusinessDigest, true, true));
        control.ApplyVerifiedActivation(RecoveryManifestReadbackVerifier.Verify(manifest, readbacks));
    }

    private static RecoveryContext GenerationContext(long index) => new(Guid.NewGuid(), Fixtures.SampleDatasetId,
        1, 3, 1, 3, index, new byte[32], index, new byte[32]);

    private static void GenerationThrows<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static async Task GenerationThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action().WaitAsync(GenerationTestDeadline); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    // Fake SQL I/O, actual admission gate and coordinator. Hooks pause only outside a
    // lease unless a test deliberately verifies a genuine fault while that lease is held.
    private sealed class GenerationStore(ClusterControl control) : De6.Booking.Domain.IBookingStore
    {
        internal readonly FakeBookingStore Inner = new();
        internal Func<Task>? BeforeApply, InApply, AfterStable, AfterSeats, AfterReservations, AfterFind;
        public long GetStableIndex() => control.Snapshot.StableIndex;

        public async Task<StoreApplyResult> DecideAndApplyAsync(AuthenticatedCommand command,
            ServingAuthorityStamp stamp, long index, CancellationToken token = default)
        {
            if (BeforeApply is not null) await BeforeApply();
            using var lease = control.EnterAdmittedPrimary(stamp, index);
            if (InApply is not null) await InApply();
            var result = await Inner.DecideAndApplyAsync(command, stamp, index, token);
            control.RecordLocalAppliedIndex(index);
            return result;
        }

        public async Task MarkStableAsync(long index, ServingAuthorityStamp stamp, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            control.PublishStableIndex(stamp, index);
            await Inner.MarkStableAsync(index, stamp, token);
            if (AfterStable is not null) await AfterStable();
        }

        public async ValueTask<ExistingRequestRecord?> FindByRequestIdAsync(Guid id, CancellationToken token = default)
        {
            var result = await Inner.FindByRequestIdAsync(id, token);
            if (AfterFind is not null) await AfterFind();
            return result is null ? null : result with { IsStable = result.LogIndex <= GetStableIndex() };
        }

        public async ValueTask<StableSnapshot> ReadSeatsSnapshotAsync(long index, CancellationToken token = default)
        {
            var result = await Inner.ReadSeatsSnapshotAsync(index, token);
            if (AfterSeats is not null) await AfterSeats();
            return result;
        }

        public async ValueTask<StableReservationsSnapshot> ReadReservationsSnapshotAsync(string owner, long index,
            CancellationToken token = default)
        {
            var result = await Inner.ReadReservationsSnapshotAsync(owner, index, token);
            if (AfterReservations is not null) await AfterReservations();
            return result;
        }
    }
}
