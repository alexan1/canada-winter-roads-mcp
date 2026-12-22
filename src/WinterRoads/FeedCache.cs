using System.Collections.Concurrent;

namespace WinterRoads;

/// <summary>A downloaded feed. Warning is set when it is an old copy because the source failed.</summary>
public record Feed<T>(T Data, DateTimeOffset FetchedAt, string? Warning = null);

/// <summary>
/// Keeps each feed in memory for a short time, so many questions cause one download.
/// If a refresh fails, the last copy is served for up to an hour, with a warning.
/// </summary>
public class FeedCache(TimeProvider clock)
{
    private static readonly TimeSpan MaxStale = TimeSpan.FromHours(1);

    private sealed class Entry
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public object? Feed;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public async Task<Feed<T>> GetAsync<T>(
        string key, TimeSpan ttl, Func<CancellationToken, Task<T>> load, CancellationToken ct)
    {
        var entry = _entries.GetOrAdd(key, _ => new Entry());
        await entry.Gate.WaitAsync(ct);
        try
        {
            var cached = entry.Feed as Feed<T>;
            var now = clock.GetUtcNow();
            if (cached is not null && now - cached.FetchedAt < ttl) return cached;

            try
            {
                var fresh = new Feed<T>(await load(ct), now);
                entry.Feed = fresh;
                return fresh;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (cached is null || now - cached.FetchedAt > MaxStale)
                    throw new FeedUnavailableException(key, ex);
                return cached with
                {
                    Warning = $"The {key} source could not be refreshed. This copy was downloaded at {cached.FetchedAt:u}.",
                };
            }
        }
        finally
        {
            entry.Gate.Release();
        }
    }
}

public class FeedUnavailableException(string feed, Exception inner)
    : Exception($"The {feed} source is unavailable right now ({inner.GetType().Name}). This says nothing about actual conditions.", inner);
