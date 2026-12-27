using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wallet.Accounts;

/// <summary>
/// A password, session token, authenticator code, authenticator secret or recovery code,
/// wrapped so that anything that prints it shows <c>[redacted]</c> (ADR 0017). Logging one
/// by accident is harmless.
/// </summary>
/// <remarks>
/// The real value comes out only through <see cref="Reveal"/>, so every place that reads it
/// is easy to find in review. There is no conversion to text.
/// </remarks>
[DebuggerDisplay(Redacted)]
[JsonConverter(typeof(SensitiveValueJsonConverter))]
public sealed class SensitiveValue
{
    /// <summary>The text shown wherever a sensitive value is printed (ADR 0017).</summary>
    public const string Redacted = "[redacted]";

    private readonly string value;

    public SensitiveValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        this.value = value;
    }

    /// <summary>The real value, unchanged. The only way to read it.</summary>
    public string Reveal() => value;

    /// <summary>Always <c>[redacted]</c>, never the real value.</summary>
    public override string ToString() => Redacted;

    /// <summary>
    /// Writes <c>[redacted]</c> in place of the value. Reading one back is refused, since the
    /// real value was never written.
    /// </summary>
    private sealed class SensitiveValueJsonConverter : JsonConverter<SensitiveValue>
    {
        public override SensitiveValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new JsonException("A sensitive value is written as [redacted] and cannot be read back.");

        public override void Write(Utf8JsonWriter writer, SensitiveValue value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Redacted);
    }
}
