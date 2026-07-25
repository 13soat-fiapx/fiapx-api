namespace FiapX.Tests.Integration.Helpers;

[TestClass]
public static class AssemblyInitializer
{
    public static TestAwsClientContainer AwsContainer { get; private set; } = null!;

    public static ApplicationFactory Factory { get; private set; } = null!;

    [AssemblyInitialize]
    public static async Task Setup(TestContext _)
    {
        // Observabilidade desligada nos testes
        Environment.SetEnvironmentVariable("Datadog__ApiKey", " ");

        AwsContainer = new TestAwsClientContainer();
        await AwsContainer.StartAsync();

        Factory = new ApplicationFactory(AwsContainer);
    }

    [AssemblyCleanup]
    public static async Task Cleanup()
    {
        await Factory.DisposeAsync();
        await AwsContainer.DisposeAsync();
    }
}
