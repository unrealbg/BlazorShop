namespace BlazorShop.Tests.Presentation.API
{
    using System.Net;

    using BlazorShop.API.Controllers;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Contracts.Payment;

    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.Routing;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;

    using Moq;

    using Xunit;

    // The unaudited admin order routes on CartController and the anonymous PayPal capture stub are
    // gone from the API's real route table; admin order work goes through AdminOrdersController.
    public sealed class LegacyEndpointRemovalHttpTests
    {
        [Theory]
        [InlineData("GET", "/api/cart/orders")]
        [InlineData("PUT", "/api/cart/orders/0f8fad5b-d9cb-469f-a165-70867728950e/tracking")]
        [InlineData("PUT", "/api/cart/orders/0f8fad5b-d9cb-469f-a165-70867728950e/shipping-status")]
        [InlineData("GET", "/api/payment/paypal/capture?token=any-token")]
        public async Task RemovedRoutes_ReturnNotFound(string method, string path)
        {
            await using var host = await ApiRouteHost.StartAsync();

            using var response = await host.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task RouteTable_KeepsCustomerAndAdminOrderRoutes_WithoutLegacyOnes()
        {
            await using var host = await ApiRouteHost.StartAsync();

            var routes = host.Routes();

            Assert.Contains("GET api/Cart/user/orders", routes);
            Assert.Contains("POST api/Cart/checkout", routes);
            Assert.Contains("GET api/Payment/methods", routes);
            Assert.Contains("GET api/admin/orders", routes);
            Assert.Contains("PUT api/admin/orders/{id:guid}/tracking", routes);
            Assert.Contains("PUT api/admin/orders/{id:guid}/shipping-status", routes);
            Assert.DoesNotContain(routes, route => route.StartsWith("GET api/Cart/orders", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(routes, route => route.StartsWith("PUT api/Cart/orders", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(routes, route => route.Contains("paypal", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task KeptAnonymousRoute_StillAnswers()
        {
            await using var host = await ApiRouteHost.StartAsync();

            using var response = await host.Client.GetAsync("/api/payment/methods");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private sealed class ApiRouteHost(WebApplication app, HttpClient client) : IAsyncDisposable
        {
            public HttpClient Client => client;

            public static async Task<ApiRouteHost> StartAsync()
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
                builder.WebHost.UseTestServer();
                builder.Logging.ClearProviders();
                var paymentMethods = new Mock<IPaymentMethodService>();
                paymentMethods.Setup(service => service.GetPaymentMethodsAsync())
                    .ReturnsAsync([new GetPaymentMethod { Id = Guid.NewGuid(), Name = "Credit Card" }]);
                builder.Services.AddSingleton(paymentMethods.Object);
                builder.Services.AddControllers().AddApplicationPart(typeof(CartController).Assembly);

                var app = builder.Build();
                app.MapControllers();
                await app.StartAsync();
                return new ApiRouteHost(app, app.GetTestClient());
            }

            public IReadOnlyList<string> Routes()
            {
                return app.Services.GetRequiredService<EndpointDataSource>().Endpoints
                    .OfType<RouteEndpoint>()
                    .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                        .Select(method => $"{method} {endpoint.RoutePattern.RawText}"))
                    .ToArray();
            }

            public async ValueTask DisposeAsync()
            {
                client.Dispose();
                await app.DisposeAsync();
            }
        }
    }
}
