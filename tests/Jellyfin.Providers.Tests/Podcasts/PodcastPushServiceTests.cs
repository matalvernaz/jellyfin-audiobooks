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
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Who is told what, against a fake of Apple's push service that answers the awkward way: a 410 for a phone whose app is
    /// gone, no answer at all, a user with two phones, a phone that changed hands, a user who cannot see the show, a user no
    /// longer on the server, and no key at all.
    /// </summary>
    public sealed class PodcastPushServiceTests : IDisposable
    {
        private const string ServerId = "0123456789abcdef0123456789abcdef";

        private static readonly DateTime _now = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "podcastpush-service-" + Guid.NewGuid().ToString("N"));
        private readonly FakeApns _apple = new();
        private readonly ManualClock _clock = new(_now);
        private readonly Podcast _show = new() { Id = Guid.NewGuid(), Name = "Midnight Burger" };
        private readonly List<User> _users = new();
        private readonly HashSet<Guid> _cannotSee = new();
        private readonly Mock<ILibraryManager> _library = new();

        public PodcastPushServiceTests()
        {
            Directory.CreateDirectory(_folder);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(KeyPath, key.ExportPkcs8PrivateKeyPem());
            Alice = AddUser("alice");
            Bob = AddUser("bob");
            Carol = AddUser("carol");
            _library.Setup(x => x.GetItemById<Podcast>(It.IsAny<Guid>(), It.IsAny<User?>()))
                .Returns<Guid, User?>((id, user) => id.Equals(_show.Id) && (user is null || !_cannotSee.Contains(user.Id)) ? _show : null);
            _library.Setup(x => x.GetItemById(It.IsAny<Guid>())).Returns<Guid>(id => id.Equals(_show.Id) ? _show : null);
        }

        private string KeyPath => Path.Combine(_folder, "apns-TESTKEY123.p8");

        private User Alice { get; }

        private User Bob { get; }

        private User Carol { get; }

        private static IReadOnlyList<PodcastNewEpisode> TwoEpisodes { get; } = new[]
        {
            new PodcastNewEpisode(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Chapter 41 - Older", _now.AddDays(-1)),
            new PodcastNewEpisode(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Chapter 42 - Newest", _now.AddHours(-2)),
        };

        public void Dispose()
        {
            _apple.Dispose();
            Directory.Delete(_folder, true);
        }

        private static string Token(char fill) => new(fill, 64);

        private User AddUser(string name)
        {
            var user = new User(name, "auth-provider", "reset-provider");
            _users.Add(user);
            return user;
        }

        private PodcastPushService Service(ApnsSettings? settings = null, Microsoft.Extensions.Logging.ILoggerFactory? logs = null)
        {
            var users = new Mock<IUserManager>();
            users.Setup(x => x.GetUserById(It.IsAny<Guid>())).Returns<Guid>(id => _users.FirstOrDefault(user => user.Id.Equals(id)));

            // As the real one does (UserManager.GetUserById).
            users.Setup(x => x.GetUserById(Guid.Empty)).Throws(new ArgumentException("Guid can't be empty", "id"));
            var host = new Mock<IServerApplicationHost>();
            host.Setup(x => x.SystemId).Returns(ServerId);
            var http = new Mock<IHttpClientFactory>();
            http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_apple, false));
            return new PodcastPushService(
                users.Object,
                _library.Object,
                host.Object,
                http.Object,
                logs ?? NullLoggerFactory.Instance,
                Path.Combine(_folder, PodcastPushStore.FileName),
                settings ?? new ApnsSettings { KeyPath = KeyPath, KeyId = "TESTKEY123", TeamId = "TEAMID1234" },
                _clock,
                TimeSpan.FromMilliseconds(300));
        }

        /// <summary>
        /// Apple answers BadDeviceToken for a token sent to the wrong one of its two services as well as for a dead one:
        /// the other is tried once, and a device that answers there is kept there (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task ADeviceOnTheOtherServiceIsMovedThereNotDropped()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "a build from Xcode");
            push.SetNotifying(Alice.Id, _show.Id, true);
            _apple.Answers[Token('a')] = request => request.Uri.Host.Contains("sandbox", StringComparison.Ordinal)
                ? FakeApns.Answer(HttpStatusCode.OK)
                : FakeApns.Answer(HttpStatusCode.BadRequest, "BadDeviceToken");

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Equal(
                new[] { "api.push.apple.com", "api.sandbox.push.apple.com", "api.sandbox.push.apple.com" },
                _apple.For(Token('a')).Select(request => request.Uri.Host));
        }

        /// <summary>A token both of Apple's services refuse is dropped, and not tried again.</summary>
        [Fact]
        public async Task ATokenBothServicesRefuseIsDropped()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "gone");
            push.SetNotifying(Alice.Id, _show.Id, true);
            _apple.Answers[Token('a')] = _ => FakeApns.Answer(HttpStatusCode.BadRequest, "BadDeviceToken");

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Equal(2, _apple.For(Token('a')).Count);
        }

        /// <summary>
        /// The administrator's test is how the key is proved, so it says whether sending is set up at all, and why each
        /// device failed, by the end of its token only (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task TheTestSaysWhetherSendingIsSetUpAndWhyADeviceFailed()
        {
            using (var unset = Service(new ApnsSettings()))
            {
                unset.RegisterDevice(Bob.Id, Token('a'), "production", "phone");
                var none = await unset.SendTestAsync(Bob.Id, TestContext.Current.CancellationToken);
                Assert.False(none.SetUp);
                Assert.False(string.IsNullOrWhiteSpace(none.Problem));
                Assert.Equal(1, none.Failed);
            }

            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('b'), "production", "fine");
            push.RegisterDevice(Alice.Id, Token('c'), "production", "refused");
            _apple.Answers[Token('c')] = _ => FakeApns.Answer(HttpStatusCode.Forbidden, "InvalidProviderToken");

            var tested = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.True(tested.SetUp);
            Assert.Null(tested.Problem);
            Assert.Equal(1, tested.Sent);
            Assert.Equal(1, tested.Failed);
            var failure = Assert.Single(tested.Failures);
            Assert.Contains("InvalidProviderToken", failure, StringComparison.Ordinal);
            Assert.Contains(ApnsClient.Tail(Token('c')), failure, StringComparison.Ordinal);
            Assert.DoesNotContain(Token('c'), failure, StringComparison.Ordinal);
        }

        /// <summary>
        /// The server says whether it can send (the app hides its switch when it cannot), and a key that could not be read
        /// is read again a while later, so mending its mount needs no restart.
        /// </summary>
        [Fact]
        public void TheServerSaysWhetherItCanSendAndTriesAnUnreadableKeyAgain()
        {
            using (var unset = Service(new ApnsSettings()))
            {
                Assert.False(unset.IsAvailable);
            }

            var later = Path.Combine(_folder, "apns-LATER.p8");
            using var push = Service(new ApnsSettings { KeyPath = later, KeyId = "TESTKEY123", TeamId = "TEAMID1234" });
            Assert.False(push.IsAvailable);

            File.Copy(KeyPath, later);
            Assert.False(push.IsAvailable);
            _clock.Advance(PodcastPushService.KeyRetry);
            Assert.True(push.IsAvailable);
        }

        /// <summary>
        /// An entry with no user (a hand-edited file) is dropped rather than looked up, which the server refuses; and a
        /// removed show's choices go with it, so adding it again starts with nobody told.
        /// </summary>
        [Fact]
        public void AnEmptyUserIsDroppedAndARemovedShowIsForgotten()
        {
            using var push = Service();
            push.SetNotifying(Guid.Empty, _show.Id, true);
            push.SetNotifying(Bob.Id, _show.Id, true);

            push.SetNotifying(Alice.Id, _show.Id, true);

            Assert.False(push.IsNotifying(Guid.Empty, _show.Id));
            Assert.True(push.IsNotifying(Bob.Id, _show.Id));
            push.ForgetShow(_show.Id);
            Assert.False(push.IsNotifying(Alice.Id, _show.Id));
            Assert.False(push.IsNotifying(Bob.Id, _show.Id));
        }

        /// <summary>
        /// An account that is switched off is told nothing: it cannot even sign in to turn its notifications off
        /// (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task ADisabledAccountIsToldNothing()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Alice");
            push.RegisterDevice(Bob.Id, Token('b'), "production", "Bob");
            push.SetNotifying(Alice.Id, _show.Id, true);
            push.SetNotifying(Bob.Id, _show.Id, true);
            Bob.SetPermission(PermissionKind.IsDisabled, true);

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Single(_apple.For(Token('a')));
            Assert.Empty(_apple.For(Token('b')));
        }

        /// <summary>No log line holds a whole device token or the server's signed token: only a token's last six characters.</summary>
        [Fact]
        public async Task NoLogLineHoldsAWholeToken()
        {
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var push = Service(logs: new LinesLoggerFactory(lines));
            push.RegisterDevice(Alice.Id, Token('a'), "production", "phone");
            push.RegisterDevice(Alice.Id, Token('b'), "production", "gone");
            push.RegisterDevice(Alice.Id, Token('c'), "sandbox", "refused");
            push.SetNotifying(Alice.Id, _show.Id, true);
            _apple.Answers[Token('b')] = _ => FakeApns.Answer(HttpStatusCode.Gone, "Unregistered");
            _apple.Answers[Token('c')] = _ => FakeApns.Answer(HttpStatusCode.Forbidden, "ExpiredProviderToken");

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);
            push.RemoveDevice(Alice.Id, Token('a'));

            Assert.NotEmpty(lines);
            foreach (var line in lines)
            {
                Assert.DoesNotContain(Token('a'), line, StringComparison.Ordinal);
                Assert.DoesNotContain(Token('b'), line, StringComparison.Ordinal);
                Assert.DoesNotContain(Token('c'), line, StringComparison.Ordinal);
                Assert.DoesNotContain("eyJ", line, StringComparison.Ordinal);
            }
        }

        private static PushNotice RequestNotice() => new()
        {
            Title = "Request approved",
            Body = "Alex approved Dune. It is on its way.",
            Kind = "requests",
            Data = new Dictionary<string, string> { ["medium"] = "movie", ["itemKey"] = "tmdb:438631" },
        };

        /// <summary>
        /// A notice from another service reaches each of the user's devices and nobody else's, as the request notices
        /// contract says (2026-10-30).
        /// </summary>
        [Fact]
        public async Task ANoticeReachesEachOfOneUsersDevicesAndNobodyElses()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "iPhone");
            push.RegisterDevice(Alice.Id, Token('b'), "sandbox", "iPad (debug build)");
            push.RegisterDevice(Bob.Id, Token('c'), "production", "Bob");

            var told = await push.NotifyUserAsync(Alice.Id, RequestNotice(), TestContext.Current.CancellationToken);

            Assert.NotNull(told);
            Assert.Equal((2, 0, 0), (told.Sent, told.Failed, told.Dropped));
            Assert.Single(_apple.For(Token('a')));
            Assert.Single(_apple.For(Token('b')));
            Assert.Empty(_apple.For(Token('c')));
            using var payload = JsonDocument.Parse(_apple.For(Token('a'))[0].Body);
            Assert.Equal("Alex approved Dune. It is on its way.", payload.RootElement.GetProperty("aps").GetProperty("alert").GetProperty("body").GetString());
            Assert.Equal("requests", payload.RootElement.GetProperty("kind").GetString());
            Assert.Equal(ServerId, payload.RootElement.GetProperty("serverId").GetString());
            Assert.Equal("tmdb:438631", payload.RootElement.GetProperty("itemKey").GetString());
        }

        /// <summary>
        /// One of the server's own library notices reaches each of one user's devices, shaped like a new episode (item and
        /// server, no kind); nobody else's, nobody at all for a user who is not there, and nothing on a disabled account.
        /// </summary>
        [Fact]
        public async Task ALibraryNoticeReachesEachOfOneUsersDevicesAndNobodyElses()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "iPhone");
            push.RegisterDevice(Alice.Id, Token('b'), "sandbox", "iPad (debug build)");
            push.RegisterDevice(Bob.Id, Token('c'), "production", "Bob");
            var item = Guid.Parse("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");
            var notice = new ItemNotice("New film", "Dune", item, "library-films");

            var told = await push.SendItemNoticeAsync(Alice.Id, notice, TestContext.Current.CancellationToken);

            Assert.NotNull(told);
            Assert.Equal((2, 0, 0), (told.Sent, told.Failed, told.Dropped));
            Assert.Empty(_apple.For(Token('c')));
            using var payload = JsonDocument.Parse(_apple.For(Token('a'))[0].Body);
            Assert.Equal("0a1b2c3d4e5f60718293a4b5c6d7e8f9", payload.RootElement.GetProperty("itemId").GetString());
            Assert.Equal(ServerId, payload.RootElement.GetProperty("serverId").GetString());
            Assert.False(payload.RootElement.TryGetProperty("kind", out _));

            Assert.Null(await push.SendItemNoticeAsync(Guid.NewGuid(), notice, TestContext.Current.CancellationToken));
            Bob.SetPermission(PermissionKind.IsDisabled, true);
            var disabled = await push.SendItemNoticeAsync(Bob.Id, notice, TestContext.Current.CancellationToken);
            Assert.Equal((0, 0, 0), (disabled!.Sent, disabled.Failed, disabled.Dropped));
            Assert.Empty(_apple.For(Token('c')));
        }

        /// <summary>
        /// Nobody, a disabled account, a gone phone and a server with no key: each answered without a notice where none
        /// belongs, and a phone Apple says is gone dropped as it is for an episode.
        /// </summary>
        [Fact]
        public async Task ANoticeToNobodyOrADisabledAccountOrAGonePhoneIsAnsweredAsSuch()
        {
            using var push = Service();
            Assert.Null(await push.NotifyUserAsync(Guid.NewGuid(), RequestNotice(), TestContext.Current.CancellationToken));
            Assert.Null(await push.NotifyUserAsync(Guid.Empty, RequestNotice(), TestContext.Current.CancellationToken));

            push.RegisterDevice(Bob.Id, Token('b'), "production", "Bob");
            Bob.SetPermission(PermissionKind.IsDisabled, true);
            var disabled = await push.NotifyUserAsync(Bob.Id, RequestNotice(), TestContext.Current.CancellationToken);
            Assert.Equal((0, 0, 0), (disabled!.Sent, disabled.Failed, disabled.Dropped));
            Assert.Empty(_apple.For(Token('b')));

            push.RegisterDevice(Carol.Id, Token('c'), "production", "Carol's old phone");
            push.RegisterDevice(Carol.Id, Token('d'), "production", "Carol's phone");
            _apple.Answers[Token('c')] = _ => FakeApns.Answer(HttpStatusCode.Gone, "Unregistered");
            var gone = await push.NotifyUserAsync(Carol.Id, RequestNotice(), TestContext.Current.CancellationToken);
            Assert.Equal((1, 0, 1), (gone!.Sent, gone.Failed, gone.Dropped));
            var again = await push.NotifyUserAsync(Carol.Id, RequestNotice(), TestContext.Current.CancellationToken);
            Assert.Equal((1, 0, 0), (again!.Sent, again.Failed, again.Dropped));
        }

        /// <summary>A notice the server does not send is refused before anything is sent, with the reason.</summary>
        [Fact]
        public async Task ANoticeTheServerDoesNotSendIsRefusedBeforeAnythingIsSent()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "iPhone");
            var bad = RequestNotice();
            bad.Data = new Dictionary<string, string> { ["itemId"] = "22222222222222222222222222222222" };

            var refused = await Assert.ThrowsAsync<ArgumentException>(() => push.NotifyUserAsync(Alice.Id, bad, TestContext.Current.CancellationToken));

            Assert.Contains("itemId", refused.Message, StringComparison.Ordinal);
            Assert.Empty(_apple.Requests);
        }

        /// <summary>Without a key a notice sends nothing and counts each device as failed.</summary>
        [Fact]
        public async Task WithoutAKeyANoticeSendsNothing()
        {
            using var push = Service(new ApnsSettings());
            push.RegisterDevice(Alice.Id, Token('a'), "production", "iPhone");

            var told = await push.NotifyUserAsync(Alice.Id, RequestNotice(), TestContext.Current.CancellationToken);

            Assert.Equal((0, 1, 0), (told!.Sent, told.Failed, told.Dropped));
            Assert.Empty(_apple.Requests);
        }

        [Fact]
        public async Task EachOfAUsersDevicesGetsOneNotificationForThePass()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "iPhone");
            push.RegisterDevice(Alice.Id, Token('b'), "sandbox", "iPad (debug build)");
            push.SetNotifying(Alice.Id, _show.Id, true);

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Single(_apple.For(Token('a')));
            Assert.Single(_apple.For(Token('b')));
            Assert.Equal("https://api.sandbox.push.apple.com/3/device/" + Token('b'), _apple.For(Token('b'))[0].Uri.ToString());
            using var payload = JsonDocument.Parse(_apple.For(Token('a'))[0].Body);
            Assert.Equal("Midnight Burger", payload.RootElement.GetProperty("aps").GetProperty("alert").GetProperty("title").GetString());
            Assert.Equal("2 new episodes: Chapter 42 - Newest", payload.RootElement.GetProperty("aps").GetProperty("alert").GetProperty("body").GetString());
            Assert.Equal("22222222222222222222222222222222", payload.RootElement.GetProperty("itemId").GetString());
            Assert.Equal(ServerId, payload.RootElement.GetProperty("serverId").GetString());
        }

        [Fact]
        public async Task OnlyThoseWhoAskedAreTold()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Alice");
            push.RegisterDevice(Bob.Id, Token('b'), "production", "Bob");
            push.SetNotifying(Alice.Id, _show.Id, true);

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Single(_apple.For(Token('a')));
            Assert.Empty(_apple.For(Token('b')));
        }

        [Fact]
        public async Task APhoneAppleSaysIsGoneIsDroppedAndTheOthersStillHear()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Old phone");
            push.RegisterDevice(Alice.Id, Token('b'), "production", "New phone");
            push.SetNotifying(Alice.Id, _show.Id, true);
            _apple.Answers[Token('a')] = _ => FakeApns.Answer(HttpStatusCode.Gone, "Unregistered");

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Single(_apple.For(Token('a')));
            Assert.Equal(2, _apple.For(Token('b')).Count);

            // Dropped for good: a restart reads the registry without it.
            using var again = Service();
            Assert.Equal(1, (await again.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken)).Sent);
        }

        [Fact]
        public async Task APhoneThatDoesNotAnswerFailsAndIsKeptAndTheNextStillHears()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Silent");
            push.RegisterDevice(Bob.Id, Token('b'), "production", "Fine");
            push.SetNotifying(Alice.Id, _show.Id, true);
            push.SetNotifying(Bob.Id, _show.Id, true);
            _apple.Answers[Token('a')] = _ => null;

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Single(_apple.For(Token('a')));
            Assert.Single(_apple.For(Token('b')));
            _apple.Answers.TryRemove(Token('a'), out _);
            Assert.Equal(1, (await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken)).Sent);
        }

        [Fact]
        public async Task APhoneThatChangedHandsIsToldOnlyWhatItsNewUserAsked()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Shared iPad");
            push.SetNotifying(Alice.Id, _show.Id, true);
            push.RegisterDevice(Bob.Id, Token('a'), "production", "Shared iPad");

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            Assert.Empty(_apple.For(Token('a')));

            push.SetNotifying(Bob.Id, _show.Id, true);
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            Assert.Single(_apple.For(Token('a')));
        }

        [Fact]
        public async Task AUserWhoCannotSeeTheShowIsToldNothing()
        {
            using var push = Service();
            push.RegisterDevice(Carol.Id, Token('c'), "production", "Carol");
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Alice");
            push.SetNotifying(Carol.Id, _show.Id, true);
            push.SetNotifying(Alice.Id, _show.Id, true);
            _cannotSee.Add(Carol.Id);

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Empty(_apple.For(Token('c')));
            Assert.Single(_apple.For(Token('a')));
        }

        [Fact]
        public async Task AUserNoLongerOnTheServerIsToldNothingAndForgotten()
        {
            using var push = Service();
            push.RegisterDevice(Bob.Id, Token('b'), "production", "Bob");
            push.SetNotifying(Bob.Id, _show.Id, true);
            _users.Remove(Bob);

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Empty(_apple.Requests);
            Assert.False(push.IsNotifying(Bob.Id, _show.Id));
        }

        [Fact]
        public async Task WithoutAKeyNothingIsSentAndTheChoicesAreStillKept()
        {
            using var push = Service(new ApnsSettings());
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Alice");
            push.SetNotifying(Alice.Id, _show.Id, true);

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            var test = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.Empty(_apple.Requests);
            Assert.Equal(1, test.Failed);
            Assert.True(push.IsNotifying(Alice.Id, _show.Id));
        }

        [Fact]
        public async Task AKeyFileThatCannotBeReadSendsNothing()
        {
            using var push = Service(new ApnsSettings { KeyPath = Path.Combine(_folder, "missing.p8"), KeyId = "TESTKEY123", TeamId = "TEAMID1234" });
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Alice");

            var test = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.Empty(_apple.Requests);
            Assert.Equal(1, test.Failed);
        }

        [Fact]
        public async Task TheTestCountsWhatWasSentFailedAndDropped()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Fine");
            push.RegisterDevice(Alice.Id, Token('b'), "production", "Sandbox token sent to production");
            push.RegisterDevice(Alice.Id, Token('c'), "production", "Busy");
            push.RegisterDevice(Bob.Id, Token('d'), "production", "Somebody else's");
            _apple.Answers[Token('b')] = _ => FakeApns.Answer(HttpStatusCode.BadRequest, "BadDeviceToken");
            _apple.Answers[Token('c')] = _ => FakeApns.Answer(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable");

            var test = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.Equal((1, 1, 1), (test.Sent, test.Failed, test.Dropped));
            Assert.Empty(_apple.For(Token('d')));
            using var payload = JsonDocument.Parse(_apple.For(Token('a'))[0].Body);
            Assert.Equal("Test notification from your server", payload.RootElement.GetProperty("aps").GetProperty("alert").GetProperty("body").GetString());
        }

        [Fact]
        public async Task TheServersTokenIsMadeOnceAndReused()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "A");
            push.RegisterDevice(Alice.Id, Token('b'), "production", "B");
            push.SetNotifying(Alice.Id, _show.Id, true);

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            _clock.Advance(TimeSpan.FromMinutes(30));
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            _clock.Advance(TimeSpan.FromMinutes(25));
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            var bearers = _apple.Requests.Select(request => request.Bearer).ToList();
            Assert.Equal(6, bearers.Count);
            Assert.Single(bearers.Take(4).Distinct());
            Assert.Single(bearers.Skip(4).Distinct());
            Assert.NotEqual(bearers[0], bearers[4]);
        }

        [Theory]
        [InlineData("not hex at all, not hex at all, not hex at all, not hex at all!!", "production")]
        [InlineData("abc", "production")]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "production")]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "development")]
        public void ABadTokenOrEnvironmentIsRefused(string token, string environment)
        {
            using var push = Service();

            Assert.Throws<ArgumentException>(() => push.RegisterDevice(Alice.Id, token, environment, "x"));
        }

        [Fact]
        public async Task AnUpperCaseTokenIsTheSameDevice()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('A'), "Production", "A");
            push.RemoveDevice(Alice.Id, Token('a'));

            Assert.Equal(0, (await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken)).Sent);
        }

        /// <summary>
        /// Apple's refusal arrives after the phone registered again, here as another account signs in on it: that newer
        /// registration is not dropped by an answer about the one before it (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task ADeviceThatRegisteredAgainWhileAppleAnsweredIsKept()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Shared iPad");
            push.SetNotifying(Alice.Id, _show.Id, true);
            var registeredAgain = false;
            _apple.Answers[Token('a')] = _ =>
            {
                if (!registeredAgain)
                {
                    registeredAgain = true;
                    _clock.Advance(TimeSpan.FromSeconds(5));
                    push.RegisterDevice(Bob.Id, Token('a'), "production", "Shared iPad");
                }

                return FakeApns.Answer(HttpStatusCode.BadRequest, "BadDeviceToken");
            };

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            // Refused by both services, and still Bob's.
            Assert.Equal(2, _apple.For(Token('a')).Count);
            _apple.Answers.Clear();
            Assert.Equal(1, (await push.SendTestAsync(Bob.Id, TestContext.Current.CancellationToken)).Sent);
        }

        /// <summary>
        /// A 410 says when the token stopped being good. A phone that registered after that moment has it again (Apple's
        /// advice is to stop only until it registers again), so it is kept; one that has not is dropped (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task AGoneAnswerFromBeforeTheLastRegistrationKeepsTheDevice()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "Reinstalled");
            push.SetNotifying(Alice.Id, _show.Id, true);
            _apple.Answers[Token('a')] = _ => FakeApns.Answer(HttpStatusCode.Gone, "Unregistered");
            _apple.GoneSince = new DateTimeOffset(_now.AddHours(-1), TimeSpan.Zero);

            var kept = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Equal((0, 1, 0), (kept.Sent, kept.Failed, kept.Dropped));
            Assert.Equal(2, _apple.For(Token('a')).Count);

            _apple.GoneSince = new DateTimeOffset(_now.AddHours(1), TimeSpan.Zero);
            var dropped = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);
            var after = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.Equal((0, 0, 1), (dropped.Sent, dropped.Failed, dropped.Dropped));
            Assert.Equal((0, 0, 0), (after.Sent, after.Failed, after.Dropped));
            Assert.Equal(3, _apple.For(Token('a')).Count);
        }

        /// <summary>
        /// Refused where it registered and gone on the other service: the other service's 410, with its time, decides, so
        /// a phone that registered after that time is kept like any other (review panel, round 2).
        /// </summary>
        [Fact]
        public async Task AGoneAnswerFromTheOtherServiceIsWeighedByItsTime()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "a build from Xcode");
            _apple.Answers[Token('a')] = request => request.Uri.Host.Contains("sandbox", StringComparison.Ordinal)
                ? FakeApns.Answer(HttpStatusCode.Gone, "Unregistered")
                : FakeApns.Answer(HttpStatusCode.BadRequest, "BadDeviceToken");
            _apple.GoneSince = new DateTimeOffset(_now.AddHours(-1), TimeSpan.Zero);

            var kept = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.Equal((0, 1, 0), (kept.Sent, kept.Failed, kept.Dropped));
            Assert.Contains(kept.Failures, failure => failure.Contains("410", StringComparison.Ordinal));

            _apple.GoneSince = new DateTimeOffset(_now.AddHours(1), TimeSpan.Zero);
            var dropped = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.Equal((0, 0, 1), (dropped.Sent, dropped.Failed, dropped.Dropped));
            Assert.Equal(4, _apple.For(Token('a')).Count);
        }

        /// <summary>
        /// DeviceTokenNotForTopic comes for every device alike when the topic setting is wrong: a failure the test names,
        /// never a reason to empty the registry (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task ATokenNotForTheTopicIsKeptAndSaid()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "phone");
            push.SetNotifying(Alice.Id, _show.Id, true);
            _apple.Answers[Token('a')] = _ => FakeApns.Answer(HttpStatusCode.BadRequest, "DeviceTokenNotForTopic");

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);
            var test = await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken);

            Assert.Equal((0, 1, 0), (test.Sent, test.Failed, test.Dropped));
            Assert.Contains(test.Failures, failure => failure.Contains("DeviceTokenNotForTopic", StringComparison.Ordinal));
            Assert.Equal(2, _apple.For(Token('a')).Count);
        }

        /// <summary>
        /// A drop the store cannot save leaves that device for next time, and stops nobody else being told (review
        /// 2026-10-29).
        /// </summary>
        [Fact]
        public async Task AStoreThatCannotSaveDoesNotStopTheOthersBeingTold()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "gone");
            push.RegisterDevice(Bob.Id, Token('b'), "production", "fine");
            push.SetNotifying(Alice.Id, _show.Id, true);
            push.SetNotifying(Bob.Id, _show.Id, true);
            _apple.Answers[Token('a')] = _ => FakeApns.Answer(HttpStatusCode.Gone, "Unregistered");

            // Every save fails from here: where the store writes its next copy, a folder stands.
            var blocker = Path.Combine(_folder, PodcastPushStore.FileName + ".saving");
            Directory.CreateDirectory(blocker);
            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Single(_apple.For(Token('a')));
            Assert.Single(_apple.For(Token('b')));

            // Not dropped, so tried again once saving works.
            Directory.Delete(blocker);
            _apple.Answers.Clear();
            Assert.Equal(1, (await push.SendTestAsync(Alice.Id, TestContext.Current.CancellationToken)).Sent);
        }

        /// <summary>
        /// The store turning unreadable in the middle of a pass ends it quietly: the pass finishes and says what it did,
        /// instead of failing on whoever comes next (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task AStoreThatTurnsUnreadableMidwayFinishesThePass()
        {
            using var push = Service();
            push.RegisterDevice(Alice.Id, Token('a'), "production", "gone");
            push.RegisterDevice(Bob.Id, Token('b'), "production", "fine");
            push.SetNotifying(Alice.Id, _show.Id, true);
            push.SetNotifying(Bob.Id, _show.Id, true);
            var file = Path.Combine(_folder, PodcastPushStore.FileName);
            _apple.Answers[Token('a')] = _ =>
            {
                // While Alice's answer is on its way the file is damaged, and the drop it brings cannot be saved.
                File.WriteAllText(file, "<PodcastPushState><Devices><broken");
                Directory.CreateDirectory(file + ".saving");
                return FakeApns.Answer(HttpStatusCode.Gone, "Unregistered");
            };

            await push.AnnounceAsync(_show, TwoEpisodes, TestContext.Current.CancellationToken);

            Assert.Single(_apple.For(Token('a')));
            Assert.Empty(_apple.For(Token('b')));
        }

        private sealed class LinesLoggerFactory : Microsoft.Extensions.Logging.ILoggerFactory
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines;

            public LinesLoggerFactory(System.Collections.Concurrent.ConcurrentQueue<string> lines)
            {
                _lines = lines;
            }

            public void AddProvider(Microsoft.Extensions.Logging.ILoggerProvider provider)
            {
            }

            public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new LinesLogger(_lines);

            public void Dispose()
            {
            }
        }

        private sealed class LinesLogger : Microsoft.Extensions.Logging.ILogger
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines;

            public LinesLogger(System.Collections.Concurrent.ConcurrentQueue<string> lines)
            {
                _lines = lines;
            }

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                _lines.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
            }
        }
    }
}
