namespace BlazorShop.Application.Mapping
{
    using System.Diagnostics.CodeAnalysis;

    using BlazorShop.Application.DTOs.Seo;
    using BlazorShop.Domain.Entities;

    public static class SeoMappings
    {
        [return: NotNullIfNotNull(nameof(source))]
        public static ProductSeoDto? ToProductSeoDto(this Product? source)
        {
            return source is null
                ? null
                : new ProductSeoDto
                {
                    ProductId = source.Id,
                    Slug = source.Slug,
                    MetaTitle = source.MetaTitle,
                    MetaDescription = source.MetaDescription,
                    CanonicalUrl = source.CanonicalUrl,
                    OgTitle = source.OgTitle,
                    OgDescription = source.OgDescription,
                    OgImage = source.OgImage,
                    RobotsIndex = source.RobotsIndex,
                    RobotsFollow = source.RobotsFollow,
                    SeoContent = source.SeoContent,
                    IsPublished = source.IsPublished,
                    PublishedOn = source.PublishedOn,
                };
        }

        public static void ApplyTo(this UpdateProductSeoDto? source, Product destination)
        {
            if (source is null)
            {
                return;
            }

            destination.Id = source.ProductId;
            destination.Slug = source.Slug;
            destination.MetaTitle = source.MetaTitle;
            destination.MetaDescription = source.MetaDescription;
            destination.CanonicalUrl = source.CanonicalUrl;
            destination.OgTitle = source.OgTitle;
            destination.OgDescription = source.OgDescription;
            destination.OgImage = source.OgImage;
            destination.RobotsIndex = source.RobotsIndex;
            destination.RobotsFollow = source.RobotsFollow;
            destination.SeoContent = source.SeoContent;
            destination.IsPublished = source.IsPublished;
            destination.PublishedOn = source.PublishedOn;
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static CategorySeoDto? ToCategorySeoDto(this Category? source)
        {
            return source is null
                ? null
                : new CategorySeoDto
                {
                    CategoryId = source.Id,
                    Slug = source.Slug,
                    MetaTitle = source.MetaTitle,
                    MetaDescription = source.MetaDescription,
                    CanonicalUrl = source.CanonicalUrl,
                    OgTitle = source.OgTitle,
                    OgDescription = source.OgDescription,
                    OgImage = source.OgImage,
                    RobotsIndex = source.RobotsIndex,
                    RobotsFollow = source.RobotsFollow,
                    SeoContent = source.SeoContent,
                    IsPublished = source.IsPublished,
                };
        }

        public static void ApplyTo(this UpdateCategorySeoDto? source, Category destination)
        {
            if (source is null)
            {
                return;
            }

            destination.Id = source.CategoryId;
            destination.Slug = source.Slug;
            destination.MetaTitle = source.MetaTitle;
            destination.MetaDescription = source.MetaDescription;
            destination.CanonicalUrl = source.CanonicalUrl;
            destination.OgTitle = source.OgTitle;
            destination.OgDescription = source.OgDescription;
            destination.OgImage = source.OgImage;
            destination.RobotsIndex = source.RobotsIndex;
            destination.RobotsFollow = source.RobotsFollow;
            destination.SeoContent = source.SeoContent;
            destination.IsPublished = source.IsPublished;
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static SeoSettingsDto? ToSeoSettingsDto(this SeoSettings? source)
        {
            return source is null
                ? null
                : new SeoSettingsDto
                {
                    Id = source.Id,
                    SiteName = source.SiteName,
                    DefaultTitleSuffix = source.DefaultTitleSuffix,
                    DefaultMetaDescription = source.DefaultMetaDescription,
                    DefaultOgImage = source.DefaultOgImage,
                    BaseCanonicalUrl = source.BaseCanonicalUrl,
                    CompanyName = source.CompanyName,
                    CompanyLogoUrl = source.CompanyLogoUrl,
                    CompanyPhone = source.CompanyPhone,
                    CompanyEmail = source.CompanyEmail,
                    CompanyAddress = source.CompanyAddress,
                    FacebookUrl = source.FacebookUrl,
                    InstagramUrl = source.InstagramUrl,
                    XUrl = source.XUrl,
                };
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static SeoSettings? ToSeoSettings(this UpdateSeoSettingsDto? source)
        {
            if (source is null)
            {
                return null;
            }

            var destination = new SeoSettings();
            source.ApplyTo(destination);
            return destination;
        }

        public static void ApplyTo(this UpdateSeoSettingsDto? source, SeoSettings destination)
        {
            if (source is null)
            {
                return;
            }

            destination.SiteName = source.SiteName;
            destination.DefaultTitleSuffix = source.DefaultTitleSuffix;
            destination.DefaultMetaDescription = source.DefaultMetaDescription;
            destination.DefaultOgImage = source.DefaultOgImage;
            destination.BaseCanonicalUrl = source.BaseCanonicalUrl;
            destination.CompanyName = source.CompanyName;
            destination.CompanyLogoUrl = source.CompanyLogoUrl;
            destination.CompanyPhone = source.CompanyPhone;
            destination.CompanyEmail = source.CompanyEmail;
            destination.CompanyAddress = source.CompanyAddress;
            destination.FacebookUrl = source.FacebookUrl;
            destination.InstagramUrl = source.InstagramUrl;
            destination.XUrl = source.XUrl;
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static SeoRedirectDto? ToSeoRedirectDto(this SeoRedirect? source)
        {
            return source is null
                ? null
                : new SeoRedirectDto
                {
                    Id = source.Id,
                    OldPath = source.OldPath,
                    NewPath = source.NewPath,
                    StatusCode = source.StatusCode,
                    IsActive = source.IsActive,
                    CreatedOn = source.CreatedOn,
                };
        }

        public static List<SeoRedirectDto> ToSeoRedirectDtos(this IEnumerable<SeoRedirect>? source)
        {
            return source.MapToList(redirect => redirect.ToSeoRedirectDto());
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static SeoRedirectDto? ToSeoRedirectDto(this UpsertSeoRedirectDto? source)
        {
            return source is null
                ? null
                : new SeoRedirectDto
                {
                    OldPath = source.OldPath,
                    NewPath = source.NewPath,
                    StatusCode = source.StatusCode,
                    IsActive = source.IsActive,
                };
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static SeoRedirect? ToSeoRedirect(this UpsertSeoRedirectDto? source)
        {
            if (source is null)
            {
                return null;
            }

            var destination = new SeoRedirect();
            source.ApplyTo(destination);
            return destination;
        }

        public static void ApplyTo(this UpsertSeoRedirectDto? source, SeoRedirect destination)
        {
            if (source is null)
            {
                return;
            }

            destination.OldPath = source.OldPath;
            destination.NewPath = source.NewPath;
            destination.StatusCode = source.StatusCode;
            destination.IsActive = source.IsActive;
        }
    }
}
