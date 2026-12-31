using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// What a podcast that keeps only its newest few removes (2026-10-09): the newest
    /// counted over the feed, not the folder; never what somebody asked for and has
    /// not finished; nothing at all while a feed cannot be read.
    /// </summary>
    public class PodcastKeepTests
    {
        private static readonly DateTime _day1 = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        private static readonly Guid _alice = Guid.Parse("a11ce000-0000-0000-0000-000000000001");

        private static readonly Guid _bob = Guid.Parse("b0b00000-0000-0000-0000-000000000002");

        private static readonly PodcastFeedSource _own = new() { Url = "https://feeds.example.invalid/show" };

        private static readonly PodcastFeedSource _donor = new() { Url = "https://members.example.invalid/feed", Label = "Donor" };

        private static List<PodcastFeedEpisode> Feed(int count, string prefix = "g")
        {
            return Enumerable.Range(1, count)
                .Select(n => new PodcastFeedEpisode
                {
                    Title = prefix + " Episode " + n,
                    Guid = prefix + n,
                    EnclosureUrl = "https://example.invalid/" + prefix + n + ".mp3",
                    PublishedAt = _day1.AddDays(n)
                })
                .ToList();
        }

        private static PodcastSources Sources(List<PodcastFeedEpisode> entries)
            => PodcastSources.Merge(new[] { (_own, (PodcastFeed?)new PodcastFeed { Title = "Show", Episodes = entries }) }, "Show");

        /// <summary>The library's episodes: one per id, named by it.</summary>
        private static List<(string Episode, string? EntryId)> Episodes(params string[] ids) => ids.Select(id => (id, (string?)id)).ToList();

        private static (IReadOnlyList<string> Remove, PodcastAsk[] Asks) Pass(
            PodcastSources sources,
            int keep,
            IReadOnlyCollection<string> fetched,
            IReadOnlyList<(string Episode, string? EntryId)> episodes,
            PodcastAsk[]? asks = null,
            IReadOnlyList<PodcastRoute>? routes = null,
            Func<string, bool>? partway = null,
            Func<Guid, string, bool>? finished = null,
            Func<string, bool>? anyoneFinished = null)
        {
            return PodcastKeep.Pass(
                sources,
                keep,
                routes ?? Array.Empty<PodcastRoute>(),
                fetched,
                asks ?? Array.Empty<PodcastAsk>(),
                episodes,
                partway ?? (_ => false),
                finished ?? ((_, _) => false),
                anyoneFinished ?? (_ => false));
        }

        /// <summary>Before 2026-10-09 the newest N were counted over the folder: a hand-added old file pushed a newer fetched one out.</summary>
        [Fact]
        public void TheNewestKeptAreTheFeedsNewestNotTheFolders()
        {
            var feed = Feed(6);
            var fetched = new[] { "g1", "g2", "g5", "g6" };

            var (remove, _) = Pass(Sources(feed), 2, fetched, Episodes("g1", "g2", "g3", "g5", "g6"));

            Assert.Equal(new[] { "g1", "g2" }, remove);
        }

        [Fact]
        public void OnlyWhatTheFetcherDownloadedIsEverRemoved()
        {
            var feed = Feed(6);

            var (remove, _) = Pass(Sources(feed), 1, new[] { "g2" }, Episodes("g1", "g2", "g3", "g6"));

            Assert.Equal(new[] { "g2" }, remove);
        }

        [Fact]
        public void ATrailerARuleKeepsOutDoesNotCountAmongTheNewest()
        {
            var feed = Feed(4);
            feed[3].Title = "Season 2 Trailer";
            feed[3].EpisodeType = "trailer";
            var routes = new[] { new PodcastRoute { Type = "trailer", Skip = true } };

            var (remove, _) = Pass(Sources(feed), 2, new[] { "g1", "g2", "g3", "g4" }, Episodes("g1", "g2", "g3", "g4"), routes: routes);

            // Kept: g3 and g2, the newest two no rule keeps out; the trailer was asked for or it would not be here, and it goes like any other.
            Assert.Equal(new[] { "g1", "g4" }, remove);
        }

        [Fact]
        public void AnEpisodeSomebodyIsPartwayThroughStays()
        {
            var feed = Feed(5);

            var (remove, _) = Pass(Sources(feed), 1, new[] { "g1", "g2" }, Episodes("g1", "g2", "g5"), partway: episode => episode == "g1");

            Assert.Equal(new[] { "g2" }, remove);
        }

        [Fact]
        public void AnEpisodeAskedForStaysUntilEveryoneWhoAskedHasPlayedItToTheEnd()
        {
            var feed = Feed(5);
            var asks = new[]
            {
                new PodcastAsk { EntryId = "g2", AskedBy = _alice, AskedAt = _day1 },
                new PodcastAsk { EntryId = "g2", AskedBy = _bob, AskedAt = _day1 },
            };
            var played = new HashSet<Guid>();

            var first = Pass(Sources(feed), 1, new[] { "g2" }, Episodes("g2", "g5"), asks, finished: (user, _) => played.Contains(user));
            played.Add(_alice);
            var second = Pass(Sources(feed), 1, new[] { "g2" }, Episodes("g2", "g5"), first.Asks, finished: (user, _) => played.Contains(user));
            played.Add(_bob);
            var third = Pass(Sources(feed), 1, new[] { "g2" }, Episodes("g2", "g5"), second.Asks, finished: (user, _) => played.Contains(user));

            Assert.Empty(first.Remove);
            Assert.Equal(2, first.Asks.Length);
            Assert.Empty(second.Remove);
            Assert.Equal(2, second.Asks.Length);
            Assert.Equal(new[] { "g2" }, third.Remove);
            Assert.Empty(third.Asks);
        }

        /// <summary>
        /// An ask made with an API key is nobody's, so it waits for anyone. The server
        /// answers "finished" for a user it does not know (one since deleted), and an
        /// empty asker is such a user: asked that, the ask kept nothing (2026-10-09).
        /// </summary>
        [Fact]
        public void AnAskWithNoAskerKeepsTheEpisodeUntilAnyoneHasPlayedIt()
        {
            var feed = Feed(5);
            var asks = new[] { new PodcastAsk { EntryId = "g2", AskedBy = Guid.Empty, AskedAt = _day1 } };
            var anyone = false;

            var first = Pass(Sources(feed), 1, new[] { "g2" }, Episodes("g2", "g5"), asks, finished: (_, _) => true, anyoneFinished: _ => anyone);
            anyone = true;
            var second = Pass(Sources(feed), 1, new[] { "g2" }, Episodes("g2", "g5"), first.Asks, finished: (_, _) => true, anyoneFinished: _ => anyone);

            Assert.Empty(first.Remove);
            Assert.Single(first.Asks);
            Assert.Equal(new[] { "g2" }, second.Remove);
            Assert.Empty(second.Asks);
        }

        [Fact]
        public void ARequestForAnEntryNotHereYetIsKept()
        {
            var feed = Feed(5);
            var asks = new[] { new PodcastAsk { EntryId = "g2", AskedBy = _alice, AskedAt = _day1 } };

            var (_, kept) = Pass(Sources(feed), 1, Array.Empty<string>(), Episodes("g5"), asks, finished: (_, _) => true);

            Assert.Single(kept);
        }

        [Fact]
        public void ARequestForAnEntryNoFeedListsAnyMoreIsForgotten()
        {
            var feed = Feed(5);
            var asks = new[]
            {
                new PodcastAsk { EntryId = "gone", AskedBy = _alice, AskedAt = _day1 },
                new PodcastAsk { EntryId = "g3", AskedBy = _alice, AskedAt = _day1 },
            };

            var (_, kept) = Pass(Sources(feed), 0, Array.Empty<string>(), Episodes("g5"), asks);

            Assert.Equal(new[] { "g3" }, kept.Select(ask => ask.EntryId));
        }

        /// <summary>A feed that did not answer lists nothing; every one of its episodes would look older than the newest kept.</summary>
        [Fact]
        public void NothingIsRemovedOrForgottenWhileAFeedCannotBeRead()
        {
            var feed = Feed(5);
            var sources = PodcastSources.Merge(new[] { (_own, (PodcastFeed?)new PodcastFeed { Title = "Show", Episodes = feed }), (_donor, (PodcastFeed?)null) }, "Show");
            var asks = new[] { new PodcastAsk { EntryId = "d1", AskedBy = _alice, AskedAt = _day1 } };

            var (remove, kept) = Pass(sources, 1, new[] { "g1", "g2", "d1" }, Episodes("g1", "g2", "d1", "g5"), asks, finished: (_, _) => true);

            Assert.False(sources.AllRead);
            Assert.Empty(remove);
            Assert.Same(asks[0], Assert.Single(kept));
        }

        [Fact]
        public void KeepingEverythingRemovesNothing()
        {
            var feed = Feed(5);

            var (remove, _) = Pass(Sources(feed), 0, new[] { "g1", "g2" }, Episodes("g1", "g2"));

            Assert.Empty(remove);
        }

        [Fact]
        public void AnEpisodeWhoseEntryLeftTheFeedIsNotAmongTheNewest()
        {
            var feed = Feed(5);

            var (remove, _) = Pass(Sources(feed), 3, new[] { "old", "g4" }, Episodes("old", "g4", "g5"));

            Assert.Equal(new[] { "old" }, remove);
        }

        [Fact]
        public void TheNewestAreTheSameForTheFetchAndTheKeeping()
        {
            var feed = Feed(8);
            feed[7].EpisodeType = "trailer";
            var excluded = new HashSet<string>(StringComparer.Ordinal) { "g8" };

            var newest = PodcastKeep.Newest(feed, 3, entry => excluded.Contains(entry.Guid));
            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100, keep: 3, excluded: excluded);
            var (remove, _) = Pass(Sources(feed), 3, feed.Select(entry => entry.Guid).ToList(), Episodes(feed.Select(entry => entry.Guid).ToArray()), routes: new[] { new PodcastRoute { Type = "trailer", Skip = true } });

            Assert.Equal(new[] { "g5", "g6", "g7" }, newest.Select(entry => entry.Guid).OrderBy(id => id));
            Assert.Equal(new[] { "g7", "g6", "g5" }, decision.Entries.Select(entry => entry.Guid));
            Assert.Equal(new[] { "g1", "g2", "g3", "g4", "g8" }, remove);
        }
    }
}
