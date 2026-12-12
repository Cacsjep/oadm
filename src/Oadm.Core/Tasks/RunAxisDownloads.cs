using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;

using Oadm.Sdk.Plugins;

namespace Oadm.Core.Tasks;

/// <summary>
/// The <see cref="IAxisDownloads"/> of the tasks of one run (docs/spec/myaxis.md "For plugins"): the user's sign-in is read
/// once per run and kept for <see cref="KeepFor"/> (then read again, so a sign-in during a long run counts),
/// not once per device. A failed read is logged and the run's tasks get no downloads: a plugin that does not use them never
/// fails for it. Thread safe.
/// </summary>
internal sealed partial class RunAxisDownloads(MyAxis.IAxisDownloadSource source, TimeProvider time, ILogger logger, CancellationToken stopping)
    : RunUserCache<IAxisDownloads>(time, stopping)
{
    /// <summary>How long one read of the sign-in serves the tasks of a run.</summary>
    public static TimeSpan KeepFor => RunUserCacheTimes.KeepFor;

    protected override async Task<IAxisDownloads?> ReadAsync(Guid userId, string userName, CancellationToken ct) =>
        await source.ForUserAsync(userId, ct).ConfigureAwait(false);

    protected override void LogFailed(Exception ex, Guid userId) => LogReadFailed(ex, userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MyAxis: the sign-in of user {UserId} could not be read; the run's tasks get no downloads from axis.com")]
    private partial void LogReadFailed(Exception ex, Guid userId);
}

/// <summary>
/// <see cref="IAxisDeveloperMode"/> of the tasks of one run (docs/spec/development-center.md), read like
/// <see cref="RunAxisDownloads"/>: once per run and user, kept for a minute; a failed read gives the run's tasks none.
/// </summary>
internal sealed partial class RunAxisDeveloperMode(MyAxis.IAxisServicesSource source, TimeProvider time, ILogger logger, CancellationToken stopping)
    : RunUserCache<IAxisDeveloperMode>(time, stopping)
{
    protected override async Task<IAxisDeveloperMode?> ReadAsync(Guid userId, string userName, CancellationToken ct) =>
        (await source.ForUserAsync(userId, userName, string.Empty, ct).ConfigureAwait(false)).DeveloperMode;

    protected override void LogFailed(Exception ex, Guid userId) => LogReadFailed(ex, userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MyAxis: the sign-in of user {UserId} could not be read; the run's tasks get no Developer Mode")]
    private partial void LogReadFailed(Exception ex, Guid userId);
}

/// <summary>The times of <see cref="RunUserCache{T}"/>.</summary>
internal static class RunUserCacheTimes
{
    /// <summary>How long one read of the sign-in serves the tasks of a run.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(1);
}

/// <summary>One read per run and user of something that depends on the user's MyAxis sign-in, kept for <see cref="RunUserCacheTimes.KeepFor"/>.</summary>
internal abstract class RunUserCache<T>(TimeProvider time, CancellationToken stopping)
    where T : class
{
    private readonly ConcurrentDictionary<(Guid Batch, Guid User), Entry> _runs = new();

    /// <summary>The value for the run <paramref name="batchId"/> started by <paramref name="userId"/>; null when the read failed.</summary>
    public Task<T?> ForAsync(Guid batchId, Guid userId, CancellationToken ct) => ForAsync(batchId, userId, string.Empty, ct);

    /// <inheritdoc cref="ForAsync(Guid, Guid, CancellationToken)"/>
    public Task<T?> ForAsync(Guid batchId, Guid userId, string userName, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var (key, old) in _runs)
        {
            if (now - old.At >= RunUserCacheTimes.KeepFor)
            {
                _runs.TryRemove(new KeyValuePair<(Guid, Guid), Entry>(key, old));
            }
        }

        var entry = _runs.GetOrAdd((batchId, userId), static (key, state) =>
            new Entry(new Lazy<Task<T?>>(() => state.Self.SafeReadAsync(key.User, state.Name)), state.Now), (Self: this, Now: now, Name: userName));
        return entry.Value.Value.WaitAsync(ct);
    }

    protected abstract Task<T?> ReadAsync(Guid userId, string userName, CancellationToken ct);

    protected abstract void LogFailed(Exception ex, Guid userId);

    /// <summary>One read for the run, cancelled only when the server stops (not by the device task that started it).</summary>
    private async Task<T?> SafeReadAsync(Guid userId, string userName)
    {
        try
        {
            return await ReadAsync(userId, userName, stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return null;
        }
#pragma warning disable CA1031 // A failed read must not fail a task that does not use it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(ex, userId);
            return null;
        }
    }

    private sealed record Entry(Lazy<Task<T?>> Value, DateTimeOffset At);
}
