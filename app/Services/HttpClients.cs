using System.Net;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Builds the client behind the app's own requests: the catalogue download and the
/// release notices. The links those dialogs offer open in the browser and go through the
/// shell, which already follows the system proxy, so they are not here.
///
/// The client is built per request instead of once at start-up because the network
/// section of the settings dialog can point the app at another proxy while it runs, and a
/// client created at launch would keep the old one for the rest of the session. These
/// requests are rare (start-up, the catalogue button, one per connected board), so the
/// cost disappears next to the download it performs.
///
/// With no proxy configured the handler keeps its default, i.e. the proxy Windows itself
/// is configured with. That is why turning the switch off does not mean "ignore the
/// company proxy": most machines behind one have it set up system-wide already.
/// </summary>
internal static class HttpClients
{
    public static HttpClient Create(AppConfiguration config, TimeSpan timeout) =>
        Create(
            config.UseProxy,
            config.ProxyAddress,
            config.ProxyPort,
            config.ProxyUseHttp,
            config.ProxyUseHttps,
            config.ProxyUser,
            config.ProxyPassword,
            timeout);

    /// <summary>
    /// Same client from loose values, so the settings dialog can test a proxy the user
    /// has typed but not saved yet. Everything else goes through the configuration.
    /// </summary>
    public static HttpClient Create(
        bool useProxy,
        string address,
        int port,
        bool useHttp,
        bool useHttps,
        string user,
        string password,
        TimeSpan timeout)
    {
        var handler = new HttpClientHandler();

        if (ProxyAddress(useProxy, address, port) is { } proxyAddress)
        {
            var proxy = new SchemeWebProxy(proxyAddress)
            {
                UseHttp = useHttp,
                UseHttps = useHttps,
            };

            if (!string.IsNullOrWhiteSpace(user))
            {
                // Sent only when the proxy answers 407, which is the standard dance;
                // handing them out up front would leak them to a proxy that never asked.
                proxy.Credentials = new NetworkCredential(user, password);
            }

            handler.Proxy = proxy;
            handler.UseProxy = true;
        }

        var client = new HttpClient(handler) { Timeout = timeout };
        // GitHub and most CDNs reject a request without a User-Agent.
        client.DefaultRequestHeaders.Add("User-Agent", "XPost32Monitor");
        return client;
    }

    /// <summary>
    /// The proxy to use, or null when there is none. The dialog has a field for the
    /// host and another for the port; a full URL pasted into the host field still works
    /// (its host wins over the typed port), because that is what people copy from the
    /// browser. The resulting address is plain http to the proxy itself: a proxy does not
    /// terminate TLS on that hop.
    /// </summary>
    public static Uri? ProxyAddress(bool useProxy, string address, int port)
    {
        if (!useProxy)
        {
            return null;
        }

        var text = address.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Contains("://", StringComparison.Ordinal))
        {
            // Only a real URL is read as one: "proxy.local:8080" would otherwise parse
            // as the scheme "proxy.local" and lose the host entirely.
            if (!Uri.TryCreate(text, UriKind.Absolute, out var url)
                || string.IsNullOrEmpty(url.Host))
            {
                return null;
            }

            if (url.Port > 0)
            {
                port = url.Port;
            }

            text = url.Host;
        }

        var portPart = port is > 0 and <= 65535 ? $":{port}" : string.Empty;
        return Uri.TryCreate($"http://{text}{portPart}", UriKind.Absolute, out var proxy)
            ? proxy
            : null;
    }

    /// <summary>
    /// A proxy the app may skip per scheme: the settings dialog has an HTTP switch and
    /// an HTTPS one, and the handler only knows "proxy on" or "off", so the filter has
    /// to live in the proxy itself. GetProxy returning null means "go direct".
    /// </summary>
    private sealed class SchemeWebProxy(Uri address) : IWebProxy
    {
        public bool UseHttp { get; init; } = true;

        public bool UseHttps { get; init; } = true;

        public ICredentials? Credentials { get; set; }

        public Uri? GetProxy(Uri destination) => AppliesTo(destination) ? address : null;

        public bool IsBypassed(Uri host) => !AppliesTo(host);

        // Uri.UriSchemeHttp/Https are static readonly, not constants, so they cannot
        // label a switch arm; compare them instead.
        private bool AppliesTo(Uri uri) =>
            string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                ? UseHttp
                : string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                    ? UseHttps
                    // Another scheme is not what the switches promise, so leave it direct.
                    : false;
    }
}
