using Microsoft.Extensions.Options;
using RecruiterReply.Models;
using RecruiterReply.Repositories;

namespace RecruiterReply.Services;

public interface ICareerAgentAccessService
{
    bool IsEnabled { get; }
    Task<bool> IsEntitledAsync(Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The environment flag and the per-user entitlement are separate checks: turning the flag on
/// gives nobody access by itself. Access comes from the user's plan or the pilot list.
/// </summary>
public sealed class CareerAgentAccessService : ICareerAgentAccessService
{
    private readonly CareerAgentOptions _options;
    private readonly IUserRepository _userRepository;

    public CareerAgentAccessService(IOptions<CareerAgentOptions> options, IUserRepository userRepository)
    {
        _options = options.Value;
        _userRepository = userRepository;
    }

    public bool IsEnabled => _options.Enabled;

    public async Task<bool> IsEntitledAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return false;
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return false;
        }

        // As elsewhere in PlanLimits, null means unlimited.
        var limit = PlanLimits.GetLimit(user.SubscriptionTier, UsageFeatures.CareerAgent);
        return limit is null or > 0 || IsPilotUser(userId);
    }

    private bool IsPilotUser(Guid userId) =>
        _options.PilotUserIds
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(value => Guid.TryParse(value, out var id) && id == userId);
}
