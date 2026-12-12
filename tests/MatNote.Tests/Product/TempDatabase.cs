using Npgsql;

namespace MatNote.Tests.Product;

/// <summary>
/// A database of its own for one test on a real PostgreSQL, dropped afterwards. <c>MATNOTE_TEST_DB</c> is a connection string whose user may create databases (CI
/// starts a PostgreSQL service, a computer a throwaway container on ve-docker-2); without it the tests that need one say so and pass, except in CI.
/// </summary>
internal sealed class TempDatabase : IAsyncDisposable
{
    private readonly string _server;
    private readonly string _name;

    private TempDatabase(string server, string name)
    {
        _server = server;
        _name = name;
        ConnectionString = new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;
    }

    public string ConnectionString { get; }

    /// <summary>The server of the tests, or null (then the test returns at once; CI must have one).</summary>
    public static string? Server()
    {
        var value = Environment.GetEnvironmentVariable("MATNOTE_TEST_DB");
        Assert.False(string.IsNullOrEmpty(value) && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "CI must set MATNOTE_TEST_DB");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public static async Task<TempDatabase> CreateAsync(string server)
    {
        var name = "mn_test_" + Guid.NewGuid().ToString("N")[..12];
        await using var c = new NpgsqlConnection(server);
        await c.OpenAsync();
        await using (var cmd = new NpgsqlCommand($"CREATE DATABASE {name}", c))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        return new TempDatabase(server, name);
    }

    public async ValueTask DisposeAsync()
    {
        await using var c = new NpgsqlConnection(_server);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)", c);
        await cmd.ExecuteNonQueryAsync();
    }
}
