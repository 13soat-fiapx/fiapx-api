using Amazon.SQS;
using Amazon.SQS.Model;
using FiapX.Application.ProcessingJobs.Messages;
using FiapX.Infra.Messaging.Helpers;
using FiapX.Infra.Messaging.Models;
using FiapX.Infra.Messaging.Options;
using FiapX.Infra.Messaging.Publishers;
using FiapX.Tests.Unit.Helpers;
using FiapX.Tests.Unit.Mocks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FiapX.Tests.Unit.Messaging;

[TestClass]
[DoNotParallelize]
public sealed partial class MessagePublisherTests
{
    private const string QueueName = "fiapx-dev-video-processing-requested";
    private const string QueueUrl = $"http://sqs.local/000000000000/{QueueName}";
    private const string TraceparentPattern = "^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public TestContext TestContext { get; set; } = null!;

    private Mock<IAmazonSQS> _sqsClientMock = null!;
    private LoggerMock<MessagePublisher> _loggerMock = null!;
    private MessagePublisher _publisher = null!;
    private SendMessageRequest? _capturedRequest;

    [TestInitialize]
    public void Setup()
    {
        Activity.Current = null;
        _capturedRequest = null;

        _sqsClientMock = new Mock<IAmazonSQS>(MockBehavior.Strict);
        _sqsClientMock
            .Setup(sqs => sqs.GetQueueUrlAsync(QueueName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetQueueUrlResponse { QueueUrl = QueueUrl });
        _sqsClientMock
            .Setup(sqs => sqs.SendMessageAsync(It.IsAny<SendMessageRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SendMessageRequest, CancellationToken>((request, _) => _capturedRequest = request)
            .ReturnsAsync(new SendMessageResponse());

        _loggerMock = new LoggerMock<MessagePublisher>();

        var queueUrlResolver = new QueueUrlResolver(
            _sqsClientMock.Object,
            Options.Create(new MessagingOptions
            {
                QueueNames = new Dictionary<string, string>
                {
                    ["VideoProcessingRequested"] = QueueName,
                },
            }));

        _publisher = new MessagePublisher(_sqsClientMock.Object, queueUrlResolver, _loggerMock);
    }

    [TestCleanup]
    public void Cleanup() => Activity.Current = null;

    [TestMethod]
    public async Task PublishAsync_ShouldPublishEnvelopeWithEventMetadata_WhenMessageIsPublished()
    {
        var processingJobId = Guid.NewGuid();

        await _publisher.PublishAsync(
            BuildMessage(processingJobId),
            TestContext.CancellationTokenSource.Token);

        var envelope = DeserializeCapturedEnvelope();
        Assert.AreEqual("video.processing.requested", envelope.Headers.EventType);
        Assert.AreEqual("1.0", envelope.Headers.EventVersion);
        Assert.AreEqual("fiapx-api", envelope.Headers.Source);
        Assert.IsTrue(Guid.TryParse(envelope.Headers.EventId, out _));
        Assert.AreEqual(processingJobId, envelope.Payload.ProcessingJobId);
        Assert.AreEqual(QueueUrl, _capturedRequest!.QueueUrl);
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Information, $"to queue {QueueName}"));
    }

    [TestMethod]
    public async Task PublishAsync_ShouldGenerateWellFormedTraceparent_WhenNoActivityIsActive()
    {
        await _publisher.PublishAsync(
            BuildMessage(Guid.NewGuid()),
            TestContext.CancellationTokenSource.Token);

        var envelope = DeserializeCapturedEnvelope();
        Assert.IsTrue(
            MyRegex().IsMatch(envelope.Headers.Traceparent),
            $"Traceparent '{envelope.Headers.Traceparent}' não está no formato W3C.");
    }

    [TestMethod]
    public async Task PublishAsync_ShouldPropagateCurrentTraceContext_WhenActivityIsActive()
    {
        using var listener = new FiapXActivityListener();
        var parentActivity = new Activity("http-request").SetIdFormat(ActivityIdFormat.W3C).Start();

        try
        {
            await _publisher.PublishAsync(
                BuildMessage(Guid.NewGuid()),
                TestContext.CancellationTokenSource.Token);
        }
        finally
        {
            parentActivity.Stop();
        }

        var envelope = DeserializeCapturedEnvelope();
        Assert.Contains(
            parentActivity.TraceId.ToString(),
            envelope.Headers.Traceparent,
            "O traceparent publicado deve pertencer ao trace da activity corrente.");
    }

    [TestMethod]
    public async Task PublishAsync_ShouldTagProducerActivityWithVideoId_WhenListenerIsActive()
    {
        var processingJobId = Guid.NewGuid();
        using var listener = new FiapXActivityListener();

        await _publisher.PublishAsync(
            BuildMessage(processingJobId),
            TestContext.CancellationTokenSource.Token);

        var producerActivity = listener.StartedActivities.Single();
        Assert.AreEqual($"{QueueName} publish", producerActivity.DisplayName);
        Assert.AreEqual(ActivityKind.Producer, producerActivity.Kind);
        Assert.AreEqual("aws_sqs", producerActivity.GetTagItem("messaging.system"));
        Assert.AreEqual(QueueName, producerActivity.GetTagItem("messaging.destination.name"));
        Assert.AreEqual(processingJobId, producerActivity.GetTagItem("video.id"));
    }

    [TestMethod]
    public async Task PublishAsync_ShouldIncludeBaggage_WhenActivityHasBaggage()
    {
        using var listener = new FiapXActivityListener();
        var parentActivity = new Activity("http-request").SetIdFormat(ActivityIdFormat.W3C).Start();
        parentActivity.AddBaggage("tenant", "fiap-x");

        try
        {
            await _publisher.PublishAsync(
                BuildMessage(Guid.NewGuid()),
                TestContext.CancellationTokenSource.Token);
        }
        finally
        {
            parentActivity.Stop();
        }

        var envelope = DeserializeCapturedEnvelope();
        Assert.IsNotNull(envelope.Headers.Baggage);
        Assert.Contains("tenant=fiap-x", envelope.Headers.Baggage);
    }

    [TestMethod]
    public async Task PublishAsync_ShouldThrowInvalidOperationException_WhenMessageTypeIsNotConfigured()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _publisher.PublishAsync(
                new UnknownMessage(),
                TestContext.CancellationTokenSource.Token));

