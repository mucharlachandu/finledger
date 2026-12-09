using System.Globalization;
using System.Text;
using FinLedger.Application;
using FinLedger.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinLedger.Api.Controllers;

[ApiController]
[Route("api/auth")]
[AllowAnonymous]
public sealed class AuthController(TokenService tokens) : ControllerBase
{
    /// <summary>Exchanges demo credentials for a JWT access token.</summary>
    [HttpPost("token")]
    [ProducesResponseType<TokenResponse>(200)]
    [ProducesResponseType(401)]
    public ActionResult<TokenResponse> Token(TokenRequest request) =>
        tokens.Issue(request) is { } token ? token : Problem(statusCode: 401, title: "Invalid username or password.");
}

[ApiController]
[Route("api/accounts")]
[Authorize]
public sealed class AccountsController(AccountService accounts) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<AccountDto>> List(CancellationToken ct) => accounts.ListAsync(ct);

    [HttpPost]
    [Authorize(Policies.CanWrite)]
    [ProducesResponseType<AccountDto>(201)]
    [ProducesResponseType<ValidationProblemDetails>(400)]
    public async Task<ActionResult<AccountDto>> Create(CreateAccountRequest request, CancellationToken ct)
    {
        var account = await accounts.CreateAsync(request, ct);
        return Created($"/api/accounts/{account.Id}", account);
    }
}

[ApiController]
[Route("api/invoices")]
[Authorize]
public sealed class InvoicesController(InvoiceService invoices, PaymentService payments) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<InvoiceSummaryDto>> Search([FromQuery] InvoiceQuery query, CancellationToken ct) =>
        invoices.SearchAsync(query, ct);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<InvoiceDetailDto>(200)]
    [ProducesResponseType(404)]
    public Task<InvoiceDetailDto> Get(Guid id, CancellationToken ct) => invoices.GetAsync(id, ct);

    [HttpPost]
    [Authorize(Policies.CanWrite)]
    [ProducesResponseType<InvoiceSummaryDto>(201)]
    [ProducesResponseType<ValidationProblemDetails>(400)]
    public async Task<ActionResult<InvoiceSummaryDto>> Create(CreateInvoiceRequest request, CancellationToken ct)
    {
        var invoice = await invoices.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = invoice.Id }, invoice);
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policies.CanWrite)]
    public Task<InvoiceSummaryDto> Cancel(Guid id, CancellationToken ct) => invoices.CancelAsync(id, ct);

    /// <summary>
    /// Records a payment. Send a unique Idempotency-Key header per payment; retrying with the same key
    /// returns the original payment (200) instead of creating a duplicate (201).
    /// </summary>
    [HttpPost("{id:guid}/payments")]
    [Authorize(Policies.CanWrite)]
    [ProducesResponseType<RecordPaymentResult>(201)]
    [ProducesResponseType<RecordPaymentResult>(200)]
    [ProducesResponseType(409)]
    public async Task<ActionResult<RecordPaymentResult>> RecordPayment(
        Guid id,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        RecordPaymentRequest request,
        CancellationToken ct)
    {
        var result = await payments.RecordAsync(id, idempotencyKey, request, ct);
        return result.Replayed ? Ok(result) : Created($"/api/invoices/{id}", result);
    }
}

[ApiController]
[Route("api")]
[Authorize]
public sealed class FinanceController(InvoiceService invoices, ReconciliationService reconciliation) : ControllerBase
{
    /// <summary>Previews the tiered processing fee for an invoice amount.</summary>
    [HttpGet("fees/quote")]
    public FeeQuote QuoteFee([FromQuery] decimal amount) => invoices.QuoteFee(amount);

    [HttpGet("dashboard")]
    public Task<DashboardDto> Dashboard(CancellationToken ct) => invoices.GetDashboardAsync(ct);

    /// <summary>Matches ledger payments in a date range against bank statement lines.</summary>
    [HttpPost("reconciliations")]
    public Task<ReconciliationReport> Reconcile(ReconcileRequest request, CancellationToken ct) =>
        reconciliation.ReconcileAsync(request, ct);

    /// <summary>Downloads ledger payments for a period as CSV (reference,amount,date), the same format the reconciliation screen accepts.</summary>
    [HttpGet("reconciliations/ledger.csv")]
    [Produces("text/csv")]
    public async Task<FileContentResult> ExportLedger([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        var lines = await reconciliation.ExportLedgerAsync(from, to, ct);
        var csv = new StringBuilder("reference,amount,date\n");
        foreach (var line in lines)
        {
            csv.Append(CsvField(line.Reference)).Append(',')
               .Append(line.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
               .Append(line.ValueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        }

        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv",
            $"ledger-{from.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{to.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.csv");
    }

    /// <summary>
    /// Quotes a field that contains a delimiter or quote, and prefixes values that a spreadsheet would
    /// run as a formula (OWASP CSV injection guidance).
    /// </summary>
    private static string CsvField(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@') value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\n") >= 0
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
    }
}

[ApiController]
[Route("api/admin/outbox")]
[Authorize(Policies.Admin)]
public sealed class OutboxController(OutboxAdminService outbox) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<OutboxMessageDto>> List([FromQuery] OutboxStatus? status, CancellationToken ct) =>
        outbox.ListAsync(status, ct);

    /// <summary>Re-queues a dead-lettered event after the underlying problem has been fixed.</summary>
    [HttpPost("{id:guid}/replay")]
    public Task<OutboxMessageDto> Replay(Guid id, CancellationToken ct) => outbox.ReplayAsync(id, ct);
}
