using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// How often a show puts out episodes, from the dates on its entries: the shapes real feeds have, daily, weekdays,
    /// weekly, two a day, a season put out in a week, a show that stopped.
    /// </summary>
    public class PodcastCadencesTests
    {
        /// <summary>A Monday at five in the afternoon, UTC, which every test counts back from.</summary>
        private static readonly DateTime _now = new(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc);

        private static PodcastFeedEpisode Entry(DateTime? publishedAt, string? type = "full", string? guid = null)
        {
            var id = guid ?? Guid.NewGuid().ToString("N");
            return new PodcastFeedEpisode
            {
                Guid = id,
                Title = "Episode " + id,
                EnclosureUrl = "https://audio.example.invalid/" + id + ".mp3",
                PublishedAt = publishedAt,
                EpisodeType = type,
            };
        }

        /// <summary>One entry every so many days, newest first, the newest that many days before now.</summary>
        private static List<PodcastFeedEpisode> Every(double days, int count, double newestDaysAgo = 1)
        {
            return Enumerable.Range(0, count).Select(index => Entry(_now.AddDays(-newestDaysAgo - (index * days)))).ToList();
        }

        [Fact]
        public void ADailyShowIsADayApart()
        {
            var cadence = PodcastCadences.Of(Every(1, 30), _now);

            Assert.NotNull(cadence);
            Assert.Equal(1, cadence.DaysBetween);
            Assert.Equal(_now.AddDays(-1), cadence.LatestAt);
            Assert.Equal(30, cadence.InLastYear);
        }

        [Fact]
        public void AShowOnWeekdaysOnlyIsStillADayApart()
        {
            // Monday to Friday for three weeks: four one-day gaps and a three-day weekend, each week.
            var weekdays = new List<PodcastFeedEpisode>();
            for (var daysAgo = 0; daysAgo < 21; daysAgo++)
            {
                var day = _now.AddDays(-daysAgo);
                if (day.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
                {
                    weekdays.Add(Entry(day));
                }
            }

            Assert.Equal(1, PodcastCadences.Of(weekdays, _now)!.DaysBetween);
        }

        [Fact]
        public void AWeeklyShowIsSevenDaysApart()
        {
            var cadence = PodcastCadences.Of(Every(7, 40), _now)!;

            Assert.Equal(7, cadence.DaysBetween);

            // Forty weeks back is inside the year; all of them count.
            Assert.Equal(40, cadence.InLastYear);
        }

        [Fact]
        public void AFortnightlyShowIsFourteenDaysApart()
        {
            Assert.Equal(14, PodcastCadences.Of(Every(14, 12), _now)!.DaysBetween);
        }

        [Fact]
        public void TwoEpisodesOnOneDayAreOneDayButBothCount()
        {
            var twoADay = Every(1, 10).Concat(Every(1, 10).Select(entry => Entry(entry.PublishedAt!.Value.AddHours(3)))).ToList();

            var cadence = PodcastCadences.Of(twoADay, _now)!;

            Assert.Equal(1, cadence.DaysBetween);
            Assert.Equal(20, cadence.InLastYear);
            Assert.Equal(_now.AddDays(-1).AddHours(3), cadence.LatestAt);
        }

        [Fact]
        public void ASeasonPutOutInAWeekReadsAsDailyAndItsLastEpisodeSaysWhenItStopped()
        {
            // Eight episodes on eight days, ten months ago, and nothing since: the gaps
            // are a day, and how long ago the last one was is the app's to judge.
            var season = Every(1, 8, newestDaysAgo: 300);

            var cadence = PodcastCadences.Of(season, _now)!;

            Assert.Equal(1, cadence.DaysBetween);
            Assert.Equal(_now.AddDays(-300), cadence.LatestAt);
            Assert.Equal(8, cadence.InLastYear);
        }

        [Fact]
        public void AShowThatStoppedYearsAgoHasNoneInTheLastYear()
        {
            var cadence = PodcastCadences.Of(Every(7, 30, newestDaysAgo: 900), _now)!;

            Assert.Equal(0, cadence.InLastYear);
            Assert.Equal(7, cadence.DaysBetween);
            Assert.Equal(_now.AddDays(-900), cadence.LatestAt);
        }

        [Fact]
        public void TrailersDoNotCount()
        {
            // Weekly, with a trailer for next season newest of all and another a day after an episode.
            var entries = Every(7, 10);
            entries.Insert(0, Entry(_now.AddHours(-2), "trailer"));
            entries.Add(Entry(_now.AddDays(-14 + 1), "Trailer"));

            var cadence = PodcastCadences.Of(entries, _now)!;

            Assert.Equal(7, cadence.DaysBetween);
            Assert.Equal(_now.AddDays(-1), cadence.LatestAt);
            Assert.Equal(10, cadence.InLastYear);
        }

        [Fact]
        public void BonusEpisodesAndEntriesOfNoTypeCount()
        {
            var entries = new List<PodcastFeedEpisode>
            {
                Entry(_now.AddDays(-1), "bonus"),
                Entry(_now.AddDays(-8), null),
                Entry(_now.AddDays(-15), "full"),
            };

            var cadence = PodcastCadences.Of(entries, _now)!;

            Assert.Equal(3, cadence.InLastYear);
            Assert.Equal(7, cadence.DaysBetween);
        }

        [Fact]
        public void EntriesWithNoDateOrDatedLaterThanNowDoNotCount()
        {
            var entries = Every(7, 5);
            entries.Insert(0, Entry(_now.AddDays(3)));
            entries.Add(Entry(null));

            var cadence = PodcastCadences.Of(entries, _now)!;

            Assert.Equal(_now.AddDays(-1), cadence.LatestAt);
            Assert.Equal(5, cadence.InLastYear);
            Assert.Equal(7, cadence.DaysBetween);
        }

        [Fact]
        public void AnEpisodeThatCameOutThisMomentCounts()
        {
            var cadence = PodcastCadences.Of(new[] { Entry(_now) }, _now)!;

            Assert.Equal(_now, cadence.LatestAt);
            Assert.Equal(1, cadence.InLastYear);
        }

        [Fact]
        public void TwoDaysWithEpisodesSayNothingAboutAUsualGap()
        {
            var cadence = PodcastCadences.Of(Every(7, 2), _now)!;

            Assert.Null(cadence.DaysBetween);
            Assert.Equal(_now.AddDays(-1), cadence.LatestAt);
            Assert.Equal(2, cadence.InLastYear);
        }

        [Fact]
        public void ThreeDaysWithEpisodesDo()
        {
            Assert.Equal(7, PodcastCadences.Of(Every(7, 3), _now)!.DaysBetween);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AShowWithNothingDatedHasNoNumbers(bool onlyTrailers)
        {
            var entries = onlyTrailers
                ? new[] { Entry(_now.AddDays(-1), "trailer"), Entry(_now.AddDays(-2), "trailer") }
                : new[] { Entry(null), Entry(null) };

            Assert.Null(PodcastCadences.Of(entries, _now));
            Assert.Null(PodcastCadences.Of(Array.Empty<PodcastFeedEpisode>(), _now));
        }

        [Fact]
        public void OnlyTheLatestElevenDaysSetTheUsualGap()
        {
            // Weekly lately, eleven weeks of it, after a long run of daily episodes.
            var entries = Every(7, 11).Concat(Every(1, 60, newestDaysAgo: 1 + (11 * 7))).ToList();

            Assert.Equal(7, PodcastCadences.Of(entries, _now)!.DaysBetween);
        }

        [Fact]
        public void TheUsualGapIsTheMiddleOneNotTheAverage()
        {
            // Weekly with one three-month break between seasons: the average gap would be over fifteen days.
            var entries = Every(7, 6).Concat(Every(7, 5, newestDaysAgo: 1 + (5 * 7) + 90)).ToList();

            Assert.Equal(7, PodcastCadences.Of(entries, _now)!.DaysBetween);
        }

        [Fact]
        public void AnOddNumberOfGapsTakesTheOneInTheMiddle()
        {
            // Gaps of 1, 2 and 10 days: the middle one is 2, where the average would be over 4.
            var days = new[] { 1, 2, 4, 14 };
            var entries = days.Select(daysAgo => Entry(_now.AddDays(-daysAgo))).ToList();

            Assert.Equal(2, PodcastCadences.Of(entries, _now)!.DaysBetween);
        }

        [Fact]
        public void AnEvenNumberOfGapsMeetsHalfway()
        {
            // Gaps of 2, 4, 6 and 10 days: the middle two are 4 and 6.
            var days = new[] { 1, 3, 7, 13, 23 };
            var entries = days.Select(daysAgo => Entry(_now.AddDays(-daysAgo))).ToList();

            Assert.Equal(5, PodcastCadences.Of(entries, _now)!.DaysBetween);
        }

        [Fact]
        public void AnEpisodeAYearAndADayAgoIsNotInTheLastYear()
        {
            var entries = new[] { Entry(_now.AddDays(-364)), Entry(_now.AddDays(-366)) };

            Assert.Equal(1, PodcastCadences.Of(entries, _now)!.InLastYear);
        }

        [Fact]
        public void TwoFeedsWithOneEpisodeUnderDifferentDatesCountItOnce()
        {
            // A donor feed's copy of a public episode, put out three days later under the same title.
            var publicFeed = new PodcastFeed
            {
                Title = "Public",
                Episodes = new List<PodcastFeedEpisode>
                {
                    new() { Guid = "pub-3", Title = "Episode Three", EnclosureUrl = "https://audio.example.invalid/pub-3.mp3", PublishedAt = _now.AddDays(-1) },
                    new() { Guid = "pub-2", Title = "Episode Two", EnclosureUrl = "https://audio.example.invalid/pub-2.mp3", PublishedAt = _now.AddDays(-8) },
                    new() { Guid = "pub-1", Title = "Episode One", EnclosureUrl = "https://audio.example.invalid/pub-1.mp3", PublishedAt = _now.AddDays(-15) },
                },
            };
            var donorFeed = new PodcastFeed
            {
                Title = "Donor",
                Episodes = new List<PodcastFeedEpisode>
                {
                    new() { Guid = "donor-2", Title = "Episode Two", EnclosureUrl = "https://audio.example.invalid/donor-2.mp3", PublishedAt = _now.AddDays(-5) },
                },
            };
            var sources = PodcastSources.Merge(
                new[]
                {
                    (new PodcastFeedSource { Url = "https://feeds.example.invalid/public" }, (PodcastFeed?)publicFeed),
                    (new PodcastFeedSource { Url = "https://members.example.invalid/donor" }, (PodcastFeed?)donorFeed),
                },
                "Show");

            var cadence = PodcastCadences.Of(sources.Entries, _now)!;

            Assert.Equal(3, cadence.InLastYear);
            Assert.Equal(7, cadence.DaysBetween);
        }

        [Fact]
        public void TheSameNumbersAreTheSame()
        {
            var one = new PodcastCadence { LatestAt = _now, DaysBetween = 7, InLastYear = 52 };
            var same = new PodcastCadence { LatestAt = _now, DaysBetween = 7, InLastYear = 52 };

            Assert.True(PodcastCadences.Same(null, null));
            Assert.True(PodcastCadences.Same(one, same));
            Assert.False(PodcastCadences.Same(one, null));
            Assert.False(PodcastCadences.Same(null, one));
            Assert.False(PodcastCadences.Same(one, new PodcastCadence { LatestAt = _now.AddDays(1), DaysBetween = 7, InLastYear = 52 }));
            Assert.False(PodcastCadences.Same(one, new PodcastCadence { LatestAt = _now, DaysBetween = 6.5, InLastYear = 52 }));
            Assert.False(PodcastCadences.Same(one, new PodcastCadence { LatestAt = _now, DaysBetween = null, InLastYear = 52 }));
            Assert.False(PodcastCadences.Same(one, new PodcastCadence { LatestAt = _now, DaysBetween = 7, InLastYear = 51 }));
        }
    }
}
