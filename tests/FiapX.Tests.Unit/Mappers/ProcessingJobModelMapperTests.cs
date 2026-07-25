using FiapX.Domain.ProcessingJobs;
using FiapX.Infra.Data.Mappers;
using FiapX.Tests.Unit.Mocks;

namespace FiapX.Tests.Unit.Mappers;

[TestClass]
public sealed class ProcessingJobModelMapperTests
{
    [TestMethod]
    public void FromDomain_ShouldMapResultFileAndRetention_WhenJobSucceeded()
    {
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateSucceededProcessingJob(
            processingJobId,
            ProcessingJobMocks.BuildCreateRequest());

        var model = ProcessingJobModelMapper.FromDomain(processingJob);

        Assert.AreEqual(processingJobId.ToString(), model.Id);
        Assert.AreEqual(ProcessingJobMocks.UserId, model.UserId);
        Assert.AreEqual("succeeded", model.Status);
        Assert.AreEqual(processingJob.ResultFile!.Id.ToString(), model.ResultFileId);
        Assert.AreEqual(processingJob.ResultFile.SizeBytes, model.ResultSizeBytes);
        Assert.AreEqual(processingJob.ResultFile.Checksum, model.ResultChecksum);
        Assert.AreEqual(processingJob.ResultFile.S3Object.Key, model.ResultFile!.Key);
        Assert.AreEqual(processingJob.CreatedAt.AddDays(30).ToUnixTimeSeconds(), model.ExpireAt);
        Assert.AreEqual(processingJob.Messages.Count, model.Messages.Count);
    }

    [TestMethod]
    public void ToDomain_ShouldRestoreAllFields_WhenSucceededModelRoundTrips()
    {
        var processingJob = ProcessingJobMocks.CreateSucceededProcessingJob(
            Guid.NewGuid(),
            ProcessingJobMocks.BuildCreateRequest());

        var restored = ProcessingJobModelMapper.FromDomain(processingJob).ToDomain();

        Assert.AreEqual(processingJob.Id, restored.Id);
        Assert.AreEqual(processingJob.UserId, restored.UserId);
        Assert.AreEqual(processingJob.UserName, restored.UserName);
        Assert.AreEqual(processingJob.UserEmail, restored.UserEmail);
        Assert.AreEqual(ProcessingStatus.Succeeded, restored.Status);
        Assert.AreEqual(processingJob.OutputPrefix, restored.OutputPrefix);
        Assert.AreEqual(100, restored.ProgressPercentage);
        Assert.AreEqual(processingJob.CreatedAt, restored.CreatedAt);
        Assert.AreEqual(processingJob.CompletedAt, restored.CompletedAt);

        Assert.AreEqual(processingJob.InputFile.OriginalFileName, restored.InputFile.OriginalFileName);
        Assert.AreEqual(processingJob.InputFile.ContentType, restored.InputFile.ContentType);
        Assert.AreEqual(processingJob.InputFile.SizeBytes, restored.InputFile.SizeBytes);
        Assert.AreEqual(processingJob.InputFile.Checksum, restored.InputFile.Checksum);
        Assert.AreEqual(processingJob.InputFile.S3Object.Key, restored.InputFile.S3Object.Key);

        Assert.IsNotNull(restored.ResultFile);
        Assert.AreEqual(processingJob.ResultFile!.Id, restored.ResultFile.Id);
        Assert.AreEqual(processingJob.ResultFile.FileName, restored.ResultFile.FileName);
        Assert.AreEqual(processingJob.ResultFile.SizeBytes, restored.ResultFile.SizeBytes);
        Assert.AreEqual(processingJob.ResultFile.Checksum, restored.ResultFile.Checksum);

        Assert.AreEqual(processingJob.Messages.Count, restored.Messages.Count);
    }

