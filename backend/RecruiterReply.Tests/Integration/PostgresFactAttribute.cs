namespace RecruiterReply.Tests.Integration;

// Local unit-test runs may omit PostgreSQL. The integration job requires a Passed
// result for every case, so absent configuration must be visible to the runner.
internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute(string connectionVariable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(connectionVariable)))
            Skip = $"Set {connectionVariable} to a disposable PostgreSQL database.";
    }
}
