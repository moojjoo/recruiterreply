using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RecruiterReply.Controllers;
using RecruiterReply.Models;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;

namespace RecruiterReply.Tests.Controllers;

public class BillingEconomicsControllerTests
{
    private readonly Mock<ISubscriptionEconomicsService> _economics = new();
    private readonly Mock<IBillingService> _billing = new();
    private readonly Guid _userId = Guid.NewGuid();

    private BillingEconomicsController Sut()
    {
        var sut = new BillingEconomicsController(_economics.Object, _billing.Object, NullLogger<BillingEconomicsController>.Instance);
        sut.SetUser(_userId);
        return sut;
    }

    [Fact]
    public async Task NonOwnersGetNotFoundAndNoDataIsRead()
    {
        _economics.Setup(e => e.IsReportOwner(_userId)).Returns(false);

        Assert.IsType<NotFoundResult>(await Sut().Get());
        Assert.IsType<NotFoundResult>(await Sut().Backfill(CancellationToken.None));
        _economics.Verify(e => e.GetDashboardAsync(It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _billing.Verify(b => b.BackfillBillingLedgerAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OwnerGetsTheReportForTheConfiguredStripeMode()
    {
        var empty = new SubscriptionEconomicsReport(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), "test", null, null, null, [], null, []);
        _economics.Setup(e => e.IsReportOwner(_userId)).Returns(true);
        _billing.Setup(b => b.ConfiguredLivemode()).Returns(false);
        _economics.Setup(e => e.GetDashboardAsync(false, 6, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SubscriptionEconomicsDashboard("test", DateTimeOffset.UnixEpoch, null, empty, empty, [empty, empty]));

        var ok = Assert.IsType<OkObjectResult>(await Sut().Get());
        Assert.Equal("test", Assert.IsType<SubscriptionEconomicsDashboard>(ok.Value).Mode);
    }

    [Fact]
    public async Task UnknownStripeModeIsUnavailable()
    {
        _economics.Setup(e => e.IsReportOwner(_userId)).Returns(true);
        _billing.Setup(b => b.ConfiguredLivemode()).Returns((bool?)null);

        var result = Assert.IsType<ObjectResult>(await Sut().Get());
        Assert.Equal(503, result.StatusCode);
    }
}
