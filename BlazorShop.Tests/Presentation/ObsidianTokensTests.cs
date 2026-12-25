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

    [Theory]
    [InlineData("success-ink", "success-bg", "surface", "canvas")]
    [InlineData("warning-ink", "warning-bg", "surface", "canvas")]
    [InlineData("danger-ink", "danger-bg", "surface", "canvas")]
    [InlineData("info-ink", "info-bg", "surface", "canvas")]
    [InlineData("ink-secondary", "surface", "surface-subtle", "canvas")]
    [InlineData("ink-muted", "surface", "surface-subtle", "canvas")]
    [InlineData("accent-hover", "accent-soft", "surface", "canvas")]
    [InlineData("on-brand", "brand", "brand-hover")]
    [InlineData("brand-ink", "brand-soft", "surface", "canvas")]
    [InlineData("ink", "brand-soft")]
    [InlineData("surface", "primary", "primary-hover", "success-ink")]
    [InlineData("accent", "surface", "canvas")]
    [InlineData("surface", "accent", "accent-hover")]
    [InlineData("chrome-ink", "chrome-bg", "chrome-surface", "chrome-hover")]
    [InlineData("chrome-muted", "chrome-bg", "chrome-surface", "chrome-hover")]
    [InlineData("chrome-accent", "chrome-bg", "chrome-surface", "chrome-hover")]
    public void TextTokens_MeetWcagAaOnTheirSurfaces(string text, params string[] surfaces)
    {
        var css = Read(Tokens);

        Assert.All(surfaces, surface => Assert.True(
            Contrast(css, text, surface) >= 4.5,
            $"--obs-{text} on --obs-{surface} is {Contrast(css, text, surface):0.00}:1"));
    }

    [Fact]
    public void Storefront_PreloadsAndUsesTheTokenFont()
    {
        const string storefront = "BlazorShop.Presentation/BlazorShop.Storefront/";

        Assert.Contains("rel=\"preload\" href=\"fonts/InterVariable.woff2\" as=\"font\" type=\"font/woff2\" crossorigin", Read(storefront + "App.razor"));
        Assert.Contains("font-family: var(--obs-font-sans);", Read(storefront + "wwwroot/css/ui-v2-storefront.css"));
    }

    [Fact]
    public void WebShell_LoadsTheWorkspaceStylesAfterTheLegacyRules()
    {
        var index = Read("BlazorShop.Presentation/BlazorShop.Web/wwwroot/index.html");
        var order = new[] { "obsidian-tokens", "site", "app", "input", "ui-v2-account", "ui-v2-admin", "ui-v2-checkout" }
            .Select(name => index.IndexOf($"css/{name}.css", StringComparison.Ordinal))
            .ToArray();

        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
    }

    [Theory]
    [InlineData("account")]
    [InlineData("admin")]
    [InlineData("checkout")]
    public void WorkspaceStyles_UseOnlyDefinedTokens(string shell)
    {
        var css = Read($"BlazorShop.Presentation/BlazorShop.Web/wwwroot/css/ui-v2-{shell}.css");
        var tokens = Read(Tokens);

        var used = Regex.Matches(css, "var\\((?<name>--obs-[a-z-]+)\\)").Select(match => match.Groups["name"].Value).Distinct().ToArray();
        Assert.NotEmpty(used);
        Assert.All(used, name => Assert.Contains($"{name}:", tokens, StringComparison.Ordinal));
        Assert.DoesNotContain("Segoe UI", css, StringComparison.Ordinal);
    }

    [Fact]
    public void AdminCharts_UseTheAccentAndBorderTokens()
    {
        var tokens = Read(Tokens);
        var dashboard = Read("BlazorShop.Presentation/BlazorShop.Web/Pages/Admin/Dashboard.razor.cs");
        var interop = Read("BlazorShop.Presentation/BlazorShop.Web/wwwroot/js/interop.js");

        Assert.Contains("--obs-accent: #2563EB;", tokens);
        Assert.Contains("ChartLineColor = \"#2563EB\"", dashboard);
        Assert.Contains("--obs-border: #E2E8F0;", tokens);
        Assert.Contains("token(\"--obs-border\", \"#E2E8F0\")", interop);
    }

    [Theory]
    [InlineData("BlazorShop.Presentation/BlazorShop.Storefront/wwwroot/css/ui-v2-storefront.css")]
    [InlineData("BlazorShop.Presentation/BlazorShop.Web/wwwroot/css/ui-v2-account.css")]
    public void AmberButtonsAndBadges_UseDarkText(string path)
    {
        // Selected navigation items only draw a thin amber edge, so just filled backgrounds count here.
        var filled = Regex.Matches(Read(path), "\\{(?<body>[^}]*background: var\\(--obs-brand(-hover)?\\);[^}]*)\\}")
            .Select(match => match.Groups["body"].Value)
            .Where(body => Regex.IsMatch(body, "(?<![-a-z])color:"))
            .ToArray();

        Assert.NotEmpty(filled);
        Assert.All(filled, body => Assert.Contains("color: var(--obs-on-brand);", body, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BlazorShop.Presentation/BlazorShop.Storefront")]
    [InlineData("BlazorShop.Presentation/BlazorShop.Web")]
    public void Markup_NeverPutsWhiteTextOnAmber(string project)
    {
        var components = Directory.EnumerateFiles(Path.Combine(Root(), project), "*.razor", SearchOption.AllDirectories)
            .Where(file => !Regex.IsMatch(file, @"[\\/](bin|obj|node_modules)[\\/]"))
            .ToArray();

        Assert.NotEmpty(components);
        Assert.All(components, file => Assert.DoesNotMatch(
            "class=\"(?=[^\"]*\\bbg-amber-[45]00\\b)[^\"]*\\btext-white\\b",
            File.ReadAllText(file)));
    }

    [Fact]
    public void BrandEmblem_IsTheSameInlineSvgInBothAppsAndTheFavicon()
    {
        var emblems = new[]
        {
            "BlazorShop.Presentation/BlazorShop.Storefront/Components/Layout/BrandMark.razor",
            "BlazorShop.Presentation/BlazorShop.Web/Layout/BrandMark.razor",
            "BlazorShop.Presentation/BlazorShop.Web/wwwroot/favicon.svg",
        }.Select(Read).ToArray();

        // An inline style attribute would be blocked by the Web Content-Security-Policy.
        Assert.All(emblems, svg => Assert.DoesNotContain("style=", svg, StringComparison.OrdinalIgnoreCase));
        var paths = emblems.Select(svg => Regex.Matches(svg, "<path [^>]*/>").Select(match => match.Value).ToArray()).ToArray();
        Assert.Equal(3, paths[0].Length);
        Assert.All(paths, shape => Assert.Equal(paths[0], shape));
    }

    private static double Contrast(string css, string first, string second)
    {
        var luminances = new[] { Luminance(css, first), Luminance(css, second) };
        return (luminances.Max() + 0.05) / (luminances.Min() + 0.05);
    }

    private static double Luminance(string css, string token)
    {
        var match = Regex.Match(css, $"--obs-{token}: #(?<hex>[0-9A-F]{{6}});");
        Assert.True(match.Success, $"--obs-{token} must be a six-digit hex colour.");
        var channels = Convert.FromHexString(match.Groups["hex"].Value)
            .Select(value => value / 255d)
            .Select(value => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4))
            .ToArray();
        return (0.2126 * channels[0]) + (0.7152 * channels[1]) + (0.0722 * channels[2]);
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
