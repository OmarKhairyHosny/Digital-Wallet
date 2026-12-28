using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Every request is traceable from start to finish (ADR 0017): structured JSON log entries,
/// one correlation ID per request in a response header and on its log entries, and request
/// logging that records the method, the route, the status, and the duration, never a body.
/// </summary>
/// <remarks>
/// The entries are captured by writing them with the app's own console formatter, so what
/// the test reads is what the console gets.
/// </remarks>
public sealed class RequestLoggingTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string CorrelationIdHeader = "X-Correlation-Id";
    private const string RequestCategory = "Wallet.Api.RequestLogging";

    [Fact]
    public async Task The_console_writes_JSON()
    {
        await using var app = Build(new CapturedLog());

        var options = app.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value;

        Assert.Equal(ConsoleFormatterNames.Json, options.FormatterName);
    }

    [Fact]
    public async Task Each_log_entry_is_one_JSON_object_with_named_fields()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var log = new CapturedLog();
        await using var app = await StartAsync(log, cancellationToken);
        using var client = ClientFor(app);

        using var response = await client.GetAsync("/v1/health", cancellationToken);

        Assert.NotEmpty(log.Entries);
        Assert.All(log.Entries, entry =>
        {
            using var json = JsonDocument.Parse(entry);
            Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
            Assert.True(json.RootElement.TryGetProperty("LogLevel", out _));
            Assert.True(json.RootElement.TryGetProperty("Category", out _));
            Assert.True(json.RootElement.TryGetProperty("Message", out _));
        });
    }

    [Fact]
    public async Task The_correlation_ID_in_the_response_header_is_on_the_log_entries_for_that_request()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var log = new CapturedLog();
        await using var app = await StartAsync(log, cancellationToken);
        using var client = ClientFor(app);

        using var response = await client.GetAsync("/v1/health", cancellationToken);

        var correlationId = Assert.Single(response.Headers.GetValues(CorrelationIdHeader));
        Assert.False(string.IsNullOrWhiteSpace(correlationId));
        var requestEntry = Assert.Single(await log.ParsedOnceRequestIsLoggedAsync(cancellationToken), IsRequestEntry);
        Assert.Equal(correlationId, TraceId(requestEntry));
    }

    [Fact]
    public async Task Two_requests_get_two_correlation_IDs()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(new CapturedLog(), cancellationToken);
        using var client = ClientFor(app);

        using var first = await client.GetAsync("/v1/health", cancellationToken);
        using var second = await client.GetAsync("/v1/health", cancellationToken);

        Assert.NotEqual(
            Assert.Single(first.Headers.GetValues(CorrelationIdHeader)),
            Assert.Single(second.Headers.GetValues(CorrelationIdHeader)));
    }

    [Fact]
    public async Task Request_logging_records_the_method_the_route_the_status_and_the_duration_and_no_body()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var log = new CapturedLog();
        await using var app = await StartAsync(log, cancellationToken);
        using var client = ClientFor(app);

        using var response = await client.GetAsync("/v1/health", cancellationToken);

        var requestEntry = Assert.Single(await log.ParsedOnceRequestIsLoggedAsync(cancellationToken), IsRequestEntry);
        var state = requestEntry.GetProperty("State");
        Assert.Equal("GET", state.GetProperty("Method").GetString());
        Assert.Equal("/v1/health", state.GetProperty("Route").GetString());
        Assert.Equal("200", state.GetProperty("StatusCode").ToString());
        Assert.True(double.TryParse(
            state.GetProperty("DurationMs").ToString(),
            System.Globalization.CultureInfo.InvariantCulture,
            out _));

        // Those fields and the message template, and nothing else: no body has a place to go.
        Assert.Equal(
            ["DurationMs", "Method", "Route", "StatusCode", "{OriginalFormat}"],
            state.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
    }

    private WebApplication Build(CapturedLog log)
    {
        var builder = WalletApi.CreateBuilder([$"--{WalletApi.PortSetting}=5098"]);
        // Inside the test process, on a free loopback port, so no fixed port can clash.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        TestKeysFolder.GiveTo(builder);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AccountsDatabase.AppConnectionSetting] = database.AppConnectionString,
        });
        builder.Services.AddSingleton<ILoggerProvider>(services => new CapturingProvider(
            services.GetServices<ConsoleFormatter>().Single(formatter => formatter.Name == ConsoleFormatterNames.Json),
            log));
        return WalletApi.Build(builder);
    }

    private async Task<WebApplication> StartAsync(CapturedLog log, CancellationToken cancellationToken)
    {
        var app = Build(log);
        await app.StartAsync(cancellationToken);
        return app;
    }

    private static HttpClient ClientFor(WebApplication app) =>
        new() { BaseAddress = new Uri(Assert.Single(app.Urls)) };

    private static string? Category(JsonElement entry) => entry.GetProperty("Category").GetString();

    private static bool IsRequestEntry(JsonElement entry) => Category(entry) == RequestCategory;

    private static string? TraceId(JsonElement entry) =>
        entry.TryGetProperty("Scopes", out var scopes)
            ? scopes.EnumerateArray()
                .Where(scope => scope.ValueKind == JsonValueKind.Object && scope.TryGetProperty("TraceId", out _))
                .Select(scope => scope.GetProperty("TraceId").GetString())
                .FirstOrDefault()
            : null;

    private sealed class CapturedLog
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public IReadOnlyCollection<string> Entries => _entries;

        public void Add(string entry) => _entries.Enqueue(entry);

        public List<JsonElement> Parsed() =>
            [.. _entries.Select(entry => JsonDocument.Parse(entry).RootElement.Clone())];

        /// <summary>
        /// The parsed entries, once the request entry is among them or 10 seconds have passed.
        /// RequestLogging writes that entry after the response is finished, so the client can
        /// hold the response before the entry exists.
        /// </summary>
        public async Task<List<JsonElement>> ParsedOnceRequestIsLoggedAsync(CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (!Parsed().Any(IsRequestEntry))
            {
                try
                {
                    await Task.Delay(10, timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }

            return Parsed();
        }
    }

    /// <summary>Writes each entry with the given console formatter into <see cref="CapturedLog"/>.</summary>
    private sealed class CapturingProvider(ConsoleFormatter formatter, CapturedLog log) : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(CapturingProvider provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => provider._scopes.Push(state);

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                provider.Write(new LogEntry<TState>(logLevel, category, eventId, state, exception, formatter));
            }
        }

        private void Write<TState>(in LogEntry<TState> entry)
        {
            using var writer = new StringWriter();
            formatter.Write(in entry, _scopes, writer);
            var text = writer.ToString().Trim();
            if (text.Length > 0)
            {
                log.Add(text);
            }
        }
    }
}
