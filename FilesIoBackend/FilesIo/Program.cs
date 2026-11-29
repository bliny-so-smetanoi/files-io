using FilesIo.Application;
using FilesIo.Endpoints;
using FilesIo.Hosting;
using FilesIo.Infrastructure;
using FilesIo.Infrastructure.Downloads;
using FilesIo.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddCloudFrontSigningKeyFromSecretsManager();

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = RequestPipelineMiddleware.MaxRequestBodyBytes;
    kestrel.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
});

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(o =>
    {
        o.IncludeScopes = true;
        o.UseUtcTimestamp = true;
        o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    });
}

builder.Services
    .AddFilesIoApplication(builder.Configuration)
    .AddFilesIoInfrastructure(builder.Configuration)
    .AddFilesIoHosting(builder.Configuration);
builder.Services.AddOpenApi();
builder.Services.AddHostedService<CleanupWorker>();

var app = builder.Build();
app.ValidateEnvironmentRules();
await app.Services.MigrateFilesIoDatabaseAsync();

app.UseForwardedHeaders();
app.UseMiddleware<RequestPipelineMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapUploadEndpoints();
app.MapFileEndpoints();

await app.RunAsync();
