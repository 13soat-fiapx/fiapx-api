using FiapX.Application.Abstractions.Auth;
using FiapX.Domain.Base.Exceptions;
using FiapX.Infra.CrossCutting.Options;
using FiapX.Infra.CrossCutting.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;
using System.Net;
using System.Text;

namespace FiapX.Tests.Unit.Security;

[TestClass]
public sealed class Auth0UserProfileServiceTests
{
    private const string UserId = "auth0|user-1";
    private const string UserInfoEndpoint = "https://auth0.local/userinfo";

    public TestContext TestContext { get; set; } = null!;

    private HttpRequestMessage? _capturedRequest;

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldReturnUserProfile_WhenAuth0RespondsSuccessfully()
    {
        var service = CreateService(BuildUserInfoResponse());

        var profile = await service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token);

        Assert.AreEqual(UserId, profile.Id);
        Assert.AreEqual("User One", profile.Name);
        Assert.AreEqual("user.one@example.com", profile.Email);

        Assert.IsNotNull(_capturedRequest);
        Assert.AreEqual(UserInfoEndpoint, _capturedRequest.RequestUri!.ToString());
        Assert.AreEqual("Bearer token-123", _capturedRequest.Headers.Authorization!.ToString());
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowInvalidOperationException_WhenEndpointIsNotConfigured()
    {
        var service = CreateService(BuildUserInfoResponse(), endpoint: "");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));

        Assert.IsNull(_capturedRequest);
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowUnauthorizedAccessException_WhenAuth0ReturnsUnauthorized()
    {
        var service = CreateService(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowUnauthorizedAccessException_WhenAuth0ReturnsForbidden()
    {
        var service = CreateService(new HttpResponseMessage(HttpStatusCode.Forbidden));

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowInvalidOperationException_WhenAuth0ReturnsServerError()
    {
        var service = CreateService(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));

        StringAssert.Contains(exception.Message, "500");
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowUnauthorizedAccessException_WhenSubjectIsMissing()
    {
        var service = CreateService(BuildRawResponse("""{"name":"User One","email":"user.one@example.com"}"""));

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowForbiddenException_WhenSubjectDoesNotMatchCurrentUser()
    {
        var service = CreateService(BuildUserInfoResponse(sub: "auth0|someone-else"));

        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowUnauthorizedAccessException_WhenAuthorizationHeaderIsMissing()
    {
        var service = CreateService(BuildUserInfoResponse(), authorizationHeader: null);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowUnauthorizedAccessException_WhenAuthorizationIsNotBearer()
    {
        var service = CreateService(BuildUserInfoResponse(), authorizationHeader: "Basic dXNlcjpwYXNz");

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));
    }

    [TestMethod]
    public async Task GetCurrentUserAsync_ShouldThrowUnauthorizedAccessException_WhenHttpContextIsNull()
    {
        var service = CreateService(BuildUserInfoResponse(), hasHttpContext: false);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(
            () => service.GetCurrentUserAsync(TestContext.CancellationTokenSource.Token));
    }

    private Auth0UserProfileService CreateService(
        HttpResponseMessage response,
        string? authorizationHeader = "Bearer token-123",
        string endpoint = UserInfoEndpoint,
        bool hasHttpContext = true)
    {
        var httpMessageHandlerMock = new Mock<HttpMessageHandler>();
        httpMessageHandlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) => _capturedRequest = request)
            .ReturnsAsync(response);

        DefaultHttpContext? httpContext = null;
        if (hasHttpContext)
        {
            httpContext = new DefaultHttpContext();
            if (authorizationHeader is not null)
                httpContext.Request.Headers.Authorization = authorizationHeader;
        }

        var httpContextAccessorMock = new Mock<IHttpContextAccessor>();
        httpContextAccessorMock.SetupGet(accessor => accessor.HttpContext).Returns(httpContext);

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(currentUser => currentUser.UserId).Returns(UserId);

        return new Auth0UserProfileService(
            new HttpClient(httpMessageHandlerMock.Object),
            httpContextAccessorMock.Object,
            currentUserServiceMock.Object,
            Options.Create(new Auth0Options { UserInfoEndpoint = endpoint }));
    }

    private static HttpResponseMessage BuildUserInfoResponse(
        string sub = UserId,
        string name = "User One",
        string email = "user.one@example.com") =>
        BuildRawResponse($$"""{"sub":"{{sub}}","name":"{{name}}","email":"{{email}}"}""");

    private static HttpResponseMessage BuildRawResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}
