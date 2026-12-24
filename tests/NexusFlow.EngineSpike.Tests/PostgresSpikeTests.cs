using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NexusFlow.Domain;
using Npgsql;

namespace NexusFlow.EngineSpike.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PostgresSpikeTests
{
    [TestMethod]
    public async Task ExternalCallRecoveryUsesIdempotencyAndFencing()
    {
        RequireDockerSpikeOptIn();
        await using var store = new PostgresSpikeStore(GetConnectionString());
        await store.InitializeAsync();

        var tenantId = Guid.NewGuid();
        var input = JsonDocument.Parse("{\"value\":1}").RootElement.Clone();
        var idempotent = await store.CreateExecutionAsync(tenantId, Workflow("PUT"), input);
        var trigger = await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(trigger);
        Assert.AreEqual("trigger", trigger.NodeId);
        Assert.IsTrue(await store.CompleteStepAsync(trigger, input));

        var staleClaim = await store.ClaimNextAsync("worker-a", TimeSpan.FromMilliseconds(100));
        Assert.IsNotNull(staleClaim);
        Assert.AreEqual("request", staleClaim.NodeId);
        Assert.IsTrue(await store.MarkExternalIntentAsync(staleClaim));
        await Task.Delay(150);
        var recoveredClaim = await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(recoveredClaim);
        Assert.AreEqual("request", recoveredClaim.NodeId);
        Assert.IsTrue(recoveredClaim.IsIdempotent);
        Assert.AreEqual(staleClaim.IdempotencyKey, recoveredClaim.IdempotencyKey);
        Assert.IsTrue(recoveredClaim.FencingToken > staleClaim.FencingToken);
        Assert.IsFalse(await store.CompleteStepAsync(staleClaim, input), "A stale worker must not write after recovery.");
        Assert.IsTrue(await store.CompleteStepAsync(recoveredClaim, input));
        var end = await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(end);
        Assert.AreEqual("end", end.NodeId);
        Assert.IsTrue(await store.CompleteStepAsync(end, input));
        Assert.AreEqual(RunStatus.Completed, await store.GetExecutionStatusAsync(idempotent.ExecutionId));

        var ambiguous = await store.CreateExecutionAsync(tenantId, Workflow("POST"), input);
        trigger = await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(2));
        Assert.IsNotNull(trigger);
        Assert.IsTrue(await store.CompleteStepAsync(trigger, input));
        var postClaim = await store.ClaimNextAsync("worker-a", TimeSpan.FromMilliseconds(100));
        Assert.IsNotNull(postClaim);
        Assert.IsTrue(await store.MarkExternalIntentAsync(postClaim));
        await Task.Delay(150);
        Assert.IsNull(await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(2)));
        Assert.AreEqual(StepStatus.Unknown,
            (await store.GetStepsAsync(ambiguous.ExecutionId)).Single(step => step.NodeId == "request").Status);
        Assert.AreEqual(RunStatus.WaitingUnknown, await store.GetExecutionStatusAsync(ambiguous.ExecutionId));
    }

    [TestMethod]
    public async Task FairClaimAllowsOtherTenantToProgress()
    {
        RequireDockerSpikeOptIn();
        await using var store = new PostgresSpikeStore(GetConnectionString());
        await store.InitializeAsync();

        var input = JsonDocument.Parse("{}").RootElement.Clone();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await store.CreateExecutionAsync(tenantA, Workflow("GET"), input);
        await store.CreateExecutionAsync(tenantA, Workflow("GET"), input);
        await store.CreateExecutionAsync(tenantB, Workflow("GET"), input);

        var first = await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(5));
        var second = await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(5));
        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
        Assert.AreNotEqual(first.TenantId, second.TenantId,
            "A tenant with queued work must progress before a tenant receives a second claim.");
        Assert.IsTrue(await store.CompleteStepAsync(first, first.Input));
        Assert.IsTrue(await store.CompleteStepAsync(second, second.Input));
        while (await store.ClaimNextAsync("worker-drain", TimeSpan.FromSeconds(5)) is { } claim)
            Assert.IsTrue(await store.CompleteStepAsync(claim, claim.Input));
    }

    [TestMethod]
    public async Task DatabaseAccessLossDuringExternalCallRecoversWithSameIdempotencyKey()
    {
        RequireDockerSpikeOptIn();
        var adminConnectionString = new NpgsqlConnectionStringBuilder(GetConnectionString());
        await using (var schemaStore = new PostgresSpikeStore(adminConnectionString.ConnectionString))
            await schemaStore.InitializeAsync();

        await using var connectionGate = new TcpConnectionGate(
            adminConnectionString.Host ?? throw new InvalidOperationException("PostgreSQL host is required."),
            adminConnectionString.Port);
        await connectionGate.StartAsync();
        var workerConnectionString = new NpgsqlConnectionStringBuilder(adminConnectionString.ConnectionString)
        {
            Host = IPAddress.Loopback.ToString(),
            Port = connectionGate.Port,
            Pooling = false
        }.ConnectionString;
        await using var store = new PostgresSpikeStore(workerConnectionString);
        var input = JsonDocument.Parse("{\"value\":42}").RootElement.Clone();
        var execution = await store.CreateExecutionAsync(Guid.NewGuid(), Workflow("PUT"), input);
        var external = new GatedIdempotentExternalCall();
        var lease = TimeSpan.FromMilliseconds(300);
        var firstWorker = new SpikeWorker(store, "worker-before-db-loss", external, lease);

        Assert.IsTrue(await firstWorker.RunOneAsync(), "The trigger should complete before the HTTP step.");
        var inFlight = firstWorker.RunOneAsync();
        var firstKey = await external.FirstCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        connectionGate.BlockNewConnections();
        await Task.Delay(lease + TimeSpan.FromMilliseconds(100));
        external.Release();

        NpgsqlException? completionFailure = null;
        try
        {
            await inFlight;
        }
        catch (NpgsqlException exception)
        {
            completionFailure = exception;
        }
        Assert.IsNotNull(completionFailure,
            "The worker must observe the dropped PostgreSQL connection when it persists the external result.");

        connectionGate.RestoreConnections();
        var recoveryWorker = new SpikeWorker(store, "worker-after-db-restore", external, TimeSpan.FromSeconds(2));
        while (await recoveryWorker.RunOneAsync())
        {
        }

        Assert.AreEqual(2, external.CallCount, "The recovered HTTP step should reuse the idempotent operation.");
        Assert.AreEqual(1, external.SideEffectCount, "The provider fake should apply the external effect once.");
        CollectionAssert.AreEqual(new[] { firstKey, firstKey }, external.Keys.ToArray());
        Assert.AreEqual(RunStatus.Completed, await store.GetExecutionStatusAsync(execution.ExecutionId));
    }

    private static void RequireDockerSpikeOptIn()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NEXUSFLOW_POSTGRES_CONNECTION_STRING")))
            Assert.Inconclusive("Set NEXUSFLOW_POSTGRES_CONNECTION_STRING to run PostgreSQL integration scenarios.");
    }

    private static string GetConnectionString() =>
        Environment.GetEnvironmentVariable("NEXUSFLOW_POSTGRES_CONNECTION_STRING")!;

    private static WorkflowDefinition Workflow(string method) => new(1, "spike",
        [
            new("trigger", "ManualTrigger", new Dictionary<string, object?>()),
            new("request", "HttpRequest", new Dictionary<string, object?> { ["method"] = method }),
            new("end", "End", new Dictionary<string, object?>())
        ],
        [new("trigger", "request"), new("request", "end")]);
}

