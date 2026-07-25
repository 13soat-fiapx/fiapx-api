using FiapX.Application.Abstractions.Auth;
using FiapX.Application.Abstractions.Messaging;
using FiapX.Application.Abstractions.Storage;
using FiapX.Application.ProcessingJobs.Messages;
using FiapX.Application.ProcessingJobs.Repositories;
using FiapX.Application.ProcessingJobs.Responses;
using FiapX.Application.ProcessingJobs.Services;
using FiapX.Domain.Base.Exceptions;
using FiapX.Domain.ProcessingJobs;
using FiapX.Tests.Unit.Helpers;
using FiapX.Tests.Unit.Mocks;
using Microsoft.Extensions.Logging;
using Moq;
using System.Diagnostics;

namespace FiapX.Tests.Unit.ProcessingJobs;

[TestClass]
[DoNotParallelize]
public sealed class ProcessingJobAppServiceObservabilityTests
{
    public TestContext TestContext { get; set; } = null!;

    private Mock<IProcessingJobRepository> _processingJobRepositoryMock = null!;
    private Mock<IStorageService> _storageServiceMock = null!;
    private Mock<IMessagePublisher> _messagePublisherMock = null!;
    private Mock<ICurrentUserService> _currentUserServiceMock = null!;
    private Mock<IUserProfileService> _userProfileServiceMock = null!;
    private LoggerMock<ProcessingJobAppService> _loggerMock = null!;
    private ProcessingJobAppService _service = null!;

    [TestInitialize]
    public void Setup()
    {
        Activity.Current = null;

        _processingJobRepositoryMock = new Mock<IProcessingJobRepository>(MockBehavior.Strict);
        _storageServiceMock = new Mock<IStorageService>(MockBehavior.Strict);
        _messagePublisherMock = new Mock<IMessagePublisher>(MockBehavior.Strict);
        _currentUserServiceMock = new Mock<ICurrentUserService>(MockBehavior.Strict);
        _userProfileServiceMock = new Mock<IUserProfileService>(MockBehavior.Strict);
        _loggerMock = new LoggerMock<ProcessingJobAppService>();

        _currentUserServiceMock
            .SetupGet(currentUser => currentUser.UserId)
            .Returns(ProcessingJobMocks.UserId);

        _service = new ProcessingJobAppService(
            _processingJobRepositoryMock.Object,
            _storageServiceMock.Object,
            _messagePublisherMock.Object,
            _currentUserServiceMock.Object,
            _userProfileServiceMock.Object,
            _loggerMock);
    }

    [TestCleanup]
    public void Cleanup() => Activity.Current = null;

