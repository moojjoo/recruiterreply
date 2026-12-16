using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Services;

namespace RecruiterReply.Tests.Integration;

// #712 on real PostgreSQL: migration data preservation, partial unique indexes, serializable
// commits under concurrency and rollback. Runs only with an explicitly provided, disposable
// database: it migrates down and up. Never point IDENTITY_LINK_TEST_DATABASE_URL at a shared
// environment.
public sealed class IdentityLinkPostgresTests
{
    private static readonly string? Connection = Environment.GetEnvironmentVariable("IDENTITY_LINK_TEST_DATABASE_URL");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();

    [Fact]
    public async Task MigrationPreservesLegacyRowsAndEnforcesConstraints()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        // Down needs a database with no multi-identity profiles, so this test owns a fresh one.
        var databaseName = $"rr_identity_migration_{Guid.NewGuid():N}";
        // PostgreSQL database identifiers cannot be bound as value parameters.
        using var builder = new Npgsql.NpgsqlCommandBuilder();
        var identifier = builder.QuoteIdentifier(databaseName);
        var createSql = $"CREATE DATABASE {identifier}";
        var dropSql = $"DROP DATABASE IF EXISTS {identifier} WITH (FORCE)";
        await using (var admin = Context()) await admin.Database.ExecuteSqlRawAsync(createSql);
        try { await MigrationRoundTripAsync(new Npgsql.NpgsqlConnectionStringBuilder(Connection) { Database = databaseName }.ConnectionString); }
        finally
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var admin = Context();
            await admin.Database.ExecuteSqlRawAsync(dropSql);
        }
    }

    private static async Task MigrationRoundTripAsync(string connection)
    {
        await using var db = new RecruiterReplyDbContext(new DbContextOptionsBuilder<RecruiterReplyDbContext>().UseNpgsql(connection).Options);
        var migration = db.Database.GetMigrations().Single(m => m.EndsWith("_AddIdentityCredentialMethods"));
        var previous = db.Database.GetMigrations().TakeWhile(m => m != migration).Last();
        var migrator = db.GetService<IMigrator>();
        await db.Database.MigrateAsync();
        await migrator.MigrateAsync(previous);

        // A pre-#712 profile with one identity row and billing data.
        var userId = Guid.NewGuid();
        var legacySubject = $"legacy-{Guid.NewGuid():N}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, email, password_hash, auth_provider, provider_user_id, is_active, created_at, updated_at,
                               stripe_customer_id, subscription_tier)
            VALUES ({userId}, {userId + "@example.invalid"}, '', 'cognito', {legacySubject}, true, {Now.UtcDateTime}, {Now.UtcDateTime},
                    'cus_synthetic', 'professional')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO user_identities (id, user_id, provider, subject, email, created_at, last_used_at)
            VALUES ({Guid.NewGuid()}, {userId}, 'cognito', {legacySubject}, {userId + "@example.invalid"}, {Now.UtcDateTime}, {Now.UtcDateTime})
            """);

        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        var legacy = await db.UserIdentities.SingleAsync(identity => identity.UserId == userId);
        Assert.Equal(legacySubject, legacy.Subject);
        Assert.Null(legacy.Method);
        Assert.Null(legacy.RevokedAt);
        var user = await db.Users.SingleAsync(candidate => candidate.Id == userId);
        Assert.Equal("cus_synthetic", user.StripeCustomerId);
        Assert.Equal("professional", user.SubscriptionTier);

        // Still one unclassified row per profile.
        await AssertRejectedAsync(db, Row(userId, $"x-{Guid.NewGuid():N}", null));

        legacy.Method = IdentityMethods.Email;
        await db.SaveChangesAsync();
        db.UserIdentities.Add(Row(userId, $"g-{Guid.NewGuid():N}", IdentityMethods.Google));
        await db.SaveChangesAsync();
        // One active row per method.
        await AssertRejectedAsync(db, Row(userId, $"g-{Guid.NewGuid():N}", IdentityMethods.Google));
        // A subject is claimed globally, even once revoked.
        var revoked = Row(userId, $"r-{Guid.NewGuid():N}", IdentityMethods.Google);
        revoked.RevokedAt = Now.UtcDateTime;
        db.UserIdentities.Add(revoked);
        await db.SaveChangesAsync();
        var otherId = await NewUserAsync(db);
        await AssertRejectedAsync(db, Row(otherId, revoked.Subject, IdentityMethods.Google));

        // Down is refused while a profile has several identity rows: data is never dropped.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Equal(3, await db.UserIdentities.CountAsync(identity => identity.UserId == userId));
        // With one row per profile, Down and Up round-trip.
        await db.UserIdentities.Where(identity => identity.UserId == userId && identity.Method != IdentityMethods.Email)
            .ExecuteDeleteAsync();
        await migrator.MigrateAsync(previous);
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task ConcurrentLinksForTheSameMethodCommitAtMostOne()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        await using (var setup = Context()) await setup.Database.MigrateAsync();
        var (userId, fingerprint) = await NewEmailUserAsync();

        var attempts = Enumerable.Range(0, 6).Select(index => Task.Run(async () =>
        {
            await using var db = Context();
            try
            {
                await Service(db).CommitAsync(Pending(userId, $"google-{index}-{Guid.NewGuid():N}", fingerprint), "email", Now);
                return true;
            }
            catch (IdentityLinkException) { return false; }
        })).ToList();
        var results = await Task.WhenAll(attempts);

        Assert.Equal(1, results.Count(success => success));
        await using var check = Context();
        Assert.Equal(1, await check.UserIdentities.CountAsync(identity =>
            identity.UserId == userId && identity.Method == IdentityMethods.Google && identity.RevokedAt == null));
    }

    [Fact]
    public async Task ConcurrentClaimsOfOneSubjectByTwoProfilesCommitAtMostOne()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        await using (var setup = Context()) await setup.Database.MigrateAsync();
        var first = await NewEmailUserAsync();
        var second = await NewEmailUserAsync();
        var subject = $"contested-{Guid.NewGuid():N}";

        var results = await Task.WhenAll(new[] { first, second }.Select(target => Task.Run(async () =>
        {
            await using var db = Context();
            try
            {
                await Service(db).CommitAsync(Pending(target.UserId, subject, target.Fingerprint), "email", Now);
                return true;
            }
            catch (IdentityLinkException) { return false; }
        })));

        Assert.Equal(1, results.Count(success => success));
        await using var check = Context();
        Assert.Equal(1, await check.UserIdentities.CountAsync(identity => identity.Subject == subject));
    }

    [Fact]
    public async Task FailedCommitRollsBackTheReplacement()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        await using (var setup = Context()) await setup.Database.MigrateAsync();
        var (userId, _) = await NewEmailUserAsync();
        var oldGoogle = $"old-google-{Guid.NewGuid():N}";
        string fingerprint;
        await using (var db = Context())
        {
            db.UserIdentities.Add(Row(userId, oldGoogle, IdentityMethods.Google));
            await db.SaveChangesAsync();
            fingerprint = await Service(db).GetBindingFingerprintAsync(userId);
        }

        await using (var failing = new FailOnSecondSave(Options()))
        {
            await Assert.ThrowsAsync<IdentityLinkException>(() => Service(failing).CommitAsync(
                Pending(userId, $"new-google-{Guid.NewGuid():N}", fingerprint) with { ReplaceExisting = true }, "email", Now));
        }

        await using var check = Context();
        var rows = await check.UserIdentities.Where(identity => identity.UserId == userId).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, identity => Assert.Null(identity.RevokedAt));
        Assert.Contains(rows, identity => identity.Subject == oldGoogle);
    }

    private IdentityLinkService Service(RecruiterReplyDbContext db)
        => new(db, _protection, NullLogger<IdentityLinkService>.Instance);

    private static PendingIdentityLink Pending(Guid userId, string subject, string fingerprint)
        => new(userId, "binding", subject, "google.user@example.invalid", IdentityMethods.Google, false, fingerprint,
            Now.AddMinutes(5));

    private async Task<(Guid UserId, string Fingerprint)> NewEmailUserAsync()
    {
        await using var db = Context();
        var userId = await NewUserAsync(db);
        db.UserIdentities.Add(Row(userId, $"email-{Guid.NewGuid():N}", IdentityMethods.Email));
        await db.SaveChangesAsync();
        return (userId, await Service(db).GetBindingFingerprintAsync(userId));
    }

    private static async Task<Guid> NewUserAsync(RecruiterReplyDbContext db)
    {
        var user = new UserEntity
        {
            Id = Guid.NewGuid(), Email = $"{Guid.NewGuid():N}@example.invalid", AuthProvider = "cognito",
            ProviderUserId = Guid.NewGuid().ToString(), IsActive = true, CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static UserIdentityEntity Row(Guid userId, string subject, string? method) => new()
    {
        Id = Guid.NewGuid(), UserId = userId, Provider = "cognito", Subject = subject, Method = method,
        Email = "identity@example.invalid", CreatedAt = Now.UtcDateTime, LastUsedAt = Now.UtcDateTime
    };

    private static async Task AssertRejectedAsync(RecruiterReplyDbContext db, UserIdentityEntity row)
    {
        db.UserIdentities.Add(row);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
    }

    private static DbContextOptions<RecruiterReplyDbContext> Options()
        => new DbContextOptionsBuilder<RecruiterReplyDbContext>().UseNpgsql(Connection).Options;

    private static RecruiterReplyDbContext Context() => new(Options());

    private sealed class FailOnSecondSave(DbContextOptions<RecruiterReplyDbContext> options) : RecruiterReplyDbContext(options)
    {
        private int _saves;
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => ++_saves == 2
                ? throw new DbUpdateException("Injected commit failure")
                : base.SaveChangesAsync(cancellationToken);
    }
}
