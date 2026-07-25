using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using FiapX.Application.ProcessingJobs.Requests;
using FiapX.Application.ProcessingJobs.Responses;
using FiapX.Tests.Integration.Helpers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Microsoft.VisualStudio.TestTools.UnitTesting.Assert;

namespace FiapX.Tests.Integration.Tests.ProcessingJobs;

[TestClass]
[TestCategory("ProcessingJobs")]
[TestCategory("Integration")]
public sealed partial class ProcessingJobsControllerTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod("Creates a processing job and returns a presigned upload URL")]
    public async Task It_ShouldCreateProcessingJob_WhenRequestIsValid()
    {
        var client = AssemblyInitializer.Factory.GetAuthenticatedClient();
        var request = new CreateProcessingJobRequest
        {
            Description = "Integration test video",
            Author = "FIAP X",
            ClientReference = $"test-{Guid.NewGuid():N}",
            InputFile = new RequestedFileRequest
            {
                OriginalFileName = "sample.mp4",
                ContentType = "video/mp4",
                SizeBytes = 1024,
                Checksum = "abc123"
            }
        };

        var response = await client.PostAsJsonAsync(
            "/api/v1/processing-jobs",
            request,
            TestContext.CancellationTokenSource.Token);

        AreEqual(HttpStatusCode.Created, response.StatusCode);

        var content = await response.Content.ReadFromJsonAsync<ProcessingJobCreatedResponse>(
            TestContext.CancellationTokenSource.Token);

        IsNotNull(content);
        AreNotEqual(Guid.Empty, content.Id);
        AreEqual("upload_pending", content.Status);
        AreEqual("PUT", content.Upload.Method);
        IsTrue(content.Upload.Url.Contains("sample.mp4") || content.Upload.Url.Contains("original.mp4"));
    }

    [TestMethod("Publishes the processing request with a W3C traceparent after upload completion")]
    public async Task It_ShouldPublishMessageWithTraceparent_WhenUploadIsCompleted()
    {
        var token = TestContext.CancellationTokenSource.Token;
        var client = AssemblyInitializer.Factory.GetAuthenticatedClient();
        var fileBytes = "fake-video-content"u8.ToArray();

        var createRequest = new CreateProcessingJobRequest
        {
            Description = "Traceparent integration test",
            Author = "FIAP X",
            ClientReference = $"trace-{Guid.NewGuid():N}",
            InputFile = new RequestedFileRequest
            {
                OriginalFileName = "sample.mp4",
                ContentType = "video/mp4",
                SizeBytes = fileBytes.Length,
                Checksum = "abc123"
            }
        };

        var createResponse = await client.PostAsJsonAsync("/api/v1/processing-jobs", createRequest, token);
        AreEqual(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<ProcessingJobCreatedResponse>(token);
        IsNotNull(created);

        using var uploadClient = new HttpClient();
        using var uploadContent = new ByteArrayContent(fileBytes);
        uploadContent.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        var uploadResponse = await uploadClient.PutAsync(created.Upload.Url, uploadContent, token);
        IsTrue(uploadResponse.IsSuccessStatusCode, $"Upload falhou: {uploadResponse.StatusCode}");

        var completeResponse = await client.PostAsJsonAsync(
            $"/api/v1/processing-jobs/{created.Id}/upload-completion",
            new CompleteProcessingJobUploadRequest { SizeBytes = fileBytes.Length },
            token);
        AreEqual(HttpStatusCode.Accepted, completeResponse.StatusCode);

        var headers = await ReceivePublishedHeadersAsync(created.Id, token);

        IsNotNull(headers, "Mensagem do processing job não encontrada na fila.");
        var headersElement = headers.Value;
        AreEqual("video.processing.requested", headersElement.GetProperty("eventType").GetString());
        AreEqual("fiapx-api", headersElement.GetProperty("source").GetString());

        var traceparent = headersElement.GetProperty("traceparent").GetString();
        IsNotNull(traceparent);
        IsTrue(
            MyRegex().IsMatch(traceparent),
            $"Traceparent '{traceparent}' não está no formato W3C.");
    }

    private static async Task<JsonElement?> ReceivePublishedHeadersAsync(
        Guid processingJobId,
        CancellationToken cancellationToken)
    {
        using var sqsClient = new AmazonSQSClient(
            new BasicAWSCredentials("test", "test"),
            new AmazonSQSConfig
            {
                ServiceURL = AssemblyInitializer.AwsContainer.Endpoint,
                AuthenticationRegion = "us-east-1"
            });

        var queueUrl = (await sqsClient.GetQueueUrlAsync(
            "fiapx-dev-video-processing-requested",
            cancellationToken)).QueueUrl;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var received = await sqsClient.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queueUrl,
                MaxNumberOfMessages = 10,
                WaitTimeSeconds = 2
            }, cancellationToken);

            foreach (var message in received.Messages ?? [])
            {
                using var document = JsonDocument.Parse(message.Body);
                var root = document.RootElement;

                var publishedJobId = root
                    .GetProperty("payload")
                    .GetProperty("processingJobId")
                    .GetGuid();

                if (publishedJobId != processingJobId)
                    continue;

                await sqsClient.DeleteMessageAsync(queueUrl, message.ReceiptHandle, cancellationToken);
                return root.GetProperty("headers").Clone();
            }
        }

        return null;
    }

    [GeneratedRegex("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$")]
    private static partial Regex MyRegex();
}
