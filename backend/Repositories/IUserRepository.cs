using RecruiterReply.Entities;

namespace RecruiterReply.Repositories;

public interface IUserRepository : IRepository<UserEntity>
{
    Task<UserEntity?> GetByEmailAsync(string email, CancellationToken cancellationToken = default);
    Task<UserEntity?> GetByStripeCustomerIdAsync(string stripeCustomerId, CancellationToken cancellationToken = default);
    /// <summary>Atomically clears the pending cancellation event. True only for the caller that cleared it.</summary>
    Task<bool> TryClaimCancellationEventAsync(Guid userId, Guid eventId, CancellationToken cancellationToken = default);
}
