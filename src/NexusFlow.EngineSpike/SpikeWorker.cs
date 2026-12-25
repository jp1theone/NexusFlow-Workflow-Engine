using System.Text.Json;
using NexusFlow.ExecutionCore;

namespace NexusFlow.EngineSpike;

/// <summary>Minimal interpreter for the node subset exercised by the Sprint 2 spike.</summary>
public sealed class SpikeWorker
{
    private readonly PostgresSpikeStore _store;
    private readonly ISpikeExternalCall _externalCall;
    private readonly TimeSpan _leaseDuration;
    private readonly string _workerId;

    public SpikeWorker(
        PostgresSpikeStore store,
        string workerId,
        ISpikeExternalCall externalCall,
        TimeSpan? leaseDuration = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _externalCall = externalCall ?? throw new ArgumentNullException(nameof(externalCall));
        _workerId = string.IsNullOrWhiteSpace(workerId)
            ? throw new ArgumentException("Worker id is required.", nameof(workerId))
            : workerId;
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(30);
        if (_leaseDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
    }

    public async Task<bool> RunOneAsync(CancellationToken cancellationToken = default)
    {
        var claim = await _store.ClaimNextAsync(_workerId, _leaseDuration, cancellationToken)
            .ConfigureAwait(false);
        if (claim is null)
            return false;

        JsonElement output;
        switch (claim.NodeType)
        {
            case "ManualTrigger":
            case "Transform":
            case "End":
                output = SpikeJson.Clone(claim.Input);
                break;
            case "HttpRequest":
                if (!await _store.MarkExternalIntentAsync(claim, cancellationToken).ConfigureAwait(false))
                    return true; // Lease was lost before the side effect; a later claim will recover it.
                output = await _externalCall.SendAsync(
                    claim.IdempotencyKey ?? throw new InvalidOperationException("HTTP node has no stable idempotency key."),
                    claim.Input,
                    cancellationToken).ConfigureAwait(false);
                break;
            case "ForEach":
                var items = claim.Input.ValueKind == JsonValueKind.Array
                    ? claim.Input.EnumerateArray().Select(SpikeJson.Clone).ToArray()
                    : [];
                var maxItems = SpikeJson.ReadConfigValue<int>(claim.Config, "maxItems");
                var maxConcurrency = SpikeJson.ReadConfigValue<int>(claim.Config, "maxConcurrency");
                var result = await ForEachExecutor.ExecuteAsync(items, maxItems, maxConcurrency is > 0 ? maxConcurrency : 5,
                    (item, _, _) => ValueTask.FromResult(item), cancellationToken).ConfigureAwait(false);
                output = SpikeJson.FromObject(result.Items);
                break;
            default:
                throw new InvalidOperationException($"Unsupported spike node '{claim.NodeType}'.");
        }

        await _store.CompleteStepAsync(claim, output, cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Test adapter that applies a side effect at most once per stable key.</summary>
public sealed class InMemoryIdempotentExternalCall : ISpikeExternalCall
{
    private readonly Dictionary<string, JsonElement> _results = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public int SideEffectCount { get; private set; }

    public ValueTask<JsonElement> SendAsync(string idempotencyKey, JsonElement input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_results.TryGetValue(idempotencyKey, out var prior))
                return ValueTask.FromResult(SpikeJson.Clone(prior));
            SideEffectCount++;
            var result = SpikeJson.Clone(input);
            _results.Add(idempotencyKey, result);
            return ValueTask.FromResult(result);
        }
    }
}
