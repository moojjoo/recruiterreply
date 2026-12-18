using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RecruiterReply.Data;
using RecruiterReply.Entities;
using RecruiterReply.Repositories;

namespace RecruiterReply.Tests.Integration;

// Runs only with an explicitly provided, disposable PostgreSQL database: it rolls a migration back.
// Never point CAREER_AGENT_TEST_DATABASE_URL at a shared environment.
public sealed class CareerAgentProfilePostgresTests
{
    private const string ConnectionVariable = "CAREER_AGENT_TEST_DATABASE_URL";

    [PostgresFact(ConnectionVariable)]
    public async Task MigrationRoundTripConstraintsAndRollbackWorkOnPostgres()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);

        var options = new DbContextOptionsBuilder<RecruiterReplyDbContext>().UseNpgsql(connection).Options;
        await using var db = new RecruiterReplyDbContext(options);
        var migration = db.Database.GetMigrations().Single(m => m.EndsWith("_AddCareerAgentProfiles"));
        var previous = db.Database.GetMigrations().TakeWhile(m => m != migration).Last();
        await db.Database.MigrateAsync();

        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var user = new UserEntity
        {
            Id = Guid.NewGuid(), Email = $"{Guid.NewGuid():N}@example.invalid", ProviderUserId = Guid.NewGuid().ToString(),
            CreatedAt = now, UpdatedAt = now,
        };
        CareerAgentProfileEntity NewProfile() => new()
        {
            Id = Guid.NewGuid(), UserId = user.Id, ConsentVersion = 1, ConsentedAt = now, CreatedAt = now, UpdatedAt = now,
            Employment = """[{"Employer": "Example Harbor"}]""",
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var repository = new CareerAgentProfileRepository(db);
        await repository.SaveAsync(NewProfile());

        db.ChangeTracker.Clear();
        Assert.Contains("Example Harbor", (await repository.GetAsync(user.Id))!.Employment);

        // One profile per user.
        db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateException>(() => repository.SaveAsync(NewProfile()));

        // Deleting the account deletes the profile.
        db.ChangeTracker.Clear();
        await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync();
        Assert.Null(await repository.GetAsync(user.Id));

        // Rolling back to the preceding migration also reverts every later migration.
        // Check the exact pending sequence, including the career profile migration itself.
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        var expectedPending = db.Database.GetMigrations().SkipWhile(m => m != migration);
        Assert.Equal(expectedPending, await db.Database.GetPendingMigrationsAsync());
        Assert.False(await db.Database.SqlQueryRaw<bool>(
            """SELECT to_regclass('public.career_agent_profiles') IS NOT NULL AS "Value" """).SingleAsync());
        Assert.Equal(0, await db.CareerProfiles.CountAsync());
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await db.CareerAgentProfiles.CountAsync());
    }
}
