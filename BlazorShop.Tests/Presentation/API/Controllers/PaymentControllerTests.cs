namespace BlazorShop.Tests.Presentation.API.Controllers
{
    using BlazorShop.API.Controllers;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Contracts.Payment;

    using Microsoft.AspNetCore.Mvc;
    using Microsoft.AspNetCore.Mvc.Routing;

    using Moq;

    using Xunit;

    public class PaymentControllerTests
    {
        [Fact]
        public void Routes_ExposeOnlyPaymentMethods_WithoutThePayPalCaptureStub()
        {
            var routeTemplates = typeof(PaymentController)
                .GetMethods()
                .SelectMany(method => method.GetCustomAttributes(typeof(HttpMethodAttribute), inherit: true))
                .Cast<HttpMethodAttribute>()
                .Select(attribute => attribute.Template)
                .ToArray();

            Assert.Equal("methods", Assert.Single(routeTemplates));
        }

        [Fact]
        public async Task GetPaymentMethods_ReturnsTheSupportedMethods()
        {
            var methods = new[] { new GetPaymentMethod { Id = Guid.NewGuid(), Name = "Credit Card" } };
            var paymentMethodService = new Mock<IPaymentMethodService>();
            paymentMethodService.Setup(service => service.GetPaymentMethodsAsync()).ReturnsAsync(methods);
            var controller = new PaymentController(paymentMethodService.Object);

            var result = await controller.GetPaymentMethods();

            var ok = Assert.IsType<OkObjectResult>(result.Result);
            Assert.Same(methods, ok.Value);
        }
    }
}
