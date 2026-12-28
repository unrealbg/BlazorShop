namespace BlazorShop.Tests.TestUtilities
{
    using System.Net;

    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;

    /// <summary>
    /// Gives a TestServer request a TCP peer. It runs before the pipeline of the application under
    /// test, exactly where Kestrel would have set the connection address, and removes its header.
    /// </summary>
    internal sealed class PeerAddressStartupFilter : IStartupFilter
    {
        public const string HeaderName = "X-Test-Tcp-Peer";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                if (context.Request.Headers.Remove(HeaderName, out var peer))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(peer.ToString());
                }

                return following(context);
            });
            next(app);
        };
    }
}
