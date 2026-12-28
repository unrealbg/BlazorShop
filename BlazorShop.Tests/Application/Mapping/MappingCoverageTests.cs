namespace BlazorShop.Tests.Application.Mapping
{
    using System.Reflection;

    using BlazorShop.Application.DTOs.Category;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.DTOs.Product;
    using BlazorShop.Application.DTOs.Product.ProductVariant;
    using BlazorShop.Application.DTOs.Seo;
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Mapping;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Entities;
    using BlazorShop.Domain.Entities.Payment;

    using Xunit;

    /// <summary>
    /// A property added to both sides of a mapping is not picked up by itself. These tests fail when a
    /// property with the same name exists on both sides but its value is not copied.
    /// </summary>
    public sealed class MappingCoverageTests
    {
        public static TheoryData<string, Func<(object Source, object Destination)>, string[]> Mappings => new()
        {
            { "CreateCategory > Category", Create<CreateCategory>(source => source.ToCategory()), [] },
            { "UpdateCategory > Category", Apply<UpdateCategory, Category>((source, target) => source.ApplyTo(target)), [] },
            { "Category > GetCategory", Create<Category>(source => source.ToGetCategory()), [] },
            { "CreateProduct > Product", Create<CreateProduct>(source => source.ToProduct()), ["Quantity"] },
            { "UpdateProduct > Product", Apply<UpdateProduct, Product>((source, target) => source.ApplyTo(target)), ["Quantity"] },
            { "Product > GetProduct", Create<Product>(source => source.ToGetProduct()), [] },
            { "Product > GetProductRecommendation", Create<Product>(source => source.ToGetProductRecommendation()), [] },
            { "CatalogProductReadModel > GetCatalogProduct", Create<CatalogProductReadModel>(source => source.ToGetCatalogProduct()), [] },
            { "CreateProductVariant > ProductVariant", Create<CreateProductVariant>(source => source.ToProductVariant()), ["Stock"] },
            { "UpdateProductVariant > ProductVariant", Apply<UpdateProductVariant, ProductVariant>((source, target) => source.ApplyTo(target)), ["Stock", "ProductId"] },
            { "ProductVariant > GetProductVariant", Create<ProductVariant>(source => source.ToGetProductVariant()), [] },
            { "Product > ProductSeoDto", Create<Product>(source => source.ToProductSeoDto()), [] },
            { "UpdateProductSeoDto > Product", Apply<UpdateProductSeoDto, Product>((source, target) => source.ApplyTo(target)), [] },
            { "Category > CategorySeoDto", Create<Category>(source => source.ToCategorySeoDto()), [] },
            { "UpdateCategorySeoDto > Category", Apply<UpdateCategorySeoDto, Category>((source, target) => source.ApplyTo(target)), [] },
            { "SeoSettings > SeoSettingsDto", Create<SeoSettings>(source => source.ToSeoSettingsDto()), [] },
            { "UpdateSeoSettingsDto > SeoSettings", Create<UpdateSeoSettingsDto>(source => source.ToSeoSettings()), [] },
            { "SeoRedirect > SeoRedirectDto", Create<SeoRedirect>(source => source.ToSeoRedirectDto()), [] },
            { "UpsertSeoRedirectDto > SeoRedirectDto", Create<UpsertSeoRedirectDto>(source => source.ToSeoRedirectDto()), [] },
            { "UpsertSeoRedirectDto > SeoRedirect", Create<UpsertSeoRedirectDto>(source => source.ToSeoRedirect()), [] },
            { "CreateUser > AppUser", Create<CreateUser>(source => source.ToAppUser()), [] },
            { "LoginUser > AppUser", Create<LoginUser>(source => source.ToAppUser()), [] },
            { "PaymentMethod > GetPaymentMethod", Create<PaymentMethod>(source => source.ToGetPaymentMethod()), [] },
        };

        [Theory]
        [MemberData(nameof(Mappings), DisableDiscoveryEnumeration = true)]
        public void EveryPropertyWithTheSameName_IsCopied(string mapping, Func<(object Source, object Destination)> map, string[] ignored)
        {
            var (source, destination) = map();
            var compared = 0;

            foreach (var target in destination.GetType().GetProperties())
            {
                var origin = source.GetType().GetProperty(target.Name);
                if (origin is null || !IsScalar(origin.PropertyType))
                {
                    continue;
                }

                var expected = Comparable(origin.GetValue(source));
                var actual = Comparable(target.GetValue(destination));
                if (ignored.Contains(target.Name))
                {
                    Assert.NotEqual(expected, actual);
                    continue;
                }

                Assert.True(Equals(expected, actual), $"{mapping}: {target.Name} is '{actual}', expected '{expected}'.");
                compared++;
            }

            Assert.True(compared > 0, $"{mapping}: nothing was compared.");
        }

        [Fact]
        public void NullSources_MapToNullOrAnEmptyList()
        {
            Assert.Null(((Product?)null).ToGetProduct());
            Assert.Null(((Category?)null).ToGetCategory());
            Assert.Null(((Product?)null).ToProductSeoDto());
            Assert.Null(((SeoSettings?)null).ToSeoSettingsDto());
            Assert.Null(((CreateUser?)null).ToAppUser());
            Assert.Null(((PaymentMethod?)null).ToGetPaymentMethod());

            Assert.Empty(((IEnumerable<Product>?)null).ToGetProducts());
            Assert.Empty(((IEnumerable<Category>?)null).ToGetCategories());
            Assert.Empty(((IEnumerable<CatalogProductReadModel>?)null).ToGetCatalogProducts());
            Assert.Empty(((IEnumerable<SeoRedirect>?)null).ToSeoRedirectDtos());
            Assert.Empty(((IEnumerable<PaymentMethod>?)null).ToGetPaymentMethods());

            var category = new Category { Name = "Kept" };
            ((UpdateCategory?)null).ApplyTo(category);
            Assert.Equal("Kept", category.Name);
        }

        [Fact]
        public void ToAppUser_NeverCopiesThePassword()
        {
            var user = new CreateUser { Email = "a@example.com", Password = "secret", ConfirmPassword = "secret", FullName = "A" }.ToAppUser();

            Assert.Equal(("a@example.com", "A"), (user.Email, user.FullName));
            Assert.Null(user.PasswordHash);
            Assert.Null(user.UserName);
        }

        private static Func<(object Source, object Destination)> Create<TSource>(Func<TSource, object> map)
            where TSource : class
        {
            return () =>
            {
                var source = Populated<TSource>();
                return (source, map(source));
            };
        }

        private static Func<(object Source, object Destination)> Apply<TSource, TDestination>(Action<TSource, TDestination> apply)
            where TSource : class
            where TDestination : class, new()
        {
            return () =>
            {
                var source = Populated<TSource>();
                var destination = new TDestination();
                apply(source, destination);
                return (source, destination);
            };
        }

        // Every scalar gets a value that differs from the default of both sides.
        private static T Populated<T>()
            where T : class
        {
            var instance = Activator.CreateInstance<T>();
            var number = 1;
            foreach (var property in typeof(T).GetProperties().Where(property => property.CanWrite && IsScalar(property.PropertyType)))
            {
                property.SetValue(instance, Value(property, number++));
            }

            return instance;
        }

        private static object Value(PropertyInfo property, int number)
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type == typeof(string)) return $"{property.Name}-{number}";
            if (type == typeof(Guid)) return Guid.NewGuid();
            if (type == typeof(DateTime)) return new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(number);
            if (type == typeof(decimal)) return number + 0.5m;
            if (type.IsEnum) return Enum.GetValues(type).GetValue(1)!;
            // The published flag gates the SEO fields, so it stays on; the robots flags default to true.
            if (type == typeof(bool)) return property.Name is not ("RobotsIndex" or "RobotsFollow" or "IsActive");
            return Convert.ChangeType(number + 1000, type);
        }

        private static bool IsScalar(Type type)
        {
            return type == typeof(string) || (Nullable.GetUnderlyingType(type) ?? type).IsValueType;
        }

        private static object? Comparable(object? value)
        {
            return value is Enum ? Convert.ToInt32(value) : value;
        }
    }
}
