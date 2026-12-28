namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using BlazorShop.Domain.Entities.Payment;

using Xunit;

using static RefreshEligibilityHttpTests;

/// <summary>The staff note on an order must never reach a customer endpoint.</summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OrderAdminNotePrivacyHttpTests(PostgreSqlFixture database) : IAsyncLifetime
{
    private const string Note = "Internal: suspected chargeback, call before shipping";
    private const string CustomerOrdersPath = "/api/cart/user/orders";

    public Task InitializeAsync() => database.ResetDatabaseAsync();

    public Task DisposeAsync() => database.ResetDatabaseAsync();

    [Theory]
    [InlineData("User")]
    [InlineData("Admin")]
    public async Task CustomerOrders_NeverContainTheAdminNote_WhileAdminOrdersReturnItExactly(string customerRole)
    {
        await using var api = await IdentityHttpHost.CreateAsync(database.ConnectionString);
        var customer = await api.CreateUserAsync(customerRole);
        var customerSession = await api.LoginAsync(customer);
        var adminSession = await api.LoginAsync(await api.CreateUserAsync("Admin"));
        var order = new Order
        {
            UserId = customer.Id,
            Reference = "NOTE-1",
            Currency = "EUR",
            TotalAmount = 20m,
            SubtotalAmount = 20m,
            AdminNote = Note,
            Lines = [new OrderLine { ProductId = Guid.NewGuid(), ProductNameSnapshot = "Runner", Quantity = 2, UnitPrice = 10m, LineTotal = 20m }],
        };
        await using (var db = database.CreateContext())
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync();
        }

        var (customerStatus, customerBody) = await GetAsync(api, CustomerOrdersPath, customerSession);
        Assert.Equal(HttpStatusCode.OK, customerStatus);
        Assert.DoesNotContain("Internal:", customerBody, StringComparison.Ordinal);
        using (var customerOrders = JsonDocument.Parse(customerBody))
        {
            var listed = Assert.Single(customerOrders.RootElement.EnumerateArray());
            Assert.Equal("NOTE-1", listed.GetProperty("reference").GetString());
            Assert.Equal(JsonValueKind.Null, listed.GetProperty("adminNote").ValueKind);
            Assert.False(listed.GetProperty("requiresPaymentAttention").GetBoolean());
        }

        // There is no customer detail route; adding one must come with the same guarantee.
        var (detailStatus, detailBody) = await GetAsync(api, $"{CustomerOrdersPath}/{order.Id}", customerSession);
        Assert.Equal(HttpStatusCode.NotFound, detailStatus);
        Assert.DoesNotContain("Internal:", detailBody, StringComparison.Ordinal);

        var (listStatus, adminList) = await GetAsync(api, "/api/admin/orders", adminSession);
        Assert.Equal(HttpStatusCode.OK, listStatus);
        using (var page = JsonDocument.Parse(adminList))
        {
            var listed = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(Note, listed.GetProperty("adminNote").GetString());
        }

        var (adminDetailStatus, adminDetail) = await GetAsync(api, $"/api/admin/orders/{order.Id}", adminSession);
        Assert.Equal(HttpStatusCode.OK, adminDetailStatus);
        using (var detail = JsonDocument.Parse(adminDetail))
        {
            Assert.Equal(Note, detail.RootElement.GetProperty("adminNote").GetString());
        }

        if (customerRole == "User")
        {
            foreach (var path in new[] { "/api/admin/orders", $"/api/admin/orders/{order.Id}" })
            {
                var (status, body) = await GetAsync(api, path, customerSession);
                Assert.Equal(HttpStatusCode.Forbidden, status);
                Assert.DoesNotContain("Internal:", body, StringComparison.Ordinal);
            }
        }
    }

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(IdentityHttpHost api, string path, Session session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await api.SendRawAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
