namespace BlazorShop.Tests.Application.Services
{
    using BlazorShop.Application.DTOs.Product.ProductVariant;
    using BlazorShop.Application.Mapping;
    using BlazorShop.Application.Services;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Entities;

    using Moq;

    using Xunit;

    public sealed class ProductVariantServiceTests
    {
        [Fact]
        public async Task UpdateAsync_DoesNotMutateStock()
        {
            var variantId = Guid.NewGuid();
            var request = new UpdateProductVariant { Id = variantId, ProductId = Guid.NewGuid(), Stock = 4 };
            var existing = new ProductVariant { Id = variantId, ProductId = request.ProductId, Stock = 1 };
            var repository = new Mock<IGenericRepository<ProductVariant>>();
            repository.Setup(item => item.GetByIdAsync(variantId)).ReturnsAsync(existing);
            repository.Setup(item => item.UpdateAsync(existing)).ReturnsAsync(1);
            var topologyRepository = new Mock<IProductInventoryTopologyRepository>();
            var service = new ProductVariantService(repository.Object, topologyRepository.Object);

            var result = await service.UpdateAsync(request);

            Assert.True(result.Success);
            Assert.Equal(1, existing.Stock);
            repository.Verify(item => item.UpdateAsync(existing), Times.Once);
        }

        [Fact]
        public async Task UpdateAsync_DoesNotAllowChangingProductId()
        {
            var variantId = Guid.NewGuid();
            var originalProductId = Guid.NewGuid();
            var existing = new ProductVariant
            {
                Id = variantId,
                ProductId = originalProductId,
                Stock = 3,
            };
            var request = new UpdateProductVariant
            {
                Id = variantId,
                ProductId = Guid.NewGuid(),
                Stock = 9,
            };
            var repository = new Mock<IGenericRepository<ProductVariant>>();
            repository.Setup(item => item.GetByIdAsync(variantId)).ReturnsAsync(existing);
            var topologyRepository = new Mock<IProductInventoryTopologyRepository>();
            var service = new ProductVariantService(repository.Object, topologyRepository.Object);

            var result = await service.UpdateAsync(request);

            Assert.False(result.Success);
            Assert.Equal("A product variant cannot be moved to another product", result.Message);
            Assert.Equal(originalProductId, existing.ProductId);
            Assert.Equal(3, existing.Stock);
            repository.Verify(item => item.UpdateAsync(It.IsAny<ProductVariant>()), Times.Never);
        }

        [Fact]
        public void UpdateMapping_DoesNotMutateStockOrProductId()
        {
            var originalProductId = Guid.NewGuid();
            var destination = new ProductVariant
            {
                Id = Guid.NewGuid(),
                ProductId = originalProductId,
                Stock = 3,
            };
            var source = new UpdateProductVariant
            {
                Id = destination.Id,
                ProductId = Guid.NewGuid(),
                Stock = 9,
            };

            source.ApplyTo(destination);

            Assert.Equal(originalProductId, destination.ProductId);
            Assert.Equal(3, destination.Stock);
        }

        [Fact]
        public async Task AddAsync_CreatesVariantWithZeroStock()
        {
            var request = new CreateProductVariant { ProductId = Guid.NewGuid(), Stock = 9 };
            ProductVariant? added = null;
            var repository = new Mock<IGenericRepository<ProductVariant>>();
            var topologyRepository = new Mock<IProductInventoryTopologyRepository>();
            topologyRepository
                .Setup(item => item.AddVariantAsync(It.IsAny<ProductVariant>(), It.IsAny<CancellationToken>()))
                .Callback((ProductVariant variant, CancellationToken _) => added = variant)
                .ReturnsAsync(new ProductInventoryTopologyResult(true, "Variant added successfully"));
            var service = new ProductVariantService(repository.Object, topologyRepository.Object);

            var result = await service.AddAsync(request);

            Assert.True(result.Success);
            Assert.NotNull(added);
            Assert.NotEqual(Guid.Empty, added.Id);
            Assert.Equal(request.ProductId, added.ProductId);
            Assert.Equal(0, added.Stock);
            topologyRepository.Verify(
                item => item.AddVariantAsync(It.IsAny<ProductVariant>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }
    }
}
