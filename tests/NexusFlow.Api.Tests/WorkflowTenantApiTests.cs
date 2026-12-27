using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NexusFlow.Api.Tests;

[TestClass]
[DoNotParallelize]
public sealed class WorkflowTenantApiTests
{
    private static PostgreSqlContainer? _postgres;
    private static WebApplicationFactory<Program>? _factory;
    private static HttpClient? _client;
    private static Guid _tenantA;
    private static Guid _tenantB;
    private static string _builderSubject = string.Empty;
    private static string _viewerSubject = string.Empty;

    [ClassInitialize]
    public static async Task InitializeAsync(TestContext _)
    {
        _postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("nexusflow")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await _postgres.StartAsync();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:nexusflow", _postgres.GetConnectionString());
            builder.UseSetting("Authentication:Development:AllowHeaderIdentity", "true");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:nexusflow"] = _postgres.GetConnectionString(),
                    ["Authentication:Development:AllowHeaderIdentity"] = "true"
                }));
        });
        _client = _factory.CreateClient();
        using (var health = await _client.GetAsync("/health"))
        {
            Assert.AreEqual(HttpStatusCode.OK, health.StatusCode,
                "Starting the API should apply the initial tenant schema migration.");
        }

        _tenantA = Guid.NewGuid();
        _tenantB = Guid.NewGuid();
        _builderSubject = "sprint3-builder-" + Guid.NewGuid().ToString("N");
        _viewerSubject = "sprint3-viewer-" + Guid.NewGuid().ToString("N");
        await using var dataSource = NpgsqlDataSource.Create(_postgres.GetConnectionString());
        await using var connection = await dataSource.OpenConnectionAsync();
        foreach (var tenant in new[] { (_tenantA, "Tenant A"), (_tenantB, "Tenant B") })
        {
            await using var command = new NpgsqlCommand(
                "INSERT INTO tenants (tenant_id, display_name) VALUES (@id, @name)", connection);
            command.Parameters.AddWithValue("id", tenant.Item1);
            command.Parameters.AddWithValue("name", tenant.Item2);
            await command.ExecuteNonQueryAsync();
        }

        await AddMembershipAsync(connection, _tenantA, _builderSubject, "Builder");
        await AddMembershipAsync(connection, _tenantB, _viewerSubject, "Viewer");
    }

    [ClassCleanup]
    public static async Task CleanupAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task NodeCatalogRequiresAuthenticationButNotAnActiveTenant()
    {
        using var request = Request("GET", "/api/v1/node-types", _builderSubject);
        using var response = await _client!.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var descriptors = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(9, descriptors.GetArrayLength());
        var condition = descriptors.EnumerateArray().Single(item => item.GetProperty("nodeType").GetString() == "Condition");
        CollectionAssert.AreEquivalent(
            new[] { "true", "false", "onError" },
            condition.GetProperty("outputPorts").EnumerateArray().Select(port => port.GetProperty("name").GetString()).ToArray());
        Assert.AreEqual("https://json-schema.org/draft/2020-12/schema",
            condition.GetProperty("configSchema").GetProperty("$schema").GetString());
    }

    [TestMethod]
    public async Task NodeCatalogRejectsAnonymousRequests()
    {
        using var response = await _client!.GetAsync("/api/v1/node-types");
        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task TenantSelectionAndDraftCrudEnforceMembershipRoleAndEtag()
    {
        using var tenantList = Request("GET", "/api/tenants", _builderSubject);
        using var tenantResponse = await _client!.SendAsync(tenantList);
        Assert.AreEqual(HttpStatusCode.OK, tenantResponse.StatusCode);
        var tenants = await tenantResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(1, tenants.GetArrayLength());
        Assert.AreEqual(_tenantA, tenants[0].GetProperty("tenantId").GetGuid());

        using var create = Request("POST", "/api/v1/workflows", _builderSubject, _tenantA);
        create.Content = JsonContent.Create(Definition("Draft A"));
        using var created = await _client.SendAsync(create);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var firstEtag = created.Headers.ETag?.Tag;
        Assert.IsNotNull(firstEtag);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var workflowId = body.GetProperty("workflowId").GetGuid();

        using var get = Request("GET", $"/api/v1/workflows/{workflowId}", _builderSubject, _tenantA);
        using var fetched = await _client.SendAsync(get);
        Assert.AreEqual(HttpStatusCode.OK, fetched.StatusCode);
        Assert.AreEqual(firstEtag, fetched.Headers.ETag?.Tag);

        using var update = Request("PUT", $"/api/v1/workflows/{workflowId}/draft", _builderSubject, _tenantA);
        update.Headers.TryAddWithoutValidation("If-Match", firstEtag);
        update.Content = JsonContent.Create(Definition("Draft A updated"));
        using var updated = await _client.SendAsync(update);
        Assert.AreEqual(HttpStatusCode.OK, updated.StatusCode);
        var secondEtag = updated.Headers.ETag?.Tag;
        Assert.AreNotEqual(firstEtag, secondEtag);

        using var staleUpdate = Request("PUT", $"/api/v1/workflows/{workflowId}/draft", _builderSubject, _tenantA);
        staleUpdate.Headers.TryAddWithoutValidation("If-Match", firstEtag);
        staleUpdate.Content = JsonContent.Create(Definition("Stale draft"));
        using var stale = await _client.SendAsync(staleUpdate);
        Assert.AreEqual(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var otherTenant = Request("GET", $"/api/v1/workflows/{workflowId}", _viewerSubject, _tenantB);
        using var hidden = await _client.SendAsync(otherTenant);
        Assert.AreEqual(HttpStatusCode.NotFound, hidden.StatusCode);

        using var viewerCreate = Request("POST", "/api/v1/workflows", _viewerSubject, _tenantB);
        viewerCreate.Content = JsonContent.Create(Definition("Viewer must not write"));
        using var forbiddenWrite = await _client.SendAsync(viewerCreate);
        Assert.AreEqual(HttpStatusCode.Forbidden, forbiddenWrite.StatusCode);

        using var nonMember = Request("GET", "/api/v1/workflows", _builderSubject, _tenantB);
        using var forbiddenTenant = await _client.SendAsync(nonMember);
        Assert.AreEqual(HttpStatusCode.Forbidden, forbiddenTenant.StatusCode);
    }

    private static HttpRequestMessage Request(string method, string path, string subject, Guid? tenantId = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("X-Development-Subject", subject);
        if (tenantId is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Tenant-Id", tenantId.Value.ToString());
        }

        return request;
    }

    private static object Definition(string name) => new
    {
        schemaVersion = 1,
        name,
        nodes = new object[]
        {
            new { id = "trigger", type = "ManualTrigger", config = new { } },
            new { id = "end", type = "End", config = new { } }
        },
        edges = new[] { new { from = "trigger", to = "end" } }
    };

    private static async Task AddMembershipAsync(NpgsqlConnection connection, Guid tenantId, string subject, string role)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO tenant_memberships (tenant_id, subject_id, role, status)
            VALUES (@tenant_id, @subject, @role, 'Active')
            """, connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("role", role);
        await command.ExecuteNonQueryAsync();
    }
}
