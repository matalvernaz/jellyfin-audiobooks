using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The silent notification for a smaller copy: Apple's background kind (push type background, priority 5,
    /// content-available and nothing to show), to the one device that asked and only if it is that user's.
    /// </summary>
    public sealed class PodcastPushConversionNoticeTests : IDisposable
    {
        private const string ServerId = "0123456789abcdef0123456789abcdef";

        private static readonly DateTime _now = new(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "podcastpush-conversion-" + Guid.NewGuid().ToString("N"));
        private readonly FakeApns _apple = new();
        private readonly ManualClock _clock = new(_now);
        private readonly User _alice = new("alice", "auth-provider", "reset-provider");
        private readonly User _bob = new("bob", "auth-provider", "reset-provider");
        private readonly ConversionNotice _ready = new(Guid.Parse("11111111-2222-3333-4444-555555555555"), Guid.Parse("66666666-7777-8888-9999-000000000000"), ConversionState.Ready);

        public PodcastPushConversionNoticeTests()
        {
            Directory.CreateDirectory(_folder);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(KeyPath, key.ExportPkcs8PrivateKeyPem());
        }

        private string KeyPath => Path.Combine(_folder, "apns-TESTKEY123.p8");

        public void Dispose()
        {
            _apple.Dispose();
            Directory.Delete(_folder, true);
        }

        private static string Token(char fill) => new(fill, 64);

        private PodcastPushService Service()
        {
            var users = new Mock<IUserManager>();
            users.Setup(x => x.GetUserById(It.IsAny<Guid>())).Returns<Guid>(id => new[] { _alice, _bob }.FirstOrDefault(user => user.Id.Equals(id)));
            var host = new Mock<IServerApplicationHost>();
            host.Setup(x => x.SystemId).Returns(ServerId);
            var http = new Mock<IHttpClientFactory>();
            http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_apple, false));
            return new PodcastPushService(
                users.Object,
                Mock.Of<ILibraryManager>(),
                host.Object,
                http.Object,
                NullLoggerFactory.Instance,
                Path.Combine(_folder, PodcastPushStore.FileName),
                new ApnsSettings { KeyPath = KeyPath, KeyId = "TESTKEY123", TeamId = "TEAMID1234" },
                _clock,
                TimeSpan.FromMilliseconds(300));
        }

        [Fact]
        public async Task OnlyTheDeviceThatAskedIsWokenSilently()
        {
            using var push = Service();
            push.RegisterDevice(_alice.Id, Token('a'), "production", "her other phone");
            push.RegisterDevice(_alice.Id, Token('b'), "production", "the phone that asked");

            Assert.True(await push.SendConversionNoticeAsync(_alice.Id, Token('b').ToUpperInvariant(), _ready, TestContext.Current.CancellationToken));

            var sent = Assert.Single(_apple.Requests);
            Assert.Equal(Token('b'), sent.Token);
            Assert.Equal("background", sent.Headers["apns-push-type"]);
            Assert.Equal("5", sent.Headers["apns-priority"]);
            using var body = JsonDocument.Parse(sent.Body);
            var aps = body.RootElement.GetProperty("aps");
            Assert.Equal(1, aps.GetProperty("content-available").GetInt32());
            Assert.Equal(new[] { "content-available" }, aps.EnumerateObject().Select(property => property.Name));
            Assert.Equal("11111111222233334444555555555555", body.RootElement.GetProperty("conversionId").GetString());
            Assert.Equal("66666666777788889999000000000000", body.RootElement.GetProperty("itemId").GetString());
            Assert.Equal("Ready", body.RootElement.GetProperty("state").GetString());
            Assert.Equal(ServerId, body.RootElement.GetProperty("serverId").GetString());
        }

        /// <summary>A request names a token: one that is somebody else's device is never woken, nor one nobody registered.</summary>
        [Fact]
        public async Task SomebodyElsesDeviceIsNeverWoken()
        {
            using var push = Service();
            push.RegisterDevice(_bob.Id, Token('b'), "production", "bob's phone");

            Assert.False(await push.SendConversionNoticeAsync(_alice.Id, Token('b'), _ready, TestContext.Current.CancellationToken));
            Assert.False(await push.SendConversionNoticeAsync(_alice.Id, Token('c'), _ready, TestContext.Current.CancellationToken));
            Assert.False(await push.SendConversionNoticeAsync(_alice.Id, "not hexadecimal", _ready, TestContext.Current.CancellationToken));
            Assert.Empty(_apple.Requests);
        }

        [Fact]
        public async Task ADisabledAccountIsNotWoken()
        {
            using var push = Service();
            push.RegisterDevice(_alice.Id, Token('a'), "production", "the phone");
            _alice.SetPermission(PermissionKind.IsDisabled, true);

            Assert.False(await push.SendConversionNoticeAsync(_alice.Id, Token('a'), _ready, TestContext.Current.CancellationToken));
            Assert.Empty(_apple.Requests);
        }

        /// <summary>The new-episode notifications are unchanged: shown and heard, priority 10.</summary>
        [Fact]
        public async Task OtherNotificationsAreStillAlerts()
        {
            using var push = Service();
            push.RegisterDevice(_alice.Id, Token('a'), "production", "the phone");

            await push.SendTestAsync(_alice.Id, TestContext.Current.CancellationToken);

            var sent = Assert.Single(_apple.Requests);
            Assert.Equal("alert", sent.Headers["apns-push-type"]);
            Assert.Equal("10", sent.Headers["apns-priority"]);
        }
    }
}
