using System.Net;
using FiapX.Tests.Integration.Helpers;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using static Microsoft.VisualStudio.TestTools.UnitTesting.Assert;

namespace FiapX.Tests.Integration.Tests.Observability;

[TestClass]
[TestCategory("Observability")]
[TestCategory("Integration")]
public sealed class ObservabilityStartupTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod("Keeps telemetry disabled when no Datadog API key is configured")]
    public void It_ShouldNotRegisterTelemetryProviders_WhenApiKeyIsMissing()
    {
        var services = AssemblyInitializer.Factory.Services;

        IsNull(services.GetService<TracerProvider>());
        IsNull(services.GetService<MeterProvider>());
    }

    [TestMethod("Boots and responds even when observability points to an unreachable OTLP endpoint")]
    public async Task It_ShouldStartAndRespond_WhenObservabilityIsEnabledWithUnreachableEndpoint()
    {
        Environment.SetEnvironmentVariable("Datadog__ApiKey", "integration-test-key");
        Environment.SetEnvironmentVariable("Datadog__OtlpEndpoint", "http://127.0.0.1:9");

        try
        {
            await using var factory = new ApplicationFactory(AssemblyInitializer.AwsContainer);

            IsNotNull(factory.Services.GetService<TracerProvider>());
            IsNotNull(factory.Services.GetService<MeterProvider>());

            var client = factory.CreateClient();
            var response = await client.GetAsync("/health", TestContext.CancellationTokenSource.Token);

            AreEqual(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Datadog__ApiKey", " ");
            Environment.SetEnvironmentVariable("Datadog__OtlpEndpoint", null);
        }
    }
}
