namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using BlazorShop.Application.DTOs.Admin.Settings;
using BlazorShop.Domain.Contracts.Payment;
using BlazorShop.Tests.TestUtilities;

using Microsoft.EntityFrameworkCore;

using Xunit;

using static RefreshEligibilityHttpTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class ShippingSettingsHttpTests(PostgreSqlFixture database) : IAsyncLifetime
{
    private const string SettingsPath = "/api/admin/settings/shipping";
    private const string PolicyPath = "/api/cart/shipping-policy";

    public async Task InitializeAsync()
    {
        await database.ResetDatabaseAsync();
        await DisposeAsync();
    }

    public async Task DisposeAsync()
    {
        // Other tests rely on the default policy, and the shared reset keeps this table.
        await using var db = database.CreateContext();
        await db.AdminSettings.ExecuteDeleteAsync();
    }

    [Fact]
    public async Task AdminUpdate_IsStoredAudited_AndServedToTheCustomer()
    {
        await using var api = await IdentityHttpHost.CreateAsync(database.ConnectionString);
        var admin = await api.CreateUserAsync("Admin");
        var adminSession = await api.LoginAsync(admin);
        var customer = await api.LoginAsync(await api.CreateUserAsync("User"));

        Assert.Equal(new ShippingPolicy(4.99m, 100m, "EUR"), await GetPolicyAsync(api, customer));
        await using (var db = database.CreateContext())
        {
            Assert.Empty(await db.AdminSettings.ToListAsync());
        }

        using (var response = await SendAsync(api, HttpMethod.Put, SettingsPath, adminSession, new { standardShippingFee = 6.50m, freeShippingThreshold = 80m }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var payload = body.RootElement.GetProperty("payload");
            Assert.Equal(6.50m, payload.GetProperty("standardShippingFee").GetDecimal());
            Assert.Equal("EUR", payload.GetProperty("currency").GetString());
        }

        Assert.Equal(new ShippingPolicy(6.50m, 80m, "EUR"), await GetPolicyAsync(api, customer));

        // An empty threshold disables the offer.
        using (var response = await SendAsync(api, HttpMethod.Put, SettingsPath, adminSession, new UpdateShippingSettingsDto { StandardShippingFee = 0m }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(new ShippingPolicy(0m, null, "EUR"), await GetPolicyAsync(api, customer));
        using (var response = await SendAsync(api, HttpMethod.Get, "/api/admin/settings", adminSession))
        {
            var settings = await response.Content.ReadFromJsonAsync<AdminSettingsDto>();
            Assert.Equal((0m, null), (settings!.Shipping.StandardShippingFee, settings.Shipping.FreeShippingThreshold));
        }

        await using var assertion = database.CreateContext();
        var stored = await assertion.AdminSettings.SingleAsync();
        Assert.Equal((0m, null, admin.Id), (stored.StandardShippingFee, stored.FreeShippingThreshold, stored.UpdatedByUserId));
        var audit = await assertion.AdminAuditLogs
            .Where(entry => entry.Action == "AdminSettings.ShippingUpdated" && entry.ActorUserId == admin.Id)
            .OrderBy(entry => entry.CreatedOn)
            .ToListAsync();
        Assert.Equal(2, audit.Count);
        Assert.All(audit, entry => Assert.Equal(("AdminSettings", stored.Id.ToString()), (entry.EntityType, entry.EntityId)));
        using var metadata = JsonDocument.Parse(audit[0].MetadataJson!);
        Assert.Equal(6.50m, metadata.RootElement.GetProperty("StandardShippingFee").GetDecimal());
        Assert.Equal(4.99m, metadata.RootElement.GetProperty("PreviousStandardShippingFee").GetDecimal());
        Assert.Equal(100m, metadata.RootElement.GetProperty("PreviousFreeShippingThreshold").GetDecimal());
    }

    [Fact]
    public async Task InvalidOrUnauthorizedRequests_ChangeNothing()
    {
        await using var api = await IdentityHttpHost.CreateAsync(database.ConnectionString);
        var admin = await api.CreateUserAsync("Admin");
        var adminSession = await api.LoginAsync(admin);
        var customer = await api.LoginAsync(await api.CreateUserAsync("User"));

        foreach (var body in new object[]
        {
            new { freeShippingThreshold = 100m },
            new { standardShippingFee = -1m },
            new { standardShippingFee = 1000.01m },
            new { standardShippingFee = 4.999m },
            new { standardShippingFee = 4.99m, freeShippingThreshold = 0m },
        })
        {
            using var response = await SendAsync(api, HttpMethod.Put, SettingsPath, adminSession, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var valid = new UpdateShippingSettingsDto { StandardShippingFee = 1m };
        using (var response = await SendAsync(api, HttpMethod.Put, SettingsPath, customer, valid))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using (var response = await SendAsync(api, HttpMethod.Put, SettingsPath, session: null, valid))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using (var response = await SendAsync(api, HttpMethod.Get, PolicyPath, session: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        await using var db = database.CreateContext();
        Assert.Empty(await db.AdminSettings.ToListAsync());
        Assert.False(await db.AdminAuditLogs.AnyAsync(entry => entry.ActorUserId == admin.Id));
    }

    private static async Task<ShippingPolicy?> GetPolicyAsync(IdentityHttpHost api, Session session)
    {
        using var response = await SendAsync(api, HttpMethod.Get, PolicyPath, session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<ShippingPolicy>();
    }

    private static async Task<HttpResponseMessage> SendAsync(IdentityHttpHost api, HttpMethod method, string path, Session? session, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await api.SendRawAsync(request);
    }
}
