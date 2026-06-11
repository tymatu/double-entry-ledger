using Ledger.Application.Accounts;
using Ledger.Application.Reconciliation;
using Ledger.Application.Transfers;
using Ledger.Domain.Common;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api;

internal static class LedgerEndpoints
{
    public static void MapLedgerEndpoints(this WebApplication app)
    {
        // --- Accounts ---------------------------------------------------------

        app.MapPost("/accounts", async (
            CreateAccountRequest request, CreateAccountHandler handler, CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(new CreateAccountCommand(request.Currency, request.Name), ct);
            return result.IsSuccess
                ? Results.Created($"/accounts/{result.Value.Id}", result.Value)
                : ApiResults.Problem(result.Error);
        })
        .RequireApiKey()
        .WithName("CreateAccount");

        app.MapGet("/accounts", async (
            int? limit, int? offset, ListAccountsHandler handler, CancellationToken ct) =>
            Results.Ok(await handler.HandleAsync(limit, offset, ct)))
        .WithName("ListAccounts");

        app.MapGet("/accounts/{id:guid}", async (Guid id, GetAccountHandler handler, CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(id, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ApiResults.Problem(result.Error);
        })
        .WithName("GetAccount");

        app.MapGet("/accounts/{id:guid}/balance", async (
            Guid id, GetAccountBalanceHandler handler, CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(id, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ApiResults.Problem(result.Error);
        })
        .WithName("GetAccountBalance");

        app.MapGet("/accounts/{id:guid}/entries", async (
            Guid id, int? limit, int? offset, GetAccountEntriesHandler handler, CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(id, limit, offset, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ApiResults.Problem(result.Error);
        })
        .WithName("GetAccountEntries");

        // --- Money movement ---------------------------------------------------

        app.MapPost("/transfers", async (
            TransferRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            TransferHandler handler,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                return ApiResults.Problem(DomainErrors.Transfer.IdempotencyKeyRequired);

            var result = await handler.HandleAsync(
                new TransferCommand(
                    request.SourceAccountId, request.DestinationAccountId,
                    request.AmountMinor, request.Currency, idempotencyKey),
                ct);

            return ToMovementResult(result);
        })
        .RequireApiKey()
        .WithName("CreateTransfer");

        app.MapGet("/transfers/{id:guid}", async (
            Guid id, GetTransferStatusHandler handler, CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(id, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ApiResults.Problem(result.Error);
        })
        .WithName("GetTransferStatus");

        app.MapPost("/admin/fund", async (
            FundRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            FundAccountHandler handler,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                return ApiResults.Problem(DomainErrors.Transfer.IdempotencyKeyRequired);

            var result = await handler.HandleAsync(
                new FundAccountCommand(
                    request.DestinationAccountId, request.AmountMinor, request.Currency, idempotencyKey),
                ct);

            return ToMovementResult(result);
        })
        .RequireApiKey()
        .WithName("FundAccount");

        app.MapPost("/admin/reconcile", async (ReconcileHandler handler, CancellationToken ct) =>
        {
            var report = await handler.HandleAsync(ct);
            return Results.Ok(report);
        })
        .RequireApiKey()
        .WithName("Reconcile");
    }

    private static IResult ToMovementResult(Result<MovementOutcome> result)
    {
        if (result.IsFailure)
            return ApiResults.Problem(result.Error);

        var outcome = result.Value;
        var response = new MovementResponse(outcome.TransactionId, outcome.Status.ToString(), outcome.Replayed);

        // Recorded as Pending, posted asynchronously: 202 with the location to poll for status.
        return Results.Accepted($"/transfers/{outcome.TransactionId}", response);
    }
}
