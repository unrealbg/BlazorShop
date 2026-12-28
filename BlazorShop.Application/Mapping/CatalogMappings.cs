namespace BlazorShop.Application.Mapping
{
    using System.Diagnostics.CodeAnalysis;

    using BlazorShop.Application.DTOs.Category;
    using BlazorShop.Application.DTOs.Product;
    using BlazorShop.Application.DTOs.Product.ProductVariant;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Entities;

    public static class CatalogMappings
    {
        [return: NotNullIfNotNull(nameof(source))]
        public static Category? ToCategory(this CreateCategory? source)
        {
            return source is null ? null : new Category { Name = source.Name };
        }

        public static void ApplyTo(this UpdateCategory? source, Category destination)
        {
            if (source is null)
            {
                return;
            }

            destination.Id = source.Id;
            destination.Name = source.Name;
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static GetCategory? ToGetCategory(this Category? source)
        {
            return MapCategory(source, NewReferenceMap());
        }

        public static List<GetCategory> ToGetCategories(this IEnumerable<Category>? source)
        {
            var mapped = NewReferenceMap();
            return source.MapToList(category => MapCategory(category, mapped));
        }

        /// <summary>Stock is never taken from the request, so <see cref="Product.Quantity"/> is not mapped.</summary>
        [return: NotNullIfNotNull(nameof(source))]
        public static Product? ToProduct(this CreateProduct? source)
        {
            return source is null
                ? null
                : new Product
                {
                    Name = source.Name,
                    Description = source.Description,
                    Price = source.Price,
                    Image = source.Image,
                    CategoryId = source.CategoryId,
                };
        }

        /// <summary>Stock is never taken from the request, so <see cref="Product.Quantity"/> is not mapped.</summary>
        public static void ApplyTo(this UpdateProduct? source, Product destination)
        {
            if (source is null)
            {
                return;
            }

            destination.Id = source.Id;
            destination.Name = source.Name;
            destination.Description = source.Description;
            destination.Price = source.Price;
            destination.Image = source.Image;
            destination.CategoryId = source.CategoryId;
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static GetProduct? ToGetProduct(this Product? source)
        {
            return MapProduct(source, NewReferenceMap());
        }

        public static List<GetProduct> ToGetProducts(this IEnumerable<Product>? source)
        {
            var mapped = NewReferenceMap();
            return source.MapToList(product => MapProduct(product, mapped));
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static GetCatalogProduct? ToGetCatalogProduct(this CatalogProductReadModel? source)
        {
            return source is null
                ? null
                : new GetCatalogProduct
                {
                    Id = source.Id,
                    Slug = source.Slug,
                    Name = source.Name,
                    Description = source.Description,
                    Price = source.Price,
                    Image = source.Image,
                    CreatedOn = source.CreatedOn,
                    CategoryId = source.CategoryId,
                    CategoryName = source.CategoryName,
                    CategorySlug = source.CategorySlug,
                    HasVariants = source.HasVariants,
                };
        }

        public static List<GetCatalogProduct> ToGetCatalogProducts(this IEnumerable<CatalogProductReadModel>? source)
        {
            return source.MapToList(product => product.ToGetCatalogProduct());
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static GetProductRecommendation? ToGetProductRecommendation(this Product? source)
        {
            return source is null
                ? null
                : new GetProductRecommendation
                {
                    Id = source.Id,
                    Name = source.Name,
                    Image = source.Image,
                    Price = source.Price,
                    CategoryName = source.Category?.Name,
                };
        }

        public static List<GetProductRecommendation> ToGetProductRecommendations(this IEnumerable<Product>? source)
        {
            return source.MapToList(product => product.ToGetProductRecommendation());
        }

        /// <summary>Stock is never taken from the request, so <see cref="ProductVariant.Stock"/> is not mapped.</summary>
        [return: NotNullIfNotNull(nameof(source))]
        public static ProductVariant? ToProductVariant(this CreateProductVariant? source)
        {
            return source is null
                ? null
                : new ProductVariant
                {
                    ProductId = source.ProductId,
                    Sku = source.Sku,
                    SizeScale = (SizeScale)source.SizeScale,
                    SizeValue = source.SizeValue,
                    Price = source.Price,
                    Color = source.Color,
                    IsDefault = source.IsDefault,
                };
        }

        /// <summary>
        /// Neither <see cref="ProductVariant.Stock"/> nor <see cref="ProductVariant.ProductId"/> can change
        /// through an update, so they are not mapped.
        /// </summary>
        public static void ApplyTo(this UpdateProductVariant? source, ProductVariant destination)
        {
            if (source is null)
            {
                return;
            }

            destination.Id = source.Id;
            destination.Sku = source.Sku;
            destination.SizeScale = (SizeScale)source.SizeScale;
            destination.SizeValue = source.SizeValue;
            destination.Price = source.Price;
            destination.Color = source.Color;
            destination.IsDefault = source.IsDefault;
        }

        [return: NotNullIfNotNull(nameof(source))]
        public static GetProductVariant? ToGetProductVariant(this ProductVariant? source)
        {
            return source is null
                ? null
                : new GetProductVariant
                {
                    Id = source.Id,
                    ProductId = source.ProductId,
                    Sku = source.Sku,
                    SizeScale = (int)source.SizeScale,
                    SizeValue = source.SizeValue,
                    Price = source.Price,
                    Stock = source.Stock,
                    Color = source.Color,
                    IsDefault = source.IsDefault,
                };
        }

        public static List<GetProductVariant> ToGetProductVariants(this IEnumerable<ProductVariant>? source)
        {
            return source.MapToList(variant => variant.ToGetProductVariant());
        }

        // EF fixes up both sides of Product.Category and Category.Products, so the graph has cycles.
        // Each source object maps to one destination object per call: that ends the recursion and keeps
        // the shape that the API's IgnoreCycles serialization depends on.
        private static Dictionary<object, object> NewReferenceMap()
        {
            return new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
        }

        [return: NotNullIfNotNull(nameof(source))]
        private static GetCategory? MapCategory(Category? source, Dictionary<object, object> mapped)
        {
            if (source is null)
            {
                return null;
            }

            if (mapped.TryGetValue(source, out var existing))
            {
                return (GetCategory)existing;
            }

            var isPublished = source.IsPublished;
            var destination = new GetCategory
            {
                Id = source.Id,
                Name = source.Name,
                Slug = isPublished ? source.Slug : null,
                MetaTitle = isPublished ? source.MetaTitle : null,
                MetaDescription = isPublished ? source.MetaDescription : null,
                CanonicalUrl = isPublished ? source.CanonicalUrl : null,
                OgTitle = isPublished ? source.OgTitle : null,
                OgDescription = isPublished ? source.OgDescription : null,
                OgImage = isPublished ? source.OgImage : null,
                SeoContent = isPublished ? source.SeoContent : null,
                RobotsIndex = !isPublished || source.RobotsIndex,
                RobotsFollow = !isPublished || source.RobotsFollow,
            };

            // Registered before the products, because they refer back to this category.
            mapped.Add(source, destination);
            destination.Products = source.Products.MapToList(product => MapProduct(product, mapped));
            return destination;
        }

        [return: NotNullIfNotNull(nameof(source))]
        private static GetProduct? MapProduct(Product? source, Dictionary<object, object> mapped)
        {
            if (source is null)
            {
                return null;
            }

            if (mapped.TryGetValue(source, out var existing))
            {
                return (GetProduct)existing;
            }

            var isPublished = source.IsPublished;
            var destination = new GetProduct
            {
                Id = source.Id,
                Name = source.Name,
                Description = source.Description,
                Price = source.Price,
                Image = source.Image,
                Quantity = source.Quantity,
                CategoryId = source.CategoryId,
                CreatedOn = source.CreatedOn,
                Slug = isPublished ? source.Slug : null,
                MetaTitle = isPublished ? source.MetaTitle : null,
                MetaDescription = isPublished ? source.MetaDescription : null,
                CanonicalUrl = isPublished ? source.CanonicalUrl : null,
                OgTitle = isPublished ? source.OgTitle : null,
                OgDescription = isPublished ? source.OgDescription : null,
                OgImage = isPublished ? source.OgImage : null,
                SeoContent = isPublished ? source.SeoContent : null,
                RobotsIndex = !isPublished || source.RobotsIndex,
                RobotsFollow = !isPublished || source.RobotsFollow,
                Variants = source.Variants.ToGetProductVariants(),
            };

            // Registered before the category, because it refers back to this product.
            mapped.Add(source, destination);
            destination.Category = MapCategory(source.Category, mapped);
            return destination;
        }
    }
}
