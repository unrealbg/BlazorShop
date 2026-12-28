namespace BlazorShop.Application.Services
{
    using BlazorShop.Application.DTOs.Category;
    using BlazorShop.Application.DTOs.Discovery;
    using BlazorShop.Application.DTOs.Product;
    using BlazorShop.Application.Mapping;
    using BlazorShop.Application.Services.Contracts;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.CategoryPersistence;

    public class PublicCatalogService : IPublicCatalogService
    {
        private readonly ICategoryRepository _categoryRepository;
        private readonly IProductReadRepository _productReadRepository;
        private readonly ISlugService _slugService;

        public PublicCatalogService(
            ICategoryRepository categoryRepository,
            IProductReadRepository productReadRepository,
            ISlugService slugService)
        {
            _categoryRepository = categoryRepository;
            _productReadRepository = productReadRepository;
            _slugService = slugService;
        }

        public async Task<IEnumerable<GetCategory>> GetPublishedCategoriesAsync()
        {
            var categories = await _categoryRepository.GetPublishedCategoriesAsync();
            return categories.Any() ? categories.ToGetCategories() : [];
        }

        public async Task<GetPublicCatalogSitemap> GetPublishedSitemapAsync()
        {
            var categories = await _categoryRepository.GetPublishedCategorySitemapEntriesAsync();
            var products = await _productReadRepository.GetPublishedProductSitemapEntriesAsync();

            return new GetPublicCatalogSitemap
            {
                Categories = categories
                    .Select(category => new GetCategorySitemapEntry
                    {
                        Slug = category.Slug,
                        LastModifiedUtc = category.LastModifiedUtc,
                    })
                    .ToArray(),
                Products = products
                    .Select(product => new GetProductSitemapEntry
                    {
                        Slug = product.Slug,
                        LastModifiedUtc = product.LastModifiedUtc,
                    })
                    .ToArray(),
            };
        }

        public async Task<PagedResult<GetCatalogProduct>> GetPublishedCatalogPageAsync(ProductCatalogQuery query)
        {
            var result = await _productReadRepository.GetPublishedCatalogPageAsync(query);
            var mappedItems = result.Items.ToGetCatalogProducts();

            return new PagedResult<GetCatalogProduct>
            {
                Items = mappedItems,
                PageNumber = result.PageNumber,
                PageSize = result.PageSize,
                TotalCount = result.TotalCount,
            };
        }

        public async Task<GetProduct?> GetPublishedProductByIdAsync(Guid id)
        {
            if (id == Guid.Empty)
            {
                return null;
            }

            var product = await _productReadRepository.GetPublishedProductDetailsByIdAsync(id);
            return product is null ? null : product.ToGetProduct();
        }

        public async Task<GetProduct?> GetPublishedProductBySlugAsync(string slug)
        {
            var normalizedSlug = NormalizeSlug(slug);
            if (normalizedSlug is null)
            {
                return null;
            }

            var product = await _productReadRepository.GetPublishedProductBySlugAsync(normalizedSlug);
            return product is null ? null : product.ToGetProduct();
        }

        public async Task<GetCategory?> GetPublishedCategoryByIdAsync(Guid id)
        {
            if (id == Guid.Empty)
            {
                return null;
            }

            var category = await _categoryRepository.GetPublishedCategoryByIdAsync(id);
            return category is null ? null : category.ToGetCategory();
        }

        public async Task<IReadOnlyList<GetCatalogProduct>> GetPublishedProductsByCategoryAsync(Guid categoryId)
        {
            if (categoryId == Guid.Empty)
            {
                return [];
            }

            var products = await _productReadRepository.GetPublishedProductsByCategoryAsync(categoryId);
            return products.Count > 0 ? products.ToGetCatalogProducts() : [];
        }

        public async Task<GetCategoryPage?> GetPublishedCategoryPageBySlugAsync(string slug)
        {
            var normalizedSlug = NormalizeSlug(slug);
            if (normalizedSlug is null)
            {
                return null;
            }

            var category = await _categoryRepository.GetPublishedCategoryBySlugAsync(normalizedSlug);
            if (category is null)
            {
                return null;
            }

            var products = await _productReadRepository.GetPublishedProductsByCategoryAsync(category.Id);

            return new GetCategoryPage
            {
                Category = category.ToGetCategory(),
                Products = products.ToGetCatalogProducts(),
            };
        }

        private string? NormalizeSlug(string slug)
        {
            var normalizedSlug = _slugService.NormalizeSlug(slug);
            return string.IsNullOrWhiteSpace(normalizedSlug) ? null : normalizedSlug;
        }
    }
}
