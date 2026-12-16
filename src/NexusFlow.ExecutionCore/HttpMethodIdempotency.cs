using System.Text.Json;

namespace NexusFlow.ExecutionCore;

public static class HttpMethodIdempotency
{
    private static readonly HashSet<string> IdempotentMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "HEAD", "OPTIONS", "TRACE", "PUT", "DELETE"
    };

    public static bool IsIdempotent(string? method, bool destinationHonorsIdempotencyKey = false) =>
        (method is not null && IdempotentMethods.Contains(method)) || destinationHonorsIdempotencyKey;

    public static bool FromConfig(JsonElement config)
    {
        var method = config.TryGetProperty("method", out var methodProperty)
            ? methodProperty.GetString()
            : null;
        var guaranteedKey = config.TryGetProperty("destinationHonorsIdempotencyKey", out var keyProperty)
            && keyProperty.ValueKind == JsonValueKind.True;
        return IsIdempotent(method, guaranteedKey);
    }
}
