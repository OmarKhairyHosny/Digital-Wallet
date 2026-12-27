using System.Text.Json;

namespace FundingSource.Simulator;

/// <summary>
/// <c>POST /requests</c>: one Funding Source request in, its answer out (ADR 0009). It
/// reads the JSON itself, so every broken rule is a 400 that registers nothing.
/// </summary>
internal static class RequestsEndpoint
{
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowDuplicateProperties = false };

    public static async Task<IResult> AnswerAsync(
        HttpRequest httpRequest, FundingSourceSimulator simulator, CancellationToken cancellationToken)
    {
        FundingSourceRequest? request;
        try
        {
            using var body = await JsonDocument.ParseAsync(httpRequest.Body, ReadOptions, cancellationToken);
            request = Read(body.RootElement, out var problem);
            if (request is null)
            {
                return Results.Problem(title: problem, statusCode: StatusCodes.Status400BadRequest);
            }
        }
        catch (JsonException)
        {
            return Results.Problem(title: "The body is not JSON.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!simulator.TryAnswer(request, out var answer))
        {
            return Results.Problem(
                title: "This reference is already registered with a different kind or amount.",
                statusCode: StatusCodes.Status409Conflict);
        }

        return Results.Ok(new Reply(request.Reference, Name(answer)));
    }

    private static FundingSourceRequest? Read(JsonElement body, out string problem)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            problem = "The body must be a JSON object.";
            return null;
        }

        if (!body.TryGetProperty("reference", out var referenceElement)
            || referenceElement.ValueKind != JsonValueKind.String
            || referenceElement.GetString() is not { } reference
            || !FundingSourceRequest.IsValidReference(reference))
        {
            problem = "'reference' must be text of 1 to 64 characters: A-Z, a-z, 0-9 and '-'.";
            return null;
        }

        if (!body.TryGetProperty("kind", out var kindElement)
            || kindElement.ValueKind != JsonValueKind.String
            || ParseKind(kindElement.GetString()) is not { } kind)
        {
            problem = "'kind' must be \"top-up\" or \"withdrawal\".";
            return null;
        }

        if (!body.TryGetProperty("amount", out var amountElement)
            || amountElement.ValueKind != JsonValueKind.Number
            || !amountElement.GetRawText().All(char.IsAsciiDigit)
            || !amountElement.TryGetInt64(out var amount)
            || !FundingSourceRequest.IsValidAmount(amount))
        {
            problem = "'amount' must be whole Halalas as an integer from 1 to 9223372036854775807.";
            return null;
        }

        problem = string.Empty;
        return new FundingSourceRequest(reference, kind, amount);
    }

    private static FundingSourceRequestKind? ParseKind(string? kind) => kind switch
    {
        "top-up" => FundingSourceRequestKind.TopUp,
        "withdrawal" => FundingSourceRequestKind.Withdrawal,
        _ => null,
    };

    private static string Name(FundingSourceAnswer answer) => answer switch
    {
        FundingSourceAnswer.Approved => "approved",
        FundingSourceAnswer.Refused => "refused",
        FundingSourceAnswer.NoAnswerYet => "no-answer-yet",
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "Not a Funding Source answer."),
    };

    private sealed record Reply(string Reference, string Answer);
}
