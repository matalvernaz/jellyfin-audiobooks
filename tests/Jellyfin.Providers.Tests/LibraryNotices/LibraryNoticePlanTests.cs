using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Providers.LibraryNotices;
using Xunit;

namespace Jellyfin.Providers.Tests.LibraryNotices
{
    /// <summary>
    /// What one user is told about one quiet period (the notifications plan, Part 4): one notice per show or a summary
    /// above the threshold, one per kind, names as many as fit, and a tap opens the newest.
    /// </summary>
    public class LibraryNoticePlanTests
    {
        private static readonly DateTime _now = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

        private static readonly Guid _bluey = Guid.Parse("11111111-2222-3333-4444-555555555555");

        private static LibraryArrival Episode(string name, int season, int number, int daysAgo = 1, int count = 1)
            => new(Guid.NewGuid(), name, _now.AddDays(-daysAgo), _now, season, number, count);

        private static LibraryArrival Thing(string name, int releasedDaysAgo, int addedMinutesAgo = 0)
            => new(Guid.NewGuid(), name, _now.AddDays(-releasedDaysAgo), _now.AddMinutes(-addedMinutesAgo));

        private static LibraryShowArrivals Show(string name, params LibraryArrival[] episodes) => new(Guid.NewGuid(), name, episodes);

        /// <summary>One new episode is told by its place and its name, under the show's name, and opens that episode.</summary>
        [Fact]
        public void OneNewEpisodeIsToldByItsPlaceAndName()
        {
            var sign = Episode("The Sign", 3, 49);

            var notice = LibraryNoticePlan.EpisodesNotice(new LibraryShowArrivals(_bluey, "Bluey", new[] { sign }));

            Assert.Equal("Bluey", notice.Title);
            Assert.Equal("Season 3, episode 49: The Sign", notice.Body);
            Assert.Equal(sign.ItemId, notice.ItemId);
            Assert.Equal(_bluey.ToString("N", CultureInfo.InvariantCulture), notice.ThreadId);
        }

        /// <summary>Several are counted and named in the show's order, and a tap opens the one released last.</summary>
        [Fact]
        public void SeveralNewEpisodesAreCountedAndNamedInOrder()
        {
            var surprise = Episode("Surprise", 3, 50, daysAgo: 2);
            var ghostbasket = Episode("Ghostbasket", 3, 51, daysAgo: 1);
            var sign = Episode("The Sign", 3, 49, daysAgo: 3);

            var notice = LibraryNoticePlan.EpisodesNotice(Show("Bluey", ghostbasket, sign, surprise));

            Assert.Equal("3 new episodes: The Sign, Surprise and Ghostbasket", notice.Body);
            Assert.Equal(ghostbasket.ItemId, notice.ItemId);
        }

        /// <summary>A file holding two new episodes is two new episodes.</summary>
        [Fact]
        public void AFileHoldingTwoNewEpisodesIsTwo()
        {
            var notice = LibraryNoticePlan.EpisodesNotice(Show("Bluey", Episode("Double Babysitter", 1, 7, count: 2)));

            Assert.Equal("2 new episodes: Double Babysitter", notice.Body);
        }

        /// <summary>
        /// Up to the threshold, one notice per show; one show more and it is one summary naming them all with their
        /// counts, which opens the newest episode of them all.
        /// </summary>
        [Fact]
        public void MoreShowsThanTheThresholdAreOneSummary()
        {
            var newest = Episode("Finale", 2, 10, daysAgo: 0);
            var shows = new List<LibraryShowArrivals>
            {
                Show("Severance", Episode("One", 2, 1), Episode("Two", 2, 2)),
                Show("Andor", newest),
                Show("Bluey", Episode("The Sign", 3, 49)),
            };
            var none = Array.Empty<LibraryArrival>();

            var three = LibraryNoticePlan.NoticesFor(shows, none, none, none, 3);
            Assert.Equal(new[] { "Severance", "Andor", "Bluey" }, three.Select(notice => notice.Title));

            shows.Add(Show("The Bear", Episode("Fishes", 2, 6)));
            var four = LibraryNoticePlan.NoticesFor(shows, none, none, none, 3);

            var summary = Assert.Single(four);
            Assert.Equal(LibraryNoticePlan.EpisodesTitle, summary.Title);
            Assert.Equal("Andor, Bluey, Severance (2 episodes) and The Bear", summary.Body);
            Assert.Equal(newest.ItemId, summary.ItemId);
            Assert.Equal(LibraryNoticePlan.EpisodesThread, summary.ThreadId);
        }

