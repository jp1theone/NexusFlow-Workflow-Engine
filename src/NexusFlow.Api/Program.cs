using NexusFlow.ServiceDefaults;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.Tokens;
using NexusFlow.Api.Authentication;
using NexusFlow.Api.NodeTypes;
using NexusFlow.Persistence;
using Npgsql;
using NexusFlow.Api.Workflows;
using NexusFlow.NodeRegistry;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var useDevelopmentIdentity = builder.Environment.IsDevelopment()
    && builder.Configuration.GetValue<bool>("Authentication:Development:AllowHeaderIdentity");
if (useDevelopmentIdentity)
{
    builder.Services.AddAuthentication(DevelopmentIdentityHandler.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, DevelopmentIdentityHandler>(
            DevelopmentIdentityHandler.SchemeName, _ => { });
}
else
{
    var authority = builder.Configuration["Authentication:Authority"];
    var audience = builder.Configuration["Authentication:Audience"];
    if (!builder.Environment.IsDevelopment()
        && (string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience)))
    {
        throw new InvalidOperationException(
            "Authentication:Authority and Authentication:Audience are required outside Development.");
    }

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.Authority = authority;
            options.Audience = audience;
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = !string.IsNullOrWhiteSpace(authority),
                ValidateAudience = !string.IsNullOrWhiteSpace(audience),
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true
            };
        });
}
builder.Services.AddAuthorization();
builder.Services.AddSingleton<INodeRegistry, BuiltInNodeRegistry>();
builder.Services.AddProblemDetails();

var connectionString = builder.Configuration.GetConnectionString("nexusflow");
if (useDevelopmentIdentity && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:nexusflow is required when the Development identity scheme is enabled.");
}

if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("ConnectionStrings:nexusflow is required outside Development.");
}

if (!string.IsNullOrWhiteSpace(connectionString))
{
    var dataSource = NpgsqlDataSource.Create(connectionString);
    builder.Services.AddSingleton(dataSource);
    builder.Services.AddSingleton<TenantMembershipRepository>();
    builder.Services.AddSingleton<DatabaseMigrator>();
    builder.Services.AddSingleton<WorkflowRepository>();
}

var app = builder.Build();

if (app.Environment.IsDevelopment()
    && app.Services.GetService<DatabaseMigrator>() is { } migrator)
{
    await migrator.ApplyAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    var supplied = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    var correlationId = supplied is { Length: > 0 and <= 64 }
        && supplied.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
        ? supplied : Guid.NewGuid().ToString("N");
    context.TraceIdentifier = correlationId;
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Correlation-Id"] = correlationId;
        return Task.CompletedTask;
    });
    await next(context);
});
app.UseAuthentication();
if (app.Services.GetService<TenantMembershipRepository>() is not null)
{
    app.UseMiddleware<TenantMembershipMiddleware>();
}
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapNodeTypeEndpoints();
if (app.Services.GetService<WorkflowRepository>() is not null)
    app.MapWorkflowEndpoints();

app.Run();

public partial class Program { }
