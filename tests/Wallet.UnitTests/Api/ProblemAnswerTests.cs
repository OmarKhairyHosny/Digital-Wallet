using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// Every Rejection and Failure has one shape (ADRs 0012, 0017): problem-details format with
/// the request's correlation ID in <c>correlationId</c>, the same value as the response
/// header. Only a Rejection carries a <c>code</c>. The endpoints used here exist only in
/// this test.
/// </summary>
public sealed class ProblemAnswerTests
{
    private const string ProblemJson = "application/problem+json";
    private const string ThrowsPath = "/v1/test-only/throws";
    private const string HolderPath = "/v1/test-only/holder";
    private const string OperatorPath = "/v1/test-only/operator";
    private const string ExceptionMarker = "marker-of-the-exception-3f9c";

    public static TheoryData<string> Codes => new(RejectionCode.All.Order(StringComparer.Ordinal));

    [Fact]
    public void The_codes_of_this_milestone_are_defined()
    {
        Assert.Equal(
            ["current-credentials-invalid", "display-name-invalid", "password-invalid", "username-invalid", "username-taken"],
            RejectionCode.All.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Codes))]
    public async Task A_Rejection_answers_422_with_its_code_and_the_correlation_ID(string code)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartWithTestEndpointsAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.GetAsync($"/v1/test-only/rejection/{code}", cancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        using var body = await ReadBodyAsync(response, cancellationToken);
        Assert.Equal(422, body.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        Assert.Equal(CorrelationIdHeader(response), body.RootElement.GetProperty("correlationId").GetString());
    }

    [Fact]
    public void A_Rejection_is_only_ever_for_a_defined_code()
    {
        Assert.Throws<ArgumentException>(() => Rejection.Answer("no-such-code"));
    }

    [Fact]
    public async Task An_unexpected_error_answers_500_as_a_Failure_that_reveals_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartWithTestEndpointsAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.GetAsync(ThrowsPath, cancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.DoesNotContain(ExceptionMarker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(InvalidOperationException), text, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(StartWithTestEndpointsAsync), text, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(text);
        Assert.False(body.RootElement.TryGetProperty("code", out _));
        Assert.False(body.RootElement.TryGetProperty("detail", out _));
        Assert.Equal(CorrelationIdHeader(response), body.RootElement.GetProperty("correlationId").GetString());
    }

    [Theory]
    [InlineData(HolderPath, null, HttpStatusCode.Unauthorized)]
    [InlineData(HolderPath, AccountKindClaim.Operator, HttpStatusCode.Forbidden)]
    [InlineData(OperatorPath, null, HttpStatusCode.Unauthorized)]
    [InlineData(OperatorPath, AccountKindClaim.Holder, HttpStatusCode.Forbidden)]
    public async Task A_refusal_by_an_area_carries_the_correlation_ID_and_no_code(
        string path, string? accountKind, HttpStatusCode expected)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartWithTestEndpointsAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.SendAsync(TestSignIn.Get(path, accountKind), cancellationToken);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        using var body = await ReadBodyAsync(response, cancellationToken);
        Assert.False(body.RootElement.TryGetProperty("code", out _));
        Assert.Equal(CorrelationIdHeader(response), body.RootElement.GetProperty("correlationId").GetString());
    }

    private static string CorrelationIdHeader(HttpResponseMessage response)
    {
        var value = Assert.Single(response.Headers.GetValues("X-Correlation-Id"));
        Assert.False(string.IsNullOrWhiteSpace(value));
        return value;
    }

    private static async Task<JsonDocument> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

    private static async Task<WebApplication> StartWithTestEndpointsAsync(CancellationToken cancellationToken)
    {
        var builder = TestWallet.CreateBuilder();
        TestSignIn.AddTo(builder.Services);

        var app = WalletApi.Build(builder);
        var v1 = app.MapGroup(WalletApi.PathBase);
        v1.MapGet("/test-only/rejection/{code}", (string code) => Rejection.Answer(code)).MarkOutsideTheAreas();
        v1.MapGet("/test-only/throws", IResult () => throw new InvalidOperationException(ExceptionMarker))
            .MarkOutsideTheAreas();
        v1.MapHolderArea().MapGet("/test-only/holder", () => Results.Text("holder"));
        v1.MapOperatorArea().MapGet("/test-only/operator", () => Results.Text("operator"));
        await app.StartAsync(cancellationToken);
        return app;
    }
}
