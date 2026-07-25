using FiapX.Application.Abstractions.Storage;
using FiapX.Application.ProcessingJobs.Requests;
using FiapX.Domain.Files;
using FiapX.Domain.ProcessingJobs;
using FiapX.Domain.Storage;

namespace FiapX.Tests.Unit.Mocks;

public static class ProcessingJobMocks
{
    public const string UserId = "auth0|user-1";
    public const string UserName = "User One";
    public const string UserEmail = "user.one@example.com";

    public static CreateProcessingJobRequest BuildCreateRequest(string clientReference = "client-123") => new()
    {
        Description = "Video processing",
        Author = "FIAP X",
        ClientReference = clientReference,
        InputFile = new RequestedFileRequest
        {
            OriginalFileName = "video.mp4",
            ContentType = "video/mp4",
            SizeBytes = 1024,
            Checksum = "abc123",
        },
    };

    public static CompleteProcessingJobUploadRequest BuildCompleteUploadRequest(
        CreateProcessingJobRequest request) => new()
    {
        SizeBytes = request.InputFile.SizeBytes,
        Checksum = request.InputFile.Checksum,
    };

    public static ProcessingJob CreateProcessingJob(
        Guid processingJobId,
        CreateProcessingJobRequest request,
        string? idempotencyKey = null,
        string userId = UserId)
    {
        return ProcessingJob.Create(
            processingJobId,
            userId,
            UserName,
            UserEmail,
            CreateInputFile(processingJobId, request),
            idempotencyKey,
            request.Description,
            request.Author,
            request.ClientReference);
    }

    public static ProcessingJob CreateSucceededProcessingJob(
        Guid processingJobId,
        CreateProcessingJobRequest request,
        string userId = UserId)
    {
        var processingJob = CreateProcessingJob(processingJobId, request, userId: userId);
        processingJob.ConfirmUpload();
        processingJob.StartProcessing();
        processingJob.CompleteSuccessfully(CreateResultFile(processingJobId));
        return processingJob;
    }

    public static FileResult CreateResultFile(Guid processingJobId) => new(
        processingJobId,
        "frames.zip",
        "application/zip",
        512,
        "zip-checksum",
        new S3ObjectReference("fiapx-artifacts", $"frames/{processingJobId}/frames.zip"));

    public static ProcessingInputFile CreateInputFile(
        Guid processingJobId,
        CreateProcessingJobRequest request)
    {
        return new ProcessingInputFile(
            new S3ObjectReference("fiapx-input", $"uploads/{processingJobId}/{request.InputFile.OriginalFileName}"),
            request.InputFile.OriginalFileName,
            request.InputFile.ContentType,
            request.InputFile.SizeBytes,
            request.InputFile.Checksum);
    }

    public static S3ObjectMetadata BuildMatchingMetadata(CreateProcessingJobRequest request) => new()
    {
        SizeBytes = request.InputFile.SizeBytes,
        Checksum = request.InputFile.Checksum,
    };

    public static PresignedUploadTarget BuildUploadTarget(
        Guid processingJobId,
        string originalFileName,
        string contentType)
    {
        return new PresignedUploadTarget
        {
            Method = "PUT",
            Url = $"https://storage.local/{processingJobId}/{originalFileName}",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15),
            Headers = new Dictionary<string, string>
            {
                ["Content-Type"] = contentType,
            },
            S3Object = new S3ObjectReference("fiapx-input", $"uploads/{processingJobId}/{originalFileName}"),
        };
    }
}
