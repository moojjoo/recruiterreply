using Microsoft.EntityFrameworkCore;
using RecruiterReply.Data;
using RecruiterReply.Entities;

namespace RecruiterReply.Repositories;

public class UserRepository : EfRepository<UserEntity>, IUserRepository
{
    public UserRepository(RecruiterReplyDbContext dbContext) : base(dbContext)
    {
    }

    public Task<UserEntity?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        return DbSet.FirstOrDefaultAsync(u => u.Email == email, cancellationToken);
    }

    public Task<UserEntity?> GetByStripeCustomerIdAsync(string stripeCustomerId, CancellationToken cancellationToken = default)
    {
        return DbSet.FirstOrDefaultAsync(u => u.StripeCustomerId == stripeCustomerId, cancellationToken);
    }

    public async Task UpdateSubscriptionAsync(UserEntity user, CancellationToken cancellationToken = default)
    {
        // The Stripe request runs without a database lock. If a newer webhook won the race,
        // fail this delivery so a retry reads fresh state instead of overwriting the winner.
        var entry = DbContext.Entry(user);
        if (entry.State == EntityState.Detached)
            throw new InvalidOperationException("Subscription updates require a tracked user.");

        var before = (UserEntity)entry.OriginalValues.ToObject();
        var updated = await DbSet
            .Where(u => u.Id == before.Id && u.StripeCustomerId == before.StripeCustomerId
                && u.StripeSubscriptionId == before.StripeSubscriptionId
                && u.SubscriptionTier == before.SubscriptionTier
                && u.SubscriptionStatus == before.SubscriptionStatus
                && u.SubscriptionCurrentPeriodEnd == before.SubscriptionCurrentPeriodEnd
                && u.SubscriptionCancelAtPeriodEnd == before.SubscriptionCancelAtPeriodEnd
                && u.SubscriptionCancellationEventId == before.SubscriptionCancellationEventId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(u => u.StripeSubscriptionId, user.StripeSubscriptionId)
                .SetProperty(u => u.SubscriptionTier, user.SubscriptionTier)
                .SetProperty(u => u.SubscriptionStatus, user.SubscriptionStatus)
                .SetProperty(u => u.SubscriptionCurrentPeriodEnd, user.SubscriptionCurrentPeriodEnd)
                .SetProperty(u => u.SubscriptionCancelAtPeriodEnd, user.SubscriptionCancelAtPeriodEnd)
                .SetProperty(u => u.SubscriptionCancellationEventId, user.SubscriptionCancellationEventId), cancellationToken);

        if (updated != 1)
            throw new DbUpdateConcurrencyException("Subscription changed during Stripe refresh.");

        // ExecuteUpdate bypasses EF tracking. Accept only the fields written above.
        entry.OriginalValues.SetValues(new
        {
            user.StripeSubscriptionId, user.SubscriptionTier, user.SubscriptionStatus,
            user.SubscriptionCurrentPeriodEnd, user.SubscriptionCancelAtPeriodEnd, user.SubscriptionCancellationEventId
        });
    }

    public async Task<bool> TryClaimCancellationEventAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default)
    {
        // One conditional UPDATE, so concurrent tabs or devices cannot both claim the event.
        return await DbSet
            .Where(u => u.Id == userId && u.SubscriptionCancellationEventId == eventId)
            .ExecuteUpdateAsync(update => update.SetProperty(u => u.SubscriptionCancellationEventId, (Guid?)null), cancellationToken) == 1;
    }
}
