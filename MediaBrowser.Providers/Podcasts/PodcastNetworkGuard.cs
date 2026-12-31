using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Keeps the server's podcast fetching off its own network: every connection a podcast fetch makes (a feed, an
    /// episode, artwork, a transcript, chapters, Apple's directory) goes to a public address, checked at the moment
    /// of connecting, so a redirect, or a name that answers with a private address, gets nowhere.
    /// </summary>
    /// <remarks>
    /// Anyone signed in may add a feed, and a feed names addresses the server then fetches. Without this, a feed or a
    /// redirect from one could point the server at its router, a container beside it or a service on its loopback,
    /// and a listener would read the answer as a podcast. The rules are nextup's <c>public_address_problem</c>, which
    /// listeners' adds went through before podcasts were the server's own. The address checked is the one connected
    /// to, not a lookup made a moment before, so a name whose answer changes in between gains nothing. A keyholder may
    /// list host names that are allowed a private address, for a feed on the home network.
    /// </remarks>
    public static class PodcastNetworkGuard
    {
        /// <summary>
        /// Whether an address is one the internet at large can reach: not loopback, private, link-local, shared
        /// (carrier-grade NAT), multicast, documentation, benchmarking, reserved or unspecified, in either family, and
        /// not an IPv6 address carrying one of those IPv4 addresses inside it.
        /// </summary>
        /// <param name="address">The address.</param>
        /// <returns>True for a public address.</returns>
        public static bool IsPublic(IPAddress address)
        {
            ArgumentNullException.ThrowIfNull(address);

            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            var b = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                return !(b[0] == 0
                    || b[0] == 10
                    || b[0] == 127
                    || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                    || (b[0] == 169 && b[1] == 254)
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 0 && b[2] == 0)
                    || (b[0] == 192 && b[1] == 0 && b[2] == 2)
                    || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 198 && (b[1] == 18 || b[1] == 19))
                    || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                    || (b[0] == 203 && b[1] == 0 && b[2] == 113)
                    || b[0] >= 224);
            }

            if (address.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)
                || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6UniqueLocal)
            {
                return false;
            }

            // 2001:db8::/32, documentation.
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8)
            {
                return false;
            }

            // 64:ff9b::/96, NAT64: the IPv4 address it reaches is its last four bytes.
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b.Skip(4).Take(8).All(part => part == 0))
            {
                return IsPublic(new IPAddress(b[12..16]));
            }

            // 2002::/16, 6to4: the IPv4 address it reaches is bytes two to five.
            if (b[0] == 0x20 && b[1] == 0x02)
            {
                return IsPublic(new IPAddress(b[2..6]));
            }

            // ::/96 apart from the two above, IPv4-compatible addresses: long retired, never a podcast host.
            return !b.Take(12).All(part => part == 0);
        }

        /// <summary>
        /// Whether a host name is one only a home network knows: localhost, or a name under .localhost, .local or .internal.
        /// </summary>
        /// <param name="host">The host name.</param>
        /// <returns>True for such a name.</returns>
        public static bool IsHomeName(string host)
        {
            var name = (host ?? string.Empty).TrimEnd('.').ToLowerInvariant();
            return name == "localhost"
                || name.EndsWith(".localhost", StringComparison.Ordinal)
                || name.EndsWith(".local", StringComparison.Ordinal)
                || name.EndsWith(".internal", StringComparison.Ordinal);
        }

        /// <summary>
        /// Connects to a host for a podcast fetch: only at a public address, unless a keyholder allowed the host a
        /// private one. IPv4 addresses are tried first, then IPv6.
        /// </summary>
        /// <param name="endPoint">The host and port the request is for.</param>
        /// <param name="resolve">Looks up a host name's addresses.</param>
        /// <param name="allowed">The host names allowed a private address.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The connection.</returns>
        /// <exception cref="HttpRequestException">The host has no address the server may fetch from.</exception>
        public static async ValueTask<Stream> ConnectAsync(DnsEndPoint endPoint, Func<string, CancellationToken, Task<IPAddress[]>> resolve, IReadOnlyCollection<string> allowed, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(endPoint);
            ArgumentNullException.ThrowIfNull(resolve);
            ArgumentNullException.ThrowIfNull(allowed);

            var host = endPoint.Host;
            var mayBePrivate = allowed.Contains(host, StringComparer.OrdinalIgnoreCase);
            if (!mayBePrivate && IsHomeName(host))
            {
                throw new HttpRequestException(host + " is a name on a home network, and the server fetches podcasts only from the internet.");
            }

            var addresses = IPAddress.TryParse(host, out var literal)
                ? new[] { literal }
                : await resolve(host, cancellationToken).ConfigureAwait(false);
            var usable = addresses
                .Where(address => mayBePrivate || IsPublic(address))
                .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .ToArray();
            if (usable.Length == 0)
            {
                throw new HttpRequestException(host + " is not at a public address, and the server fetches podcasts only from the internet.");
            }

            // A dual-mode socket where the system has IPv6, so one socket can try either family.
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(usable, endPoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The handler the server's podcast client is built on.
        /// </summary>
        /// <param name="allowed">Reads the host names allowed a private address. It is read at each connection, so a keyholder's change applies at once.</param>
        /// <returns>The handler.</returns>
        public static SocketsHttpHandler CreateHandler(Func<IReadOnlyCollection<string>> allowed)
        {
            return CreateHandler(allowed, (host, cancellationToken) => Dns.GetHostAddressesAsync(host, cancellationToken));
        }

        /// <summary>
        /// The handler, with the look-up of host names its caller's own: a test answers names itself.
        /// </summary>
        /// <param name="allowed">Reads the host names allowed a private address, at each connection.</param>
        /// <param name="resolve">Looks up a host name's addresses.</param>
        /// <returns>The handler.</returns>
        internal static SocketsHttpHandler CreateHandler(Func<IReadOnlyCollection<string>> allowed, Func<string, CancellationToken, Task<IPAddress[]>> resolve)
        {
            ArgumentNullException.ThrowIfNull(allowed);

            return new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,

                // A proxy would make the connection itself, and the address would never be checked.
                UseProxy = false,
                ConnectCallback = (context, cancellationToken) => ConnectAsync(context.DnsEndPoint, resolve, allowed(), cancellationToken),
            };
        }
    }
}
