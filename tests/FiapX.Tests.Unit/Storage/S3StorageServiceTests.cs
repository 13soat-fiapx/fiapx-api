using Amazon.S3;
using Amazon.S3.Model;
using FiapX.Domain.Storage;
using FiapX.Infra.Storage.Options;
using FiapX.Infra.Storage.Services;
using FiapX.Tests.Unit.Mocks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;

namespace FiapX.Tests.Unit.Storage;

[TestClass]
public sealed class S3StorageServiceTests
{
    private const string BucketName = "fiapx-artifacts";

    public TestContext TestContext { get; set; } = null!;

    private Mock<IAmazonS3> _s3ClientMock = null!;
    private LoggerMock<S3StorageService> _loggerMock = null!;

    [TestInitialize]
    public void Setup()
    {
        _s3ClientMock = new Mock<IAmazonS3>(MockBehavior.Strict);
        _loggerMock = new LoggerMock<S3StorageService>();
    }

    [TestMethod]
    public async Task GetObjectMetadataAsync_ShouldReturnNullAndLogWarning_WhenObjectDoesNotExist()
    {
        var s3Object = new S3ObjectReference(BucketName, "videos/job-1/original.mp4");
        _s3ClientMock
            .Setup(s3 => s3.GetObjectMetadataAsync(
                It.IsAny<GetObjectMetadataRequest>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("Not found") { StatusCode = HttpStatusCode.NotFound });

        var service = CreateService();

        var metadata = await service.GetObjectMetadataAsync(
            s3Object,
            TestContext.CancellationTokenSource.Token);

        Assert.IsNull(metadata);
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, "was not found in bucket"));
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, s3Object.Key));
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, BucketName));
    }

    [TestMethod]
    public async Task GetObjectMetadataAsync_ShouldReturnSizeAndChecksum_WhenObjectExists()
    {
        var response = new GetObjectMetadataResponse { ContentLength = 2048 };
        response.Metadata["x-amz-meta-checksum"] = "abc123";

        _s3ClientMock
            .Setup(s3 => s3.GetObjectMetadataAsync(
                It.Is<GetObjectMetadataRequest>(request =>
                    request.BucketName == BucketName &&
                    request.Key == "videos/job-1/original.mp4"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        var service = CreateService();

        var metadata = await service.GetObjectMetadataAsync(
            new S3ObjectReference(BucketName, "videos/job-1/original.mp4"),
            TestContext.CancellationTokenSource.Token);

        Assert.IsNotNull(metadata);
        Assert.AreEqual(2048, metadata.SizeBytes);
        Assert.AreEqual("abc123", metadata.Checksum);
        Assert.IsEmpty(_loggerMock.Entries);
    }

    [TestMethod]
    public async Task GetObjectMetadataAsync_ShouldReturnNullChecksum_WhenChecksumMetadataIsAbsent()
    {
        _s3ClientMock
            .Setup(s3 => s3.GetObjectMetadataAsync(
                It.IsAny<GetObjectMetadataRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetObjectMetadataResponse { ContentLength = 2048 });

        var service = CreateService();

        var metadata = await service.GetObjectMetadataAsync(
            new S3ObjectReference(BucketName, "videos/job-1/original.mp4"),
            TestContext.CancellationTokenSource.Token);

        Assert.IsNotNull(metadata);
        Assert.IsNull(metadata.Checksum);
    }

    [TestMethod]
    public async Task GetObjectMetadataAsync_ShouldPropagateException_WhenErrorIsNotNotFound()
    {
        _s3ClientMock
            .Setup(s3 => s3.GetObjectMetadataAsync(
                It.IsAny<GetObjectMetadataRequest>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("Access denied") { StatusCode = HttpStatusCode.Forbidden });

        var service = CreateService();

        await Assert.ThrowsExactlyAsync<AmazonS3Exception>(
            () => service.GetObjectMetadataAsync(
                new S3ObjectReference(BucketName, "videos/job-1/original.mp4"),
                TestContext.CancellationTokenSource.Token));

        Assert.IsEmpty(_loggerMock.Entries);
    }

    [TestMethod]
    public async Task CreatePresignedUploadAsync_ShouldBuildObjectKeyAndRewritePublicUrl_WhenPublicServiceUrlIsConfigured()
    {
        var processingJobId = Guid.NewGuid();
        GetPreSignedUrlRequest? capturedRequest = null;
        _s3ClientMock
            .Setup(s3 => s3.GetPreSignedURL(It.IsAny<GetPreSignedUrlRequest>()))
            .Callback<GetPreSignedUrlRequest>(request => capturedRequest = request)
            .Returns($"https://s3.amazonaws.com/{BucketName}/videos/{processingJobId}/original.mp4?X-Amz-Signature=abc");

        var service = CreateService(publicServiceUrl: "http://localhost:4566");

        var upload = await service.CreatePresignedUploadAsync(
            processingJobId,
            "video.MP4",
            "video/mp4",
            TestContext.CancellationTokenSource.Token);

        Assert.AreEqual("PUT", upload.Method);
        Assert.AreEqual($"videos/{processingJobId}/original.mp4", upload.S3Object.Key);
        Assert.AreEqual(BucketName, upload.S3Object.Bucket);
        Assert.AreEqual("video/mp4", upload.Headers["Content-Type"]);
        Assert.StartsWith("http://localhost:4566/", upload.Url);
        Assert.Contains("X-Amz-Signature=abc", upload.Url);

        Assert.IsNotNull(capturedRequest);
        Assert.AreEqual(HttpVerb.PUT, capturedRequest.Verb);
        Assert.AreEqual("video/mp4", capturedRequest.ContentType);
    }

    [TestMethod]
    public async Task CreatePresignedUploadAsync_ShouldUseBinExtension_WhenFileNameHasNoExtension()
    {
        var processingJobId = Guid.NewGuid();
        _s3ClientMock
            .Setup(s3 => s3.GetPreSignedURL(It.IsAny<GetPreSignedUrlRequest>()))
            .Returns("https://s3.amazonaws.com/signed-url");

        var service = CreateService();

        var upload = await service.CreatePresignedUploadAsync(
            processingJobId,
            "video",
            "application/octet-stream",
            TestContext.CancellationTokenSource.Token);

        Assert.AreEqual($"videos/{processingJobId}/original.bin", upload.S3Object.Key);
        Assert.AreEqual("https://s3.amazonaws.com/signed-url", upload.Url);
    }

    [TestMethod]
    public async Task CreatePresignedDownloadAsync_ShouldRewritePublicUrl_WhenPublicServiceUrlIsConfigured()
    {
        var s3Object = new S3ObjectReference(BucketName, "frames/job-1/frames.zip");
        _s3ClientMock
            .Setup(s3 => s3.GetPreSignedURL(It.Is<GetPreSignedUrlRequest>(request =>
                request.Verb == HttpVerb.GET &&
                request.BucketName == BucketName &&
                request.Key == s3Object.Key)))
            .Returns($"https://s3.amazonaws.com/{BucketName}/frames/job-1/frames.zip?X-Amz-Signature=abc");

        var service = CreateService(publicServiceUrl: "http://localhost:4566");

        var download = await service.CreatePresignedDownloadAsync(
            s3Object,
            "frames.zip",
            TestContext.CancellationTokenSource.Token);

        Assert.StartsWith("http://localhost:4566/", download.Url);
        Assert.IsTrue(download.ExpiresAt > DateTimeOffset.UtcNow);
    }

    private S3StorageService CreateService(string? publicServiceUrl = null) => new(
        _s3ClientMock.Object,
        Options.Create(new StorageOptions
        {
            BucketName = BucketName,
            Region = "us-east-1",
            PublicServiceUrl = publicServiceUrl,
        }),
        _loggerMock);
}
