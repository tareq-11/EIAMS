using System.IO.Compression;
using Application;
using Infrastructure;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.ResponseCompression;
using Serilog;
using Web.Api;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Configuration.ValidateProductionSecurityConfiguration(builder.Environment);

builder.Host.UseSerilog((context, loggerConfig) => loggerConfig.ReadFrom.Configuration(context.Configuration));

builder.Services.AddSwaggerGenWithAuth();

builder.Services
    .AddApplication(options => options.SlowHandlerThresholdMilliseconds =
        builder.Configuration.GetValue<int?>(
            $"{Application.Abstractions.Behaviors.PerformanceMonitoringOptions.SectionName}:SlowHandlerThresholdMilliseconds")
        ?? options.SlowHandlerThresholdMilliseconds)
    .AddPresentation(builder.Configuration)
    .AddInfrastructure(builder.Configuration);

builder.Services.AddObservability(builder.Configuration, builder.Environment.ApplicationName);

builder.Services.AddRateLimitingInternal(builder.Configuration);

builder.Services.AddForwardedHeaders(builder.Configuration);

int requestTimeoutSeconds = builder.Configuration.GetValue<int?>("DatabasePerformance:RequestTimeoutSeconds") ?? 30;
builder.Services.AddRequestTimeouts(options =>
{
    options.DefaultPolicy = new RequestTimeoutPolicy
    {
        Timeout = TimeSpan.FromSeconds(requestTimeoutSeconds),
        TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
        WriteTimeoutResponse = async context =>
        {
            IResult result = ApiResults.ErrorFromStatusCode(context, StatusCodes.Status504GatewayTimeout);
            await result.ExecuteAsync(context);
        }
    };
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});

builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

WebApplication app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwaggerWithUi();

    // Applying migrations from every web-process startup is unsafe for long-running DDL.
    // Local developers may opt in explicitly; deployed environments use one dedicated
    // migration-owner job after the preflight script succeeds.
    if (builder.Configuration.GetValue<bool>("DatabaseMigrations:ApplyOnStartup"))
    {
        app.ApplyMigrations();
    }
}

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.MapHealthChecks("api/v1/health", new HealthCheckOptions
{
    ResponseWriter = HealthCheckResponseWriter.WriteAsync
})
    .RequireRateLimiting(RateLimitingPolicies.Health)
    .WithMetadata(new HttpMethodMetadata([HttpMethods.Get, HttpMethods.Head]));

app.MapHealthChecks("api/v1/health/live", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("live"),
    ResponseWriter = HealthCheckResponseWriter.WriteAsync
})
    .RequireRateLimiting(RateLimitingPolicies.Health)
    .WithMetadata(new HttpMethodMetadata([HttpMethods.Get, HttpMethods.Head]));

app.MapHealthChecks("api/v1/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResponseWriter = HealthCheckResponseWriter.WriteAsync
})
    .RequireRateLimiting(RateLimitingPolicies.Health)
    .WithMetadata(new HttpMethodMetadata([HttpMethods.Get, HttpMethods.Head]));

app.UseRequestContextLogging();

app.UseSerilogRequestLogging();

app.UseSecurityOutcomeMetrics();

app.UseExceptionHandler();

app.UseRequestTimeouts();

app.UseSecurityHeaders();

app.UseStatusCodePages(async statusCodeContext =>
{
    IResult result = ApiResults.ErrorFromStatusCode(
        statusCodeContext.HttpContext,
        statusCodeContext.HttpContext.Response.StatusCode);

    await result.ExecuteAsync(statusCodeContext.HttpContext);
});

// Browser requests arrive through the UI's same-origin /api/v1 proxy; there is deliberately
// no CORS policy, since a deny-all policy still logs a failure for every request with Origin.
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api/v1/auth"),
    branch => branch.UseResponseCompression());

app.UseAuthentication();

app.UseRateLimiter();

app.UseAuthorization();

app.MapControllers();

await app.RunAsync();

// REMARK: Required for functional and integration tests to work.
namespace Web.Api
{
    public partial class Program;
}
