using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using MiniBank.Api;
using MiniBank.Api.Common;
using MiniBank.Api.Consumers;
using MiniBank.Api.Data;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Features.Customers;
using MiniBank.Api.Features.Transfers;
using MiniBank.Api.Messaging;
using MiniBank.Api.Observability;
using MiniBank.Api.Security;
using OpenTelemetry.Metrics;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Formatting.Compact;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(new RenderedCompactJsonFormatter())
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, configuration) =>
    {
        configuration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .Enrich.WithMachineName()
            .Enrich.WithProperty("Application", "MiniBank.Api")
            .WriteTo.Console(new RenderedCompactJsonFormatter());
    });

    builder.Services
        .AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.JsonSerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString;
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

    // Cloudflare terminates TLS and cloudflared forwards plain HTTP to this container, so the
    // original scheme only arrives in X-Forwarded-Proto. Honour it so absolute URLs (OpenAPI
    // servers, Location headers) use https. The proxy's address on the Docker network is not
    // fixed, so the known-proxy lists are cleared; the API port is published on 127.0.0.1 only,
    // so cloudflared is the only thing that can reach it. Only the scheme is trusted, not
    // X-Forwarded-For or X-Forwarded-Host.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });

    builder.Services.AddOpenApi();
    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddValidatorsFromAssemblyContaining<Program>();

    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

    builder.Services.AddDbContext<BankDbContext>(options =>
        options.UseNpgsql(connectionString));

    builder.Services.AddMiniBankSecurity(builder.Configuration);

    builder.Services.AddScoped<ICustomerService, CustomerService>();
    builder.Services.AddScoped<IAccountService, AccountService>();
    builder.Services.AddScoped<TransferService>();
    builder.Services.AddScoped<ITransferService>(sp => sp.GetRequiredService<TransferService>());
    builder.Services.AddScoped<ITransferExecutionService>(sp => sp.GetRequiredService<TransferService>());
    builder.Services.AddScoped<DatabaseSeeder>();

    builder.Services.Configure<ArtemisOptions>(builder.Configuration.GetSection(ArtemisOptions.SectionName));
    builder.Services.AddSingleton<INmsConnectionManager, NmsConnectionManager>();
    builder.Services.AddSingleton<TopicSubscriptions>();
    builder.Services.AddSingleton<IMessagePublisher, MessagePublisher>();

    builder.Services.AddHostedService<NmsConnectionHostedService>();
    builder.Services.AddHostedService<TransferProcessor>();
    builder.Services.AddHostedService<NotificationConsumer>();
    builder.Services.AddHostedService<AuditConsumer>();

    builder.Services.AddSingleton<MiniBankMetrics>();
    builder.Services
        .AddOpenTelemetry()
        .WithMetrics(metrics =>
        {
            metrics
                .AddMeter(MiniBankMetrics.MeterName)
                .AddAspNetCoreInstrumentation()
                .AddPrometheusExporter();
        });

    builder.Services
        .AddHealthChecks()
        .AddNpgSql(connectionString, name: "postgresql", tags: ["ready"])
        .AddCheck<ArtemisHealthCheck>("artemis", tags: ["ready"])
        .AddCheck<TopicSubscriptionsHealthCheck>("topic-subscriptions", tags: ["ready"]);

    var app = builder.Build();

    app.UseForwardedHeaders();
    app.UseMiddleware<CorrelationIdMiddleware>();
    app.UseSerilogRequestLogging(options =>
    {
        options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("CorrelationId", CorrelationIdContext.GetOrCreate(httpContext));
        };
    });

    app.UseExceptionHandler();

    var openApiEnabled = app.Environment.IsDevelopment()
        || builder.Configuration.GetValue("OpenApi:Enabled", false);
    if (openApiEnabled)
    {
        app.MapOpenApi();
        app.MapScalarApiReference();
    }

    var autoMigrate = app.Environment.IsDevelopment()
        || builder.Configuration.GetValue("Database:AutoMigrate", false);
    var seedDemoData = app.Environment.IsDevelopment()
        || builder.Configuration.GetValue("Database:SeedDemoData", false);

    if (autoMigrate || seedDemoData)
    {
        using var scope = app.Services.CreateScope();
        if (autoMigrate)
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<BankDbContext>();
            await dbContext.Database.MigrateAsync();
        }

        if (seedDemoData)
        {
            var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
            await seeder.SeedDemoDataAsync();
        }
    }

    app.UseAuthentication();
    app.UseAuthorization();

    app.MapControllers();
    app.MapPrometheusScrapingEndpoint("/metrics");

    app.MapHealthChecks("/health/ready", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready"),
        ResponseWriter = WriteHealthResponseAsync
    });

    app.MapHealthChecks("/health/live", new HealthCheckOptions
    {
        Predicate = _ => false,
        ResponseWriter = WriteHealthResponseAsync
    });

    // Which build is serving traffic; the deploy job checks the commit after each rollout.
    var buildInfo = BuildInfo.FromAssembly(typeof(Program).Assembly);
    app.MapGet("/version", () => Results.Ok(buildInfo));

    // A short "what is this and how do I try it" page, so the bare URL isn't a 404.
    var landingPage = LandingPage.Render(
        app.Services.GetRequiredService<IOptions<DemoUserOptions>>().Value,
        openApiEnabled);
    app.MapGet("/", () => Results.Content(landingPage, "text/html; charset=utf-8"))
        .ExcludeFromDescription();

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "MiniBank API terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static Task WriteHealthResponseAsync(HttpContext context, HealthReport report)
{
    context.Response.ContentType = "application/json; charset=utf-8";

    var payload = new
    {
        status = report.Status.ToString(),
        checks = report.Entries.ToDictionary(
            entry => entry.Key,
            entry => new
            {
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description
            })
    };

    return context.Response.WriteAsync(JsonSerializer.Serialize(payload));
}

public partial class Program;
