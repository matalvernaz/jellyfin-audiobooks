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
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The server's podcast fetching stays off its own network: only public addresses, checked as each connection is
    /// made, unless a keyholder allowed a host name a private one.
    /// </summary>
    public class PodcastNetworkGuardTests
    {
        [Theory]
        [InlineData("8.8.8.8")]
        [InlineData("151.101.130.133")]
        [InlineData("172.15.255.255")]
        [InlineData("172.32.0.0")]
        [InlineData("100.63.255.255")]
        [InlineData("100.128.0.0")]
        [InlineData("2606:4700::6810:b415")]
        [InlineData("::ffff:8.8.8.8")]
        [InlineData("64:ff9b::808:808")]
        [InlineData("2002:0808:0808::1")]
        public void APublicAddressIsPublic(string address)
        {
            Assert.True(PodcastNetworkGuard.IsPublic(IPAddress.Parse(address)));
        }

        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("10.0.0.1")]
        [InlineData("172.16.5.4")]
        [InlineData("172.31.255.255")]
        [InlineData("192.168.1.1")]
        [InlineData("169.254.1.1")]
        [InlineData("100.64.0.1")]
        [InlineData("100.127.255.255")]
        [InlineData("0.0.0.0")]
        [InlineData("0.1.2.3")]
        [InlineData("224.0.0.1")]
        [InlineData("240.0.0.1")]
        [InlineData("255.255.255.255")]
        [InlineData("192.0.0.8")]
        [InlineData("192.0.2.5")]
        [InlineData("198.51.100.7")]
        [InlineData("203.0.113.9")]
        [InlineData("198.18.0.1")]
        [InlineData("198.19.255.255")]
        [InlineData("::1")]
        [InlineData("::")]
        [InlineData("fe80::1")]
        [InlineData("fec0::1")]
        [InlineData("fc00::1")]
        [InlineData("fd12:3456::1")]
        [InlineData("ff02::1")]
        [InlineData("2001:db8::1")]
        [InlineData("::ffff:10.0.0.1")]
        [InlineData("::ffff:127.0.0.1")]
        [InlineData("64:ff9b::a00:1")]
        [InlineData("2002:0a00:0001::1")]
        [InlineData("::10.0.0.1")]
        public void AnAddressOnSomebodysOwnNetworkIsNot(string address)
        {
            Assert.False(PodcastNetworkGuard.IsPublic(IPAddress.Parse(address)));
        }

        [Theory]
        [InlineData("localhost", true)]
        [InlineData("app.localhost", true)]
        [InlineData("printer.local", true)]
        [InlineData("nas.internal.", true)]
        [InlineData("feeds.example.com", false)]
        [InlineData("reh-feed", false)]
        public void AHomeNetworksNamesAreKnownByTheirEnding(string host, bool home)
        {
            Assert.Equal(home, PodcastNetworkGuard.IsHomeName(host));
        }

        [Fact]
        public async Task APublicNameThatAnswersWithAPrivateAddressIsNotConnectedTo()
        {
            using var soon = Soon();
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => PodcastNetworkGuard.ConnectAsync(
                new DnsEndPoint("feeds.example.invalid", 80),
                Answers(("feeds.example.invalid", IPAddress.Parse("10.0.0.5"))),
                Array.Empty<string>(),
                soon.Token).AsTask());

            Assert.Contains("not at a public address", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task APrivateAddressWrittenOutOrAHomeNameIsRefusedWithoutAskingAnyone()
        {
            foreach (var host in new[] { "192.168.1.1", "printer.local", "localhost" })
            {
                using var soon = Soon();
                await Assert.ThrowsAsync<HttpRequestException>(() => PodcastNetworkGuard.ConnectAsync(
                    new DnsEndPoint(host, 80),
                    (_, _) => throw new InvalidOperationException("nothing should be looked up"),
                    Array.Empty<string>(),
                    soon.Token).AsTask());
            }
        }

        [Fact]
        public async Task AHostAKeyholderAllowedConnectsAtItsPrivateAddress()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var resolve = Answers(("reh-feed", IPAddress.Loopback));

            await Assert.ThrowsAsync<HttpRequestException>(() => PodcastNetworkGuard.ConnectAsync(new DnsEndPoint("reh-feed", port), resolve, Array.Empty<string>(), TestContext.Current.CancellationToken).AsTask());

            var accepted = listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await using var stream = await PodcastNetworkGuard.ConnectAsync(new DnsEndPoint("reh-feed", port), resolve, new[] { "REH-FEED" }, TestContext.Current.CancellationToken);
            using var client = await accepted;

            Assert.True(stream.CanRead);
        }

        /// <summary>The list of allowed names is read at each connection, so a keyholder's change applies at once.</summary>
        [Fact]
        public async Task AKeyholdersChangeToTheAllowedNamesAppliesAtTheNextConnection()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serving = Serve(listener, _ => "HTTP/1.1 200 OK\r\nContent-Type: application/rss+xml\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok", TestContext.Current.CancellationToken);
            var allowed = new List<string>();
            using var client = new HttpClient(PodcastNetworkGuard.CreateHandler(() => allowed.ToList(), Answers(("reh-feed", IPAddress.Loopback))));

            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync(new Uri("http://reh-feed:" + port + "/feed.xml"), TestContext.Current.CancellationToken));
            allowed.Add("reh-feed");
            var body = await client.GetStringAsync(new Uri("http://reh-feed:" + port + "/feed.xml"), TestContext.Current.CancellationToken);

            Assert.Equal("ok", body);
            listener.Stop();
            await serving;
        }

        /// <summary>A host allowed a private address may still not redirect the fetch to another private address: each hop is checked as it connects.</summary>
        [Fact]
        public async Task ARedirectToAPrivateAddressIsRefusedWhenItsConnectionIsMade()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serving = Serve(listener, _ => "HTTP/1.1 302 Found\r\nLocation: http://10.9.8.7:" + port + "/elsewhere.xml\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", TestContext.Current.CancellationToken);
            using var client = new HttpClient(PodcastNetworkGuard.CreateHandler(() => new[] { "reh-feed" }, Answers(("reh-feed", IPAddress.Loopback))));

            using var soon = Soon();
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("http://reh-feed:" + port + "/feed.xml"), soon.Token));

            Assert.Contains("10.9.8.7", ex.ToString(), StringComparison.Ordinal);
            listener.Stop();
            await serving;
        }

        [Fact]
        public async Task AFeedRunningPastItsCapStopsWithAnIOException()
        {
            await using var within = new PodcastCappedStream(new MemoryStream(new byte[5]), 5);
            Assert.Equal(5, await within.ReadAtLeastAsync(new byte[10], 5, false, TestContext.Current.CancellationToken));

            await using var past = new PodcastCappedStream(new MemoryStream(new byte[10]), 5);
            await Assert.ThrowsAsync<IOException>(async () => await past.ReadAtLeastAsync(new byte[10], 10, false, TestContext.Current.CancellationToken));
        }

        /// <summary>Every podcast fetch goes through the guarded client: no podcast source file asks for the plain one.</summary>
        [Fact]
        public void NoPodcastCodeAsksForThePlainClient()
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "MediaBrowser.Providers", "Podcasts")))
            {
                folder = folder.Parent;
            }

            Assert.NotNull(folder);
            var asking = Directory.EnumerateFiles(Path.Combine(folder.FullName, "MediaBrowser.Providers", "Podcasts"), "*.cs")
                .Where(file => File.ReadAllText(file).Contains("NamedClient.Default", StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .ToList();
            Assert.Empty(asking);
        }

        /// <summary>
        /// Ten seconds for a connection a test expects the guard to refuse: were it let through, an address nobody
        /// answers would hold the test for minutes, and the failure would read as a hang rather than a wrong answer.
        /// </summary>
        private static CancellationTokenSource Soon()
        {
            var soon = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            soon.CancelAfter(TimeSpan.FromSeconds(10));
            return soon;
        }

        private static Func<string, CancellationToken, Task<IPAddress[]>> Answers(params (string Host, IPAddress Address)[] answers)
        {
            return (host, _) => Task.FromResult(answers.Where(answer => string.Equals(answer.Host, host, StringComparison.OrdinalIgnoreCase)).Select(answer => answer.Address).ToArray());
        }

        /// <summary>Answers each connection with the response given, until the listener stops.</summary>
        private static async Task Serve(TcpListener listener, Func<string, string> respond, CancellationToken cancellationToken)
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException or OperationCanceledException or InvalidOperationException)
                {
                    // Stopped: during a wait, or before the next one began, when accepting says it is not listening.
                    return;
                }

                using (client)
                {
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var request = new StringBuilder();
                    while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    var answer = Encoding.ASCII.GetBytes(respond(request.ToString()));
                    await stream.WriteAsync(answer, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
