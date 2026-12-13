using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Extensions;
using RecruiterReply.Models;
using RecruiterReply.Repositories;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;

namespace RecruiterReply.Tests.Services;

public class CareerAgentAccessServiceTests
{
    private static CareerAgentAccessService Create(RecruiterReplyDbContext db, bool enabled, string pilotUserIds = "") =>
        new(Options.Create(new CareerAgentOptions { Enabled = enabled, PilotUserIds = pilotUserIds }), new UserRepository(db));

    private static async Task<Guid> AddUserAsync(RecruiterReplyDbContext db, string tier)
    {
        var user = new UserEntity { Id = Guid.NewGuid(), Email = $"{Guid.NewGuid():N}@example.invalid", SubscriptionTier = tier };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    [Fact]
    public void WithoutConfiguration_TheFlagIsOffAndNobodyIsInThePilot()
    {
        using var provider = new ServiceCollection()
            .AddCareerAgent(new ConfigurationBuilder().Build())
            .BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<CareerAgentOptions>>().Value;

        Assert.False(options.Enabled);
        Assert.Empty(options.PilotUserIds);
    }

    [Theory]
    [InlineData(PlanTiers.Free)]
    [InlineData(PlanTiers.Professional)]
    [InlineData(PlanTiers.RecruiterPro)]
    [InlineData("unknown")]
    public async Task NoCurrentPlanIncludesCareerAgent(string tier)
    {
        using var db = TestDb.Create();

        Assert.False(await Create(db, enabled: true).IsEntitledAsync(await AddUserAsync(db, tier)));
    }

    [Fact]
    public async Task PilotUser_IsEntitledOnlyWhileTheFlagIsOn()
    {
        using var db = TestDb.Create();
        var pilot = await AddUserAsync(db, PlanTiers.Free);
        var other = await AddUserAsync(db, PlanTiers.Free);
        var pilotUserIds = $" not-an-id, {Guid.NewGuid()} , {pilot} ,";

        Assert.True(await Create(db, enabled: true, pilotUserIds).IsEntitledAsync(pilot));
        Assert.False(await Create(db, enabled: true, pilotUserIds).IsEntitledAsync(other));
        Assert.False(await Create(db, enabled: false, pilotUserIds).IsEntitledAsync(pilot));
    }

    [Fact]
    public async Task PilotEntryWithoutAnAccount_IsNotEntitled()
    {
        using var db = TestDb.Create();
        var missing = Guid.NewGuid();

        Assert.False(await Create(db, enabled: true, missing.ToString()).IsEntitledAsync(missing));
    }
}
