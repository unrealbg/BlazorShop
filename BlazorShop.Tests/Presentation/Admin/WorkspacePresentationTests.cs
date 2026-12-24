namespace BlazorShop.Tests.Presentation.Admin;

using System.Reflection;
using System.Security.Claims;

using BlazorShop.Application.Services.Contracts.Demo;
using BlazorShop.Domain.Entities.Payment;
using BlazorShop.Web.Layout;
using BlazorShop.Web.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Moq;

using Xunit;

public sealed class WorkspacePresentationTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("another_claim", false)]
    [InlineData(DemoSessionConstants.ClaimType, true)]
    public async Task DemoStrip_RendersOnlyForTokensWithTheDemoClaim(string? claimType, bool expected)
    {
        var identity = new ClaimsIdentity(claimType is null ? [] : [new Claim(claimType, "synthetic-session")], "jwtAuth");
        var state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
        await using var services = CreateServices(typeof(WorkspaceDemoStrip));
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Value"] = state,
                ["ChildContent"] = (RenderFragment)(builder =>
                {
                    builder.OpenComponent<WorkspaceDemoStrip>(0);
                    builder.CloseComponent();
                }),
            }))).ToHtmlString());

        Assert.Equal(expected, html.Contains("aria-label=\"Demo session\"", StringComparison.Ordinal));
        Assert.DoesNotContain("synthetic-session", html);
    }

    [Fact]
    public void DemoStrip_ReadsTheClaimTheApiIssues() =>
        Assert.Equal(DemoSessionConstants.ClaimType, WorkspaceDemoStrip.DemoClaimType);

    [Theory]
    [InlineData(nameof(OrderPaymentStatus.Paid), "v2-status-success")]
    [InlineData(nameof(OrderStatus.Confirmed), "v2-status-info")]
    [InlineData(nameof(OrderStatus.Pending), "v2-status-warning")]
    [InlineData(nameof(OrderPaymentStatus.Failed), "v2-status-danger")]
    public void StatusTone_MapsKnownStatuses(string status, string expected) =>
        Assert.EndsWith(expected, StatusTone.For(status));

    [Fact]
    public void StatusTone_LeavesOnlyNotStartedNeutral()
    {
        var names = Enum.GetNames<OrderStatus>().Concat(Enum.GetNames<OrderPaymentStatus>()).Concat(Enum.GetNames<FulfillmentStatus>());

        Assert.Equal([nameof(FulfillmentStatus.NotStarted)], names.Where(name => StatusTone.For(name) == "v2-status").Distinct());
        Assert.Equal("v2-status", StatusTone.For(null));
    }

    // _Imports.razor injects shared services into every component; none is used here.
    private static ServiceProvider CreateServices(Type component)
    {
        var services = new ServiceCollection().AddLogging();
        foreach (var type in component.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.GetCustomAttribute<InjectAttribute>() is not null)
            .Select(property => property.PropertyType)
            .Distinct())
        {
            var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!;
            services.AddSingleton(type, mock.Object);
        }

        return services.BuildServiceProvider();
    }
}
