using System.Diagnostics.CodeAnalysis;
using BtmsGateway.Config;
using BtmsGateway.Extensions;
using Elastic.Serilog.Enrichers.Web;
using Microsoft.AspNetCore.HeaderPropagation;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;
using Environment = System.Environment;

namespace BtmsGateway.Utils.Logging;

[ExcludeFromCodeCoverage]
public static class WebApplicationBuilderExtensions
{
    public static void ConfigureLoggingAndTracing(this WebApplicationBuilder builder)
    {
        builder.Services.AddHttpContextAccessor();
        builder.Services.TryAddSingleton<ITraceContextAccessor, TraceContextAccessor>();
        builder
            .Services.AddOptions<TraceHeader>()
            .Bind(builder.Configuration)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder
            .Services.AddOptions<MessageLoggingOptions>()
            .BindConfiguration(MessageLoggingOptions.SectionName)
            .ValidateDataAnnotations();
        builder.Services.AddOperationalMetrics();

        // Replaces use of AddHeaderPropagation so we can configure outside startup
        // and use the TraceHeader options configured above that will have been validated
        builder.Services.AddSingleton<IConfigureOptions<HeaderPropagationOptions>>(sp =>
        {
            var traceHeader = sp.GetRequiredService<IOptions<TraceHeader>>().Value;
            return new ConfigureOptions<HeaderPropagationOptions>(options =>
            {
                if (!string.IsNullOrWhiteSpace(traceHeader.Name))
                    options.Headers.Add(traceHeader.Name);
            });
        });
        builder.Services.TryAddSingleton<HeaderPropagationValues>();

        builder.Host.UseSerilog(ConfigureLogging);
    }

    private static void ConfigureLogging(
        HostBuilderContext hostBuilderContext,
        IServiceProvider services,
        LoggerConfiguration config
    )
    {
        var httpAccessor = services.GetRequiredService<IHttpContextAccessor>();
        var serviceVersion = Environment.GetEnvironmentVariable("SERVICE_VERSION") ?? "";

        config
            .ReadFrom.Configuration(hostBuilderContext.Configuration)
            .Enrich.WithEcsHttpContext(httpAccessor)
            .Enrich.FromLogContext()
            .Enrich.With(new TraceContextEnricher())
            .Filter.ByExcluding(x =>
                x.Level == LogEventLevel.Information
                && x.Properties.TryGetValue("RequestPath", out var path)
                && path.ToString().Contains("/health")
                && !x.MessageTemplate.Text.StartsWith("Request finished")
            )
            .Filter.ByExcluding(x =>
                x.Level == LogEventLevel.Error
                && x.Properties.TryGetValue("SourceContext", out var sourceContext)
                && sourceContext.ToString().Contains("SlimMessageBus.Host.AmazonSQS.SqsQueueConsumer")
                && x.MessageTemplate.Text.StartsWith("Message processing error")
            )
            .Filter.ByExcluding(IsSuppressedFrameworkStartupWarning);

        if (!string.IsNullOrWhiteSpace(serviceVersion))
            config.Enrich.WithProperty("service.version", serviceVersion);
    }

    // Framework warnings logged once at startup that are expected in our container environment
    // (URLS set by the platform, data protection unused) and so are noise rather than actionable.
    private static readonly string[] s_suppressedFrameworkStartupWarnings =
    [
        "Overriding HTTP_PORTS",
        "No XML encryptor configured",
        "Storing keys in a directory",
    ];

    private static bool IsSuppressedFrameworkStartupWarning(LogEvent logEvent) =>
        logEvent.Level == LogEventLevel.Warning
        && logEvent.Properties.TryGetValue("SourceContext", out var sourceContext)
        && sourceContext.ToString().StartsWith("\"Microsoft.AspNetCore.")
        && s_suppressedFrameworkStartupWarnings.Any(prefix =>
            logEvent.MessageTemplate.Text.StartsWith(prefix, StringComparison.Ordinal)
        );
}
