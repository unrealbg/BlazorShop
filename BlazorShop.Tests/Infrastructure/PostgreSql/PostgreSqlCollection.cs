namespace BlazorShop.Tests.Infrastructure.PostgreSql
{
    using BlazorShop.Infrastructure.Data;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Diagnostics;

    using Npgsql;

    using Testcontainers.PostgreSql;

    using Xunit;

    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlFixture>
    {
        public const string Name = "PostgreSQL inventory";
    }

    public sealed class PostgreSqlFixture : IAsyncLifetime
    {
        public const string DefaultImage = "postgres:17-alpine";
        public const string ImageEnvironmentVariable = "BLAZORSHOP_TEST_POSTGRES_IMAGE";

        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(ResolveImage())
            .Build();

        /// <summary>Set to <c>true</c> to run the suite as the production application role, not as a superuser.</summary>
        public const string AppRoleEnvironmentVariable = "BLAZORSHOP_TEST_POSTGRES_APP_ROLE";

        private readonly bool _useAppRole = string.Equals(
            Environment.GetEnvironmentVariable(AppRoleEnvironmentVariable), "true", StringComparison.OrdinalIgnoreCase);

        public string ConnectionString => _useAppRole
            ? AppDatabaseRole.ConnectionString(_container)
            : _container.GetConnectionString();

        public string Image { get; } = ResolveImage();

        public async Task InitializeAsync()
        {
            await _container.StartAsync();
            if (_useAppRole)
            {
                await AppDatabaseRole.ProvisionAsync(_container);
            }

            await using var context = CreateContext();
            await context.Database.MigrateAsync();
        }

        public async Task DisposeAsync()
        {
            await _container.DisposeAsync().AsTask();
        }

        public AppDbContext CreateContext()
        {
            return new AppDbContext(CreateOptions());
        }

        public IDbContextFactory<AppDbContext> CreateContextFactory(params IInterceptor[] interceptors)
        {
            return new TestAppDbContextFactory(CreateOptions(interceptors));
        }

        private DbContextOptions<AppDbContext> CreateOptions(params IInterceptor[] interceptors)
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(ConnectionString, npgsql =>
                {
                    npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                    npgsql.EnableRetryOnFailure();
                });

            if (interceptors.Length > 0)
            {
                builder.AddInterceptors(interceptors);
            }

            return builder.Options;
        }

        private sealed class TestAppDbContextFactory : IDbContextFactory<AppDbContext>
        {
            private readonly DbContextOptions<AppDbContext> _options;

            public TestAppDbContextFactory(DbContextOptions<AppDbContext> options)
            {
                _options = options;
            }

            public AppDbContext CreateDbContext() => new(_options);

            public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult(CreateDbContext());
        }

        /// <summary>Empties schema public as the bootstrap role; the application role must not own the schema.</summary>
        public async Task ResetSchemaAsync()
        {
            await using (var connection = new NpgsqlConnection(_container.GetConnectionString()))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand(
                    "DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;", connection);
                await command.ExecuteNonQueryAsync();
            }

            if (_useAppRole)
            {
                await AppDatabaseRole.ProvisionAsync(_container);
            }
        }

        public async Task ResetDatabaseAsync()
        {
            await using var context = CreateContext();
            // Migration tests may intentionally leave a historical schema behind.
            await context.Database.MigrateAsync();
            await context.Database.ExecuteSqlRawAsync("""
                TRUNCATE TABLE
                    "RegistrationConfirmationDeliveries",
                    "LegacyCheckoutOrderItemsArchive",
                    "PaymentProviderEvents",
                    "PaymentTransactions",
                    "CheckoutIdempotencyRecords",
                    "InventoryReservations",
                    "OrderLines",
                    "Orders",
                    "ProductVariants",
                    "Products",
                    "Categories"
                CASCADE;
                """);
        }

        private static string ResolveImage()
        {
            return Environment.GetEnvironmentVariable(ImageEnvironmentVariable) is { Length: > 0 } configured
                ? configured
                : DefaultImage;
        }
    }
}
