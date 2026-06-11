using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;

namespace Ledger.Api.E2ETests;

/// <summary>
/// Full-cycle end-to-end test over HTTP against the real API + PostgreSQL + RabbitMQ: create accounts,
/// fund one (202), wait until the funding posts, transfer (202), wait until it posts, verify balances, and
/// confirm reconciliation reports a balanced ledger.
/// </summary>
public sealed class LedgerE2ETests(E2EFixture fixture) : IClassFixture<E2EFixture>
{
    // Unique per run: the test container may be reused across runs, so keys must not collide.
    private readonly string _run = Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task Create_fund_transfer_and_reconcile_over_http()
    {
        await using var factory = new LedgerApiFactory(fixture);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", LedgerApiFactory.ApiKey);

        var source = await CreateAccountAsync(client, "CZK", $"e2e-source-{_run}");
        var dest = await CreateAccountAsync(client, "CZK", $"e2e-dest-{_run}");

        // Fund the source (Treasury -> User), then wait for the async posting.
        var funding = await MoveAsync(client, "/admin/fund",
            new { destinationAccountId = source, amountMinor = 1000L, currency = "CZK" }, $"fund-{_run}");
        await WaitForPostedAsync(client, funding);

        // Transfer User -> User, then wait for the async posting.
        var transfer = await MoveAsync(client, "/transfers",
            new { sourceAccountId = source, destinationAccountId = dest, amountMinor = 400L, currency = "CZK" }, $"transfer-{_run}");
        await WaitForPostedAsync(client, transfer);

        (await BalanceAsync(client, source)).Should().Be(600);
        (await BalanceAsync(client, dest)).Should().Be(400);

        var report = await client.PostAsync("/admin/reconcile", content: null);
        report.StatusCode.Should().Be(HttpStatusCode.OK);
        (await report.Content.ReadFromJsonAsync<ReconcileResponse>())!.IsBalanced.Should().BeTrue();
    }

    [Fact]
    public async Task Mutating_endpoints_require_the_api_key()
    {
        await using var factory = new LedgerApiFactory(fixture);
        using var client = factory.CreateClient(); // no X-Api-Key header

        var response = await client.PostAsJsonAsync("/accounts", new { currency = "CZK", name = "no-key" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Reusing_an_idempotency_key_replays_and_a_different_payload_conflicts()
    {
        await using var factory = new LedgerApiFactory(fixture);
        using var client = AuthedClient(factory);

        var source = await CreateAccountAsync(client, "CZK", $"idem-src-{_run}");
        var dest = await CreateAccountAsync(client, "CZK", $"idem-dst-{_run}");
        await WaitForPostedAsync(client, await MoveAsync(client, "/admin/fund",
            new { destinationAccountId = source, amountMinor = 100L, currency = "CZK" }, $"idem-fund-{_run}"));

        var key = $"idem-key-{_run}";
        var payload = new { sourceAccountId = source, destinationAccountId = dest, amountMinor = 10L, currency = "CZK" };

        var first = await PostRawAsync(client, "/transfers", payload, key);
        var replay = await PostRawAsync(client, "/transfers", payload, key);
        first.StatusCode.Should().Be(HttpStatusCode.Accepted);
        replay.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var firstId = (await first.Content.ReadFromJsonAsync<MovementResponse>())!.TransactionId;
        (await replay.Content.ReadFromJsonAsync<MovementResponse>())!.TransactionId.Should().Be(firstId);

        // Same key, different amount -> 409.
        var conflict = await PostRawAsync(client, "/transfers",
            new { sourceAccountId = source, destinationAccountId = dest, amountMinor = 20L, currency = "CZK" }, key);
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_transfer_without_funds_ends_failed()
    {
        await using var factory = new LedgerApiFactory(fixture);
        using var client = AuthedClient(factory);

        var source = await CreateAccountAsync(client, "CZK", $"poor-src-{_run}"); // never funded
        var dest = await CreateAccountAsync(client, "CZK", $"poor-dst-{_run}");

        var transfer = await MoveAsync(client, "/transfers",
            new { sourceAccountId = source, destinationAccountId = dest, amountMinor = 10L, currency = "CZK" }, $"poor-{_run}");

        await WaitForStatusAsync(client, transfer, "Failed");
        (await BalanceAsync(client, dest)).Should().Be(0);
    }

    [Fact]
    public async Task Invalid_requests_return_problem_details_400()
    {
        await using var factory = new LedgerApiFactory(fixture);
        using var client = AuthedClient(factory);

        var source = await CreateAccountAsync(client, "CZK", $"bad-src-{_run}");
        var dest = await CreateAccountAsync(client, "CZK", $"bad-dst-{_run}");

        var nonPositive = await PostRawAsync(client, "/transfers",
            new { sourceAccountId = source, destinationAccountId = dest, amountMinor = 0L, currency = "CZK" }, $"bad-amt-{_run}");
        nonPositive.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        nonPositive.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        var badCurrency = await PostRawAsync(client, "/transfers",
            new { sourceAccountId = source, destinationAccountId = dest, amountMinor = 10L, currency = "X" }, $"bad-cur-{_run}");
        badCurrency.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Unknown_account_and_transfer_return_404()
    {
        await using var factory = new LedgerApiFactory(fixture);
        using var client = AuthedClient(factory);

        (await client.GetAsync($"/accounts/{Guid.NewGuid()}/balance")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/transfers/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // --- helpers ---------------------------------------------------------------

    private static HttpClient AuthedClient(LedgerApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", LedgerApiFactory.ApiKey);
        return client;
    }

    private static async Task<HttpResponseMessage> PostRawAsync(HttpClient client, string url, object body, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private static async Task WaitForStatusAsync(HttpClient client, Guid transactionId, string expected)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            var status = await client.GetFromJsonAsync<StatusResponse>($"/transfers/{transactionId}");
            if (status!.Status == expected)
                return;
            await Task.Delay(250);
        }

        Assert.Fail($"Transaction {transactionId} did not reach {expected} within the timeout.");
    }

    private static async Task<Guid> CreateAccountAsync(HttpClient client, string currency, string name)
    {
        var response = await client.PostAsJsonAsync("/accounts", new { currency, name });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var account = await response.Content.ReadFromJsonAsync<AccountResponse>();
        return account!.Id;
    }

    private static async Task<Guid> MoveAsync(HttpClient client, string url, object body, string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted); // 202: recorded Pending, posts asynchronously
        var movement = await response.Content.ReadFromJsonAsync<MovementResponse>();
        return movement!.TransactionId;
    }

    private static async Task WaitForPostedAsync(HttpClient client, Guid transactionId)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            var status = await client.GetFromJsonAsync<StatusResponse>($"/transfers/{transactionId}");
            if (status!.Status == "Posted")
                return;
            status.Status.Should().NotBe("Failed", "the transfer should post, not fail");
            await Task.Delay(250);
        }

        Assert.Fail($"Transaction {transactionId} did not reach Posted within the timeout.");
    }

    private static async Task<long> BalanceAsync(HttpClient client, Guid accountId)
    {
        var balance = await client.GetFromJsonAsync<BalanceResponse>($"/accounts/{accountId}/balance");
        return balance!.BalanceMinor;
    }

    private sealed record AccountResponse(Guid Id, string Currency, string Name);
    private sealed record MovementResponse(Guid TransactionId, string Status, bool Replayed);
    private sealed record StatusResponse(Guid TransactionId, string Status);
    private sealed record BalanceResponse(Guid AccountId, string Currency, long BalanceMinor);
    private sealed record ReconcileResponse(bool IsBalanced);
}
