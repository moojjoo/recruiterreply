namespace RecruiterReply.Entities;

public sealed class UserIdentityEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime LastUsedAt { get; set; }

    // Sign-in method proven by a signed Cognito ID token (see IdentityMethods).
    // Null marks a row written before #712. It is classified at its next verified sign-in,
    // never by guessing.
    public string? Method { get; set; }

    // A replaced identity keeps its row so its subject stays claimed and can never sign in
    // or be linked again.
    public DateTime? RevokedAt { get; set; }
}

public static class IdentityMethods
{
    public const string Email = "email";
    public const string Google = "google";

    public static bool IsKnown(string? method) => method is Email or Google;
}
