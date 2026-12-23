namespace BlazorShop.Tests.Presentation.Helper
{
    using BlazorShop.Web.Shared;

    using Xunit;

    public class SafeHrefTests
    {
        [Theory]
        [InlineData("https://carrier.test/track?id=1Z123", "https://carrier.test/track?id=1Z123")]
        [InlineData("http://carrier.test/track", "http://carrier.test/track")]
        [InlineData("  https://carrier.test/track \n", "https://carrier.test/track")]
        public void ForExternalUrl_ReturnsTrimmedHttpOrHttpsUrl(string url, string expected)
        {
            Assert.Equal(expected, SafeHref.ForExternalUrl(url));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("javascript:alert(1)")]
        [InlineData("JAVASCRIPT:alert(1)")]
        [InlineData("java\nscript:alert(1)")]
        [InlineData("data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==")]
        [InlineData("vbscript:msgbox(1)")]
        [InlineData("//evil.test")]
        [InlineData("/account/orders")]
        [InlineData("https:evil.test")]
        [InlineData("https://user@evil.test")]
        [InlineData("not a url")]
        public void ForExternalUrl_BlocksUnsafeSchemesAndMalformedValues(string? url)
        {
            Assert.Null(SafeHref.ForExternalUrl(url));
        }

        [Fact]
        public void ForExternalUrl_BlocksOverlongUrls()
        {
            Assert.Null(SafeHref.ForExternalUrl("https://carrier.test/" + new string('a', 2048)));
        }

        // Legacy rows may predate the API validation, so every TrackingUrl href goes through the helper.
        [Theory]
        [InlineData("BlazorShop.Presentation/BlazorShop.Web/Pages/Account/Dashboard.razor", 1)]
        [InlineData("BlazorShop.Presentation/BlazorShop.Web/Pages/Account/Orders.razor", 2)]
        [InlineData("BlazorShop.Presentation/BlazorShop.Web/Pages/Admin/Dashboard.razor", 1)]
        [InlineData("BlazorShop.Presentation/BlazorShop.Web/Pages/Admin/Orders.razor", 1)]
        public void TrackingLinks_BindOnlyTheSafeHref(string relativePath, int expectedLinks)
        {
            var markup = ReadRepositoryFile(relativePath);

            Assert.Equal(expectedLinks, markup.Split("SafeHref.ForExternalUrl(").Length - 1);
            Assert.DoesNotContain("href=\"@order.TrackingUrl\"", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("href=\"@o.TrackingUrl\"", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("href=\"@SelectedOrder.TrackingUrl\"", markup, StringComparison.Ordinal);
        }

        private static string ReadRepositoryFile(string relativePath)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln")))
            {
                directory = directory.Parent;
            }

            Assert.NotNull(directory);
            return File.ReadAllText(Path.Combine(directory.FullName, relativePath));
        }
    }
}
