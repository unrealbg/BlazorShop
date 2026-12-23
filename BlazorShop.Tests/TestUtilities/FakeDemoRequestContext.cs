namespace BlazorShop.Tests.TestUtilities;

using BlazorShop.Application.Services.Contracts.Demo;

internal sealed class FakeDemoRequestContext(string? sessionId = null, bool isDemo = false) : IDemoRequestContext
{
    public static FakeDemoRequestContext Store { get; } = new();

    public static FakeDemoRequestContext Demo { get; } = new("demo-session", isDemo: true);

    public bool IsDemo { get; } = isDemo;

    public string? SessionId { get; } = sessionId;

    public void EndAfterRequest()
    {
    }
}
