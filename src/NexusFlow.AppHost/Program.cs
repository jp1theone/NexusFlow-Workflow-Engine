var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres")
    .WithDataVolume()
    .AddDatabase("nexusflow");
var storage = builder.AddAzureStorage("storage").RunAsEmulator();
var payloads = storage.AddBlobs("payloads");

builder.AddDotnetProject("api", "../NexusFlow.Api/NexusFlow.Api.csproj")
    .WithReference(postgres)
    .WithReference(payloads)
    .WaitFor(postgres);

builder.AddDotnetProject("worker", "../NexusFlow.Worker/NexusFlow.Worker.csproj")
    .WithReference(postgres)
    .WithReference(payloads)
    .WaitFor(postgres);

builder.Build().Run();
