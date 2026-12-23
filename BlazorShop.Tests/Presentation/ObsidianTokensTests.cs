namespace BlazorShop.Tests.Presentation;

using System.Text.RegularExpressions;
using Xunit;

public sealed class ObsidianTokensTests
{
    private const string Tokens = "BlazorShop.Presentation/BlazorShop.Web/wwwroot/css/obsidian-tokens.css";

    [Theory]
    [InlineData("BlazorShop.Presentation/BlazorShop.Web/wwwroot/index.html")]
    [InlineData("BlazorShop.Presentation/BlazorShop.Storefront/App.razor")]
    public void Shell_LinksTokensOnceBeforeTheMainStylesheet(string shell)
    {
        var markup = Read(shell);

        var tokens = Assert.Single(Regex.Matches(markup, "css/obsidian-tokens\\.css"));
        Assert.True(tokens.Index < markup.IndexOf("css/site.css", StringComparison.Ordinal));
    }

    [Fact]
    public void Tokens_LoadOnlyLocalAssets()
    {
        var css = Read(Tokens);

        Assert.DoesNotContain("@import", css, StringComparison.OrdinalIgnoreCase);
        var url = Assert.Single(Regex.Matches(css, "url\\(\"(?<path>[^\"]+)\"\\)")).Groups["path"].Value;
        Assert.Equal("../fonts/InterVariable.woff2", url);
        Assert.True(File.Exists(Path.Combine(Root(), Path.GetDirectoryName(Tokens)!, url)));
    }

    [Fact]
    public void TailwindMapping_CoversExactlyTheDefinedTokens()
    {
        var defined = Regex.Matches(Read(Tokens), "^\\s*(?<name>--obs-[a-z-]+):", RegexOptions.Multiline)
            .Select(match => match.Groups["name"].Value)
            .ToArray();
        var mapped = Regex.Matches(Read("BlazorShop.Presentation/BlazorShop.Web/tailwind.config.js"), "var\\((?<name>--obs-[a-z-]+)\\)")
            .Select(match => match.Groups["name"].Value)
            .ToArray();

        Assert.NotEmpty(defined);
        Assert.Equal(defined.Order(StringComparer.Ordinal), mapped.Order(StringComparer.Ordinal));
    }

    private static string Read(string path) => File.ReadAllText(Path.Combine(Root(), path));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory.FullName;
    }
}
