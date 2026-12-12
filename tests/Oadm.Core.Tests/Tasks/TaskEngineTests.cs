using System.Collections.Concurrent;

using Oadm.Core.Plugins;
using Oadm.Core.Tasks;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;
using Oadm.Sdk.Vapix;

namespace Oadm.Core.Tests.Tasks;

#pragma warning disable CA1001 // Disposed by xUnit through IAsyncLifetime.DisposeAsync.
public sealed class TaskEngineTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private static readonly TimeSpan Timeout = Eventually.DefaultTimeout;

    private readonly FakeDeviceRepository _devices = new();
    private readonly FakeVapixClientFactory _vapix = new();
    private readonly PluginRegistry _registry = new();
    private ITaskStore _store = new InMemoryTaskStore();
    private TaskEngine? _engine;

    private TaskEngine Engine => _engine ??= new TaskEngine(_store, _registry, _devices, _vapix);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_engine is not null)
        {
            await _engine.DisposeAsync();
        }
    }

    [Fact]
    public async Task RunCreatesOneTaskPerDeviceInOneBatch()
    {
        Register("t.ok", async (ctx, _, ct) =>
        {
            ctx.ReportProgress(50, "half");
            await Task.Yield();
        });
        var ids = _devices.AddMany(3);

        var taskIds = await Engine.RunAsync("t.ok", ids, "{\"a\":1}", "alice@pc", CancellationToken.None);

        Assert.Equal(3, taskIds.Count);
        var records = await WaitAllAsync(taskIds);
        Assert.Equal(ids, records.Select(r => r.DeviceId));
        Assert.Single(records.Select(r => r.BatchId).Distinct());
        Assert.NotEqual(Guid.Empty, records[0].BatchId);
        Assert.All(records, stored =>
        {
            Assert.Equal(TaskState.Done, stored.State);
            Assert.Equal(100, stored.Progress);
            Assert.Equal("alice@pc", stored.Owner);
            Assert.Equal("Test t.ok", stored.Name);
            Assert.Null(stored.PayloadJson); // payloads are never persisted
            Assert.NotNull(stored.StartedUtc);
            Assert.NotNull(stored.FinishedUtc);
            var d = Assert.Single(stored.Devices);
            Assert.Equal(TaskState.Done, d.State);
            Assert.Equal(100, d.Progress);
            Assert.Equal("half", d.Message);
        });
    }

    [Fact]
    public async Task NoTaskStartsWhileTheServerUpdates()
    {
        Register("t.ok", (_, _, _) => Task.CompletedTask);
        var ids = _devices.AddMany(1);

        Engine.HoldStarts("Updating the server to V4.9.0. Try again after the update.");
        var held = await Assert.ThrowsAsync<TasksHeldException>(() => Engine.RunAsync("t.ok", ids, null, "alice@pc", CancellationToken.None));
        Assert.Equal("Updating the server to V4.9.0. Try again after the update.", held.Message);
        Assert.Empty(await Engine.ListAsync(CancellationToken.None));

        Engine.ResumeStarts();
        await WaitAllAsync(await Engine.RunAsync("t.ok", ids, null, "alice@pc", CancellationToken.None));
    }

    [Fact]
    public async Task AHoldWaitsForARunThatPassedTheCheckBeforeIt()
    {
        var store = new GatedStore();
        _store = store;
        Register("t.ok", (_, _, _) => Task.CompletedTask);
        var ids = _devices.AddMany(1);

        var run = Engine.RunAsync("t.ok", ids, null, "alice@pc", CancellationToken.None);
        await Eventually.TrueAsync(() => store.Adds >= 1, "the run is being stored");
        Engine.HoldStarts("Updating the server to V4.9.0.");
        var wait = Engine.WaitForStartsAsync(TimeProvider.System, CancellationToken.None);
        Assert.False(wait.IsCompleted); // the run passed the check before the hold: the hold waits for it

        store.Gate.SetResult();
        await wait;
        var started = await run;
        Assert.Single(started); // counted as a task now: an update refuses with "1 task is running"
    }

    /// <summary>The in-memory store whose AddAsync waits for the test.</summary>
    private sealed class GatedStore : ITaskStore
    {
        private readonly InMemoryTaskStore _inner = new();
        private int _adds;

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Adds => Volatile.Read(ref _adds);

        public async Task AddAsync(TaskRecord task, CancellationToken ct)
        {
            Interlocked.Increment(ref _adds);
            await Gate.Task.WaitAsync(ct);
            await _inner.AddAsync(task, ct);
        }

        public Task UpdateAsync(TaskRecord task, CancellationToken ct) => _inner.UpdateAsync(task, ct);

        public Task<TaskRecord?> GetAsync(Guid id, CancellationToken ct) => _inner.GetAsync(id, ct);

        public Task<IReadOnlyList<TaskRecord>> ListAsync(CancellationToken ct) => _inner.ListAsync(ct);

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct) => _inner.DeleteAsync(id, ct);

        public Task AppendLogAsync(Guid taskId, IReadOnlyList<TaskLogEntry> entries, CancellationToken ct) => _inner.AppendLogAsync(taskId, entries, ct);

        public Task<IReadOnlyList<TaskLogEntry>> GetLogAsync(Guid taskId, CancellationToken ct) => _inner.GetLogAsync(taskId, ct);
    }

    [Theory]
    [InlineData(null, null, 16)]
    [InlineData(3, null, 3)]
    [InlineData(null, 2, 2)]
    [InlineData(5, 1, 1)]
    [InlineData(3, 5, 3)] // a plugin limit never raises the server limit: min(setting, plugin)
    public async Task ParallelismPerPluginIsBounded(int? configured, int? pluginLimit, int expected)
    {
        if (configured is { } max)
        {
            _engine = new TaskEngine(_store, _registry, _devices, _vapix, options: new TaskEngineOptions { MaxParallelTasksPerPlugin = max });
        }

        // The first tasks wait at a gate, so the limit is reached however slow the machine is; once it is, the gate
        // opens and the rest run through (the peak would show any task beyond the limit).
        var current = 0;
        var peak = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plugin = new DelegateTaskPlugin("t.slow", async (_, _, ct) =>
        {
            var now = Interlocked.Increment(ref current);
            InterlockedMax(ref peak, now);
            await gate.Task.WaitAsync(ct);
            Interlocked.Decrement(ref current);
        })
        { Limit = pluginLimit };
        Assert.True(_registry.RegisterTaskPlugin(plugin, new PluginOrigin("test", "1.0.0", null)));

        var taskIds = await Engine.RunAsync("t.slow", _devices.AddMany(40), null, "o", CancellationToken.None);
        await Eventually.TrueAsync(() => Volatile.Read(ref peak) >= expected, $"{expected} tasks running");
        Assert.Equal(expected, Engine.RunningCount("t.slow"));
        gate.SetResult();
        var records = await WaitAllAsync(taskIds);

        Assert.Equal(expected, peak);
        Assert.All(records, r => Assert.Equal(TaskState.Done, r.State));
    }

    [Theory]
    [InlineData(16, null, 16)]
    [InlineData(16, 4, 4)]
    [InlineData(2, 4, 2)]
    [InlineData(300, null, 256)] // clamped to the setting's range
    [InlineData(0, null, 1)]
    public void ParallelLimitIsTheSmallerOfSettingAndPluginLimit(int setting, int? pluginLimit, int expected)
    {
        _engine = new TaskEngine(_store, _registry, _devices, _vapix,
            options: new TaskEngineOptions { MaxParallelTasksPerPluginSource = () => setting });
        var plugin = new DelegateTaskPlugin("t.limit", (_, _, _) => Task.CompletedTask) { Limit = pluginLimit };
        Assert.True(_registry.RegisterTaskPlugin(plugin, new PluginOrigin("test", "1.0.0", null)));
        Assert.True(_registry.TryGetTaskPlugin("t.limit", out var registration));

        Assert.Equal(expected, Engine.ParallelLimit(registration));
    }

    [Fact]
    public async Task AChangedSettingAppliesToNewTasksWithoutARestart()
    {
        var limit = 2;
        _engine = new TaskEngine(_store, _registry, _devices, _vapix,
            options: new TaskEngineOptions { MaxParallelTasksPerPluginSource = () => Volatile.Read(ref limit) });
        var current = 0;
        var peak = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Register("t.live", async (_, _, ct) =>
        {
            InterlockedMax(ref peak, Interlocked.Increment(ref current));
            await Volatile.Read(ref gate).Task.WaitAsync(ct);
            Interlocked.Decrement(ref current);
        });

        var first = await Engine.RunAsync("t.live", _devices.AddMany(12), null, "o", CancellationToken.None);
        await Eventually.TrueAsync(() => Volatile.Read(ref peak) >= 2, "2 tasks running");
        gate.SetResult();
        await WaitAllAsync(first);
        Assert.Equal(2, peak);

        Volatile.Write(ref limit, 5);
        Volatile.Write(ref gate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        Volatile.Write(ref peak, 0);
        var second = await Engine.RunAsync("t.live", _devices.AddMany(20), null, "o", CancellationToken.None);
        await Eventually.TrueAsync(() => Volatile.Read(ref peak) >= 5, "5 tasks running");
        gate.SetResult();
        await WaitAllAsync(second);
        Assert.Equal(5, peak);
    }

    [Fact]
    public async Task QueuedTasksPickUpAChangedLimitAndRunningTasksAreNotInterrupted()
    {
        var limit = 1;
        _engine = new TaskEngine(_store, _registry, _devices, _vapix,
            options: new TaskEngineOptions { MaxParallelTasksPerPluginSource = () => Volatile.Read(ref limit) });
        var started = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Register("t.wait", async (_, _, ct) =>
        {
            Interlocked.Increment(ref started);
            await release.Task.WaitAsync(ct);
        });

        var taskIds = await Engine.RunAsync("t.wait", _devices.AddMany(6), null, "o", CancellationToken.None);
        await WaitUntilAsync(() => Volatile.Read(ref started) == 1);
        await Eventually.StaysTrueAsync(() => Volatile.Read(ref started) == 1, "one task started", TimeSpan.FromMilliseconds(50));

        // Raised: queued tasks start at once (the server host calls RescheduleQueued on a setting change).
        Volatile.Write(ref limit, 4);
        Engine.RescheduleQueued();
        await WaitUntilAsync(() => Volatile.Read(ref started) == 4);
        Assert.Equal(4, Engine.RunningCount("t.wait"));

        // Lowered: the running ones go on, nothing new starts.
        Volatile.Write(ref limit, 1);
        Engine.RescheduleQueued();
        await Eventually.StaysTrueAsync(() => Engine.RunningCount("t.wait") == 4, "4 tasks running", TimeSpan.FromMilliseconds(50));
        var live = await Task.WhenAll(taskIds.Select(id => Engine.GetAsync(id, CancellationToken.None)));
        Assert.Equal(4, live.Count(t => t!.State == TaskState.Running));
        Assert.Equal(2, live.Count(t => t!.State == TaskState.Queued));

        release.SetResult();
        Assert.All(await WaitAllAsync(taskIds), r => Assert.Equal(TaskState.Done, r.State));
        Assert.Equal(6, started);
        Assert.Equal(0, Engine.RunningCount("t.wait"));
    }

    private static Task WaitUntilAsync(Func<bool> condition) => Eventually.TrueAsync(condition, "the condition", Timeout);

    [Fact]
    public async Task TasksBeyondThePluginLimitWaitQueued()
    {
        var started = 0;
        var twoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plugin = new DelegateTaskPlugin("t.firmware", async (_, _, ct) =>
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                twoStarted.SetResult();
            }

            await release.Task.WaitAsync(ct);
        })
        { Limit = 2 };
        Assert.True(_registry.RegisterTaskPlugin(plugin, new PluginOrigin("test", "1.0.0", null)));

        var taskIds = await Engine.RunAsync("t.firmware", _devices.AddMany(4), null, "o", CancellationToken.None);
        await twoStarted.Task.WaitAsync(Timeout);
        await Eventually.StaysTrueAsync(() => Volatile.Read(ref started) == 2, "two tasks started", TimeSpan.FromMilliseconds(50));

        var live = await Task.WhenAll(taskIds.Select(id => Engine.GetAsync(id, CancellationToken.None)));
        Assert.Equal(2, live.Count(t => t!.State == TaskState.Running));
        Assert.Equal(2, live.Count(t => t!.State == TaskState.Queued));

        release.SetResult();
        Assert.All(await WaitAllAsync(taskIds), r => Assert.Equal(TaskState.Done, r.State));
        Assert.Equal(4, started);
    }

    [Fact]
    public async Task TasksOfARunStartInTheOrderOfTheDevices()
    {
        // One at a time: the order of the starts is the queue order. Before the fix every task asked for its slot on its
        // own pool thread, so the devices of a run started in a random order.
        var order = new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        var plugin = new DelegateTaskPlugin("t.order", (_, device, _) =>
        {
            order.Enqueue(device.Id);
            return Task.CompletedTask;
        })
        { Limit = 1 };
        Assert.True(_registry.RegisterTaskPlugin(plugin, new PluginOrigin("test", "1.0.0", null)));
        var devices = _devices.AddMany(40);

        var taskIds = await Engine.RunAsync("t.order", devices, null, "o", CancellationToken.None);
        await WaitAllAsync(taskIds);

        Assert.Equal(devices, order.ToArray());
    }

    [Fact]
    public async Task CancelStopsARunningTaskAndAQueuedOne()
    {
        _engine = new TaskEngine(_store, _registry, _devices, _vapix, options: new TaskEngineOptions { MaxParallelTasksPerPlugin = 2 });
        var started = 0;
        var twoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Register("t.forever", async (_, _, ct) =>
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                twoStarted.SetResult();
            }

            await Task.Delay(System.Threading.Timeout.Infinite, ct);
        });

        var taskIds = await Engine.RunAsync("t.forever", _devices.AddMany(10), null, "o", CancellationToken.None);
        await twoStarted.Task.WaitAsync(Timeout);
        Assert.All(taskIds, id => Assert.True(Engine.IsActive(id))); // queued and running

        // Queued ones first: cancelling a running one first frees its slot, and a queued task not cancelled
        // yet could start in between (a race of the test, not of the engine).
        var live = await Task.WhenAll(taskIds.Select(id => Engine.GetAsync(id, CancellationToken.None)));
        var queuedFirst = live.OrderBy(t => t!.State == TaskState.Queued ? 0 : 1).Select(t => t!.Id).ToList();
        Assert.All(queuedFirst, id => Assert.True(Engine.Cancel(id)));
        var records = await WaitAllAsync(taskIds);

        Assert.All(records, r => Assert.Equal(TaskState.Cancelled, r.State));
        Assert.All(records, r => Assert.Equal(TaskState.Cancelled, r.Devices[0].State));
        Assert.Equal(8, records.Count(r => r.Devices[0].Message == "Cancelled before start."));
        Assert.Equal(2, started);
        Assert.False(Engine.Cancel(taskIds[0]));
        Assert.All(taskIds, id => Assert.False(Engine.IsActive(id)));
    }

    [Fact]
    public async Task CancelForDeviceStopsOnlyThatDevicesTasks()
    {
        var running = new ConcurrentDictionary<Guid, bool>();
        Register("t.hold", async (_, device, ct) =>
        {
            running[device.Id] = true;
            await Task.Delay(System.Threading.Timeout.Infinite, ct);
        });
        var ids = _devices.AddMany(2);
        var taskIds = await Engine.RunAsync("t.hold", ids, null, "o", CancellationToken.None);
        await Eventually.TrueAsync(() => running.Count == 2, "both tasks run");

        Assert.Equal(1, Engine.CancelForDevice(ids[0]));

        var first = (await WaitAllAsync([taskIds[0]]))[0];
        Assert.Equal(TaskState.Cancelled, first.State);
        Assert.True(Engine.IsActive(taskIds[1]));
        Assert.Equal(0, Engine.CancelForDevice(ids[0]));
        Assert.True(Engine.Cancel(taskIds[1]));
        await WaitAllAsync([taskIds[1]]);
    }

    [Fact]
    public async Task OneFailingDeviceNeverFailsTheOthers()
    {
        var ids = _devices.AddMany(4);
        var throwsAsync = ids[1];
        var throwsSync = ids[2];
        Register("t.mixed", (_, device, _) =>
        {
            if (device.Id == throwsSync)
            {
                throw new InvalidOperationException("sync boom");
            }

            return device.Id == throwsAsync ? FailAsync() : Task.CompletedTask;

            static async Task FailAsync()
            {
                await Task.Yield();
                throw new HttpRequestException("async boom");
            }
        });

        var records = await WaitAllAsync(await Engine.RunAsync("t.mixed", ids, null, "o", CancellationToken.None));

        TaskRecord Of(Guid id) => records.Single(r => r.DeviceId == id);
        Assert.Equal(TaskState.Done, Of(ids[0]).State);
        Assert.Equal(TaskState.Done, Of(ids[3]).State);
        Assert.Equal((TaskState.Failed, "async boom"), (Of(throwsAsync).State, Of(throwsAsync).Devices[0].Message));
        Assert.Equal((TaskState.Failed, "sync boom"), (Of(throwsSync).State, Of(throwsSync).Devices[0].Message));
    }

    [Fact]
    public async Task PreconditionsFailTheDeviceWithoutRunningThePlugin()
    {
        var runs = 0;
        Register("t.pre", (_, _, _) =>
        {
            Interlocked.Increment(ref runs);
            return Task.CompletedTask;
        }, canRun: d => d.Status != DeviceStatus.Unreachable);

        var missing = Guid.NewGuid();
        var certChanged = _devices.Add(DeviceStatus.CertificateChanged);
        var unreachable = _devices.Add(DeviceStatus.Unreachable);
        var noCredentials = _devices.Add();
        _vapix.Failing.Add(noCredentials);
        var ok = _devices.Add();

        var records = await WaitAllAsync(await Engine.RunAsync("t.pre", [missing, certChanged, unreachable, noCredentials, ok], null, "o", CancellationToken.None));

        string? Message(Guid id) => records.Single(r => r.DeviceId == id).Devices[0].Message;
        Assert.Equal("The device was removed from OADM.", Message(missing));
        Assert.Contains("certificate", Message(certChanged), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cannot run", Message(unreachable), StringComparison.Ordinal);
        Assert.Equal("No credentials stored for device.", Message(noCredentials));
        Assert.Equal(4, records.Count(r => r.State == TaskState.Failed));
        Assert.Equal(TaskState.Done, records.Single(r => r.DeviceId == ok).State);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task TaskProgressIsTheDeviceProgress()
    {
        var device = _devices.Add();
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Register("t.progress", async (ctx, _, _) =>
        {
            ctx.ReportProgress(60, "sixty");
            ctx.ReportProgress(150); // clamped to 100
            ctx.ReportProgress(60);
            reported.SetResult();
            await release.Task;
        });

        var taskId = await Engine.RunOneAsync("t.progress", [device], null, "o", CancellationToken.None);
        await reported.Task.WaitAsync(Timeout);

        var live = (await Engine.GetAsync(taskId, CancellationToken.None))!;
        Assert.Equal(60, live.Progress);
        Assert.Equal("sixty", live.Devices[0].Message);
        Assert.Equal(60, (await Engine.ListAsync(CancellationToken.None)).Single().Progress);

        release.SetResult();
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);
        Assert.Equal(100, (await Engine.GetAsync(taskId, CancellationToken.None))!.Progress);
    }

    [Fact]
    public async Task MarkCredentialsInvalidClearsTheStoredCredentials()
    {
        var credentials = new RecordingCredentials();
        _engine = new TaskEngine(_store, _registry, _devices, _vapix, credentials: credentials);
        var device = _devices.Add();
        Register("t.reset", (ctx, _, _) =>
        {
            ctx.MarkCredentialsInvalid();
            return Task.CompletedTask;
        });

        var taskId = await Engine.RunOneAsync("t.reset", [device], null, "o", CancellationToken.None);
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal([device], credentials.Invalidated);
        var entry = Assert.Single(await _store.GetLogAsync(taskId, CancellationToken.None));
        Assert.Equal(TaskLogLevel.Warning, entry.Level);
    }

    [Fact]
    public async Task UpdateCredentialsStoresThemAndSwapsTheVapixClient()
    {
        var credentials = new RecordingCredentials();
        _engine = new TaskEngine(_store, _registry, _devices, _vapix, credentials: credentials);
        var device = _devices.Add();
        IVapixClient? before = null;
        IVapixClient? after = null;
        Register("t.password", async (ctx, _, ct) =>
        {
            before = ctx.Vapix;
            await ctx.UpdateCredentialsAsync("root", "N3w-Passw0rd!", ct);
            after = ctx.Vapix;
        });

        var taskId = await Engine.RunOneAsync("t.password", [device], null, "o", CancellationToken.None);
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(TaskState.Done, (await _store.GetAsync(taskId, CancellationToken.None))!.State);
        Assert.Equal([(device, "root", "N3w-Passw0rd!")], credentials.Updated);
        Assert.NotNull(after);
        Assert.NotSame(before, after);
        var log = await _store.GetLogAsync(taskId, CancellationToken.None);
        Assert.Equal("Stored credentials updated (user root).", Assert.Single(log).Message);
        Assert.DoesNotContain(log, e => e.Message.Contains("N3w-Passw0rd!", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CredentialChangesFailTheTaskWhenTheEngineHasNoCredentialStore()
    {
        Register("t.password", (ctx, _, ct) => ctx.UpdateCredentialsAsync("root", "x", ct));

        var taskId = await Engine.RunOneAsync("t.password", [_devices.Add()], null, "o", CancellationToken.None);
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(TaskState.Failed, (await _store.GetAsync(taskId, CancellationToken.None))!.State);
    }

    private async Task<List<TaskRecord>> WaitAllAsync(IReadOnlyList<Guid> taskIds)
    {
        var records = new List<TaskRecord>();
        foreach (var taskId in taskIds)
        {
            await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);
            records.Add((await _store.GetAsync(taskId, CancellationToken.None))!);
        }

        return records;
    }

    private sealed class RecordingCredentials : ITaskDeviceCredentials
    {
        public ConcurrentQueue<Guid> InvalidatedQueue { get; } = new();

        public List<Guid> Invalidated => [.. InvalidatedQueue];

        public List<(Guid, string, string)> Updated { get; } = [];

        public Task InvalidateAsync(Guid deviceId, CancellationToken ct)
        {
            InvalidatedQueue.Enqueue(deviceId);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Guid deviceId, string userName, string password, CancellationToken ct)
        {
            Updated.Add((deviceId, userName, password));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task TaskGoesQueuedRunningDoneOnTheChangeFeed()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Register("t.gate", (_, _, _) => gate.Task);
        var device = _devices.Add();
        using var subscription = Engine.Changes.Subscribe();

        var taskId = await Engine.RunOneAsync("t.gate", [device], null, "o", CancellationToken.None);
        var running = await ReadUntilAsync(subscription, c => c.Task.Devices[0].State == TaskState.Running);
        Assert.Equal(TaskState.Running, running.Task.State);
        Assert.Equal(TaskState.Running, (await Engine.GetAsync(taskId, CancellationToken.None))!.State);

        gate.SetResult();
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);

        var all = Drain(subscription);
        Assert.Equal(TaskState.Done, all[^1].Task.State);

        // A new watcher starts with a snapshot of existing tasks.
        var watched = new List<TaskChange>();
        using var cts = new CancellationTokenSource(Timeout);
        await foreach (var change in Engine.WatchAsync(includeSnapshot: true, cts.Token))
        {
            watched.Add(change);
            break;
        }

        Assert.Equal(TaskChangeKind.Added, watched[0].Kind);
        Assert.Equal(TaskState.Done, watched[0].Task.State);
    }

    [Fact]
    public async Task FirstChangeIsAddedInQueuedState()
    {
        Register("t.ok", (_, _, _) => Task.CompletedTask);
        using var subscription = Engine.Changes.Subscribe();

        var taskId = await Engine.RunOneAsync("t.ok", [_devices.Add()], null, "o", CancellationToken.None);
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);

        var changes = Drain(subscription);
        Assert.Equal(TaskChangeKind.Added, changes[0].Kind);
        Assert.Equal(TaskState.Queued, changes[0].Task.State);
        Assert.Equal(TaskState.Queued, changes[0].Task.Devices[0].State);
        Assert.Contains(changes, c => c.Task.State == TaskState.Running);
        Assert.Equal(TaskState.Done, changes[^1].Task.State);
        Assert.All(changes.Skip(1), c => Assert.Equal(TaskChangeKind.Updated, c.Kind));
    }

    [Fact]
    public async Task ContributedTaskReceivesItsOwner()
    {
        ICorePlugin? seenOwner = null;
        var core = new OwnerCorePlugin(new DelegateTaskPlugin("t.contributed", (ctx, _, _) =>
        {
            seenOwner = ctx.Owner;
            return Task.CompletedTask;
        }));
        Assert.True(_registry.RegisterCorePlugin(core, new PluginOrigin("test", "1.0.0", null)));

        var taskId = await Engine.RunOneAsync("t.contributed", [_devices.Add()], null, "o", CancellationToken.None);
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);

        Assert.Same(core, seenOwner);
    }

    [Fact]
    public async Task InvalidRequestsThrow()
    {
        Register("t.ok", (_, _, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<ArgumentException>(() => Engine.RunAsync("nope", [_devices.Add()], null, "o", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => Engine.RunAsync("t.ok", [], null, "o", CancellationToken.None));
        Assert.Empty(await Engine.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task StoreFailuresDoNotStopTheTask()
    {
        _store = new FlakyStore();
        Register("t.ok", (_, _, _) => Task.CompletedTask);
        using var subscription = Engine.Changes.Subscribe();

        var taskId = await Engine.RunOneAsync("t.ok", [_devices.Add()], null, "o", CancellationToken.None);
        await Engine.WaitForCompletionAsync(taskId, CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(TaskState.Done, Drain(subscription)[^1].Task.State);
    }

    [Fact]
    public async Task DeleteCancelsAnActiveTaskAndRemovesIt()
    {
        Register("t.forever", (_, _, ct) => Task.Delay(System.Threading.Timeout.Infinite, ct));
        using var subscription = Engine.Changes.Subscribe();
        var taskId = await Engine.RunOneAsync("t.forever", [_devices.Add()], null, "o", CancellationToken.None);
        await ReadUntilAsync(subscription, c => c.Task.State == TaskState.Running);

        Assert.True(await Engine.DeleteAsync(taskId, CancellationToken.None).WaitAsync(Timeout));

        Assert.Null(await Engine.GetAsync(taskId, CancellationToken.None));
        var changes = Drain(subscription);
        Assert.Equal(TaskChangeKind.Removed, changes[^1].Kind);
        Assert.Equal(TaskState.Cancelled, changes[^1].Task.State);
        Assert.False(await Engine.DeleteAsync(taskId, CancellationToken.None));
    }

    [Fact]
    public async Task RecoverMarksInterruptedTasksFailed()
    {
        var device = Guid.NewGuid();
        var interrupted = new TaskRecord(
            Guid.NewGuid(), "t.x", "X", TaskState.Running, "o", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, 40, null,
            [new TaskDeviceRecord(device, TaskState.Running, null, 40)]);
        var finished = interrupted with { Id = Guid.NewGuid(), State = TaskState.Done, Progress = 100 };
        await _store.AddAsync(interrupted, CancellationToken.None);
        await _store.AddAsync(finished, CancellationToken.None);

        await Engine.RecoverInterruptedAsync(CancellationToken.None);

        var recovered = (await _store.GetAsync(interrupted.Id, CancellationToken.None))!;
        Assert.Equal(TaskState.Failed, recovered.State);
        Assert.Equal(TaskState.Failed, recovered.Devices[0].State);
        Assert.NotNull(recovered.FinishedUtc);
        Assert.Equal(finished, await _store.GetAsync(finished.Id, CancellationToken.None));
    }

    [Fact]
    public async Task DisposeCancelsRunningTasks()
    {
        Register("t.forever", (_, _, ct) => Task.Delay(System.Threading.Timeout.Infinite, ct));
        var engine = Engine;
        var taskId = await engine.RunOneAsync("t.forever", [_devices.Add()], null, "o", CancellationToken.None);

        await engine.DisposeAsync().AsTask().WaitAsync(Timeout);

        Assert.Equal(TaskState.Cancelled, (await _store.GetAsync(taskId, CancellationToken.None))!.State);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.RunAsync("t.forever", [_devices.Add()], null, "o", CancellationToken.None));
    }

    [Fact]
    public async Task ManagedAddressesAnswerOnlyOtherDevicesOnTheTasksRoute()
    {
        var site = Guid.NewGuid();
        var self = _devices.Add(new Sdk.Testing.FakeDevice { Address = "10.0.0.48" });
        _devices.Add(new Sdk.Testing.FakeDevice { Address = "10.0.0.60", Status = DeviceStatus.Unreachable }); // same route, outside any view
        _devices.Add(new Sdk.Testing.FakeDevice { Address = "10.0.0.61", SiteId = site }); // another route: another network
        IReadOnlySet<string>? used = null;
        Exception? tooMany = null;
        Register("t.addresses", async (ctx, _, ct) =>
        {
            used = await ctx.ManagedAddressesAsync(["10.0.0.48", "10.0.0.60", " 10.0.0.60", "10.0.0.61", "10.0.0.62", "bogus"], ct);
            tooMany = await Record.ExceptionAsync(() => ctx.ManagedAddressesAsync([.. Enumerable.Range(0, 257).Select(i => $"10.1.{i / 256}.{i % 256}")], ct));
        });

        await WaitAllAsync(await Engine.RunAsync("t.addresses", [self], null, "o", CancellationToken.None));

        Assert.True(used!.SetEquals(["10.0.0.60", " 10.0.0.60"]), string.Join(",", used)); // never the task's own device
        Assert.IsType<ArgumentException>(tooMany);
    }

    private void Register(string id, Func<ITaskExecutionContext, IDeviceInfo, CancellationToken, Task> execute, Func<IDeviceInfo, bool>? canRun = null)
    {
        Assert.True(_registry.RegisterTaskPlugin(new DelegateTaskPlugin(id, execute, canRun), new PluginOrigin("test", "1.0.0", null)));
    }

    private static TaskDeviceRecord Device(TaskRecord record, Guid id) => record.Devices.Single(d => d.DeviceId == id);

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    private static async Task<TaskChange> ReadUntilAsync(TaskChangeSubscription subscription, Func<TaskChange, bool> predicate)
    {
        using var cts = new CancellationTokenSource(Timeout);
        await foreach (var change in subscription.Reader.ReadAllAsync(cts.Token))
        {
            if (predicate(change))
            {
                return change;
            }
        }

        throw new InvalidOperationException("Feed completed.");
    }

    private static List<TaskChange> Drain(TaskChangeSubscription subscription)
    {
        var list = new List<TaskChange>();
        while (subscription.Reader.TryRead(out var change))
        {
            list.Add(change);
        }

        return list;
    }

    private static Task WaitUntilAsync(Func<Task<bool>> condition) => Eventually.TrueAsync(condition, "the condition", Timeout);

    private sealed class OwnerCorePlugin(ITaskPlugin contributed) : ICorePlugin
    {
        public string Id => "core.owner";

        public string DisplayName => "Owner";

        public string? IconKey => null;

        public IReadOnlyList<ITaskPlugin> TaskPlugins { get; } = [contributed];

        public Task StartAsync(ICorePluginContext ctx, CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<string?> InvokeAsync(string method, string? payloadJson, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private sealed class FlakyStore : ITaskStore
    {
        private readonly InMemoryTaskStore _inner = new();

        public Task AddAsync(TaskRecord task, CancellationToken ct) => _inner.AddAsync(task, ct);

        public Task UpdateAsync(TaskRecord task, CancellationToken ct) => throw new IOException("disk full");

        public Task<TaskRecord?> GetAsync(Guid id, CancellationToken ct) => _inner.GetAsync(id, ct);

        public Task<IReadOnlyList<TaskRecord>> ListAsync(CancellationToken ct) => _inner.ListAsync(ct);

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct) => _inner.DeleteAsync(id, ct);

        public Task AppendLogAsync(Guid taskId, IReadOnlyList<TaskLogEntry> entries, CancellationToken ct) => _inner.AppendLogAsync(taskId, entries, ct);

        public Task<IReadOnlyList<TaskLogEntry>> GetLogAsync(Guid taskId, CancellationToken ct) => _inner.GetLogAsync(taskId, ct);
    }
}
