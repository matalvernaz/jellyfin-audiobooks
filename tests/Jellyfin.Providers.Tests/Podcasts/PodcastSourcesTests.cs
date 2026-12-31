using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// A podcast's entries from several feeds, each episode once. The donor
    /// entries are Mission to Zyxx's Maximum Fun bonus feed as it read on
    /// 2026-10-05: titles, dates, lengths and file sizes as published.
    /// </summary>
    public class PodcastSourcesTests
    {
        private static readonly PodcastFeedSource _public = new() { Url = "https://feeds.example.invalid/zyxx", Label = "Public" };

        private static readonly PodcastFeedSource _donor = new() { Url = "https://members.example.invalid/feeds/token/boco.rss", Label = "Donor", AddedAt = new DateTime(2026, 10, 5, 15, 0, 0, DateTimeKind.Utc) };

        private static PodcastFeedEpisode Entry(string guid, string title, string date, int seconds, long? bytes = null)
        {
            return new PodcastFeedEpisode
            {
                Guid = guid,
                Title = title,
                EnclosureUrl = "https://audio.example.invalid/" + guid + ".mp3",
                PublishedAt = DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal),
                Duration = TimeSpan.FromSeconds(seconds),
                EnclosureLength = bytes
            };
        }

        private static PodcastFeed Feed(params PodcastFeedEpisode[] entries)
        {
            return new PodcastFeed { Title = "Feed", Episodes = entries.ToList() };
        }

        /// <summary>The donor feed lists the newest first, so the re-release comes before the original.</summary>
        private static PodcastFeed DonorFeed() => Feed(
            Entry("89561fdf", "Mission to Zyxx - Blurbs for Derf", "2026-04-20T10:00:00Z", 1078, 19946133),
            Entry("be567708", "Mission to Zyxx - The Derfcast: Advice! (December to Be Member 2025 re-release)", "2025-12-19T10:00:00Z", 811, 13388877),
            Entry("b7c8be76", "Mission to Zyxx - Mission to Zyxx: NIGHTS", "2025-06-27T10:00:00Z", 2657, 42931906),
            Entry("46f44677", "Mission to Zyxx - The Derfcast: Advice!", "2025-03-17T10:00:00Z", 811, 13388877),
            Entry("E24287D9", "Mission to Zyxx - Zima Mailbag (post-MaxFunDrive 2019)", "2020-01-22T10:00:00Z", 1097, 17555236),
            Entry("33B67306", "Mission to Zyxx - Mailbag 2 (post-MaxFunDrive 2018)", "2019-02-06T10:00:00Z", 925, 14803468),
            Entry("2CAA3196", "Mission to Zyxx - Mailbag 1 (post-MaxFunDrive 2018)", "2019-02-06T10:00:00Z", 1153, 18449744));

        private static PodcastFeed PublicFeed() => Feed(
            Entry("p-larry", "Larry and Booket Die", "2026-09-03T10:00:00Z", 3151, 50427301),
            Entry("p-d06", "D06: The Morgue the Merrier", "2026-06-24T10:00:00Z", 2605, 41672245),
            Entry("p-paradox", "The Paradox", "2025-03-26T10:00:00Z", 1344, 21512000));

        [Fact]
        public void OneFeedIsTakenAsItIs()
        {
            var donor = DonorFeed();

            var sources = PodcastSources.Merge(new[] { (_donor, (PodcastFeed?)donor) }, "Mission to Zyxx");

            // Even its re-release: a podcast with one feed is fetched as it always was.
            Assert.Equal(donor.Episodes, sources.Entries);
        }

        [Fact]
        public void AnEpisodePublishedAgainIsTakenOnceAtItsFirstDate()
        {
            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)PublicFeed()), (_donor, (PodcastFeed?)DonorFeed()) }, "Mission to Zyxx");

            var derfcast = sources.Entries.Where(entry => entry.Title!.Contains("Derfcast", StringComparison.Ordinal)).ToList();
            Assert.Equal("46f44677", Assert.Single(derfcast).Guid);
            Assert.Equal(9, sources.Entries.Count);
        }

        [Fact]
        public void TheSameLengthAndTheTitleInsideTheOtherIsOneEpisodeWithoutAFileSize()
        {
            var donor = Feed(
                Entry("again", "Mission to Zyxx - The Derfcast: Advice! (December to Be Member 2025 re-release)", "2025-12-19T10:00:00Z", 812),
                Entry("first", "Mission to Zyxx - The Derfcast: Advice!", "2025-03-17T10:00:00Z", 811));

            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)PublicFeed()), (_donor, (PodcastFeed?)donor) }, "Mission to Zyxx");

            Assert.Equal("first", Assert.Single(sources.Entries, entry => entry.Title!.Contains("Derfcast", StringComparison.Ordinal)).Guid);
        }

        [Fact]
        public void OneFileUnderTwoTitlesIsOneEpisode()
        {
            // Published again under a new title, its length not given: the file's size says it is the same recording.
            var again = Entry("rerun", "Derfcast Rerun for the Holidays", "2025-12-19T10:00:00Z", 0, 13388877);
            again.Duration = null;
            var donor = Feed(again, Entry("first", "Mission to Zyxx - The Derfcast: Advice!", "2025-03-17T10:00:00Z", 811, 13388877));

            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)PublicFeed()), (_donor, (PodcastFeed?)donor) }, "Mission to Zyxx");

            Assert.DoesNotContain(sources.Entries, entry => entry.Guid == "rerun");
            Assert.Contains(sources.Entries, entry => entry.Guid == "first");
        }

        [Fact]
        public void EpisodesThatOnlyShareALengthAreBothKept()
        {
            // Mailbag 1 and 2 came out the same day; a shared length would not make them one.
            var donor = Feed(
                Entry("m2", "Mission to Zyxx - Mailbag 2 (post-MaxFunDrive 2018)", "2019-02-06T10:00:00Z", 925),
                Entry("m1", "Mission to Zyxx - Mailbag 1 (post-MaxFunDrive 2018)", "2019-02-06T10:00:00Z", 925));

            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)PublicFeed()), (_donor, (PodcastFeed?)donor) }, "Mission to Zyxx");

            Assert.Contains(sources.Entries, entry => entry.Guid == "m1");
            Assert.Contains(sources.Entries, entry => entry.Guid == "m2");
        }

        [Fact]
        public void TheFirstFeedListedKeepsAnEpisodeBothCarry()
        {
            // A patron feed's copy of a public episode: same title, the ads cut, so not the same length.
            var patron = Feed(Entry("patron-paradox", "The Paradox", "2025-03-25T10:00:00Z", 1201, 19000000));
            var patronFirst = new PodcastFeedSource { Url = "https://patron.example.invalid/feed", Label = "Patron", AddedAt = _donor.AddedAt };

            var sources = PodcastSources.Merge(new[] { (patronFirst, (PodcastFeed?)patron), (_public, (PodcastFeed?)PublicFeed()) }, "Mission to Zyxx");

            var paradox = Assert.Single(sources.Entries, entry => entry.Title == "The Paradox");
            Assert.Equal("patron-paradox", paradox.Guid);
            Assert.Equal("Patron", sources.LabelOf(paradox));
        }

        /// <summary>A title a show reuses: the same words at another length, months apart, is another episode. (The same length too would be a re-release.)</summary>
        [Fact]
        public void TheSameTitleMonthsApartAtAnotherLengthIsTwoEpisodes()
        {
            var donor = Feed(Entry("again-later", "The Paradox", "2025-09-01T10:00:00Z", 1500));

            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)PublicFeed()), (_donor, (PodcastFeed?)donor) }, "Mission to Zyxx");

            Assert.Equal(2, sources.Entries.Count(entry => entry.Title == "The Paradox"));
        }

        [Fact]
        public void TheSameIdInTwoFeedsIsOneEpisode()
        {
            var donor = Feed(Entry("p-larry", "Larry and Booket Die (ad-free)", "2026-09-03T10:00:00Z", 3000));

            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)PublicFeed()), (_donor, (PodcastFeed?)donor) }, "Mission to Zyxx");

            Assert.Equal("Larry and Booket Die", Assert.Single(sources.Entries, entry => entry.Guid == "p-larry").Title);
        }

        [Fact]
        public void EachEntryKnowsItsFeedAndWhenThatFeedWasAdded()
        {
            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)PublicFeed()), (_donor, (PodcastFeed?)DonorFeed()) }, "Mission to Zyxx");

            var larry = sources.Entries.Single(entry => entry.Guid == "p-larry");
            var blurbs = sources.Entries.Single(entry => entry.Guid == "89561fdf");
            Assert.Equal("Public", sources.LabelOf(larry));
            Assert.Null(sources.FloorOf(larry));
            Assert.Equal("Donor", sources.LabelOf(blurbs));
            Assert.Equal(_donor.AddedAt, sources.FloorOf(blurbs));
        }

        [Fact]
        public void AFeedThatCouldNotBeReadLeavesTheOthers()
        {
            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)null), (_donor, (PodcastFeed?)DonorFeed()) }, "Mission to Zyxx");

            Assert.False(sources.AllRead);
            Assert.Equal(6, sources.Entries.Count);
        }
    }
}
