using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FinLedger.Api;
using FinLedger.Application;
using FinLedger.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FinLedger.IntegrationTests;

public class FinLedgerFactory : WebApplicationFactory<Program>
{
    /// <summary>The suite signs in many times; individual tests lower this to exercise the limiter.</summary>
    protected virtual int SignInPermitLimit => 1_000;

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"finledger-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development"); // demo users + signing key from appsettings.Development.json
        builder.UseSetting("ConnectionStrings:FinLedger", $"Data Source={_dbPath};Pooling=False");
        builder.UseSetting("SeedDemoData", "false");
        builder.UseSetting("Outbox:Enabled", "false");
        builder.UseSetting("RateLimiting:SignInPermitLimit", SignInPermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { File.Delete(_dbPath); } catch (IOException) { /* best effort */ }
    }
}

public class ApiTests(FinLedgerFactory factory) : IClassFixture<FinLedgerFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private async Task<HttpClient> ClientAsAsync(string user)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/token", new TokenRequest(user, $"{user}-demo"));
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    private static async Task<InvoiceSummaryDto> CreateInvoiceAsync(HttpClient client, decimal amount = 1_000)
    {
        var account = await (await client.PostAsJsonAsync("/api/accounts",
            new CreateAccountRequest("Integration Co", "ap@integration.example", "USD")))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<AccountDto>(Json);

        var response = await client.PostAsJsonAsync("/api/invoices",
            new CreateInvoiceRequest(account!.Id, amount, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30))));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InvoiceSummaryDto>(Json))!;
    }

    private static Task<HttpResponseMessage> PayAsync(HttpClient client, Guid invoiceId, decimal amount, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/invoices/{invoiceId}/payments")
        {
            Content = JsonContent.Create(new RecordPaymentRequest(amount, null)),
        };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    [Fact]
    public async Task Requests_without_a_token_are_rejected()
    {
        var response = await factory.CreateClient().GetAsync("/api/invoices");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_returns_401()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/token", new TokenRequest("admin", "nope"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Viewer_can_read_but_cannot_write()
    {
        var viewer = await ClientAsAsync("viewer");

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/invoices")).StatusCode);
        var write = await viewer.PostAsJsonAsync("/api/accounts", new CreateAccountRequest("X", "x@x.example", "USD"));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task Operator_cannot_reach_admin_endpoints()
    {
        var op = await ClientAsAsync("operator");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync("/api/admin/outbox")).StatusCode);
    }

    [Fact]
    public async Task Invoice_includes_the_tiered_fee()
    {
        var invoice = await CreateInvoiceAsync(await ClientAsAsync("operator"), amount: 20_000);

        Assert.Equal(400, invoice.Fee);
        Assert.Equal(20_400, invoice.Total);
        Assert.StartsWith("INV-", invoice.Number);
    }

    [Fact]
    public async Task Payment_is_idempotent_over_http()
    {
        var client = await ClientAsAsync("operator");
        var invoice = await CreateInvoiceAsync(client);
        var key = Guid.NewGuid().ToString();

        var first = await PayAsync(client, invoice.Id, 300, key);
        var retry = await PayAsync(client, invoice.Id, 300, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var a = await first.Content.ReadFromJsonAsync<RecordPaymentResult>(Json);
        var b = await retry.Content.ReadFromJsonAsync<RecordPaymentResult>(Json);
        Assert.Equal(a!.Payment.Id, b!.Payment.Id);
        Assert.True(b.Replayed);

        var detail = await client.GetFromJsonAsync<InvoiceDetailDto>($"/api/invoices/{invoice.Id}", Json);
        Assert.Single(detail!.Payments);
        Assert.Equal(300, detail.Invoice.AmountPaid);
    }

    [Fact]
    public async Task Missing_idempotency_key_and_bad_amount_return_validation_problem()
    {
        var client = await ClientAsAsync("operator");
        var invoice = await CreateInvoiceAsync(client);

        var response = await PayAsync(client, invoice.Id, -5, key: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json);
        Assert.Contains("Idempotency-Key", problem!.Errors.Keys);
        Assert.Contains("amount", problem.Errors.Keys);
    }

    [Fact]
    public async Task Overpayment_returns_409_conflict()
    {
        var client = await ClientAsAsync("operator");
        var invoice = await CreateInvoiceAsync(client);

        var response = await PayAsync(client, invoice.Id, invoice.Total + 1, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Json);
        Assert.Contains("exceeds the outstanding balance", problem!.Detail);
    }

    [Fact]
    public async Task Unknown_invoice_returns_404_problem_details()
    {
        var client = await ClientAsAsync("viewer");
        var response = await client.GetAsync($"/api/invoices/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Reconciliation_flags_breaks_against_recorded_payments()
    {
        var client = await ClientAsAsync("operator");
        var invoice = await CreateInvoiceAsync(client);
        var paid = await (await PayAsync(client, invoice.Id, 250, Guid.NewGuid().ToString()))
            .Content.ReadFromJsonAsync<RecordPaymentResult>(Json);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var response = await client.PostAsJsonAsync("/api/reconciliations", new ReconcileRequest(today, today,
        [
            new StatementLine(paid!.Payment.Reference, 249.50m, today),
            new StatementLine("UNKNOWN-REF", 10, today),
        ]), Json);

        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var outcomes = doc.RootElement.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("reference").GetString()!, i => i.GetProperty("outcome").GetString());
        Assert.Equal("AmountMismatch", outcomes[paid.Payment.Reference]);
        Assert.Equal("MissingInLedger", outcomes["UNKNOWN-REF"]);
    }

    [Fact]
    public async Task Health_endpoint_is_public()
    {
        var response = await factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

public sealed class StrictSignInFactory : FinLedgerFactory
{
    protected override int SignInPermitLimit => 2;
}

public class SignInRateLimitTests(StrictSignInFactory factory) : IClassFixture<StrictSignInFactory>
{
    [Fact]
    public async Task Repeated_sign_in_attempts_are_throttled_with_retry_after()
    {
        var client = factory.CreateClient();
        var wrong = new TokenRequest("admin", "guess");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/token", wrong)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/token", wrong)).StatusCode);

        // Even the right password is refused once the window's attempts are used up.
        var throttled = await client.PostAsJsonAsync("/api/auth/token", new TokenRequest("admin", "admin-demo"));

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.NotNull(throttled.Headers.RetryAfter?.Delta);
        Assert.Equal("application/problem+json", throttled.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Other_endpoints_are_not_limited_by_the_sign_in_policy()
    {
        var client = factory.CreateClient();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }
}
