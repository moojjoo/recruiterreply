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

    public async Task<bool> TryClaimCancellationEventAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default)
    {
        // One conditional UPDATE, so concurrent tabs or devices cannot both claim the event.
        return await DbSet
            .Where(u => u.Id == userId && u.SubscriptionCancellationEventId == eventId)
            .ExecuteUpdateAsync(update => update.SetProperty(u => u.SubscriptionCancellationEventId, (Guid?)null), cancellationToken) == 1;
    }
}