    [TestMethod]
    public void ToDomain_ShouldRestoreEstimatedCompletionTime_WhenJobIsProcessing()
    {
        var estimatedCompletionTime = DateTimeOffset.UtcNow.AddMinutes(10);
        var processingJob = ProcessingJobMocks.CreateProcessingJob(
            Guid.NewGuid(),
            ProcessingJobMocks.BuildCreateRequest());
        processingJob.ConfirmUpload();
        processingJob.StartProcessing(estimatedCompletionTime);

        var restored = ProcessingJobModelMapper.FromDomain(processingJob).ToDomain();

        Assert.AreEqual(ProcessingStatus.Processing, restored.Status);
        Assert.AreEqual(estimatedCompletionTime, restored.EstimatedCompletionTime);
        Assert.IsNull(restored.ResultFile);
        Assert.IsNull(restored.CompletedAt);
    }

    [TestMethod]
    [DataRow(ProcessingStatus.UploadPending, "upload_pending")]
    [DataRow(ProcessingStatus.Queued, "queued")]
    [DataRow(ProcessingStatus.Processing, "processing")]
    [DataRow(ProcessingStatus.Succeeded, "succeeded")]
    [DataRow(ProcessingStatus.Failed, "failed")]
    public void ToStorageStatus_ShouldMapEveryStatus(ProcessingStatus status, string expected)
    {
        Assert.AreEqual(expected, ProcessingJobModelMapper.ToStorageStatus(status));
    }

    [TestMethod]
    public void ToStorageStatus_ShouldThrow_WhenStatusIsUnknown()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => ProcessingJobModelMapper.ToStorageStatus((ProcessingStatus)999));
    }

    [TestMethod]
    public void ToDomain_ShouldThrow_WhenStoredStatusIsInvalid()
    {
        var model = ProcessingJobModelMapper.FromDomain(ProcessingJobMocks.CreateProcessingJob(
            Guid.NewGuid(),
            ProcessingJobMocks.BuildCreateRequest()));
        model.Status = "bogus";

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => model.ToDomain());
    }

    [TestMethod]
    public void ToDomain_ShouldUseFallbackChecksum_WhenResultChecksumIsMissing()
    {
        var model = ProcessingJobModelMapper.FromDomain(ProcessingJobMocks.CreateSucceededProcessingJob(
            Guid.NewGuid(),
            ProcessingJobMocks.BuildCreateRequest()));
        model.ResultChecksum = null;

        var restored = model.ToDomain();

        Assert.AreEqual("not-provided", restored.ResultFile!.Checksum);
    }

    [TestMethod]
    public void ToDomain_ShouldUseDefaultFileName_WhenResultKeyHasNoFileName()
    {
        var processingJobId = Guid.NewGuid();
        var model = ProcessingJobModelMapper.FromDomain(ProcessingJobMocks.CreateSucceededProcessingJob(
            processingJobId,
            ProcessingJobMocks.BuildCreateRequest()));
        model.ResultFile!.Key = $"frames/{processingJobId}/";

        var restored = model.ToDomain();

        Assert.AreEqual("frames.zip", restored.ResultFile!.FileName);
    }

    [TestMethod]
    public void ToDomain_ShouldFallBackToUpdatedAt_WhenCompletedAtIsMissing()
    {
        var model = ProcessingJobModelMapper.FromDomain(ProcessingJobMocks.CreateSucceededProcessingJob(
            Guid.NewGuid(),
            ProcessingJobMocks.BuildCreateRequest()));
        model.CompletedAt = null;

        var restored = model.ToDomain();

        Assert.AreEqual(DateTimeOffset.Parse(model.UpdatedAt), restored.ResultFile!.CreatedAt);
    }

    [TestMethod]
    public void ToDomain_ShouldReturnNullResultFile_WhenResultFileIdIsMissing()
    {
        var model = ProcessingJobModelMapper.FromDomain(ProcessingJobMocks.CreateSucceededProcessingJob(
            Guid.NewGuid(),
            ProcessingJobMocks.BuildCreateRequest()));
        model.ResultFileId = null;

        var restored = model.ToDomain();

        Assert.IsNull(restored.ResultFile);
    }
}