        _sqsClientMock.Verify(
            sqs => sqs.GetQueueUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _sqsClientMock.Verify(
            sqs => sqs.SendMessageAsync(It.IsAny<SendMessageRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private MessageBase<VideoProcessingRequestedMessage> DeserializeCapturedEnvelope()
    {
        Assert.IsNotNull(_capturedRequest, "Nenhuma mensagem foi enviada ao SQS.");

        var envelope = JsonSerializer.Deserialize<MessageBase<VideoProcessingRequestedMessage>>(
            _capturedRequest.MessageBody,
            SerializerOptions);

        Assert.IsNotNull(envelope);
        return envelope;
    }

    private static VideoProcessingRequestedMessage BuildMessage(Guid processingJobId) => new()
    {
        ProcessingJobId = processingJobId,
        UserId = ProcessingJobMocks.UserId,
        Description = "Video processing",
        Author = "FIAP X",
        ClientReference = "client-123",
        InputFile = new InputFileReferenceMessage
        {
            Bucket = "fiapx-input",
            Key = $"videos/{processingJobId}/original.mp4",
            Region = "us-east-1",
            OriginalFileName = "video.mp4",
            ContentType = "video/mp4",
            SizeBytes = 1024,
            Checksum = "abc123",
        },
        OutputPrefix = $"frames/{processingJobId}/",
        RequestedAt = DateTimeOffset.UtcNow,
    };

    private sealed record UnknownMessage;

    [GeneratedRegex(TraceparentPattern)]
    private static partial Regex MyRegex();
}
