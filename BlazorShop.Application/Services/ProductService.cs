namespace BlazorShop.Application.Services
{
    using System.Text.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.DTOs.Product;
    using BlazorShop.Application.Mapping;
    using BlazorShop.Application.Services.Contracts;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Entities;

    public class ProductService : IProductService
    {
        private readonly IProductReadRepository _productReadRepository;
        private readonly IGenericRepository<Product> _productRepository;
        private readonly IProductInventoryTopologyRepository _inventoryTopologyRepository;
        private readonly IAdminAuditService? _auditService;

        public ProductService(
            IProductReadRepository productReadRepository,
            IGenericRepository<Product> productRepository,
            IProductInventoryTopologyRepository inventoryTopologyRepository,
            IAdminAuditService? auditService = null)
        {
            _productReadRepository = productReadRepository;
            _productRepository = productRepository;
            _inventoryTopologyRepository = inventoryTopologyRepository;
            _auditService = auditService;
        }

        public async Task<IEnumerable<GetProduct>> GetAllAsync()
        {
            var result = await _productReadRepository.GetCatalogProductsAsync();

            var mappedData = result.ToGetProducts();

            return result.Any() ? mappedData : [];
        }

        public async Task<PagedResult<GetCatalogProduct>> GetCatalogPageAsync(ProductCatalogQuery query)
        {
            var result = await _productReadRepository.GetCatalogPageAsync(query);
            var mappedItems = result.Items.ToGetCatalogProducts();

            return new PagedResult<GetCatalogProduct>
            {
                Items = mappedItems,
                PageNumber = result.PageNumber,
                PageSize = result.PageSize,
                TotalCount = result.TotalCount,
            };
        }

        public async Task<GetProduct?> GetByIdAsync(Guid id)
        {
            var result = await _productReadRepository.GetProductDetailsByIdAsync(id);
            return result != null ? result.ToGetProduct() : null;
        }

        public async Task<ServiceResponse> AddAsync(CreateProduct product)
        {
            var mappedData = product.ToProduct();
            mappedData.Quantity = 0;
            int result = await _productRepository.AddAsync(mappedData);

            if (result <= 0)
            {
                return new ServiceResponse(false, "Product not added");
            }

            await LogAsync("Product.Created", mappedData.Id, $"Product {mappedData.Name} created.", new { mappedData.Name, mappedData.Price, mappedData.Quantity });
            return new ServiceResponse(true, "Product added successfully", mappedData.Id);
        }

        public async Task<ServiceResponse> UpdateAsync(UpdateProduct product)
        {
            var existingProduct = await _productRepository.GetByIdAsync(product.Id);

            if (existingProduct is null)
            {
                return new ServiceResponse(false, "Product not found");
            }

            var currentQuantity = existingProduct.Quantity;
            product.ApplyTo(existingProduct);
            existingProduct.Quantity = currentQuantity;
            int result = await _productRepository.UpdateAsync(existingProduct);

            if (result <= 0)
            {
                return new ServiceResponse(false, "Product not found");
            }

            await LogAsync("Product.Updated", existingProduct.Id, $"Product {existingProduct.Name} updated.", new { existingProduct.Name, existingProduct.Price, existingProduct.Quantity });
            return new ServiceResponse(true, "Product updated successfully");
        }

        public async Task<ServiceResponse> DeleteAsync(Guid id)
        {
            var result = await _inventoryTopologyRepository.DeleteProductAsync(id);

            if (!result.Success)
            {
                return new ServiceResponse(false, result.Message);
            }

            await LogAsync("Product.Deleted", id, $"Product {result.ProductName ?? id.ToString()} deleted.", new { Name = result.ProductName });
            return new ServiceResponse(true, "Product deleted successfully");
        }

        private async Task LogAsync(string action, Guid entityId, string summary, object metadata)
        {
            if (_auditService is null)
            {
                return;
            }

            await _auditService.LogAsync(new CreateAdminAuditLogDto
            {
                Action = action,
                EntityType = "Product",
                EntityId = entityId.ToString(),
                Summary = summary,
                MetadataJson = JsonSerializer.Serialize(metadata),
            });
        }
    }
}
