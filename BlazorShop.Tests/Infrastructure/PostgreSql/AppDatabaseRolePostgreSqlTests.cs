namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using BlazorShop.Infrastructure.Data;
using BlazorShop.Infrastructure.Demo;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Testcontainers.PostgreSql;

using Xunit;

using static RefreshEligibilityHttpTests;

/// <summary>
/// Runs scripts/provision-app-db-role.sql on a database that the bootstrap superuser created, like
/// production, and checks what the application role can and cannot do. Uses its own container, because
/// roles belong to the whole server.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class AppDatabaseRolePostgreSqlTests : IAsyncLifetime
{
    private const string EarlierMigration = "20261218075700_AddPaymentEventAttention";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(
        Environment.GetEnvironmentVariable(PostgreSqlFixture.ImageEnvironmentVariable) is { Length: > 0 } image
            ? image
            : PostgreSqlFixture.DefaultImage).Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    [Fact]
    public async Task ProvisionedRole_MigratesAndRunsDemoWorkspaces_WithoutOwningSchemaOrDatabase()
    {
        await using (var bootstrap = CreateContext(_container.GetConnectionString()))
        {
            await bootstrap.Database.MigrateAsync(EarlierMigration);
        }

        await AppDatabaseRole.ProvisionAsync(_container);
        await ExecuteAsync(_container.GetConnectionString(), $"ALTER ROLE {AppDatabaseRole.Name} CREATEDB CREATEROLE BYPASSRLS");
        await AppDatabaseRole.ProvisionAsync(_container);

        // Two startups: one that applies the remaining migrations and one that finds nothing to do.
        for (var start = 0; start < 2; start++)
        {
            await using var application = CreateContext(AppDatabaseRole.ConnectionString(_container));
            await application.Database.MigrateAsync();
            Assert.Empty(await application.Database.GetPendingMigrationsAsync());
        }

        Assert.Equal("f,f,f,f,f", await ScalarAsync(
            $"SELECT concat_ws(',', rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls) FROM pg_roles WHERE rolname = '{AppDatabaseRole.Name}'"));
        Assert.Equal(AppDatabaseRole.Name, await ScalarAsync(
            "SELECT string_agg(DISTINCT tableowner, ',') FROM pg_tables WHERE schemaname = 'public'"));
        Assert.Equal("0", await ScalarAsync(
            $"SELECT (SELECT count(*) FROM pg_database WHERE datdba = '{AppDatabaseRole.Name}'::regrole) + (SELECT count(*) FROM pg_namespace WHERE nspowner = '{AppDatabaseRole.Name}'::regrole AND nspname = 'public')"));

        await using var api = await IdentityHttpHost.CreateAsync(AppDatabaseRole.ConnectionString(_container), demoEnabled: true);
        await api.CreateUserAsync("Admin");
        await api.CreateUserAsync("User");
        var (credential, user) = await SessionObservationHttpTests.StartDemoAsync(api, "User");
        await api.LoginAsync(user, credential);
        await api.Services.GetRequiredService<IDemoSessionManager>().EndAsync(credential);
        Assert.Equal("0", await ScalarAsync($"SELECT count(*) FROM \"AspNetUsers\" WHERE \"Email\" = '{user.Email}'"));
    }

    [Theory]
    [InlineData("COPY (SELECT 1) TO PROGRAM 'true'")]
    [InlineData("COPY (SELECT 1) TO '/tmp/app-role-test'")]
    [InlineData("SELECT pg_read_file('/etc/passwd')")]
    [InlineData("CREATE ROLE app_role_test")]
    [InlineData("ALTER ROLE blazorshop_app SUPERUSER")]
    [InlineData("CREATE DATABASE app_role_test")]
    [InlineData("DROP DATABASE app_role_other")]
    [InlineData("DROP SCHEMA public CASCADE")]
    public async Task ProvisionedRole_CannotUseServerPrivileges(string statement)
    {
        await ExecuteAsync(_container.GetConnectionString(), "CREATE DATABASE app_role_other");
        await AppDatabaseRole.ProvisionAsync(_container);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(AppDatabaseRole.ConnectionString(_container), statement));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
    }

    private static AppDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options);

    private static async Task ExecuteAsync(string connectionString, string statement)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string?> ScalarAsync(string query)
    {
        await using var connection = new NpgsqlConnection(_container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(query, connection);
        return (await command.ExecuteScalarAsync())?.ToString();
    }
}
