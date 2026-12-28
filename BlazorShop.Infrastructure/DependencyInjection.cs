namespace BlazorShop.Infrastructure
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services.Authentication;
    using BlazorShop.Application.Services.Contracts;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Logging;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Authentication;
    using BlazorShop.Domain.Contracts.CategoryPersistence;
    using BlazorShop.Domain.Contracts.Newsletters;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Contracts.Seo;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure.Authentication;
    using BlazorShop.Infrastructure.Configuration;
    using BlazorShop.Infrastructure.Data;
    using BlazorShop.Infrastructure.Demo;
    using BlazorShop.Infrastructure.ExceptionsMiddleware;
    using BlazorShop.Infrastructure.Repositories;
    using BlazorShop.Infrastructure.Repositories.Authentication;
    using BlazorShop.Infrastructure.Repositories.CategoryPersistence;
    using BlazorShop.Infrastructure.Repositories.Newsletters;
    using BlazorShop.Infrastructure.Repositories.Payment;
    using BlazorShop.Infrastructure.Repositories.Seo;
    using BlazorShop.Infrastructure.Services;
    using BlazorShop.Infrastructure.Services.Admin;

    using Microsoft.AspNetCore.Authentication.JwtBearer;
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Options;
    using Microsoft.Extensions.DependencyInjection.Extensions;
    using Microsoft.Extensions.Logging.Abstractions;
    using Microsoft.IdentityModel.Tokens;

    public static class DependencyInjection
    {
        public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
        {
            services.AddOptions<DemoOptions>()
                .Bind(config.GetSection(DemoOptions.SectionName))
                .Validate(options => options.LifetimeMinutes is >= 5 and <= 120, "Demo:LifetimeMinutes must be between 5 and 120.")
                .Validate(options => options.MaxConcurrentSessions is >= 1 and <= 100, "Demo:MaxConcurrentSessions must be between 1 and 100.")
                .Validate(options => !string.IsNullOrWhiteSpace(options.CookieName), "Demo:CookieName is required.")
                .Validate(options => !string.IsNullOrWhiteSpace(options.HeaderName), "Demo:HeaderName is required.")
                .Validate(options => !options.Enabled
                    || (!string.IsNullOrWhiteSpace(options.CustomerEmail)
                        && !string.IsNullOrWhiteSpace(options.AdminEmail)
                        && !string.IsNullOrWhiteSpace(options.Password)),
                    "Demo credentials are required when demo mode is enabled.")
                .ValidateOnStart();

            services.AddSingleton<DemoRequestContext>();
            services.AddSingleton<BlazorShop.Application.Services.Contracts.Demo.IDemoRequestContext>(
                serviceProvider => serviceProvider.GetRequiredService<DemoRequestContext>());
            services.AddSingleton<IDemoSessionManager, DemoSessionManager>();
            services.AddHostedService<DemoSessionCleanupService>();

            services.AddDbContext<AppDbContext>(
                (serviceProvider, options) =>
                {
                    var demoSession = serviceProvider.GetRequiredService<DemoRequestContext>().Current;

                    if (demoSession is not null)
                    {
                        options.UseNpgsql(
                            demoSession.Connection,
                            false,
                            npgsqlOptions => npgsqlOptions.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName));
                        return;
                    }

                    options.UseNpgsql(
                        config.GetConnectionString("DefaultConnection"),
                        npgsqlOptions =>
                        {
                            npgsqlOptions.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                            npgsqlOptions.EnableRetryOnFailure();
                        });
                });

            services.AddScoped<IDbContextFactory<AppDbContext>, ScopedAppDbContextFactory>();

            services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
            services.AddScoped<IProductReadRepository, ProductReadRepository>();
            services.AddScoped<IProductInventoryTopologyRepository, ProductInventoryTopologyRepository>();
            services.AddScoped(typeof(IAppLogger<>), typeof(LoggerAdapter<>));

            services.AddDefaultIdentity<AppUser>(
                opt =>
                    {
                        opt.Tokens.EmailConfirmationTokenProvider = TokenOptions.DefaultEmailProvider;
                        opt.Lockout.AllowedForNewUsers = true;
                        opt.Lockout.MaxFailedAccessAttempts = 5;
                        opt.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                        opt.Password.RequireDigit = true;
                        opt.Password.RequireNonAlphanumeric = true;
                        opt.Password.RequiredLength = 8;
                        opt.Password.RequireLowercase = true;
                        opt.Password.RequireUppercase = true;
                        opt.Password.RequiredUniqueChars = 1;
                    })
                .AddRoles<IdentityRole>()
                .AddEntityFrameworkStores<AppDbContext>();

            services.AddAuthentication(opt =>
                {
                    opt.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                    opt.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                    opt.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
                }).AddJwtBearer(opt =>
                {
                    opt.SaveToken = true;
                    opt.Events.OnTokenValidated = async context =>
                    {
                        await DemoTokenValidation.ValidateAsync(context);
                        if (context.Result is null)
                        {
                            // Immediate revocation: the token must match the account's current
                            // security stamp, lockout and confirmation state.
                            await AccessTokenValidation.ValidateAsync(context);
                        }
                    };
                    opt.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        RequireExpirationTime = true,
                        ValidateIssuerSigningKey = true,
                        ValidAudience = config["JWT:Audience"],
                        ValidIssuer = config["JWT:Issuer"],
                        ClockSkew = TimeSpan.Zero,
                        IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(config["JWT:Key"]!)),
                    };
                });

            services.AddScoped<IAppUserManager, AppUserManager>();
            // Only the change-email link uses the data-protection token provider (email
            // confirmation uses the email TOTP provider; there is no password reset flow).
            services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(2));
            services.AddScoped<IAppTokenManager, AppTokenManager>();
            services.AddScoped<IAppRoleManager, AppRoleManager>();

            services.AddScoped<IPaymentMethod, PaymentMethodRepository>();
            services.AddScoped<IStripeCheckoutSessionService, StripeCheckoutSessionService>();
            services.AddScoped<IPaymentService, StripePaymentService>();
            services.AddSingleton<IStripeWebhookEventParser, StripeWebhookEventParser>();
            services.AddScoped<IStripePaymentReconciliationService, StripePaymentReconciliationService>();
            services.AddScoped<IStripeWebhookService, StripeWebhookService>();
            services.AddScoped<IOrderRepository, OrderRepository>();
            services.AddScoped<ICheckoutIdempotencyStore, CheckoutIdempotencyStore>();
            services.AddScoped<IPaymentTransactionStore, PaymentTransactionStore>();
            services.AddScoped<IShippingPolicyProvider, ShippingPolicyProvider>();
            services.AddScoped<IStripePaymentStateTransitionService, StripePaymentStateTransitionService>();
            services.AddScoped<IInventoryReservationService>(serviceProvider =>
                new InventoryReservationService(
                    serviceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                    serviceProvider.GetRequiredService<IOptions<CommerceOptions>>(),
                    serviceProvider.GetRequiredService<IOptions<StripeOptions>>(),
                    serviceProvider.GetRequiredService<BlazorShop.Application.Services.Contracts.Demo.IDemoRequestContext>()));
            services.AddScoped<IOrderTrackingService, OrderTrackingService>();
            services.AddScoped<IOrderQueryService, OrderQueryService>();
            services.AddScoped<INewsletterSubscriberRepository, NewsletterSubscriberRepository>();
            services.AddScoped<ISeoSettingsRepository, SeoSettingsRepository>();
            services.AddScoped<ISeoRedirectRepository, SeoRedirectRepository>();
            services.AddScoped<IApplicationTransactionManager, ApplicationTransactionManager>();
            services.AddHttpContextAccessor();
            services.AddScoped<IAdminAuditService, AdminAuditService>();
            services.AddScoped<IAdminUserService, AdminUserService>();
            services.AddScoped<IAdminSettingsService, AdminSettingsService>();
            services.AddScoped<IAdminInventoryService, AdminInventoryService>();
            services.AddScoped<IAdminOrderService, AdminOrderService>();
            services.AddScoped<IAdminPaymentEventService, AdminPaymentEventService>();

            services.AddScoped<ICategoryRepository, CategoryRepository>();

            // Product recommendations
            services.AddScoped<IProductRecommendationRepository, ProductRecommendationRepository>();

            // Add memory cache for recommendations and access-token validation
            services.AddMemoryCache();
            services.AddSingleton<AccessTokenValidationCache>();
            services.AddSingleton<IAccessTokenValidationCache>(
                serviceProvider => serviceProvider.GetRequiredService<AccessTokenValidationCache>());
            services.AddScoped<IAccessTokenValidator, AccessTokenValidator>();
            // Uses the host's existing Data Protection key ring; the call only ensures registration.
            services.AddDataProtection();
            services.AddSingleton<IPasswordChangeTicketService, PasswordChangeTicketService>();

            // Validated whether or not card payments are enabled: the lifetime also bounds which
            // pending card checkouts count against MaxOpenStripeCheckoutsPerUser.
            services.AddOptions<StripeOptions>()
                .Bind(config.GetSection(StripeOptions.SectionName))
                .Validate(
                    options => options.HasValidCheckoutSessionLifetime(),
                    $"{StripeOptions.SectionName}:CheckoutSessionLifetimeMinutes must be between {StripeOptions.MinCheckoutSessionLifetimeMinutes} and {StripeOptions.MaxCheckoutSessionLifetimeMinutes}.")
                .ValidateOnStart();

            services.AddOptions<CheckoutIdempotencyOptions>()
                .Bind(config.GetSection(CheckoutIdempotencyOptions.SectionName))
                .Validate(options => options.RetentionDays >= 7, "CheckoutIdempotency:RetentionDays must be at least 7.")
                .Validate(options => options.LeaseSeconds > 0, "CheckoutIdempotency:LeaseSeconds must be positive.")
                .Validate(options => options.DuplicateWaitMilliseconds >= 0, "CheckoutIdempotency:DuplicateWaitMilliseconds cannot be negative.")
                .Validate(options => options.PollMilliseconds > 0, "CheckoutIdempotency:PollMilliseconds must be positive.")
                .Validate(
                    options => options.ProviderRecoveryWindowHours is > 0 and <= 23,
                    "CheckoutIdempotency:ProviderRecoveryWindowHours must be between 1 and 23.")
                .ValidateOnStart();

            Stripe.StripeConfiguration.ApiKey = config[$"{StripeOptions.SectionName}:SecretKey"];

            services.AddSingleton<IValidateOptions<EmailSettings>, EmailSettingsOptionsValidator>();
            services.AddOptions<EmailSettings>()
                .Bind(config.GetSection("EmailSettings"))
                .ValidateOnStart();
            services.Configure<BankTransferSettings>(config.GetSection("BankTransfer"));
            services.AddTransient<IEmailService, EmailService>();

            services.TryAddSingleton(TimeProvider.System);
            services.AddOptions<RegistrationConfirmationOptions>()
                .Bind(config.GetSection(RegistrationConfirmationOptions.SectionName))
                .Validate(o => o.PollSeconds is >= 1 and <= 60 && o.BatchSize is >= 1 and <= 100
                    && o.LeaseSeconds is >= 30 and <= 300 && o.MaxAttempts is >= 1 and <= 10
                    && o.InitialRetrySeconds is >= 1 and <= 3600 && o.MaxRetrySeconds >= o.InitialRetrySeconds
                    && o.MaxRetrySeconds <= 86400 && o.ResendCooldownSeconds is >= 1 and <= 86400
                    && o.RequestWindowHours is >= 1 and <= 168 && o.MaxRequestsPerWindow is >= 1 and <= 10,
                    "Registration confirmation delivery bounds are invalid.")
                .ValidateOnStart();
            services.AddScoped<RegistrationConfirmationStore>();
            services.AddScoped<BlazorShop.Application.Services.Contracts.Authentication.IRegistrationConfirmationStore>(
                provider => provider.GetRequiredService<RegistrationConfirmationStore>());
            // Same MailKit provider, confirmation-only payload-free logging. Other mail
            // functionality keeps its existing IEmailService registration and behavior.
            services.AddKeyedTransient<IEmailService>(RegistrationConfirmationDispatcher.EmailServiceKey,
                (provider, _) => CreatePayloadFreeEmailService(provider));
            // Same payload-free sender for change-email links and security notices.
            services.AddKeyedTransient<IEmailService>(EmailChangeService.EmailServiceKey,
                (provider, _) => CreatePayloadFreeEmailService(provider));
            services.AddScoped<RegistrationConfirmationDispatcher>();
            services.AddHostedService<RegistrationConfirmationWorker>();

            // Abandoned Stripe checkouts: stock is released only after Stripe confirms the
            // session expired unpaid. The worker does nothing while Stripe:Enabled is false.
            services.AddOptions<StripeCheckoutSweeperOptions>()
                .Bind(config.GetSection(StripeCheckoutSweeperOptions.SectionName))
                .Validate(
                    options => options.HasValidPollSeconds(),
                    $"{StripeCheckoutSweeperOptions.SectionName}:PollSeconds must be between 1 and {StripeCheckoutSweeperOptions.MaxPollSeconds}.")
                .Validate(
                    options => options.HasValidBatchSize(),
                    $"{StripeCheckoutSweeperOptions.SectionName}:BatchSize must be between 1 and {StripeCheckoutSweeperOptions.MaxBatchSize}.")
                .Validate(
                    options => options.HasValidGraceMinutes(),
                    $"{StripeCheckoutSweeperOptions.SectionName}:GraceMinutes must be between 0 and {StripeCheckoutSweeperOptions.MaxGraceMinutes}.")
                .ValidateOnStart();
            services.AddScoped<IStripeOrderReconciler, StripeOrderReconciler>();
            services.AddSingleton<StripeCheckoutSweepState>();
            services.AddScoped<IStripeCheckoutSweeper, StripeCheckoutSweeper>();
            services.AddHostedService<StripeCheckoutSweeperWorker>();

            return services;
        }

        private static EmailService CreatePayloadFreeEmailService(IServiceProvider provider) =>
            new(
                provider.GetRequiredService<IOptions<EmailSettings>>(),
                provider.GetRequiredService<BlazorShop.Application.Services.Contracts.Demo.IDemoRequestContext>(),
                NullLogger<EmailService>.Instance);

        public static IApplicationBuilder UseInfrastructure(this IApplicationBuilder app)
        {
            app.UseMiddleware<ExceptionHandlingMiddleware>();

            return app;
        }
    }
}
