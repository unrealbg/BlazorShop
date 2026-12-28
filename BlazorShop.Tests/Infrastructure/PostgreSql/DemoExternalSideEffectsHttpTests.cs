namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using BlazorShop.Application.DTOs;
using BlazorShop.Application.DTOs.Payment;
using BlazorShop.Application.Options;
using BlazorShop.Application.Services.Payment;
using BlazorShop.Domain.Contracts.Payment;
using BlazorShop.Domain.Entities;
using BlazorShop.Domain.Entities.Payment;
using BlazorShop.Infrastructure.Data;
using BlazorShop.Infrastructure.Demo;
using BlazorShop.Testing;
using BlazorShop.Tests.TestUtilities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Moq;

using SessionService = Stripe.Checkout.SessionService;

using Xunit;

using static RefreshEligibilityHttpTests;

/// <summary>
/// Runs the real demo middleware, services and gateways with Stripe and SMTP enabled. Only the two
/// network edges are replaced: Stripe.net's SessionService and a loopback SMTP server.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class DemoExternalSideEffectsHttpTests(PostgreSqlFixture database) : IAsyncLifetime
{
    private const string SessionId = "cs_synthetic_isolation";

    private readonly Mock<SessionService> _stripe = new(MockBehavior.Strict);

    public Task InitializeAsync() => database.ResetDatabaseAsync();

    public Task DisposeAsync() => SetStoreShippingAsync(null);

    [Fact]
    public async Task DemoCheckout_RejectsCardWithoutCommerceState_AndSendsNoBankTransferEmail()
    {
        await using var smtp = new LoopbackSmtpSink();
        await using var api = await CreateHostAsync(smtp);
        var productId = await SeedProductAsync();
        await SetStoreShippingAsync(9.50m);
        var (credential, user) = await SessionObservationHttpTests.StartDemoAsync(api, "User");
        var session = await api.LoginAsync(user, credential);

        var demoMethods = await GetMethodsAsync(api, credential);
        Assert.DoesNotContain(demoMethods, method => method.Id == PaymentMethodIds.CreditCard);
        Assert.Contains(demoMethods, method => method.Id == PaymentMethodIds.BankTransfer);
        Assert.Contains(await GetMethodsAsync(api, credential: null), method => method.Id == PaymentMethodIds.CreditCard);

        using (var card = await CheckoutAsync(api, session, credential, productId, PaymentMethodIds.CreditCard))
        {
            Assert.Equal(HttpStatusCode.BadRequest, card.StatusCode);
        }

        await InDemoAsync(api, credential, async db =>
        {
            Assert.Empty(await db.Orders.ToListAsync());
            Assert.Empty(await db.InventoryReservations.ToListAsync());
            Assert.Empty(await db.PaymentTransactions.ToListAsync());
            Assert.Equal(5, (await db.Products.SingleAsync(product => product.Id == productId)).Quantity);
        });

        using (var bank = await CheckoutAsync(api, session, credential, productId, PaymentMethodIds.BankTransfer))
        {
            Assert.Equal(HttpStatusCode.OK, bank.StatusCode);
        }

        await InDemoAsync(api, credential, async db =>
        {
            var order = Assert.Single(await db.Orders.ToListAsync());
            Assert.Equal(TestShippingAddress.Create(), OrderShippingAddress.Read(order));
            // The demo starts from the default shipping settings, whatever the store itself charges.
            Assert.Equal((25m, 4.99m, 29.99m), (order.SubtotalAmount, order.ShippingAmount, order.TotalAmount));
            // The demo customer starts with a default address, so the demo checkout is prefilled.
            var customer = await db.Users.SingleAsync(candidate => candidate.Email == user.Email);
            Assert.Equal(("10 Demo Street", "Sofia", "Bulgaria"), (customer.ShippingAddressLine1, customer.ShippingCity, customer.ShippingCountry));
        });
        await using var store = database.CreateContext();
        Assert.Empty(await store.Orders.ToListAsync());
        Assert.Equal(5, (await store.Products.SingleAsync(product => product.Id == productId)).Quantity);
        Assert.Empty(smtp.Messages);
        _stripe.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdminCancelAndTracking_ReachStripeAndSmtpOnlyOutsideDemo(bool demo)
    {
        await using var smtp = new LoopbackSmtpSink();
        await using var api = await CreateHostAsync(smtp);
        _stripe.Setup(service => service.GetAsync(SessionId, null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Synthetic Stripe outage."));
        string? credential = null;
        Session session;
        Guid cardOrderId = default;
        Guid bankOrderId = default;
        async Task SeedAsync(AppDbContext db) => (cardOrderId, bankOrderId) = await SeedOrdersAsync(db);
        if (demo)
        {
            (credential, var admin) = await SessionObservationHttpTests.StartDemoAsync(api, "Admin");
            session = await api.LoginAsync(admin, credential);
            await InDemoAsync(api, credential, SeedAsync);
        }
        else
        {
            session = await api.LoginAsync(await api.CreateUserAsync("Admin"));
            await using var db = database.CreateContext();
            await SeedAsync(db);
        }

        using var cancel = await SendAsync(api, HttpMethod.Post, $"/api/admin/orders/{cardOrderId}/cancel", session, credential);
        var cancelBody = await cancel.Content.ReadAsStringAsync();
        using var tracking = await SendAsync(api, HttpMethod.Put, $"/api/admin/orders/{bankOrderId}/tracking", session, credential,
            new UpdateTrackingRequest { Carrier = "Synthetic", TrackingNumber = "TRACK-1", TrackingUrl = "https://carrier.example.test/TRACK-1" });

        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal(demo, cancelBody.Contains("Card payments are disabled", StringComparison.Ordinal));
        Assert.True(tracking.IsSuccessStatusCode, await tracking.Content.ReadAsStringAsync());
        _stripe.Verify(
            service => service.GetAsync(SessionId, null, null, It.IsAny<CancellationToken>()),
            demo ? Times.Never() : Times.AtLeastOnce());
        _stripe.VerifyNoOtherCalls();
        Assert.Equal(demo ? 0 : 1, smtp.Messages.Count);
    }

    [Fact]
    public async Task DemoNewsletter_FireAndForgetWelcomeEmailStaysInsideTheDemo()
    {
        await using var smtp = new LoopbackSmtpSink();
        await using var api = await CreateHostAsync(smtp);
        var (credential, _) = await SessionObservationHttpTests.StartDemoAsync(api, "User");

        using var demo = await SendAsync(api, HttpMethod.Post, "/api/newsletter/subscribe", session: null, credential,
            new { Email = "demo-visitor@example.test" });
        Assert.Equal(HttpStatusCode.OK, demo.StatusCode);

        // The store subscription is sent the same way and later, so its arrival bounds the wait.
        using var store = await SendAsync(api, HttpMethod.Post, "/api/newsletter/subscribe", session: null, credential: null,
            new { Email = "store-visitor@example.test" });
        Assert.Equal(HttpStatusCode.OK, store.StatusCode);
        await smtp.DataReceived.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(TimeSpan.FromMilliseconds(250));

        var message = Assert.Single(smtp.Messages);
        Assert.Contains("store-visitor@example.test", message, StringComparison.Ordinal);
        await using var db = database.CreateContext();
        Assert.Equal("store-visitor@example.test", (await db.NewsletterSubscribers.SingleAsync()).Email);
    }

    private Task<IdentityHttpHost> CreateHostAsync(LoopbackSmtpSink smtp) =>
        IdentityHttpHost.CreateAsync(database.ConnectionString, demoEnabled: true, configureServices: services =>
        {
            services.Configure<StripeOptions>(options => options.Enabled = true);
            services.AddSingleton(_stripe.Object);
            services.Configure<BankTransferSettings>(options =>
            {
                var settings = SyntheticBankTransfer.CreateSettings();
                options.Iban = settings.Iban;
                options.Beneficiary = settings.Beneficiary;
                options.BankName = settings.BankName;
            });
            services.Configure<EmailSettings>(options =>
            {
                options.Enabled = true;
                options.From = "isolation@example.test";
                options.DisplayName = "Synthetic isolation store";
                options.SmtpServer = "127.0.0.1";
                options.Port = smtp.Port;
                options.UseSsl = false;
                options.Username = options.Password = string.Empty;
            });
            services.Configure<RegistrationConfirmationOptions>(options => options.WorkerEnabled = false);
        });

    private static async Task InDemoAsync(IdentityHttpHost api, string credential, Func<AppDbContext, Task> action)
    {
        await using var lease = await api.Services.GetRequiredService<IDemoSessionManager>().AcquireAsync(credential);
        Assert.NotNull(lease);
        using var active = api.Services.GetRequiredService<DemoRequestContext>().Activate(lease.Context);
        await using var scope = api.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static async Task<List<GetPaymentMethod>> GetMethodsAsync(IdentityHttpHost api, string? credential)
    {
        using var response = await SendAsync(api, HttpMethod.Get, "/api/payment/methods", session: null, credential);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<GetPaymentMethod>>())!;
    }

    private static async Task<HttpResponseMessage> CheckoutAsync(
        IdentityHttpHost api, Session session, string credential, Guid productId, Guid methodId)
    {
        using var request = CreateRequest(HttpMethod.Post, "/api/cart/checkout", session, credential,
            new Checkout { PaymentMethodId = methodId, Carts = [new CartLineRequest(productId, null, 1)], ShippingAddress = BlazorShop.Testing.TestShippingAddress.Create() });
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await api.SendRawAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        IdentityHttpHost api, HttpMethod method, string path, Session? session, string? credential, object? body = null)
    {
        using var request = CreateRequest(method, path, session, credential, body);
        return await api.SendRawAsync(request);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path, Session? session, string? credential, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (credential is not null) request.Headers.Add("X-BlazorShop-Demo-Session", credential);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private async Task SetStoreShippingAsync(decimal? fee)
    {
        await using var db = database.CreateContext();
        await db.AdminSettings.ExecuteDeleteAsync();
        if (fee is not null)
        {
            db.AdminSettings.Add(new AdminSettings { StandardShippingFee = fee.Value, FreeShippingThreshold = null });
            await db.SaveChangesAsync();
        }
    }

    private async Task<Guid> SeedProductAsync()
    {
        await using var db = database.CreateContext();
        var product = new Product
        {
            Name = "Synthetic isolation product",
            Slug = $"isolation-{Guid.NewGuid():N}",
            Description = "Demo isolation regression",
            Price = 25,
            Quantity = 5,
            IsPublished = true,
            PublishedOn = DateTime.UtcNow,
            Category = new Category { Name = "Synthetic isolation category", Slug = $"isolation-{Guid.NewGuid():N}", IsPublished = true },
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.Id;
    }

    private static async Task<(Guid CardOrderId, Guid BankOrderId)> SeedOrdersAsync(AppDbContext db)
    {
        const string customer = "isolation-customer";
        var card = new Order
        {
            UserId = customer,
            PaymentMethod = OrderPaymentMethod.Stripe,
            Reference = "ISOLATION-CARD",
            Currency = "EUR",
            SubtotalAmount = 25m,
            TotalAmount = 25m,
            CustomerEmailSnapshot = "order-customer@example.test",
        };
        var bank = new Order
        {
            UserId = customer,
            PaymentMethod = OrderPaymentMethod.BankTransfer,
            OrderStatus = OrderStatus.Confirmed,
            PaymentStatus = OrderPaymentStatus.Paid,
            Reference = "ISOLATION-BANK",
            Currency = "EUR",
            SubtotalAmount = 25m,
            TotalAmount = 25m,
            CustomerEmailSnapshot = "order-customer@example.test",
        };
        var transaction = new PaymentTransaction
        {
            OrderId = card.Id,
            Provider = PaymentProviderNames.Stripe,
            ProviderSessionId = SessionId,
            ExpectedAmountMinor = 2500,
            Currency = "EUR",
        };
        var initialization = new StripeCheckoutInitialization(
            3,
            card.Id,
            card.Reference,
            transaction.Id,
            2500,
            "EUR",
            ["card"],
            "payment",
            [new StripeCheckoutLineItem(Guid.NewGuid(), null, "Synthetic", null, 1, 2500, "eur")],
            "https://shop.example.test/payment-success",
            "https://shop.example.test/payment-cancel",
            DateTime.UtcNow.AddHours(1));
        db.Orders.AddRange(card, bank);
        db.PaymentTransactions.Add(transaction);
        db.CheckoutIdempotencyRecords.Add(new CheckoutIdempotencyRecord
        {
            UserId = customer,
            IdempotencyKey = Guid.NewGuid(),
            RequestFingerprint = new string('a', 64),
            PaymentMethodId = PaymentMethodIds.CreditCard,
            OrderId = card.Id,
            OrderReference = card.Reference,
            State = CheckoutIdempotencyState.Completed,
            ProviderInitializationStartedOn = DateTime.UtcNow,
            ProviderInitializationJson = JsonSerializer.Serialize(initialization, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        });
        await db.SaveChangesAsync();
        return (card.Id, bank.Id);
    }
}
