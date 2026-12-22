namespace BlazorShop.Tests.Presentation;

using System.Text.RegularExpressions;
using Xunit;

public sealed class WebShellCspTests
{
    [Fact]
    public void IndexCsp_AllowsWasmCompilationWithoutGeneralEval_AndOnlyTheUsedScriptCdn()
    {
        var scriptSrc = Directive("script-src");

        Assert.Equal(["'self'", "'wasm-unsafe-eval'", "https://cdn.jsdelivr.net"], scriptSrc);
    }

    [Fact]
    public void IndexCsp_KeepsTheRestrictiveBaseDirectives()
    {
        Assert.Equal(["'self'"], Directive("default-src"));
        Assert.Equal(["'none'"], Directive("object-src"));
        Assert.Equal(["'self'"], Directive("base-uri"));
        Assert.Equal(["'self'"], Directive("form-action"));
        Assert.DoesNotContain("'unsafe-inline'", Policy(), StringComparison.Ordinal);
    }

    private static string[] Directive(string name)
    {
        var directive = Policy()
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Single(entry => entry.StartsWith(name + " ", StringComparison.Ordinal));
        return directive.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
    }

    private static string Policy()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var index = File.ReadAllText(Path.Combine(directory.FullName, "BlazorShop.Presentation/BlazorShop.Web/wwwroot/index.html"));
        var match = Regex.Match(index, "http-equiv=\"Content-Security-Policy\"\\s+content=\"(?<policy>[^\"]+)\"");
        Assert.True(match.Success, "index.html must declare a CSP meta tag.");
        return match.Groups["policy"].Value;
    }
}
