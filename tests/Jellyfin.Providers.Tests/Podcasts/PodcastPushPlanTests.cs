using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Which episodes a pass brought are announced, and what the notification says (the EchoFin push contract, 2026-10-09).
    /// </summary>
    public class PodcastPushPlanTests
    {
        private static readonly DateTime _now = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);

        private static readonly Guid _podcast = Guid.Parse("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");

        private static PodcastFeedEpisode Entry(string id, TimeSpan age) => new() { Title = "Title " + id, Guid = id, EnclosureUrl = "https://audio.example.invalid/" + id + ".mp3", PublishedAt = _now - age };

        private static HashSet<PodcastFeedEpisode> New(params PodcastFeedEpisode[] entries) => new(entries, ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Only what is new is announced, however it came to be fetched: a new entry a listener asked for before the
        /// pass found it is as new to everyone else, and an old one asked for, the back catalogue and a retry are not.
        /// </summary>
        [Fact]
        public void OnlyWhatIsNewIsAnnouncedHoweverItWasFetched()
        {
            var fresh = Entry("new", TimeSpan.FromHours(3));
            var askedNew = Entry("asked new", TimeSpan.FromHours(2));
            var askedOld = Entry("asked old", TimeSpan.FromHours(5));
            var back = Entry("back", TimeSpan.FromHours(1));
            var again = Entry("again", TimeSpan.FromHours(4));

            var announced = PodcastPushPlan.Announceable(
                new[] { fresh, askedNew, askedOld, back, again },
                New(fresh, askedNew),
                null,
                _now);

            Assert.Equal(new[] { "asked new", "new" }, announced.Select(entry => entry.Guid));
        }

        [Fact]
        public void OnlyEpisodesReleasedInTheLastTwoWeeksAreAnnounced()
        {
            var day14 = Entry("14 days", TimeSpan.FromDays(14));
            var day15 = Entry("14 days and a second", TimeSpan.FromDays(14) + TimeSpan.FromSeconds(1));
            var undated = new PodcastFeedEpisode { Title = "Undated", Guid = "undated", EnclosureUrl = "https://audio.example.invalid/u.mp3" };
            var tomorrow = Entry("tomorrow", TimeSpan.FromDays(-1));

            var announced = PodcastPushPlan.Announceable(
                new[] { day14, day15, undated, tomorrow },
                New(day14, day15, undated, tomorrow),
                null,
                _now);

            Assert.Equal(new[] { "tomorrow", "14 days" }, announced.Select(entry => entry.Guid));
        }

        [Fact]
        public void AnEntryMappedToAFileOfItsOwnIsNotAnnounced()
        {
            var mapped = Entry("mapped", TimeSpan.FromHours(1));
            var other = Entry("other", TimeSpan.FromHours(2));

            var announced = PodcastPushPlan.Announceable(new[] { mapped, other }, New(mapped, other), new[] { "mapped" }, _now);

            Assert.Equal(new[] { "other" }, announced.Select(entry => entry.Guid));
        }

        [Fact]
        public void OneEpisodeIsNamedSeveralAreCountedWithTheNewestNamed()
        {
            var older = new PodcastNewEpisode(Guid.NewGuid(), "Episode 41", _now.AddDays(-1));
            var newest = new PodcastNewEpisode(Guid.NewGuid(), "Episode 42: The Answer", _now);
            var oldest = new PodcastNewEpisode(Guid.NewGuid(), "Episode 40", _now.AddDays(-2));

            Assert.Equal("Episode 42: The Answer", PodcastPushPlan.Body(new[] { newest }));
            Assert.Equal("3 new episodes: Episode 42: The Answer", PodcastPushPlan.Body(new[] { older, newest, oldest }));
            Assert.Same(newest, PodcastPushPlan.Newest(new[] { older, newest, oldest }));
        }

        [Fact]
        public void TheNotificationIsTheContractsShape()
        {
            var item = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var episodes = new[] { new PodcastNewEpisode(Guid.NewGuid(), "Older", _now.AddHours(-5)), new PodcastNewEpisode(item, "Épisode « neuf » 🎧", _now) };

            var payload = PodcastPushPlan.Payload("Midnight Burger", _podcast, episodes, "a1b2c3d4e5f60718293a4b5c6d7e8f90");
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;

            Assert.Equal("Midnight Burger", root.GetProperty("aps").GetProperty("alert").GetProperty("title").GetString());
            Assert.Equal("2 new episodes: Épisode « neuf » 🎧", root.GetProperty("aps").GetProperty("alert").GetProperty("body").GetString());
            Assert.Equal("default", root.GetProperty("aps").GetProperty("sound").GetString());
            Assert.Equal("0f1e2d3c4b5a69788796a5b4c3d2e1f0", root.GetProperty("aps").GetProperty("thread-id").GetString());
            Assert.Equal("11111111222233334444555555555555", root.GetProperty("itemId").GetString());
            Assert.Equal("0f1e2d3c4b5a69788796a5b4c3d2e1f0", root.GetProperty("podcastId").GetString());
            Assert.Equal("a1b2c3d4e5f60718293a4b5c6d7e8f90", root.GetProperty("serverId").GetString());
            Assert.Equal(new[] { "aps", "itemId", "podcastId", "serverId" }, root.EnumerateObject().Select(property => property.Name));

            // Letters outside ASCII travel as UTF-8, not \u escapes (a picture character outside the
            // basic plane may still be escaped; Apple reads both).
            Assert.Contains("Épisode « neuf »", payload, StringComparison.Ordinal);
        }

        [Fact]
        public void TheTestNotificationSaysWhatTheContractSays()
        {
            using var json = JsonDocument.Parse(PodcastPushPlan.TestPayload("serverid"));
            var alert = json.RootElement.GetProperty("aps").GetProperty("alert");

            Assert.Equal("EchoFin", alert.GetProperty("title").GetString());
            Assert.Equal("Test notification from your server", alert.GetProperty("body").GetString());
            Assert.Equal("serverid", json.RootElement.GetProperty("serverId").GetString());
            Assert.False(json.RootElement.TryGetProperty("itemId", out _));
        }

        /// <summary>A name longer than a notification shows is cut between characters, never inside one, and says so.</summary>
        [Fact]
        public void ALongNameIsCutBetweenCharacters()
        {
            var name = string.Concat(Enumerable.Repeat("👩‍👩‍👧", 250));

            var body = PodcastPushPlan.Body(new[] { new PodcastNewEpisode(Guid.NewGuid(), name, _now) });

            Assert.EndsWith("…", body, StringComparison.Ordinal);
            Assert.Equal(PodcastPushPlan.LongestText, new System.Globalization.StringInfo(body).LengthInTextElements);
            Assert.StartsWith(new System.Globalization.StringInfo(body).SubstringByTextElements(0, 199), name, StringComparison.Ordinal);
        }

        /// <summary>
        /// Characters are not bytes: a show and an episode named in many emoji are cut further, until the whole
        /// notification fits the 4 KB Apple takes (review 2026-10-29), and still read as cut.
        /// </summary>
        [Fact]
        public void ANotificationAlwaysFitsWhatAppleTakes()
        {
            var name = string.Concat(Enumerable.Repeat("👩‍👩‍👧", 250));
            var episodes = new[] { new PodcastNewEpisode(Guid.NewGuid(), name, _now) };

            var payload = PodcastPushPlan.Payload(name, _podcast, episodes, "a1b2c3d4e5f60718293a4b5c6d7e8f90");

            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(payload), 1, PodcastPushPlan.LargestPayload);
            using var json = JsonDocument.Parse(payload);
            var alert = json.RootElement.GetProperty("aps").GetProperty("alert");
            Assert.EndsWith("…", alert.GetProperty("title").GetString(), StringComparison.Ordinal);
            Assert.EndsWith("…", alert.GetProperty("body").GetString(), StringComparison.Ordinal);
        }

        private static PushNotice Notice(string title = "Request approved", string body = "Alex approved Dune. It is on its way.", string kind = "requests", string? thread = null, Dictionary<string, string>? data = null)
            => new() { Title = title, Body = body, Kind = kind, ThreadId = thread, Data = data ?? new Dictionary<string, string> { ["medium"] = "movie", ["itemKey"] = "tmdb:438631" } };

        /// <summary>
        /// A notice from another service is the request notices contract's shape (2026-10-30): Apple's alert, the kind
        /// the app opens by, the server, and the service's own data beside them, with no itemId an older app could take
        /// for an episode.
        /// </summary>
        [Fact]
        public void ANoticeIsTheContractsShape()
        {
            using var payload = JsonDocument.Parse(PodcastPushPlan.NoticePayload(Notice(), "server-1"));
            var root = payload.RootElement;
            var aps = root.GetProperty("aps");
            Assert.Equal("Request approved", aps.GetProperty("alert").GetProperty("title").GetString());
            Assert.Equal("Alex approved Dune. It is on its way.", aps.GetProperty("alert").GetProperty("body").GetString());
            Assert.Equal("default", aps.GetProperty("sound").GetString());
            Assert.Equal("requests", aps.GetProperty("thread-id").GetString());
            Assert.Equal("requests", root.GetProperty("kind").GetString());
            Assert.Equal("server-1", root.GetProperty("serverId").GetString());
            Assert.Equal("movie", root.GetProperty("medium").GetString());
            Assert.Equal("tmdb:438631", root.GetProperty("itemKey").GetString());
            Assert.False(root.TryGetProperty("itemId", out _));
            Assert.False(root.TryGetProperty("podcastId", out _));
        }

        /// <summary>A notice names its own thread when it has one; the kind is the thread otherwise.</summary>
        [Fact]
        public void ANoticeIsGroupedByItsThreadOrElseItsKind()
        {
            using var own = JsonDocument.Parse(PodcastPushPlan.NoticePayload(Notice(thread: "book-series"), "server-1"));
            Assert.Equal("book-series", own.RootElement.GetProperty("aps").GetProperty("thread-id").GetString());
        }

        /// <summary>
        /// What the server refuses to send, each with a reason: nothing to say, too long, a kind or data key the app would
        /// misread, a key that would stand in for Apple's or an episode's, and more data than leaves room for the text.
        /// </summary>
        [Fact]
        public void ANoticeTheServerDoesNotSendIsRefusedWithAReason()
        {
            Assert.Null(PodcastPushPlan.NoticeProblem(Notice()));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(null));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(title: " ")));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(title: new string('t', PodcastPushPlan.LongestNoticeTitle + 1))));
            Assert.Null(PodcastPushPlan.NoticeProblem(Notice(title: new string('t', PodcastPushPlan.LongestNoticeTitle))));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(body: string.Empty)));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(body: new string('b', PodcastPushPlan.LongestNoticeBody + 1))));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(kind: "Requests")));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(kind: "-requests")));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(kind: string.Empty)));
            Assert.Null(PodcastPushPlan.NoticeProblem(Notice(kind: "new-book")));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(thread: new string('x', 65))));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(data: new Dictionary<string, string> { ["ServerId"] = "another" })));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(data: new Dictionary<string, string> { ["itemId"] = "0123" })));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(data: new Dictionary<string, string> { ["item key"] = "x" })));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(data: new Dictionary<string, string> { ["medium"] = new string('v', PodcastPushPlan.LongestNoticeValue + 1) })));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(data: Enumerable.Range(0, PodcastPushPlan.MostNoticeData + 1).ToDictionary(n => "key" + (char)('a' + n), n => "v"))));
            Assert.NotNull(PodcastPushPlan.NoticeProblem(Notice(data: Enumerable.Range(0, 8).ToDictionary(n => "key" + (char)('a' + n), n => new string('\u00e9', 150)))));
        }

        /// <summary>
        /// The longest notice the server takes, in letters that are several bytes each, still fits what Apple takes: the
        /// texts are cut, and the data was bounded when it was taken.
        /// </summary>
        [Fact]
        public void TheLongestNoticeStillFitsWhatAppleTakes()
        {
            var data = Enumerable.Range(0, 8).ToDictionary(n => "key" + (char)('a' + n), n => new string('\u00e9', 100));
            var longest = Notice(title: string.Concat(Enumerable.Repeat("\U0001F4DA", PodcastPushPlan.LongestNoticeTitle)), body: string.Concat(Enumerable.Repeat("\U0001F4DA", PodcastPushPlan.LongestNoticeBody)), data: data);
            Assert.Null(PodcastPushPlan.NoticeProblem(longest));

            var payload = PodcastPushPlan.NoticePayload(longest, "server-1");

            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(payload), 1, PodcastPushPlan.LargestPayload);
            using var parsed = JsonDocument.Parse(payload);
            Assert.Equal(data["keya"], parsed.RootElement.GetProperty("keya").GetString());
        }

        /// <summary>
        /// One of the server's own library notices is shaped like a new-episode notification (the notifications plan,
        /// Part 4): the item a tap opens and the server, and no kind, so EchoFin opens it as it opens an episode; and no
        /// podcast, which it is not about.
        /// </summary>
        [Fact]
        public void ALibraryNoticeIsShapedLikeANewEpisode()
        {
            var item = Guid.Parse("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");

            using var payload = JsonDocument.Parse(PodcastPushPlan.ItemPayload(new ItemNotice("Bluey", "Season 3, episode 49: The Sign", item, "library-episodes"), "server-1"));

            var root = payload.RootElement;
            var aps = root.GetProperty("aps");
            Assert.Equal("Bluey", aps.GetProperty("alert").GetProperty("title").GetString());
            Assert.Equal("Season 3, episode 49: The Sign", aps.GetProperty("alert").GetProperty("body").GetString());
            Assert.Equal("default", aps.GetProperty("sound").GetString());
            Assert.Equal("library-episodes", aps.GetProperty("thread-id").GetString());
            Assert.Equal("0a1b2c3d4e5f60718293a4b5c6d7e8f9", root.GetProperty("itemId").GetString());
            Assert.Equal("server-1", root.GetProperty("serverId").GetString());
            Assert.False(root.TryGetProperty("kind", out _));
            Assert.False(root.TryGetProperty("podcastId", out _));
            Assert.Equal(new[] { "aps", "itemId", "serverId" }, root.EnumerateObject().Select(property => property.Name));
        }

        /// <summary>A library notice naming many things in letters several bytes each still fits what Apple takes.</summary>
        [Fact]
        public void ALongLibraryNoticeStillFitsWhatAppleTakes()
        {
            var names = string.Concat(Enumerable.Repeat("\U0001F4DA", 5000));

            var payload = PodcastPushPlan.ItemPayload(new ItemNotice(names, names, Guid.NewGuid(), "library-films"), "server-1");

            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(payload), 1, PodcastPushPlan.LargestPayload);
            using var parsed = JsonDocument.Parse(payload);
            Assert.EndsWith("…", parsed.RootElement.GetProperty("aps").GetProperty("alert").GetProperty("body").GetString(), StringComparison.Ordinal);
        }
    }
}
