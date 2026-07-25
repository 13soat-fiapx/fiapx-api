using FiapX.Infra.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace FiapX.Tests.Unit.Observability;

[TestClass]
public sealed class ObservabilityExtensionsTests
{
    private const string FakeOtlpEndpoint = "http://127.0.0.1:9";

    [TestMethod]
    public void AddObservability_ShouldNotRegisterTelemetryProviders_WhenApiKeyIsMissing()
    {
        var builder = CreateBuilder([]);

        builder.AddObservability(ObservabilityProfile.Api);

        using var host = builder.Build();
        Assert.IsNull(host.Services.GetService<TracerProvider>());
        Assert.IsNull(host.Services.GetService<MeterProvider>());
        Assert.IsFalse(HasOpenTelemetryLoggerProvider(host));
    }

    [TestMethod]
    public void AddObservability_ShouldNotRegisterTelemetryProviders_WhenApiKeyIsWhiteSpace()
    {
        var builder = CreateBuilder(new Dictionary<string, string?>
        {
            ["Datadog:ApiKey"] = "   ",
            ["Datadog:OtlpEndpoint"] = FakeOtlpEndpoint,
        });

        builder.AddObservability(ObservabilityProfile.Api);

        using var host = builder.Build();
        Assert.IsNull(host.Services.GetService<TracerProvider>());
        Assert.IsNull(host.Services.GetService<MeterProvider>());
    }

    [TestMethod]
    public void AddObservability_ShouldRegisterAllTelemetryProviders_WhenApiKeyIsConfigured()
    {
        var builder = CreateBuilder(new Dictionary<string, string?>
        {
            ["Datadog:ApiKey"] = "test-key",
            ["Datadog:OtlpEndpoint"] = $"{FakeOtlpEndpoint}/",
            ["AppInfo:Name"] = "api",
            ["AppInfo:Version"] = "9.9.9",
        });

        builder.AddObservability(ObservabilityProfile.Api);

        using var host = builder.Build();
        Assert.IsNotNull(host.Services.GetService<TracerProvider>());
        Assert.IsNotNull(host.Services.GetService<MeterProvider>());
        Assert.IsTrue(HasOpenTelemetryLoggerProvider(host));
    }

    [TestMethod]
    public void AddObservability_ShouldComposeServiceNameWithFiapXPrefix_WhenAppInfoIsConfigured()
    {
        var builder = CreateBuilder(new Dictionary<string, string?>
        {
            ["Datadog:ApiKey"] = "test-key",
            ["Datadog:OtlpEndpoint"] = FakeOtlpEndpoint,
            ["AppInfo:Name"] = "api",
            ["AppInfo:Version"] = "9.9.9",
        });

        builder.AddObservability(ObservabilityProfile.Api);

        using var host = builder.Build();
        var tracerProvider = host.Services.GetRequiredService<TracerProvider>();
        var attributes = tracerProvider.GetResource().Attributes
            .ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

        Assert.AreEqual("fiapx-api", attributes["service.name"]);
        Assert.AreEqual("9.9.9", attributes["service.version"]);
        Assert.AreEqual("development", attributes["deployment.environment"]);
    }

    [TestMethod]
    public void AddObservability_ShouldUseDefaultAppInfo_WhenSectionIsMissing()
    {
        var builder = CreateBuilder(new Dictionary<string, string?>
        {
            ["Datadog:ApiKey"] = "test-key",
            ["Datadog:OtlpEndpoint"] = FakeOtlpEndpoint,
        });

        builder.AddObservability(ObservabilityProfile.Api);

        using var host = builder.Build();
        var tracerProvider = host.Services.GetRequiredService<TracerProvider>();
        var attributes = tracerProvider.GetResource().Attributes
            .ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

        Assert.AreEqual("fiapx-service", attributes["service.name"]);
        Assert.AreEqual("1.0.0", attributes["service.version"]);
    }

    [TestMethod]
    public void AddObservability_ShouldRegisterTelemetryProviders_WhenProfileIsWorker()
    {
        var builder = CreateBuilder(new Dictionary<string, string?>
        {
            ["Datadog:ApiKey"] = "test-key",
            ["Datadog:OtlpEndpoint"] = FakeOtlpEndpoint,
        });

        builder.AddObservability(ObservabilityProfile.Worker);

        using var host = builder.Build();
        Assert.IsNotNull(host.Services.GetService<TracerProvider>());
        Assert.IsNotNull(host.Services.GetService<MeterProvider>());
    }

    [TestMethod]
    public void AddObservability_ShouldFailProviderResolution_WhenApiKeyIsSetWithoutEndpoint()
    {
        var builder = CreateBuilder(new Dictionary<string, string?>
        {
            ["Datadog:ApiKey"] = "test-key",
        });

        builder.AddObservability(ObservabilityProfile.Api);

        Exception? caught = null;
        try
        {
            using var host = builder.Build();
            host.Services.GetRequiredService<TracerProvider>();
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        Assert.IsNotNull(caught);
        Assert.IsInstanceOfType<UriFormatException>(GetInnermost(caught));
    }

    private static HostApplicationBuilder CreateBuilder(Dictionary<string, string?> configuration)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = "Development",
        });

        builder.Configuration.AddInMemoryCollection(configuration);
        return builder;
    }

    private static bool HasOpenTelemetryLoggerProvider(IHost host) =>
        host.Services.GetServices<ILoggerProvider>()
            .Any(provider => provider.GetType().Name == "OpenTelemetryLoggerProvider");

    private static Exception GetInnermost(Exception exception)
    {
        while (exception.InnerException is not null)
            exception = exception.InnerException;

        return exception;
    }
}