        /// <summary>
        /// Every episode on its own: a notice each, in the show's order, each worded and opened as one new episode is,
        /// under its show's thread; and never a summary, however many shows.
        /// </summary>
        [Fact]
        public void EveryEpisodeOnItsOwnIsANoticeEachAndNeverASummary()
        {
            var one = Episode("One", 2, 1);
            var two = Episode("Two", 2, 2);
            var severance = new LibraryShowArrivals(_bluey, "Severance", new[] { two, one });
            var shows = new List<LibraryShowArrivals>
            {
                severance,
                Show("Andor", Episode("Finale", 2, 10)),
                Show("Bluey", Episode("The Sign", 3, 49)),
                Show("The Bear", Episode("Fishes", 2, 6)),
            };
            var none = Array.Empty<LibraryArrival>();

            var each = LibraryNoticePlan.EachEpisodeNotices(severance).ToList();
            Assert.Equal(new[] { ("Season 2, episode 1: One", one.ItemId), ("Season 2, episode 2: Two", two.ItemId) }, each.Select(notice => (notice.Body, notice.ItemId)));
            Assert.All(each, notice => Assert.Equal(("Severance", _bluey.ToString("N", CultureInfo.InvariantCulture)), (notice.Title, notice.ThreadId)));

            var notices = LibraryNoticePlan.NoticesFor(shows, none, none, none, 3, eachEpisode: true);
            Assert.Equal(5, notices.Count);
            Assert.DoesNotContain(notices, notice => notice.Title == LibraryNoticePlan.EpisodesTitle);
        }

        /// <summary>One notice per kind, its title singular or plural, names newest first, opening the newest.</summary>
        [Fact]
        public void EachKindIsOneNotice()
        {
            var dune = Thing("Dune", 10);
            var heat = Thing("Heat", 9000);
            var bluey = Thing("Bluey", 2000);
            var book = Thing("Project Hail Mary", 1000);

            var notices = LibraryNoticePlan.NoticesFor(Array.Empty<LibraryShowArrivals>(), new[] { heat, dune }, new[] { bluey }, new[] { book }, 3);

            Assert.Equal(new[] { "New films", "New TV show", "New audiobook" }, notices.Select(notice => notice.Title));
            Assert.Equal("Dune and Heat", notices[0].Body);
            Assert.Equal(dune.ItemId, notices[0].ItemId);
            Assert.Equal(new[] { "library-films", "library-shows", "library-books" }, notices.Select(notice => notice.ThreadId));
        }

        /// <summary>Names that do not all fit end with how many more there are.</summary>
        [Fact]
        public void NamesThatDoNotFitEndWithHowManyMore()
        {
            var names = new[] { "Dune", "Heat", "Alien", "Arrival", "Blade Runner" };

            Assert.Equal("Dune, Heat, Alien, Arrival and Blade Runner", LibraryNoticePlan.InBrief(names, 200));
            Assert.Equal("Dune, Heat and 3 more", LibraryNoticePlan.InBrief(names, 22));
            Assert.Equal("Dune", LibraryNoticePlan.InBrief(new[] { "Dune" }, 200));
            Assert.Equal("Dune and Heat", LibraryNoticePlan.InBrief(new[] { "Dune", "Heat" }, 200));
        }

        /// <summary>The newest is the one released last; of two released together, the one added last.</summary>
        [Fact]
        public void TheNewestIsTheLastReleasedThenTheLastAdded()
        {
            var older = Thing("Older", 30);
            var earlier = Thing("Earlier", 2, addedMinutesAgo: 30);
            var later = Thing("Later", 2, addedMinutesAgo: 5);

            Assert.Equal(later, LibraryNoticePlan.Newest(new[] { older, later, earlier }));
        }

        /// <summary>More than the flood guard's number is a flood; exactly that many is not.</summary>
        [Fact]
        public void TheFloodGuardIsAboveItsNumber()
        {
            Assert.False(LibraryNoticePlan.IsFlood(150, 150));
            Assert.True(LibraryNoticePlan.IsFlood(151, 150));
        }

        /// <summary>Audio description is told in the describing service's own sentence, opening the newest item.</summary>
        [Fact]
        public void AudioDescriptionIsToldInTheServicesOwnWords()
        {
            var first = Episode("One", 1, 1, daysAgo: 300);
            var second = Episode("Two", 1, 2, daysAgo: 200);

            var notice = LibraryNoticePlan.DescribedNotice("Bluey: audio description added to 2 episodes.", new[] { second, first });

            Assert.Equal(LibraryNoticePlan.DescribedTitle, notice.Title);
            Assert.Equal("Bluey: audio description added to 2 episodes.", notice.Body);
            Assert.Equal(second.ItemId, notice.ItemId);
            Assert.Equal(LibraryNoticePlan.DescribedThread, notice.ThreadId);
        }
    }
}
