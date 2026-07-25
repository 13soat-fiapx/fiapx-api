using Amazon.DynamoDBv2.DataModel;
using FiapX.Domain.ProcessingJobs;
using FiapX.Infra.Data.Mappers;
using FiapX.Infra.Data.Models;
using FiapX.Infra.Data.Options;
using FiapX.Infra.Data.Repositories;
using FiapX.Tests.Unit.Mocks;
using Microsoft.Extensions.Options;
using Moq;

namespace FiapX.Tests.Unit.Repositories;

[TestClass]
public sealed class ProcessingJobRepositoryTests
{
    private const string TableName = "fiapx-test-videos-db";

    public TestContext TestContext { get; set; } = null!;

    private Mock<IDynamoDBContext> _dynamoContextMock = null!;
    private ProcessingJobRepository _repository = null!;

    [TestInitialize]
    public void Setup()
    {
        _dynamoContextMock = new Mock<IDynamoDBContext>(MockBehavior.Strict);
        _repository = new ProcessingJobRepository(
            _dynamoContextMock.Object,
            Options.Create(new TableNames { ProcessingJobs = TableName }));
    }

    [TestMethod]
    public async Task GetByIdAsync_ShouldReturnNull_WhenJobDoesNotExist()
    {
        var processingJobId = Guid.NewGuid();
        _dynamoContextMock
            .Setup(context => context.LoadAsync<ProcessingJobModel>(
                processingJobId.ToString(),
                It.IsAny<LoadConfig>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessingJobModel?)null!);

        var result = await _repository.GetByIdAsync(
            processingJobId,
            TestContext.CancellationTokenSource.Token);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task GetByIdAsync_ShouldReturnDomainJob_WhenModelExists()
    {
        var processingJobId = Guid.NewGuid();
        var model = ProcessingJobModelMapper.FromDomain(ProcessingJobMocks.CreateProcessingJob(
            processingJobId,
            ProcessingJobMocks.BuildCreateRequest()));

        LoadConfig? capturedConfig = null;
        _dynamoContextMock
            .Setup(context => context.LoadAsync<ProcessingJobModel>(
                processingJobId.ToString(),
                It.IsAny<LoadConfig>(),
                It.IsAny<CancellationToken>()))
            .Callback<object, LoadConfig, CancellationToken>((_, config, _) => capturedConfig = config)
            .ReturnsAsync(model);

        var result = await _repository.GetByIdAsync(
            processingJobId,
            TestContext.CancellationTokenSource.Token);

        Assert.IsNotNull(result);
        Assert.AreEqual(processingJobId, result.Id);
        Assert.AreEqual(ProcessingStatus.UploadPending, result.Status);
        Assert.AreEqual(TableName, capturedConfig!.OverrideTableName);
    }

    [TestMethod]
    public async Task SaveAsync_ShouldPersistMappedModelWithTableName()
    {
        var processingJobId = Guid.NewGuid();
        var processingJob = ProcessingJobMocks.CreateProcessingJob(
            processingJobId,
            ProcessingJobMocks.BuildCreateRequest());

        ProcessingJobModel? capturedModel = null;
        SaveConfig? capturedConfig = null;
        _dynamoContextMock
            .Setup(context => context.SaveAsync(
                It.IsAny<ProcessingJobModel>(),
                It.IsAny<SaveConfig>(),
                It.IsAny<CancellationToken>()))
            .Callback<ProcessingJobModel, SaveConfig, CancellationToken>((model, config, _) =>
            {
                capturedModel = model;
                capturedConfig = config;
            })
            .Returns(Task.CompletedTask);

        await _repository.SaveAsync(processingJob, TestContext.CancellationTokenSource.Token);

        Assert.IsNotNull(capturedModel);
        Assert.AreEqual(processingJobId.ToString(), capturedModel.Id);
        Assert.AreEqual("upload_pending", capturedModel.Status);
        Assert.AreEqual(TableName, capturedConfig!.OverrideTableName);
    }
}
