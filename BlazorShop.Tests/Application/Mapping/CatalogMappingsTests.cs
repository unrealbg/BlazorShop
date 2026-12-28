namespace BlazorShop.Tests.Application.Mapping
{
    using System.Text.Json;
    using System.Text.Json.Serialization;

    using BlazorShop.Application.DTOs.Product;
    using BlazorShop.Application.DTOs.Product.ProductVariant;
    using BlazorShop.Application.Mapping;
    using BlazorShop.Domain.Entities;

    using Xunit;

    public sealed class CatalogMappingsTests
    {
        // The options that the API registers for its controllers.
        private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
        {
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
        };

        [Fact]
        public void ToGetProduct_MapsCategoryAndVariants()
        {
            var category = new Category { Id = Guid.NewGuid(), Name = "Shoes", Slug = "shoes" };
            var variant = new ProductVariant
            {
                Id = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                Sku = "SKU-1",
                SizeScale = SizeScale.ShoesEU,
                SizeValue = "42",
                Price = 12.5m,
                Stock = 3,
                Color = "Red",
                IsDefault = true,
            };
            var product = new Product { Id = variant.ProductId, Quantity = 7, CategoryId = category.Id, Category = category, Variants = [variant] };

            var result = product.ToGetProduct();

            Assert.Equal(7, result.Quantity);
            Assert.Equal(product.CreatedOn, result.CreatedOn);
            Assert.Equal(category.Id, result.Category!.Id);
            Assert.Equal("shoes", result.Category.Slug);
            Assert.Equivalent(
                new GetProductVariant
                {
                    Id = variant.Id,
                    ProductId = variant.ProductId,
                    Sku = "SKU-1",
                    SizeScale = (int)SizeScale.ShoesEU,
                    SizeValue = "42",
                    Price = 12.5m,
                    Stock = 3,
                    Color = "Red",
                    IsDefault = true,
                },
                Assert.Single(result.Variants),
                strict: true);
        }

        [Fact]
        public void ToGetProduct_WhenNotPublished_HidesSeoFieldsAndRestoresRobotsDefaults()
        {
            var product = new Product
            {
                Name = "Draft",
                Slug = "draft",
                MetaTitle = "Draft",
                MetaDescription = "Draft",
                CanonicalUrl = "https://shop.example.com/draft",
                OgTitle = "Draft",
                OgDescription = "Draft",
                OgImage = "https://shop.example.com/draft.png",
                SeoContent = "Draft",
                RobotsIndex = false,
                RobotsFollow = false,
                IsPublished = false,
            };

            Assert.Equivalent(new GetProduct { Name = "Draft", CreatedOn = product.CreatedOn }, product.ToGetProduct(), strict: true);
        }

        [Fact]
        public void ToGetProduct_WithEntityFrameworkCycle_KeepsReferencesAndJsonShape()
        {
            var category = new Category { Id = Guid.NewGuid(), Name = "Shoes" };
            var product = new Product { Id = Guid.NewGuid(), Category = category };
            category.Products = [product];

            var result = product.ToGetProduct();

            Assert.Same(result, Assert.Single(result.Category!.Products!));
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, ApiJson));
            var nested = json.RootElement.GetProperty("category").GetProperty("products");
            Assert.Equal(JsonValueKind.Null, Assert.Single(nested.EnumerateArray()).ValueKind);
        }

        [Fact]
        public void ToGetProducts_MapsASharedCategoryOnce()
        {
            var category = new Category { Name = "Shoes" };

            var result = new[] { new Product { Category = category }, new Product { Category = category } }.ToGetProducts();

            Assert.Same(result[0].Category, result[1].Category);
        }

        [Fact]
        public void MissingNestedCollections_BecomeEmptyLists()
        {
            Assert.Empty(new Product { Variants = null! }.ToGetProduct().Variants);

            var products = new Category { Products = null }.ToGetCategory().Products;
            Assert.NotNull(products);
            Assert.Empty(products);
        }

        [Fact]
        public void NullElements_StayInTheList()
        {
            var result = new Product[] { null!, new() { Name = "Shoes" } }.ToGetProducts();

            Assert.Equal(2, result.Count);
            Assert.Null(result[0]);
            Assert.Equal("Shoes", result[1].Name);
        }

        [Fact]
        public void UpdateProduct_ApplyTo_KeepsStockAndUnmappedFields()
        {
            var createdOn = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
            var product = new Product { Quantity = 4, CreatedOn = createdOn, Slug = "kept", IsPublished = false };
            var request = new UpdateProduct { Id = Guid.NewGuid(), Name = "New", Description = "Text", Price = 5m, Image = "/a.png", Quantity = 99, CategoryId = Guid.NewGuid() };

            request.ApplyTo(product);

            Assert.Equal(
                (request.Id, "New", "Text", 5m, "/a.png", request.CategoryId),
                (product.Id, product.Name, product.Description, product.Price, product.Image, product.CategoryId));
            Assert.Equal((4, createdOn, "kept", false), (product.Quantity, product.CreatedOn, product.Slug, product.IsPublished));
        }

        [Fact]
        public void CreateRequests_IgnoreStock()
        {
            Assert.Equal(0, new CreateProduct { Quantity = 9 }.ToProduct().Quantity);

            var variant = new CreateProductVariant { Stock = 9, SizeScale = (int)SizeScale.ShoesEU }.ToProductVariant();
            Assert.Equal(0, variant.Stock);
            Assert.Equal(SizeScale.ShoesEU, variant.SizeScale);
        }

        [Fact]
        public void ToGetProductRecommendation_UsesCategoryNameWhenPresent()
        {
            Assert.Equal("Shoes", new Product { Category = new Category { Name = "Shoes" } }.ToGetProductRecommendation().CategoryName);
            Assert.Null(new Product().ToGetProductRecommendation().CategoryName);
        }
    }
}
