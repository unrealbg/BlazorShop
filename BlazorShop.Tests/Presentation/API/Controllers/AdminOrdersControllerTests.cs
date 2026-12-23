namespace BlazorShop.Tests.Presentation.API.Controllers
{
    using BlazorShop.API.Controllers;
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Contracts.Admin;

    using Microsoft.AspNetCore.Authorization;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.Mvc;

    using Moq;

    using Xunit;

    // AdminOrdersController replaces the removed CartController tracking and shipping-status routes.
    public class AdminOrdersControllerTests
    {
        [Fact]
        public void Controller_RequiresTheAdminRole()
        {
            var authorize = Assert.Single(typeof(AdminOrdersController).GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).Cast<AuthorizeAttribute>());
            Assert.Equal("Admin", authorize.Roles);
        }

        [Theory]
        [InlineData("tracking", ServiceResponseType.Success, StatusCodes.Status200OK)]
        [InlineData("tracking", ServiceResponseType.ValidationError, StatusCodes.Status400BadRequest)]
        [InlineData("tracking", ServiceResponseType.NotFound, StatusCodes.Status404NotFound)]
        [InlineData("tracking", ServiceResponseType.Conflict, StatusCodes.Status409Conflict)]
        [InlineData("shipping-status", ServiceResponseType.Success, StatusCodes.Status200OK)]
        [InlineData("shipping-status", ServiceResponseType.ValidationError, StatusCodes.Status400BadRequest)]
        [InlineData("shipping-status", ServiceResponseType.NotFound, StatusCodes.Status404NotFound)]
        [InlineData("shipping-status", ServiceResponseType.Conflict, StatusCodes.Status409Conflict)]
        public async Task FulfillmentUpdates_MapServiceOutcomesToStatusCodes(string action, ServiceResponseType responseType, int expectedStatusCode)
        {
            var response = new ServiceResponse<GetOrder>(responseType == ServiceResponseType.Success, "outcome")
            {
                ResponseType = responseType,
            };
            var service = new Mock<IAdminOrderService>();
            service.Setup(item => item.UpdateTrackingAsync(It.IsAny<Guid>(), It.IsAny<UpdateTrackingRequest>())).ReturnsAsync(response);
            service.Setup(item => item.UpdateShippingStatusAsync(It.IsAny<Guid>(), It.IsAny<UpdateShippingStatusRequest>())).ReturnsAsync(response);
            var controller = new AdminOrdersController(service.Object);

            var result = action == "tracking"
                ? await controller.UpdateTracking(Guid.NewGuid(), new UpdateTrackingRequest { Carrier = "UPS" })
                : await controller.UpdateShippingStatus(Guid.NewGuid(), new UpdateShippingStatusRequest { FulfillmentStatus = "Shipped" });

            var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
            Assert.Equal(expectedStatusCode, objectResult.StatusCode);
        }
    }
}
