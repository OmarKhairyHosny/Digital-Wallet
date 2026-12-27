using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FundingSource.Simulator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Wallet.UnitTests.Simulator;

/// <summary>
/// <c>POST /requests</c> on the simulator, called over HTTP with the simulator hosted in
/// memory (ADR 0009, "One call shape"). Each test gets a fresh simulator.
/// </summary>
public sealed class FundingSourceRequestsTests : IAsyncLifetime
{
    private const string PortSetting = "FUNDING_SOURCE_SIMULATOR_PORT";
    private const string LongestReference = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-x";

    private WebApplication? _app;
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("The simulator has not started.");

    public async ValueTask InitializeAsync()
    {
        var builder = SimulatorHost.CreateBuilder([$"--{PortSetting}=5099"]);
        // Inside the test process, on a free loopback port, so no fixed port can clash.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = SimulatorHost.Build(builder);
        await _app.StartAsync(TestContext.Current.CancellationToken);
        _client = new HttpClient { BaseAddress = new Uri(Assert.Single(_app.Urls)) };
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    [Fact]
    public void The_requests_path_is_outside_the_wallets_prefix()
    {
        Assert.Equal("/requests", SimulatorHost.RequestsPath);
    }

    [Theory]
    [InlineData("top-up")]
    [InlineData("withdrawal")]
    public async Task A_first_request_is_approved_with_its_reference(string kind)
    {
        await AssertApprovedAsync(await SendAsync("abc-1", kind, 1000), "abc-1");
    }

    [Fact]
    public async Task The_same_request_again_gets_the_same_answer()
    {
        await AssertApprovedAsync(await SendAsync("abc-1", "top-up", 1000), "abc-1");
        await AssertApprovedAsync(await SendAsync("abc-1", "top-up", 1000), "abc-1");
        await AssertApprovedAsync(await SendAsync("abc-1", "top-up", 1000), "abc-1");
    }

    [Fact]
    public async Task Two_references_do_not_affect_each_other()
    {
        await AssertApprovedAsync(await SendAsync("first", "top-up", 1000), "first");
        await AssertApprovedAsync(await SendAsync("second", "withdrawal", 25), "second");
        await AssertApprovedAsync(await SendAsync("first", "top-up", 1000), "first");
        await AssertApprovedAsync(await SendAsync("second", "withdrawal", 25), "second");
    }

    [Fact]
    public async Task A_different_amount_for_a_known_reference_is_a_conflict_and_changes_nothing()
    {
        await AssertApprovedAsync(await SendAsync("abc-1", "top-up", 1000), "abc-1");

        await AssertProblemAsync(await SendAsync("abc-1", "top-up", 1001), HttpStatusCode.Conflict);

        await AssertApprovedAsync(await SendAsync("abc-1", "top-up", 1000), "abc-1");
    }

    [Fact]
    public async Task A_different_kind_for_a_known_reference_is_a_conflict_and_changes_nothing()
    {
        await AssertApprovedAsync(await SendAsync("abc-1", "top-up", 1000), "abc-1");

        await AssertProblemAsync(await SendAsync("abc-1", "withdrawal", 1000), HttpStatusCode.Conflict);

        await AssertApprovedAsync(await SendAsync("abc-1", "top-up", 1000), "abc-1");
    }

    [Theory]
    [InlineData("a")]
    [InlineData("Z9")]
    [InlineData("-")]
    [InlineData(LongestReference)]
    public async Task Every_allowed_reference_is_approved(string reference)
    {
        await AssertApprovedAsync(await SendAsync(reference, "top-up", 1), reference);
    }

    [Fact]
    public async Task The_largest_amount_is_approved()
    {
        using var response = await PostAsync("""{ "reference": "big", "kind": "withdrawal", "amount": 9223372036854775807 }""");

        await AssertApprovedAsync(response, "big");
    }

    [Theory]
    [InlineData("""{ "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": null, "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": 12, "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": "", "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-xy", "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc 1", "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc_1", "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc.1", "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abcé", "kind": "top-up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc١", "kind": "top-up", "amount": 100 }""")]
    public async Task A_broken_reference_is_a_bad_request(string body)
    {
        await AssertProblemAsync(await PostAsync(body), HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("""{ "reference": "abc-1", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": null, "amount": 100 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": 0, "amount": 100 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "Top-Up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top_up", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "TopUp", "amount": 100 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "transfer", "amount": 100 }""")]
    public async Task A_broken_kind_is_a_bad_request(string body)
    {
        await AssertProblemAsync(await PostAsync(body), HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up" }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": null }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": "100" }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": 0 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": -1 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": 1.5 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": 100.0 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": 1e2 }""")]
    [InlineData("""{ "reference": "abc-1", "kind": "top-up", "amount": 9223372036854775808 }""")]
    public async Task A_broken_amount_is_a_bad_request(string body)
    {
        await AssertProblemAsync(await PostAsync(body), HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""["abc-1", "top-up", 100]""")]
    [InlineData("""{ "reference": "abc-1", "reference": "abc-2", "kind": "top-up", "amount": 100 }""")]
    public async Task A_body_that_is_not_one_request_is_a_bad_request(string body)
    {
        await AssertProblemAsync(await PostAsync(body), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_bad_request_registers_nothing()
    {
        await AssertProblemAsync(
            await PostAsync("""{ "reference": "abc-1", "kind": "top-up", "amount": 0 }"""), HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await PostAsync("""{ "reference": "abc-1", "kind": "transfer", "amount": 100 }"""), HttpStatusCode.BadRequest);

        // Had either been registered, this would be a conflict.
        await AssertApprovedAsync(await SendAsync("abc-1", "withdrawal", 100), "abc-1");
    }

    [Fact]
    public async Task The_same_new_reference_sent_many_times_at_the_same_instant_is_approved_every_time()
    {
        const int Count = 64;
        // Every send waits here, then all are let go together.
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = Enumerable.Range(0, Count)
            .Select(async _ =>
            {
                await start.Task;
                return await SendAsync("same-instant", "top-up", 500);
            })
            .ToArray();

        start.SetResult();
        var responses = await Task.WhenAll(sends);

        try
        {
            foreach (var response in responses)
            {
                await AssertApprovedAsync(response, "same-instant");
            }
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task The_health_check_still_answers()
    {
        await SendAsync("abc-1", "top-up", 1000);

        using var response = await Client.GetAsync(SimulatorHost.HealthPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private Task<HttpResponseMessage> SendAsync(string reference, string kind, long amount) =>
        Client.PostAsJsonAsync(
            SimulatorHost.RequestsPath,
            new { reference, kind, amount },
            TestContext.Current.CancellationToken);

    private Task<HttpResponseMessage> PostAsync(string body) =>
        Client.PostAsync(
            SimulatorHost.RequestsPath,
            new StringContent(body, Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);

    private static async Task AssertApprovedAsync(HttpResponseMessage response, string reference)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

            using var body = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(
                ["answer", "reference"],
                body.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(reference, body.RootElement.GetProperty("reference").GetString());
            Assert.Equal("approved", body.RootElement.GetProperty("answer").GetString());
        }
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

            using var body = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal((int)status, body.RootElement.GetProperty("status").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("title").GetString()));
        }
    }
}