internal sealed class GatedIdempotentExternalCall : ISpikeExternalCall
{
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, JsonElement> _results = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly List<string> _keys = [];
    private int _callCount;
    private int _sideEffectCount;

    public TaskCompletionSource<string> FirstCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int CallCount => Volatile.Read(ref _callCount);
    public int SideEffectCount => Volatile.Read(ref _sideEffectCount);
    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_gate)
                return _keys.ToArray();
        }
    }

    public async ValueTask<JsonElement> SendAsync(
        string idempotencyKey,
        JsonElement input,
        CancellationToken cancellationToken)
    {
        JsonElement result;
        lock (_gate)
        {
            _keys.Add(idempotencyKey);
            Interlocked.Increment(ref _callCount);
            if (!_results.TryGetValue(idempotencyKey, out result))
            {
                result = SpikeJson.Clone(input);
                _results.Add(idempotencyKey, result);
                Interlocked.Increment(ref _sideEffectCount);
            }
        }

        FirstCallStarted.TrySetResult(idempotencyKey);
        await _release.Task.WaitAsync(cancellationToken);
        return SpikeJson.Clone(result);
    }

    public void Release() => _release.TrySetResult();
}

internal sealed class TcpConnectionGate(string upstreamHost, int upstreamPort) : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _acceptLoop;
    private volatile bool _forwardConnections = true;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public Task StartAsync()
    {
        _listener.Start();
        _acceptLoop = AcceptLoopAsync();
        return Task.CompletedTask;
    }

    public void BlockNewConnections() => _forwardConnections = false;

    public void RestoreConnections() => _forwardConnections = true;

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_shutdown.Token);
                _ = RelayAsync(client, _shutdown.Token);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (SocketException) when (_shutdown.IsCancellationRequested)
        {
        }
    }

    private async Task RelayAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            if (!_forwardConnections)
                return;

            using var upstream = new TcpClient();
            try
            {
                await upstream.ConnectAsync(upstreamHost, upstreamPort, cancellationToken);
                using var relayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var clientToServer = client.GetStream().CopyToAsync(upstream.GetStream(), relayCancellation.Token);
                var serverToClient = upstream.GetStream().CopyToAsync(client.GetStream(), relayCancellation.Token);
                await Task.WhenAny(clientToServer, serverToClient);
                await relayCancellation.CancelAsync();
            }
            catch (Exception exception) when (exception is SocketException or IOException or OperationCanceledException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        _listener.Stop();
        if (_acceptLoop is not null)
            await _acceptLoop;
        _shutdown.Dispose();
    }
}
