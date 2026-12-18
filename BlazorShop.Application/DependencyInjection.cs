namespace BlazorShop.Application
{
    using System;

    using BlazorShop.Application.Mapping;
    using BlazorShop.Application.Options;
    using BlazorShop.Application.Services;
    using BlazorShop.Application.Services.Authentication;
    using BlazorShop.Application.Services.Contracts;
    using BlazorShop.Application.Services.Contracts.Authentication;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Application.Validations;
    using BlazorShop.Application.Validations.Authentication;

    using FluentValidation;

    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;

    public static class DependencyInjection
    {
        public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddAutoMapper(cfg => cfg.AddProfile<MappingConfig>());
            services.AddSingleton<ISlugService, SlugService>();
            services.AddSingleton<ISeoMetadataBuilder, SeoMetadataBuilder>();
            services.AddScoped<IProductService, ProductService>();
            services.AddScoped<ICategoryService, CategoryService>();
            services.AddScoped<IPublicCatalogService, PublicCatalogService>();
            services.AddScoped<IProductSeoService, ProductSeoService>();
            services.AddScoped<ICategorySeoService, CategorySeoService>();
            services.AddScoped<ISeoSettingsService, SeoSettingsService>();
            services.AddScoped<ISeoRedirectService, SeoRedirectService>();
            services.AddScoped<ISeoRedirectAutomationService, SeoRedirectAutomationService>();
            services.AddScoped<ISeoRedirectResolutionService, SeoRedirectResolutionService>();
            services.AddScoped<IProductVariantService, ProductVariantService>();
            services.AddScoped<IProductRecommendationService, ProductRecommendationService>();
            services.AddScoped<IMetricsService, MetricsService>();

            services.Configure<RecommendationOptions>(configuration.GetSection(RecommendationOptions.SectionName));
            services.AddOptions<ClientAppOptions>()
                .Bind(configuration.GetSection(ClientAppOptions.SectionName))
                .Validate(
                    options => !string.IsNullOrWhiteSpace(options.BaseUrl),
                    $"{ClientAppOptions.SectionName}:BaseUrl is required.")
                .Validate(
                    options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _),
                    $"{ClientAppOptions.SectionName}:BaseUrl must be an absolute URL.")
                .ValidateOnStart();

            services.AddOptions<CommerceOptions>()
                .Bind(configuration.GetSection(CommerceOptions.SectionName))
                .PostConfigure(options =>
                    options.Currency = CurrencyMoney.NormalizeCurrency(options.Currency))
                .Validate(
                    options => CurrencyMoney.IsSupportedCurrency(options.Currency),
                    $"{CommerceOptions.SectionName}:Currency must be one of EUR, GBP, or USD.")
                .Validate(
                    options => options.MaxQuantityPerLine > 0
                        && options.MaxLinesPerCheckout > 0
                        && options.MaxOpenStripeCheckoutsPerUser > 0,
                    $"{CommerceOptions.SectionName}:MaxQuantityPerLine, MaxLinesPerCheckout and MaxOpenStripeCheckoutsPerUser must be positive.")
                .ValidateOnStart();

            services.AddValidatorsFromAssemblyContaining<CreateUserValidator>();
            services.AddScoped<IValidationService, ValidationService>();
            services.AddScoped<IAuthenticationService, AuthenticationService>();
            services.AddScoped<IEmailChangeService, EmailChangeService>();
            services.AddScoped<ISessionObservationService, SessionObservationService>();

            services.AddScoped<ICheckoutOrchestrator, CheckoutOrchestrator>();
            services.AddScoped<IPaymentMethodService, PaymentMethodService>();

            services.AddScoped<INewsletterService, NewsletterService>();

            return services;
        }
    }
}
