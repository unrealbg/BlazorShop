namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using System.Security.Cryptography;

using Npgsql;

using Testcontainers.PostgreSql;

/// <summary>
/// The least-privilege role of the production API, created by the script that production uses.
/// </summary>
internal static class AppDatabaseRole
{
    public const string Name = "blazorshop_app";

    private static readonly string Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static string ConnectionString(PostgreSqlContainer container) =>
        new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = Name, Password = Password }.ConnectionString;

    public static async Task ProvisionAsync(PostgreSqlContainer container)
    {
        var script = await File.ReadAllTextAsync(Path.Combine(FindRepositoryRoot(), "scripts", "provision-app-db-role.sql"));
        var result = await container.ExecScriptAsync(
            $"\\set app_user '{Name}'\n\\set app_password '{Password}'\n{script.ReplaceLineEndings("\n")}");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Provisioning the application role failed: {result.Stderr}");
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Unable to locate BlazorShop.sln.");
    }
}
