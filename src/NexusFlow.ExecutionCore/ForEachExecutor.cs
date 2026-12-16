using System.Collections.Concurrent;
using System.Text.Json;

namespace NexusFlow.ExecutionCore;

public sealed record ForEachResult(JsonElement[] Items, int MaximumObservedConcurrency);

/// <summary>Spike implementation for the 100-item, concurrency-5 scenario.</summary>
public static class ForEachExecutor
{
    public const int MaximumSpikeItems = 100;
    public const int MaximumSpikeConcurrency = 5;

    public static async Task<ForEachResult> ExecuteAsync(
        IReadOnlyList<JsonElement> items,
        int maxItems,
        int maxConcurrency,
        Func<JsonElement, int, CancellationToken, ValueTask<JsonElement>> transform,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(transform);
        if (maxItems is < 1 or > MaximumSpikeItems)
            throw new ArgumentOutOfRangeException(nameof(maxItems), $"The spike allows 1 to {MaximumSpikeItems} items.");
        if (maxConcurrency is < 1 or > MaximumSpikeConcurrency)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), $"The spike allows concurrency from 1 to {MaximumSpikeConcurrency}.");
        if (items.Count > maxItems)
            throw new InvalidOperationException($"ForEach received {items.Count} items, above maxItems={maxItems}.");

        var results = new JsonElement[items.Count];
        var active = 0;
        var maximumObserved = 0;
        await Parallel.ForEachAsync(
            Enumerable.Range(0, items.Count),
            new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = cancellationToken },
            async (index, token) =>
            {
                var nowActive = Interlocked.Increment(ref active);
                UpdateMaximum(ref maximumObserved, nowActive);
                try
                {
                    results[index] = await transform(items[index], index, token).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            }).ConfigureAwait(false);

        return new ForEachResult(results, maximumObserved);
    }

    private static void UpdateMaximum(ref int target, int candidate)
    {
        var observed = Volatile.Read(ref target);
        while (candidate > observed)
        {
            var previous = Interlocked.CompareExchange(ref target, candidate, observed);
            if (previous == observed)
                return;
            observed = previous;
        }
    }
}
