using Npgsql;
using Testcontainers.PostgreSql;

namespace WpblStats.Tests.Harness;

/// <summary>
/// One Postgres container shared by every test in the collection. Each test gets its own
/// database on the container via <see cref="CreateDatabaseAsync"/>, so tests stay isolated
/// without paying container startup per test — and hands its connections back with
/// <see cref="ClosePooledConnections"/>, which is what keeps the shared container's
/// connection limit out of the tests' way.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    private int _databaseCounter;

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Creates a fresh, empty database and returns a connection string pointing at it.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"wpbl_test_{Interlocked.Increment(ref _databaseCounter)}";

        // Unpooled: this connection is used once, and a pooled one would sit idle against
        // the maintenance database for the rest of the run, counting against the limit
        // this fixture is otherwise careful to stay clear of.
        await using var connection = new NpgsqlConnection(UnpooledConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
        await command.ExecuteNonQueryAsync();

        return new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = name,
        }.ConnectionString;
    }

    /// <summary>
    /// Closes what Npgsql has pooled against a database the test has finished with.
    /// Npgsql pools per connection string and a pooled connection outlives the host that
    /// opened it, so a test that only disposes its host still leaves an idle backend
    /// behind. One per test is enough: a suite of this size then walks into the
    /// container's 100-connection limit partway through, and the next connection any page
    /// asks for is refused with <c>53300: sorry, too many clients already</c> — a 500 from
    /// whichever test happened to be running (issue #56).
    /// </summary>
    public static void ClosePooledConnections(string connectionString)
    {
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>Client connections open against the container, whatever database they are on.</summary>
    public async Task<int> CountConnectionsAsync()
    {
        await using var connection = new NpgsqlConnection(UnpooledConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE backend_type = 'client backend' AND pid <> pg_backend_pid()",
            connection);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>The container's own database, on a connection nothing will keep.</summary>
    private string UnpooledConnectionString() =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Pooling = false,
        }.ConnectionString;
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
