using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// A feed's address as the import and the logs need it: one spelling for one feed, a guard against an address that is plainly a mistake, and a label that gives nothing of it away.
    /// </summary>
    public static class PodcastFeedUrls
    {
        /// <summary>
        /// The sentence for an address that is not an http or https web address.
        /// </summary>
        public const string NotAWebAddress = "That is not a web address.";

        /// <summary>
        /// The sentence for an address on this machine or the local network.
        /// </summary>
        public const string LocalAddress = "That address is on this machine or the local network, not a podcast host.";

        /// <summary>
        /// One spelling for one feed: trimmed, the scheme and host in lower case, a default port dropped, everything after the host exactly as given.
        /// </summary>
        /// <param name="url">The address as a file or a person spelled it.</param>
        /// <returns>The canonical spelling, or the trimmed text when it is not an address at all.</returns>
        public static string Canonical(string? url)
        {
            var trimmed = (url ?? string.Empty).Trim();
            var split = trimmed.IndexOf("://", StringComparison.Ordinal);
            if (split <= 0)
            {
                return trimmed;
            }

            var scheme = trimmed[..split].ToLowerInvariant();
            var rest = trimmed[(split + 3)..];
            var end = rest.IndexOfAny(['/', '?', '#']);
            var authority = end < 0 ? rest : rest[..end];
            var tail = end < 0 ? string.Empty : rest[end..];

            var at = authority.LastIndexOf('@', StringComparison.Ordinal);
            var userInfo = at < 0 ? string.Empty : authority[..(at + 1)];
            var hostAndPort = at < 0 ? authority : authority[(at + 1)..];

            string host;
            string port;
            if (hostAndPort.StartsWith('[', StringComparison.Ordinal))
            {
                var close = hostAndPort.IndexOf(']', StringComparison.Ordinal);
                host = close < 0 ? hostAndPort : hostAndPort[..(close + 1)];
                port = close < 0 ? string.Empty : hostAndPort[(close + 1)..];
            }
            else
            {
                var colon = hostAndPort.LastIndexOf(':', StringComparison.Ordinal);
                host = colon < 0 ? hostAndPort : hostAndPort[..colon];
                port = colon < 0 ? string.Empty : hostAndPort[colon..];
            }

            host = host.ToLowerInvariant();
            if ((scheme == "http" && port == ":80") || (scheme == "https" && port == ":443"))
            {
                port = string.Empty;
            }

            return scheme + "://" + userInfo + host + port + tail;
        }

        /// <summary>
        /// Why an address cannot be a podcast feed's, before anything is fetched.
        /// </summary>
        /// <param name="url">The address.</param>
        /// <returns>A sentence, or null when nothing about its spelling rules it out.</returns>
        /// <remarks>
        /// A guard against a typed mistake, not a security boundary: it reads the
        /// spelling only. A name that resolves to a private address, or a feed
        /// that redirects to one, passes. The callers are administrators.
        /// </remarks>
        public static string? AddressProblem(string? url)
        {
            if (!Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || uri.Host.Length == 0)
            {
                return NotAWebAddress;
            }

            var host = uri.Host.ToLowerInvariant().TrimEnd('.');
            if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host.EndsWith(".local", StringComparison.Ordinal))
            {
                return LocalAddress;
            }

            if (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IsLocal(address))
            {
                return LocalAddress;
            }

            return null;
        }

        /// <summary>
        /// A short label for an address that gives nothing of it away: the first six hex characters of its SHA-256.
        /// </summary>
        /// <param name="url">The address.</param>
        /// <returns>Six lower-case hex characters.</returns>
        /// <remarks>
        /// A label for telling one feed's log lines from another's, not a
        /// disguise: it is short and unkeyed, so a guessed address can be checked
        /// against it. It is never written where the address itself would be a
        /// secret worth that effort.
        /// </remarks>
        public static string Fingerprint(string? url)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url ?? string.Empty));
            return Convert.ToHexString(hash, 0, 3).ToLowerInvariant();
        }

        private static bool IsLocal(IPAddress address)
        {
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            {
                return true;
            }

            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = address.GetAddressBytes();
                return bytes[0] == 10
                    || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                    || (bytes[0] == 192 && bytes[1] == 168)
                    || (bytes[0] == 169 && bytes[1] == 254)
                    || bytes[0] == 127
                    || bytes[0] == 0;
            }

            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
        }
    }
}
