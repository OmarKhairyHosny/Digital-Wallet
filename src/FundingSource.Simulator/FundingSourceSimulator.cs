using System.Collections.Concurrent;

namespace FundingSource.Simulator;

/// <summary>
/// The simulated Funding Source's logic (ADR 0009), usable with or without HTTP. One
/// instance serves the whole app, so it is safe when requests arrive at the same instant.
/// Everything is kept in memory: after a restart it knows no reference.
/// </summary>
public sealed class FundingSourceSimulator
{
    private readonly ConcurrentDictionary<string, Registered> _registered = new(StringComparer.Ordinal);

    /// <summary>
    /// Answers a request. The first request for a reference registers it and is approved,
    /// the default behaviour; the same request again gets the same answer and changes
    /// nothing. Returns <see langword="false"/>, and changes nothing, when the reference is
    /// already registered with a different kind or amount.
    /// </summary>
    public bool TryAnswer(FundingSourceRequest request, out FundingSourceAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(request);

        var asked = new Registered(request.Kind, request.Amount, FundingSourceAnswer.Approved);
        var registered = _registered.GetOrAdd(request.Reference, asked);

        if (registered.Kind != request.Kind || registered.Amount != request.Amount)
        {
            answer = default;
            return false;
        }

        answer = registered.Answer;
        return true;
    }

    private sealed record Registered(FundingSourceRequestKind Kind, long Amount, FundingSourceAnswer Answer);
}
