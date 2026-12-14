using Microsoft.EntityFrameworkCore;
using RecruiterReply.Data;
using RecruiterReply.Entities;

namespace RecruiterReply.Repositories;

public class CareerAgentProfileRepository : ICareerAgentProfileRepository
{
    private readonly RecruiterReplyDbContext _dbContext;

    public CareerAgentProfileRepository(RecruiterReplyDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<CareerAgentProfileEntity?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return _dbContext.CareerAgentProfiles.FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken);
    }

    public async Task SaveAsync(CareerAgentProfileEntity profile, CancellationToken cancellationToken = default)
    {
        if (_dbContext.Entry(profile).State == EntityState.Detached)
        {
            _dbContext.CareerAgentProfiles.Add(profile);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var profile = await GetAsync(userId, cancellationToken);
        if (profile is null)
        {
            return;
        }

        _dbContext.CareerAgentProfiles.Remove(profile);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
