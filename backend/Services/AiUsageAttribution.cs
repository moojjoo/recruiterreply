namespace RecruiterReply.Services;

/// <summary>
/// Carries the user an AI call is made for through async flows, so model cost can be attributed to a
/// plan without passing user IDs through every AI method.
/// </summary>
public static class AiUsageAttribution
{
    private static readonly AsyncLocal<Guid?> CurrentUser = new();

    public static Guid? UserId => CurrentUser.Value;

    /// <summary>Attributes AI calls in this async flow to <paramref name="userId"/> until disposed.</summary>
    public static IDisposable Begin(Guid userId)
    {
        var previous = CurrentUser.Value;
        CurrentUser.Value = userId;
        return new Restore(previous);
    }

    private sealed class Restore(Guid? previous) : IDisposable
    {
        public void Dispose() => CurrentUser.Value = previous;
    }
}
