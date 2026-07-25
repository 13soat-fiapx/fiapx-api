using FiapX.Infra.Observability.Messaging;
using FiapX.Tests.Unit.Helpers;
using System.Diagnostics;

namespace FiapX.Tests.Unit.Observability;

[TestClass]
[DoNotParallelize]
public sealed class MessageTracingTests
{
    private const string QueueName = "fiapx-dev-video-processing-requested";

    [TestCleanup]
    public void Cleanup() => Activity.Current = null;

    [TestMethod]
    public void StartProducerActivity_ShouldCreateProducerActivityWithMessagingTags_WhenListenerIsActive()
    {
        using var listener = new FiapXActivityListener();

        using var activity = MessageTracing.StartProducerActivity(QueueName);

        Assert.IsNotNull(activity);
        Assert.AreEqual($"{QueueName} publish", activity.DisplayName);
        Assert.AreEqual(ActivityKind.Producer, activity.Kind);
        Assert.AreEqual("aws_sqs", activity.GetTagItem("messaging.system"));
        Assert.AreEqual(QueueName, activity.GetTagItem("messaging.destination.name"));
    }

    [TestMethod]
    public void StartProducerActivity_ShouldReturnNull_WhenNoListenerIsActive()
    {
        using var activity = MessageTracing.StartProducerActivity(QueueName);

        Assert.IsNull(activity);
    }

    [TestMethod]
    public void StartConsumerActivity_ShouldLinkToParentTrace_WhenTraceparentIsValid()
    {
        var traceId = ActivityTraceId.CreateRandom();
        var spanId = ActivitySpanId.CreateRandom();
        var traceparent = $"00-{traceId}-{spanId}-01";
        using var listener = new FiapXActivityListener();

        using var activity = MessageTracing.StartConsumerActivity(QueueName, traceparent);

        Assert.IsNotNull(activity);
        Assert.AreEqual(ActivityKind.Consumer, activity.Kind);
        Assert.AreEqual(traceId, activity.TraceId);
        Assert.AreEqual(spanId.ToString(), activity.ParentSpanId.ToString());
    }

    [TestMethod]
    public void StartConsumerActivity_ShouldStartNewRootTrace_WhenTraceparentIsInvalid()
    {
        using var listener = new FiapXActivityListener();

        using var activity = MessageTracing.StartConsumerActivity(QueueName, "not-a-valid-traceparent");

        Assert.IsNotNull(activity);
        Assert.AreEqual("0000000000000000", activity.ParentSpanId.ToString());
        Assert.AreEqual("aws_sqs", activity.GetTagItem("messaging.system"));
        Assert.AreEqual(QueueName, activity.GetTagItem("messaging.destination.name"));
    }

    [TestMethod]
    public void StartConsumerActivity_ShouldStartNewRootTrace_WhenTraceparentIsNullOrWhiteSpace()
    {
        using var listener = new FiapXActivityListener();

        using (var nullActivity = MessageTracing.StartConsumerActivity(QueueName, null))
        {
            Assert.IsNotNull(nullActivity);
            Assert.AreEqual("0000000000000000", nullActivity.ParentSpanId.ToString());
        }

        using (var whiteSpaceActivity = MessageTracing.StartConsumerActivity(QueueName, "   "))
        {
            Assert.IsNotNull(whiteSpaceActivity);
            Assert.AreEqual("0000000000000000", whiteSpaceActivity.ParentSpanId.ToString());
        }
    }

    [TestMethod]
    public void CurrentTraceparent_ShouldReturnActivityId_WhenActivityIsActive()
    {
        var activity = new Activity("unit-test").SetIdFormat(ActivityIdFormat.W3C).Start();

        try
        {
            Assert.AreEqual(activity.Id, MessageTracing.CurrentTraceparent());
        }
        finally
        {
            activity.Stop();
        }
    }

    [TestMethod]
    public void CurrentTraceparent_ShouldReturnNull_WhenNoActivityIsActive()
    {
        Activity.Current = null;

        Assert.IsNull(MessageTracing.CurrentTraceparent());
    }
}
