using Ledger.Domain.Common;

namespace Ledger.Api;

/// <summary>Maps an expected domain <see cref="Error"/> to an RFC 7807 ProblemDetails response.</summary>
internal static class ApiResults
{
    public static IResult Problem(Error error)
    {
        var status = error.Code switch
        {
            "Account.NotFound" => StatusCodes.Status404NotFound,
            "Transaction.NotFound" => StatusCodes.Status404NotFound,
            "Transfer.IdempotencyConflict" => StatusCodes.Status409Conflict,
            "Transaction.NotPending" => StatusCodes.Status409Conflict,
            "Transfer.InsufficientFunds" => StatusCodes.Status422UnprocessableEntity,
            "Transfer.TreasuryNotAllowed" => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status400BadRequest,
        };

        return Results.Problem(
            detail: error.Message,
            statusCode: status,
            title: error.Code,
            extensions: new Dictionary<string, object?> { ["code"] = error.Code });
    }
}
