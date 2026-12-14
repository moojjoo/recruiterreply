using RecruiterReply.Entities;

namespace RecruiterReply.Repositories;

public interface ICareerAgentProfileRepository
{
    Task<CareerAgentProfileEntity?> GetAsync(Guid userId, CancellationToken cancellationToken = default);
    Task SaveAsync(CareerAgentProfileEntity profile, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid userId, CancellationToken cancellationToken = default);
}
