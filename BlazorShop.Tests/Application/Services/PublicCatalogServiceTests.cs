namespace BlazorShop.Tests.Application.Services
{
    using BlazorShop.Application.Services;
    using BlazorShop.Application.Services.Contracts;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.CategoryPersistence;
    using BlazorShop.Domain.Entities;

    using Moq;

    using Xunit;

    public class PublicCatalogServiceTests
    {
        private readonly Mock<ICategoryRepository> _categoryRepository = new();
        private readonly Mock<IProductReadRepository> _productReadRepository = new();
        private readonly Mock<ISlugService> _slugService = new();

        [Fact]
        public async Task GetPublishedProductBySlugAsync_NormalizesSlugBeforeLookup()
        {
            var product = new Product { Id = Guid.NewGuid(), Name = "Running Shoes", Slug = "running-shoes", IsPublished = true };

            _slugService.Setup(service => service.NormalizeSlug("Running Shoes")).Returns("running-shoes");
            _productReadRepository.Setup(repository => repository.GetPublishedProductBySlugAsync("running-shoes")).ReturnsAsync(product);

            var service = CreateService();

            var result = await service.GetPublishedProductBySlugAsync("Running Shoes");

            Assert.NotNull(result);
            Assert.Equal(product.Id, result!.Id);
            Assert.Equal("running-shoes", result.Slug);
            _productReadRepository.Verify(repository => repository.GetPublishedProductBySlugAsync("running-shoes"), Times.Once);
        }

        [Fact]
        public async Task GetPublishedCategoryPageBySlugAsync_ReturnsCategoryAndProducts()
        {
            var category = new Category { Id = Guid.NewGuid(), Name = "Shoes", Slug = "shoes", IsPublished = true };
            var products = new List<CatalogProductReadModel>
            {
                new() { Id = Guid.NewGuid(), Name = "Running Shoes", Slug = "running-shoes", CategoryId = category.Id },
            };

            _slugService.Setup(service => service.NormalizeSlug("Shoes")).Returns("shoes");
            _categoryRepository.Setup(repository => repository.GetPublishedCategoryBySlugAsync("shoes")).ReturnsAsync(category);
            _productReadRepository.Setup(repository => repository.GetPublishedProductsByCategoryAsync(category.Id)).ReturnsAsync(products);

            var service = CreateService();

            var result = await service.GetPublishedCategoryPageBySlugAsync("Shoes");

            Assert.NotNull(result);
            Assert.Equal("shoes", result!.Category.Slug);
            Assert.Single(result.Products);
            Assert.Equal("running-shoes", result.Products[0].Slug);
        }

        [Fact]
        public async Task GetPublishedCategoryPageBySlugAsync_ReturnsNullWhenCategoryIsMissing()
        {
            _slugService.Setup(service => service.NormalizeSlug("Missing Category")).Returns("missing-category");
            _categoryRepository.Setup(repository => repository.GetPublishedCategoryBySlugAsync("missing-category")).ReturnsAsync((Category?)null);

            var service = CreateService();

            var result = await service.GetPublishedCategoryPageBySlugAsync("Missing Category");

            Assert.Null(result);
            _productReadRepository.Verify(repository => repository.GetPublishedProductsByCategoryAsync(It.IsAny<Guid>()), Times.Never);
        }

        [Fact]
        public async Task GetPublishedSitemapAsync_WaitsForCategoryQueryBeforeStartingProductQuery()
        {
            var categoryCompletion = new TaskCompletionSource<IReadOnlyList<PublishedCategorySitemapEntryReadModel>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            _categoryRepository
                .Setup(repository => repository.GetPublishedCategorySitemapEntriesAsync())
                .Returns(categoryCompletion.Task);
            _productReadRepository
                .Setup(repository => repository.GetPublishedProductSitemapEntriesAsync())
                .ReturnsAsync([]);

            var service = CreateService();
            var resultTask = service.GetPublishedSitemapAsync();

            _productReadRepository.Verify(
                repository => repository.GetPublishedProductSitemapEntriesAsync(),
                Times.Never);

            categoryCompletion.SetResult([]);
            var result = await resultTask;

            Assert.Empty(result.Categories);
            Assert.Empty(result.Products);
            _productReadRepository.Verify(
                repository => repository.GetPublishedProductSitemapEntriesAsync(),
                Times.Once);
        }

        private PublicCatalogService CreateService()
        {
            return new PublicCatalogService(
                _categoryRepository.Object,
                _productReadRepository.Object,
                _slugService.Object);
        }
    }
}
