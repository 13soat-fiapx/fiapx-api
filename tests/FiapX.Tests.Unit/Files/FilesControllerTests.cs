using FiapX.Api.Controllers;
using FiapX.Application.Abstractions.Auth;
using FiapX.Application.Abstractions.Messaging;
using FiapX.Application.Abstractions.Storage;
using FiapX.Application.ProcessingJobs.Repositories;
using FiapX.Application.ProcessingJobs.Responses;
using FiapX.Application.ProcessingJobs.Services;
using FiapX.Domain.ProcessingJobs;
using FiapX.Tests.Unit.Mocks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FiapX.Tests.Unit.Files;

[TestClass]
public sealed class FilesControllerTests
{
    public TestContext TestContext { get; set; } = null!;

    private Mock<IProcessingJobRepository> _processingJobRepositoryMock = null!;
    private Mock<IStorageService> _storageServiceMock = null!;
    private FilesController _controller = null!;
    private ProcessingJob _processingJob = null!;
    private Guid _fileId;
    private DateTimeOffset _expiresAt;

    [TestInitialize]
    public void Setup()
    {
        _processingJobRepositoryMock = new Mock<IProcessingJobRepository>(MockBehavior.Strict);
        _storageServiceMock = new Mock<IStorageService>(MockBehavior.Strict);

        var currentUserServiceMock = new Mock<ICurrentUserService>(MockBehavior.Strict);
        currentUserServiceMock.SetupGet(currentUser => currentUser.UserId).Returns(ProcessingJobMocks.UserId);

        var service = new ProcessingJobAppService(
            _processingJobRepositoryMock.Object,
            _storageServiceMock.Object,
            new Mock<IMessagePublisher>(MockBehavior.Strict).Object,
            currentUserServiceMock.Object,
            new Mock<IUserProfileService>(MockBehavior.Strict).Object,
            NullLogger<ProcessingJobAppService>.Instance);

        _controller = new FilesController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var request = ProcessingJobMocks.BuildCreateRequest();
        _processingJob = ProcessingJobMocks.CreateSucceededProcessingJob(Guid.NewGuid(), request);
        _fileId = _processingJob.ResultFile!.Id;
        _expiresAt = DateTimeOffset.UtcNow.AddMinutes(5);

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByResultFileIdAsync(_fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_processingJob);

        _storageServiceMock
            .Setup(storage => storage.CreatePresignedDownloadAsync(
                _processingJob.ResultFile!.S3Object,
                _processingJob.ResultFile!.FileName,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PresignedDownloadTarget
            {
                Url = "https://storage.local/frames.zip?signature=abc",
                ExpiresAt = _expiresAt,
            });
    }

    [TestMethod]
    public async Task GetMetadataAsync_ShouldReturnFileMetadataWithCacheHeader_WhenResultFileExists()
    {
        var result = await _controller.GetMetadataAsync(_fileId, TestContext.CancellationTokenSource.Token);

        var okResult = result as OkObjectResult;
        Assert.IsNotNull(okResult);

        var response = okResult.Value as FileResultResponse;
        Assert.IsNotNull(response);
        Assert.AreEqual(_fileId, response.Id);
        Assert.AreEqual("frames.zip", response.FileName);
        Assert.AreEqual("application/zip", response.ContentType);
        Assert.AreEqual(_processingJob.ResultFile!.SizeBytes, response.SizeBytes);
        Assert.AreEqual(_expiresAt, response.ExpiresAt);
        Assert.IsTrue(response.Links.ContainsKey("content"));
        Assert.AreEqual("private, max-age=60", _controller.Response.Headers.CacheControl.ToString());
    }

    [TestMethod]
    public async Task DownloadAsync_ShouldReturnPresignedUrlWithCacheHeader_WhenResultFileExists()
    {
        var result = await _controller.DownloadAsync(_fileId, TestContext.CancellationTokenSource.Token);

        var okResult = result as OkObjectResult;
        Assert.IsNotNull(okResult);

        var response = okResult.Value as FileDownloadResponse;
        Assert.IsNotNull(response);
        Assert.AreEqual("https://storage.local/frames.zip?signature=abc", response.Url);
        Assert.AreEqual(_expiresAt, response.ExpiresAt);
        Assert.AreEqual("private, max-age=30", _controller.Response.Headers.CacheControl.ToString());
    }
}
