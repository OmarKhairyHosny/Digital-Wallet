using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Wallet.Accounts;
using Xunit.Sdk;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// A sensitive value prints as <c>[redacted]</c> everywhere, and only <see cref="SensitiveValue.Reveal"/>
/// gives the real value back (ADR 0017, story 43).
/// </summary>
public sealed class SensitiveValueTests
{
    private const string Marker = "marker-7f3c9a1e-do-not-print";
    private const string Redacted = "[redacted]";

    [Fact]
    public void The_redacted_text_is_the_one_the_ADR_names()
    {
        Assert.Equal(Redacted, SensitiveValue.Redacted);
    }

    [Fact]
    public void Converting_to_text_gives_redacted()
    {
        var secret = new SensitiveValue(Marker);

        Assert.Equal(Redacted, secret.ToString());
        Assert.Equal(Redacted, Convert.ToString(secret, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Redacted, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}", secret));
    }

    [Fact]
    public void String_interpolation_gives_redacted()
    {
        var secret = new SensitiveValue(Marker);

        Assert.Equal($"password={Redacted}", $"password={secret}");
        Assert.Equal($"password={Redacted}", $"password={secret:G}");
    }

    [Fact]
    public void Reveal_returns_the_original_value_unchanged()
    {
        const string original = "  Pa$$wörd \t\u00e9\u0301 ";

        Assert.Equal(original, new SensitiveValue(original).Reveal());
        Assert.Equal(string.Empty, new SensitiveValue(string.Empty).Reveal());
    }

    [Fact]
    public void A_missing_value_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => new SensitiveValue(null!));
    }

    [Fact]
    public void There_is_no_conversion_to_text()
    {
        var conversions = typeof(SensitiveValue)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name is "op_Implicit" or "op_Explicit");

        Assert.Empty(conversions);
    }

    [Fact]
    public void Logging_through_the_JSON_console_logger_shows_redacted_in_the_message_and_the_field()
    {
        var secret = new SensitiveValue(Marker);
        var output = new StringWriter();

        using (var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(new JsonConsoleCapture(output))))
        {
            var logger = loggerFactory.CreateLogger("Wallet.Accounts");
            logger.LogWarning("Signing in with {Password}", secret);
        }

        var written = output.ToString();
        Assert.DoesNotContain(Marker, written, StringComparison.Ordinal);

        using var entry = JsonDocument.Parse(written);
        Assert.Equal($"Signing in with {Redacted}", entry.RootElement.GetProperty("Message").GetString());
        Assert.Equal(Redacted, entry.RootElement.GetProperty("State").GetProperty("Password").GetString());
    }

    [Fact]
    public void Serialising_the_value_with_System_Text_Json_does_not_reveal_it()
    {
        var json = JsonSerializer.Serialize(new SensitiveValue(Marker));

        Assert.DoesNotContain(Marker, json, StringComparison.Ordinal);
        Assert.Equal($"\"{Redacted}\"", json);
    }

    [Fact]
    public void Serialising_an_object_that_holds_the_value_does_not_reveal_it()
    {
        var json = JsonSerializer.Serialize(new SignInAttempt("holder-1", new SensitiveValue(Marker)));

        Assert.DoesNotContain(Marker, json, StringComparison.Ordinal);
        Assert.Contains($"\"Password\":\"{Redacted}\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_a_value_from_JSON_gives_the_real_value_and_still_prints_redacted()
    {
        var secret = JsonSerializer.Deserialize<SensitiveValue>($"\"{Marker}\"");

        Assert.NotNull(secret);
        Assert.Equal(Marker, secret.Reveal());
        Assert.Equal(Redacted, secret.ToString());
        Assert.Equal($"\"{Redacted}\"", JsonSerializer.Serialize(secret));
    }

    [Fact]
    public void Reading_an_object_that_holds_the_value_gives_the_real_value()
    {
        var attempt = JsonSerializer.Deserialize<SignInAttempt>(
            $$"""{"HolderId":"holder-1","Password":"{{Marker}}"}""");

        Assert.NotNull(attempt);
        Assert.Equal(Marker, attempt.Password.Reveal());
    }

    [Theory]
    [InlineData("73519")]
    [InlineData("true")]
    [InlineData("[\"73519\"]")]
    [InlineData("{\"value\":\"73519\"}")]
    public void Reading_JSON_that_is_not_text_is_refused_without_revealing_it(string json)
    {
        var error = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SensitiveValue>(json));

        Assert.DoesNotContain("73519", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_debugger_shows_redacted()
    {
        var display = typeof(SensitiveValue).GetCustomAttribute<DebuggerDisplayAttribute>();

        Assert.NotNull(display);
        Assert.Equal(Redacted, display.Value);
    }

    [Fact]
    public void The_debugger_does_not_list_the_value_when_expanded()
    {
        var fields = typeof(SensitiveValue).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Assert.NotEmpty(fields);
        Assert.All(fields, field => Assert.Equal(
            DebuggerBrowsableState.Never,
            field.GetCustomAttribute<DebuggerBrowsableAttribute>()?.State));
        Assert.Empty(typeof(SensitiveValue).GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public));
    }

    [Fact]
    public void A_failed_assert_does_not_reveal_the_value()
    {
        var error = Assert.ThrowsAny<XunitException>(
            () => Assert.Equal(new SensitiveValue(Marker), new SensitiveValue("other-" + Marker)));

        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
        Assert.Contains(Redacted, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_assert_on_an_object_that_holds_the_value_does_not_reveal_it()
    {
        var error = Assert.ThrowsAny<XunitException>(
            () => Assert.Null(new SignInAttempt("holder-1", new SensitiveValue(Marker))));

        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
    }

    private sealed record SignInAttempt(string HolderId, SensitiveValue Password);

    /// <summary>
    /// Sends every log entry through the JSON console formatter the wallet uses
    /// (<c>AddJsonConsole</c>), into a writer instead of the console, so the test reads
    /// exactly what the console would show without racing other tests for it.
    /// </summary>
    private sealed class JsonConsoleCapture : ILoggerProvider, ILogger
    {
        private readonly ServiceProvider services;
        private readonly ConsoleFormatter formatter;
        private readonly TextWriter output;

        public JsonConsoleCapture(TextWriter output)
        {
            this.output = output;
            services = new ServiceCollection()
                .AddLogging(builder => builder.AddJsonConsole(options => options.IncludeScopes = true))
                .BuildServiceProvider();
            formatter = services.GetServices<ConsoleFormatter>()
                .Single(candidate => candidate.Name == ConsoleFormatterNames.Json);
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var entry = new LogEntry<TState>(logLevel, "Wallet.Accounts", eventId, state, exception, formatter);
            this.formatter.Write(in entry, new LoggerExternalScopeProvider(), output);
        }

        public void Dispose() => services.Dispose();
    }
}