    #region Falha de publicação

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldPropagateOriginalPublishError_WhenPersistingFailedStatusAlsoFails()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);
        var persistenceException = new TimeoutException("DynamoDB unavailable.");

        SetupJobWithMatchingMetadata(processingJobId, processingJob, request);

        _processingJobRepositoryMock
            .SetupSequence(repository => repository.SaveAsync(processingJob, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .ThrowsAsync(persistenceException);

        _messagePublisherMock
            .Setup(publisher => publisher.PublishAsync(
                It.IsAny<VideoProcessingRequestedMessage>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SQS publish failed."));

        var thrown = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.CompleteUploadAsync(
                processingJobId,
                ProcessingJobMocks.BuildCompleteUploadRequest(request),
                TestContext.CancellationTokenSource.Token));

        Assert.AreEqual("SQS publish failed.", thrown.Message);
        Assert.AreEqual(ProcessingStatus.Failed, processingJob.Status);

        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Error, "Failed to publish processing request"));
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Error, "Failed to persist failed status"));

        var persistenceEntry = _loggerMock.EntriesOf(LogLevel.Error)
            .Single(entry => entry.Message.Contains("Failed to persist failed status"));
        Assert.AreSame(persistenceException, persistenceEntry.Exception);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldLogPublishError_WhenPublishFails()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);

        SetupJobWithMatchingMetadata(processingJobId, processingJob, request);

        _processingJobRepositoryMock
            .Setup(repository => repository.SaveAsync(processingJob, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _messagePublisherMock
            .Setup(publisher => publisher.PublishAsync(
                It.IsAny<VideoProcessingRequestedMessage>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SQS publish failed."));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.CompleteUploadAsync(
                processingJobId,
                ProcessingJobMocks.BuildCompleteUploadRequest(request),
                TestContext.CancellationTokenSource.Token));

        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Error, "Failed to publish processing request"));
        Assert.IsFalse(_loggerMock.HasEntry(LogLevel.Error, "Failed to persist failed status"));
    }

    #endregion

    #region Rejeições de confirmação de upload

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldLogWarningAndThrow_WhenFileIsMissingInStorage()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByIdAsync(processingJobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        _storageServiceMock
            .Setup(storage => storage.GetObjectMetadataAsync(
                processingJob.InputFile.S3Object,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((S3ObjectMetadata?)null);

        await Assert.ThrowsExactlyAsync<BusinessException>(
            () => _service.CompleteUploadAsync(
                processingJobId,
                ProcessingJobMocks.BuildCompleteUploadRequest(request),
                TestContext.CancellationTokenSource.Token));

        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, "the file was not found in storage"));
        _processingJobRepositoryMock.Verify(
            repository => repository.SaveAsync(It.IsAny<ProcessingJob>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldLogWarningAndThrow_WhenStoredSizeDoesNotMatch()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByIdAsync(processingJobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        _storageServiceMock
            .Setup(storage => storage.GetObjectMetadataAsync(
                processingJob.InputFile.S3Object,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new S3ObjectMetadata
            {
                SizeBytes = request.InputFile.SizeBytes + 1,
                Checksum = request.InputFile.Checksum,
            });

        await Assert.ThrowsExactlyAsync<BusinessException>(
            () => _service.CompleteUploadAsync(
                processingJobId,
                ProcessingJobMocks.BuildCompleteUploadRequest(request),
                TestContext.CancellationTokenSource.Token));

        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, "does not match the informed size"));
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldLogWarningAndThrow_WhenChecksumDoesNotMatch()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByIdAsync(processingJobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        _storageServiceMock
            .Setup(storage => storage.GetObjectMetadataAsync(
                processingJob.InputFile.S3Object,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new S3ObjectMetadata
            {
                SizeBytes = request.InputFile.SizeBytes,
                Checksum = "different-checksum",
            });

        await Assert.ThrowsExactlyAsync<BusinessException>(
            () => _service.CompleteUploadAsync(
                processingJobId,
                ProcessingJobMocks.BuildCompleteUploadRequest(request),
                TestContext.CancellationTokenSource.Token));

        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, "the checksum does not match"));
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldThrowConflict_WhenStatusIsNotUploadPendingWithoutIdempotencyKey()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);
        processingJob.ConfirmUpload();

        SetupJobWithMatchingMetadata(processingJobId, processingJob, request);

        await Assert.ThrowsExactlyAsync<ConflictException>(
            () => _service.CompleteUploadAsync(
                processingJobId,
                ProcessingJobMocks.BuildCompleteUploadRequest(request),
                TestContext.CancellationTokenSource.Token));

        _processingJobRepositoryMock.Verify(
            repository => repository.SaveAsync(It.IsAny<ProcessingJob>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region Controle de acesso

    [TestMethod]
    public async Task GetStatusAsync_ShouldLogWarningAndThrowForbidden_WhenJobBelongsToAnotherUser()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(
            processingJobId,
            request,
            userId: "auth0|another-user");

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByIdAsync(processingJobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => _service.GetStatusAsync(processingJobId, TestContext.CancellationTokenSource.Token));

        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, "Access denied to processing job"));
    }

    [TestMethod]
    public async Task GetStatusAsync_ShouldReturnProcessingJob_WhenCurrentUserOwnsIt()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByIdAsync(processingJobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        var result = await _service.GetStatusAsync(
            processingJobId,
            TestContext.CancellationTokenSource.Token);

        Assert.AreSame(processingJob, result);
        Assert.AreEqual(0, _loggerMock.EntriesOf(LogLevel.Warning).Count);
    }

    #endregion

    #region Download de resultado

    [TestMethod]
    public async Task GetFileDownloadAsync_ShouldReturnUrlAndLogDownload_WhenResultFileExists()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateSucceededProcessingJob(processingJobId, request);
        var fileId = processingJob.ResultFile!.Id;
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(5);

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByResultFileIdAsync(fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        _storageServiceMock
            .Setup(storage => storage.CreatePresignedDownloadAsync(
                processingJob.ResultFile.S3Object,
                processingJob.ResultFile.FileName,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PresignedDownloadTarget
            {
                Url = "https://storage.local/frames.zip",
                ExpiresAt = expiresAt,
            });

        var result = await _service.GetFileDownloadAsync(
            fileId,
            TestContext.CancellationTokenSource.Token);

        Assert.AreEqual("https://storage.local/frames.zip", result.Url);
        Assert.AreEqual(expiresAt, result.ExpiresAt);
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Information, "Presigned download generated"));
    }

    [TestMethod]
    public async Task GetFileDownloadAsync_ShouldThrowEntityNotFound_WhenJobHasNoResultFile()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(Guid.NewGuid(), request);
        var fileId = Guid.NewGuid();

        _processingJobRepositoryMock
            .Setup(repository => repository.GetByResultFileIdAsync(fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        await Assert.ThrowsExactlyAsync<EntityNotFoundException>(
            () => _service.GetFileDownloadAsync(fileId, TestContext.CancellationTokenSource.Token));
    }

    #endregion

    #region Perfil do usuário

    [TestMethod]
    public async Task CreateAsync_ShouldThrowBusinessException_WhenUserProfileNameIsMissing()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();

        SetupSuccessfulCreate(request);
        _userProfileServiceMock
            .Setup(service => service.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserProfile(ProcessingJobMocks.UserId, "  ", ProcessingJobMocks.UserEmail));

        await Assert.ThrowsExactlyAsync<BusinessException>(
            () => _service.CreateAsync(request, TestContext.CancellationTokenSource.Token));

        _processingJobRepositoryMock.Verify(
            repository => repository.SaveAsync(It.IsAny<ProcessingJob>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region Métricas de negócio

    [TestMethod]
    public async Task CreateAsync_ShouldRecordUploadPendingStatusTransition_WhenJobIsCreated()
    {
        using var meterListener = new FiapXMeterListener();
        var request = ProcessingJobMocks.BuildCreateRequest();
        SetupSuccessfulCreate(request);

        await _service.CreateAsync(request, TestContext.CancellationTokenSource.Token);

        Assert.AreEqual(0, meterListener.TotalFor("videos.uploaded"));

        var transition = meterListener.MeasurementsFor("videos.status_transitions").Single();
        Assert.AreEqual(1, transition.Value);
        Assert.AreEqual(
            ProcessingStatusContractMapper.ToContract(ProcessingStatus.UploadPending),
            transition.Tags["status"]);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldIncrementVideosUploadedAndQueuedTransition_WhenUploadIsConfirmed()
    {
        using var meterListener = new FiapXMeterListener();
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);

        SetupJobWithMatchingMetadata(processingJobId, processingJob, request);

        _processingJobRepositoryMock
            .Setup(repository => repository.SaveAsync(processingJob, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _messagePublisherMock
            .Setup(publisher => publisher.PublishAsync(
                It.IsAny<VideoProcessingRequestedMessage>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _service.CompleteUploadAsync(
            processingJobId,
            ProcessingJobMocks.BuildCompleteUploadRequest(request),
            TestContext.CancellationTokenSource.Token);

        Assert.AreEqual(1, meterListener.TotalFor("videos.uploaded"));

        var transition = meterListener.MeasurementsFor("videos.status_transitions").Single();
        Assert.AreEqual(
            ProcessingStatusContractMapper.ToContract(ProcessingStatus.Queued),
            transition.Tags["status"]);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldRecordQueuedAndFailedTransitions_WhenPublishFails()
    {
        using var meterListener = new FiapXMeterListener();
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);

        SetupJobWithMatchingMetadata(processingJobId, processingJob, request);

        _processingJobRepositoryMock
            .Setup(repository => repository.SaveAsync(processingJob, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _messagePublisherMock
            .Setup(publisher => publisher.PublishAsync(
                It.IsAny<VideoProcessingRequestedMessage>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SQS publish failed."));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.CompleteUploadAsync(
                processingJobId,
                ProcessingJobMocks.BuildCompleteUploadRequest(request),
                TestContext.CancellationTokenSource.Token));

        var transitionStatuses = meterListener.MeasurementsFor("videos.status_transitions")
            .Select(measurement => measurement.Tags["status"])
            .ToList();

        CollectionAssert.AreEqual(
            new[]
            {
                ProcessingStatusContractMapper.ToContract(ProcessingStatus.Queued),
                ProcessingStatusContractMapper.ToContract(ProcessingStatus.Failed),
            },
            transitionStatuses.ToArray());
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ShouldNotRecordMetrics_WhenReplayingAlreadyQueuedJob()
    {
        using var meterListener = new FiapXMeterListener();
        var request = ProcessingJobMocks.BuildCreateRequest();
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(processingJobId, request);
        processingJob.ConfirmUpload();

        SetupJobWithMatchingMetadata(processingJobId, processingJob, request);

        var result = await _service.CompleteUploadAsync(
            processingJobId,
            ProcessingJobMocks.BuildCompleteUploadRequest(request),
            "completion-key-1",
            TestContext.CancellationTokenSource.Token);

        Assert.AreEqual(ProcessingStatus.Queued, result.Status);
        Assert.AreEqual(0, meterListener.TotalFor("videos.uploaded"));
        Assert.AreEqual(0, meterListener.MeasurementsFor("videos.status_transitions").Count);
    }

    #endregion

    #region Tag video.id

    [TestMethod]
    public async Task CreateAsync_ShouldTagCurrentActivityWithVideoId_WhenActivityIsActive()
    {
        var request = ProcessingJobMocks.BuildCreateRequest();
        SetupSuccessfulCreate(request);

        var activity = new Activity("http-request").SetIdFormat(ActivityIdFormat.W3C).Start();

        try
        {
            var result = await _service.CreateAsync(request, TestContext.CancellationTokenSource.Token);

            Assert.AreEqual(result.ProcessingJob.Id, activity.GetTagItem("video.id"));
        }
        finally
        {
            activity.Stop();
        }
    }

    #endregion

    private void SetupJobWithMatchingMetadata(
        Guid processingJobId,
        ProcessingJob processingJob,
        FiapX.Application.ProcessingJobs.Requests.CreateProcessingJobRequest request)
    {
        _processingJobRepositoryMock
            .Setup(repository => repository.GetByIdAsync(processingJobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingJob);

        _storageServiceMock
            .Setup(storage => storage.GetObjectMetadataAsync(
                processingJob.InputFile.S3Object,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(ProcessingJobMocks.BuildMatchingMetadata(request));
    }

    private void SetupSuccessfulCreate(
        FiapX.Application.ProcessingJobs.Requests.CreateProcessingJobRequest request)
    {
        _userProfileServiceMock
            .Setup(service => service.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserProfile(
                ProcessingJobMocks.UserId,
                ProcessingJobMocks.UserName,
                ProcessingJobMocks.UserEmail));

        _storageServiceMock
            .Setup(storage => storage.CreatePresignedUploadAsync(
                It.IsAny<Guid>(),
                request.InputFile.OriginalFileName,
                request.InputFile.ContentType,
                It.IsAny<CancellationToken>()))
            .Returns((Guid processingJobId, string originalFileName, string contentType, CancellationToken _) =>
                Task.FromResult(ProcessingJobMocks.BuildUploadTarget(processingJobId, originalFileName, contentType)));

        _processingJobRepositoryMock
            .Setup(repository => repository.SaveAsync(It.IsAny<ProcessingJob>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }
}
