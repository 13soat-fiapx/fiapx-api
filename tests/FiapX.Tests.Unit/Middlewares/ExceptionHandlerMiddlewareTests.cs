using FiapX.Api.Middlewares;
using FiapX.Domain.Base.Exceptions;
using FiapX.Tests.Unit.Mocks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using System.Text.Json;

namespace FiapX.Tests.Unit.Middlewares;

[TestClass]
public sealed class ExceptionHandlerMiddlewareTests
{
    private LoggerMock<ExceptionHandlerMiddleware> _loggerMock = null!;

    [TestMethod]
    public async Task InvokeAsync_ShouldPassThrough_WhenNoExceptionIsThrown()
    {
        _loggerMock = new LoggerMock<ExceptionHandlerMiddleware>();
        var middleware = new ExceptionHandlerMiddleware(
            context =>
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return Task.CompletedTask;
            },
            _loggerMock,
            BuildEnvironment("Production"));

        var context = new DefaultHttpContext();

        await middleware.InvokeAsync(context);

        Assert.AreEqual(StatusCodes.Status204NoContent, context.Response.StatusCode);
        Assert.IsEmpty(_loggerMock.Entries);
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldReturn400AndLogWarning_WhenBusinessExceptionIsThrown()
    {
        var (context, body) = await InvokeWithExceptionAsync(new BusinessException("Invalid checksum."));

        Assert.AreEqual(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.AreEqual("application/problem+json", context.Response.ContentType);
        Assert.AreEqual(400, body.GetProperty("status").GetInt32());
        Assert.AreEqual("Bad Request", body.GetProperty("title").GetString());
        Assert.AreEqual("Invalid checksum.", body.GetProperty("detail").GetString());
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Warning, "Handled exception while processing"));
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldReturn401_WhenUnauthorizedAccessExceptionIsThrown()
    {
        var (context, _) = await InvokeWithExceptionAsync(new UnauthorizedAccessException("No token."));

        Assert.AreEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldReturn403_WhenForbiddenExceptionIsThrown()
    {
        var (context, _) = await InvokeWithExceptionAsync(new ForbiddenException("Not the owner."));

        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldReturn404_WhenEntityNotFoundExceptionIsThrown()
    {
        var (context, _) = await InvokeWithExceptionAsync(
            new EntityNotFoundException("ProcessingJob", Guid.NewGuid()));

        Assert.AreEqual(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldReturn409_WhenConflictExceptionIsThrown()
    {
        var (context, _) = await InvokeWithExceptionAsync(new ConflictException("Already queued."));

        Assert.AreEqual(StatusCodes.Status409Conflict, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldReturn500WithGenericDetailAndLogError_WhenUnhandledExceptionInProduction()
    {
        var (context, body) = await InvokeWithExceptionAsync(
            new InvalidOperationException("Connection string leaked."),
            environmentName: "Production");

        Assert.AreEqual(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.AreEqual(
            "An unexpected error occurred while processing the request.",
            body.GetProperty("detail").GetString());
        Assert.IsTrue(_loggerMock.HasEntry(LogLevel.Error, "Unhandled exception while processing"));
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldReturn500WithExceptionDetail_WhenUnhandledExceptionInDevelopment()
    {
        var (context, body) = await InvokeWithExceptionAsync(
            new InvalidOperationException("Something broke."),
            environmentName: "Development");

        Assert.AreEqual(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.AreEqual("Something broke.", body.GetProperty("detail").GetString());
    }

    [TestMethod]
    public async Task InvokeAsync_ShouldIncludeTraceIdentifiersAndInstance_WhenExceptionIsHandled()
    {
        var (context, body) = await InvokeWithExceptionAsync(new BusinessException("Invalid."));

        Assert.AreEqual("GET /api/v1/processing-jobs", body.GetProperty("instance").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(body.GetProperty("traceId").GetString()));
        Assert.AreEqual(context.TraceIdentifier, body.GetProperty("requestId").GetString());
    }

    private async Task<(HttpContext Context, JsonElement Body)> InvokeWithExceptionAsync(
        Exception exception,
        string environmentName = "Production")
    {
        _loggerMock = new LoggerMock<ExceptionHandlerMiddleware>();
        var middleware = new ExceptionHandlerMiddleware(
            _ => throw exception,
            _loggerMock,
            BuildEnvironment(environmentName));

        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = "/api/v1/processing-jobs";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body);
        return (context, document.RootElement.Clone());
    }

    private static IHostEnvironment BuildEnvironment(string environmentName)
    {
        var environmentMock = new Mock<IHostEnvironment>();
        environmentMock.SetupGet(environment => environment.EnvironmentName).Returns(environmentName);
        return environmentMock.Object;
    }
}
