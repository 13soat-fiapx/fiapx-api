using Amazon.SQS;
using Amazon.SQS.Model;
using FiapX.Infra.Messaging.Helpers;
using FiapX.Infra.Messaging.Options;
using Microsoft.Extensions.Options;
using Moq;

namespace FiapX.Tests.Unit.Messaging;

[TestClass]
public sealed class QueueUrlResolverTests
{
    private const string QueueName = "fiapx-dev-video-processing-requested";
    private const string QueueUrl = $"http://sqs.local/000000000000/{QueueName}";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ResolveAsync_ShouldReturnQueueUrl_WhenLogicalNameIsConfigured()
    {
        var sqsClientMock = new Mock<IAmazonSQS>(MockBehavior.Strict);
        sqsClientMock
            .Setup(sqs => sqs.GetQueueUrlAsync(QueueName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetQueueUrlResponse { QueueUrl = QueueUrl });

        var resolver = new QueueUrlResolver(sqsClientMock.Object, Options.Create(new MessagingOptions
        {
            QueueNames = new Dictionary<string, string>
            {
                ["VideoProcessingRequested"] = QueueName,
            },
        }));

        var resolvedUrl = await resolver.ResolveAsync(
            "VideoProcessingRequested",
            TestContext.CancellationTokenSource.Token);

        Assert.AreEqual(QueueUrl, resolvedUrl);
    }

    [TestMethod]
    public async Task ResolveAsync_ShouldThrowInvalidOperationException_WhenLogicalNameIsNotConfigured()
    {
        var sqsClientMock = new Mock<IAmazonSQS>(MockBehavior.Strict);
        var resolver = new QueueUrlResolver(sqsClientMock.Object, Options.Create(new MessagingOptions
        {
            QueueNames = [],
        }));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => resolver.ResolveAsync("VideoProcessingRequested", TestContext.CancellationTokenSource.Token));
    }

    [TestMethod]
    public async Task ResolveAsync_ShouldThrowInvalidOperationException_WhenQueueNameIsEmpty()
    {
        var sqsClientMock = new Mock<IAmazonSQS>(MockBehavior.Strict);
        var resolver = new QueueUrlResolver(sqsClientMock.Object, Options.Create(new MessagingOptions
        {
            QueueNames = new Dictionary<string, string>
            {
                ["VideoProcessingRequested"] = "  ",
            },
        }));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => resolver.ResolveAsync("VideoProcessingRequested", TestContext.CancellationTokenSource.Token));
    }
}
