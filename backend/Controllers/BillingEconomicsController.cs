using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RecruiterReply.Extensions;
using RecruiterReply.Services;

namespace RecruiterReply.Controllers;

/// <summary>
/// Owner-only aggregate revenue reconciliation (#655). Anyone else gets 404 so the endpoint is not
/// discoverable. Responses hold aggregates only, never customer or payment identifiers.
/// </summary>
[ApiController]
[Route("api/billing/economics")]
[Authorize]
public class BillingEconomicsController : ControllerBase
{
    private readonly ISubscriptionEconomicsService _economics;
    private readonly IBillingService _billing;
    private readonly ILogger<BillingEconomicsController> _logger;

    public BillingEconomicsController(ISubscriptionEconomicsService economics, IBillingService billing, ILogger<BillingEconomicsController> logger)
    {
        _economics = economics;
        _billing = billing;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int months = 6, CancellationToken ct = default)
    {
        if (!_economics.IsReportOwner(User.GetRequiredUserId())) return NotFound();
        var livemode = _billing.ConfiguredLivemode();
        if (livemode is null) return StatusCode(503, new { error = "Stripe mode is not configured." });
        Response.Headers.CacheControl = "no-store";
        return Ok(await _economics.GetDashboardAsync(livemode.Value, months, ct));
    }

    [HttpPost("backfill")]
    public async Task<IActionResult> Backfill(CancellationToken ct)
    {
        if (!_economics.IsReportOwner(User.GetRequiredUserId())) return NotFound();
        try
        {
            var result = await _billing.BackfillBillingLedgerAsync(ct);
            _logger.LogInformation("Stripe billing ledger backfill recorded {Subscriptions} subscription states, {Invoices} paid invoices, {Refunds} refunds",
                result.SubscriptionStates, result.PaidInvoices, result.Refunds);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(503, new { error = ex.Message });
        }
    }
}
