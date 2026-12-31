using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The device registry and the per-user, per-show choices: one entry per token, a token moving to whoever registered it
    /// last, a user forgetting only their own device, and every list bounded.
    /// </summary>
    public sealed class PodcastPushStoreTests : IDisposable
    {
        private static readonly DateTime _now = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);

        private static readonly Guid _alice = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

        private static readonly Guid _bob = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

        private static readonly Guid _show = Guid.Parse("cccccccc-0000-0000-0000-000000000003");

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "podcastpush-" + Guid.NewGuid().ToString("N"));

        private string FilePath => Path.Combine(_folder, PodcastPushStore.FileName);

        public void Dispose()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, true);
            }
        }

        private PodcastPushStore Store() => new(FilePath, NullLogger.Instance);

        private static string Token(int n) => n.ToString("x8", System.Globalization.CultureInfo.InvariantCulture).PadLeft(64, 'a');

        [Fact]
        public void RegisteringAgainRefreshesTheDeviceAndKeepsWhenItFirstCame()
        {
            var store = Store();
            store.Register(_alice, Token(1), "production", "Alice's iPhone", _now);
            store.Register(_alice, Token(1), "sandbox", "Alice's iPhone (debug)", _now.AddDays(3));

            var device = Assert.Single(store.DevicesOf(_alice));
            Assert.Equal(_now, device.RegisteredAt);
            Assert.Equal(_now.AddDays(3), device.LastSeenAt);
            Assert.Equal("sandbox", device.Environment);
            Assert.Equal("Alice's iPhone (debug)", device.DeviceName);
        }

        [Fact]
        public void ATokenMovesToWhoeverRegisteredItLast()
        {
            var store = Store();
            Assert.Null(store.Register(_alice, Token(1), "production", "Shared iPad", _now));

            var before = store.Register(_bob, Token(1), "production", "Shared iPad", _now.AddMinutes(5));

            Assert.Equal(_alice, before);
            Assert.Empty(store.DevicesOf(_alice));
            var device = Assert.Single(store.DevicesOf(_bob));
            Assert.Equal(_now.AddMinutes(5), device.RegisteredAt);
        }

        [Fact]
        public void AUserForgetsOnlyTheirOwnDevice()
        {
            var store = Store();
            store.Register(_alice, Token(1), "production", "A", _now);

            Assert.False(store.Remove(_bob, Token(1)));
            Assert.Single(store.DevicesOf(_alice));
            Assert.True(store.Remove(_alice, Token(1)));
            Assert.Empty(store.DevicesOf(_alice));
            Assert.False(store.Remove(_alice, Token(1)));
        }

        [Fact]
        public void ADeviceAppleRefusesIsDroppedWhoeverHoldsIt()
        {
            var store = Store();
            store.Register(_alice, Token(1), "production", "A", _now);

            Assert.True(store.Drop(Token(1), _now));
            Assert.Empty(store.DevicesOf(_alice));
        }

        /// <summary>
        /// Apple's answer is about the registration the sending used. One made since, while the answer was on its way,
        /// perhaps by another account or for the other service, is neither dropped nor moved by it (review 2026-10-29).
        /// </summary>
        [Fact]
        public void AnAnswerAboutAnEarlierRegistrationLeavesTheDeviceAsItIsNow()
        {
            var store = Store();
            store.Register(_alice, Token(1), "production", "Shared iPad", _now);
            store.Register(_bob, Token(1), "sandbox", "Shared iPad", _now.AddSeconds(2));

            Assert.False(store.Drop(Token(1), _now));
            Assert.False(store.Move(Token(1), "production", _now));
            var device = Assert.Single(store.DevicesOf(_bob));
            Assert.Equal("sandbox", device.Environment);

            // About the registration as it is now, it is done.
            Assert.True(store.Move(Token(1), "production", _now.AddSeconds(2)));
            Assert.Equal("production", Assert.Single(store.DevicesOf(_bob)).Environment);
            Assert.True(store.Drop(Token(1), _now.AddSeconds(2)));
            Assert.Empty(store.DevicesOf(_bob));
        }

        [Fact]
        public void AUserKeepsTheirTenMostRecentlySeenDevices()
        {
            var store = Store();
            for (var n = 1; n <= PodcastPushStore.MostDevicesPerUser + 2; n++)
            {
                store.Register(_alice, Token(n), "production", "Device " + n, _now.AddMinutes(n));
            }

            var kept = store.DevicesOf(_alice);
            Assert.Equal(PodcastPushStore.MostDevicesPerUser, kept.Count);
            Assert.DoesNotContain(kept, device => device.Token == Token(1) || device.Token == Token(2));
        }

        [Fact]
        public void TheServerKeepsAtMostTwoHundredDevices()
        {
            var store = Store();
            for (var n = 1; n <= PodcastPushStore.MostDevices + 5; n++)
            {
                store.Register(new Guid(n, 0, 0, new byte[8]), Token(n), "production", "D", _now.AddSeconds(n));
            }

            var all = Enumerable.Range(1, PodcastPushStore.MostDevices + 5).SelectMany(n => store.DevicesOf(new Guid(n, 0, 0, new byte[8]))).ToList();
            Assert.Equal(PodcastPushStore.MostDevices, all.Count);
            Assert.DoesNotContain(all, device => device.Token == Token(5));
            Assert.Contains(all, device => device.Token == Token(6));
        }

        [Fact]
        public void ADeviceUnseenForHalfAYearIsDropped()
        {
            var store = Store();
            store.Register(_alice, Token(1), "production", "Old phone", _now);
            store.Register(_alice, Token(2), "production", "New phone", _now.Add(PodcastPushStore.LongestUnseen).AddDays(1));

            Assert.Equal(new[] { Token(2) }, store.DevicesOf(_alice).Select(device => device.Token));
        }

        [Fact]
        public void AChoiceIsPerUserAndPerShow()
        {
            var store = Store();
            store.SetNotifying(_alice, _show, true, _now);

            Assert.True(store.IsNotifying(_alice, _show));
            Assert.False(store.IsNotifying(_bob, _show));
            Assert.False(store.IsNotifying(_alice, Guid.NewGuid()));
            Assert.Equal(new[] { _alice }, store.Listeners(_show));

            store.SetNotifying(_alice, _show, false, _now);
            Assert.False(store.IsNotifying(_alice, _show));
            Assert.Empty(store.Listeners(_show));
        }

        /// <summary>The app's list of switches (2026-10-31): a user's shows are theirs alone, and a switch turned off leaves it.</summary>
        [Fact]
        public void TheShowsAUserIsToldAboutAreTheirsAlone()
        {
            var store = Store();
            var other = Guid.NewGuid();
            var bobs = Guid.NewGuid();
            store.SetNotifying(_alice, _show, true, _now);
            store.SetNotifying(_alice, other, true, _now);
            store.SetNotifying(_bob, bobs, true, _now);

            Assert.Equal(new[] { _show, other }.Order(), store.ShowsOf(_alice).Order());
            Assert.Equal(new[] { bobs }, store.ShowsOf(_bob));
            Assert.Empty(store.ShowsOf(Guid.NewGuid()));

            store.SetNotifying(_alice, _show, false, _now);
            Assert.Equal(new[] { other }, store.ShowsOf(_alice));
        }

        [Fact]
        public void AUserIsToldAboutAtMostFiveHundredShowsTheOldestChoicesGoingFirst()
        {
            var store = Store();
            var shows = Enumerable.Range(1, PodcastPushStore.MostShowsPerUser + 1).Select(n => new Guid(n, 1, 1, new byte[8])).ToList();
            for (var n = 0; n < shows.Count; n++)
            {
                store.SetNotifying(_alice, shows[n], true, _now.AddSeconds(n));
            }

            Assert.False(store.IsNotifying(_alice, shows[0]));
            Assert.True(store.IsNotifying(_alice, shows[1]));
            Assert.True(store.IsNotifying(_alice, shows[^1]));
        }

        [Fact]
        public void WhatAUserNoLongerOnTheServerHadIsDropped()
        {
            var store = Store();
            store.Register(_alice, Token(1), "production", "A", _now);
            store.Register(_bob, Token(2), "production", "B", _now);
            store.SetNotifying(_alice, _show, true, _now);
            store.SetNotifying(_bob, _show, true, _now);

            var dropped = store.Prune(user => user.Equals(_bob), null, _now);

            Assert.Equal(2, dropped);
            Assert.Empty(store.DevicesOf(_alice));
            Assert.Equal(new[] { _bob }, store.Listeners(_show));
        }

        [Fact]
        public void AChoiceAboutAShowNoLongerInTheLibraryIsDropped()
        {
            var store = Store();
            var gone = Guid.NewGuid();
            store.SetNotifying(_alice, _show, true, _now);
            store.SetNotifying(_alice, gone, true, _now);

            store.Prune(_ => true, podcast => podcast.Equals(_show), _now);

            Assert.True(store.IsNotifying(_alice, _show));
            Assert.False(store.IsNotifying(_alice, gone));
        }

        [Fact]
        public void TheRegistrySurvivesARestartAndOnlyTheServerCanReadIt()
        {
            var store = Store();
            store.Register(_alice, Token(1), "sandbox", "Alice's iPhone", _now);
            store.SetNotifying(_alice, _show, true, _now);

            var again = Store();

            var device = Assert.Single(again.DevicesOf(_alice));
            Assert.Equal(Token(1), device.Token);
            Assert.Equal("sandbox", device.Environment);
            Assert.Equal(DateTimeKind.Utc, device.LastSeenAt.Kind);
            Assert.True(again.IsNotifying(_alice, _show));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
            }
        }

        /// <summary>
        /// A file that cannot be read is left exactly as it is, and nothing is saved over it, until it can be read
        /// (review 2026-10-29: starting empty put every user's devices and choices out of reach at the next save).
        /// Mended, it is read again without a restart.
        /// </summary>
        [Fact]
        public void AnUnreadableFileIsLeftAloneAndNothingIsSavedOverIt()
        {
            Directory.CreateDirectory(_folder);
            const string Broken = "<PodcastPushState><Devices><PodcastPushDevice>not closed";
            File.WriteAllText(FilePath, Broken);
            var store = Store();

            Assert.Throws<PodcastPushUnavailableException>(() => store.DevicesOf(_alice));
            Assert.Throws<PodcastPushUnavailableException>(() => store.Register(_alice, Token(1), "production", "A", _now));
            Assert.Throws<PodcastPushUnavailableException>(() => store.SetNotifying(_alice, _show, true, _now));
            Assert.Equal(Broken, File.ReadAllText(FilePath));
            Assert.Single(Directory.GetFiles(_folder));

            File.Delete(FilePath);
            store.Register(_alice, Token(1), "production", "A", _now);
            Assert.Single(Store().DevicesOf(_alice));
        }
    }
}
