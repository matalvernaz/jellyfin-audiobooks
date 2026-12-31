using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using MediaBrowser.Providers.Books;
using Xunit;

namespace Jellyfin.Providers.Tests.Audnexus
{
    /// <summary>
    /// When a provider's series position may be written onto a book, and when it may not.
    /// </summary>
    /// <remarks>
    /// The base merge fills an empty IndexNumber from whatever the provider
    /// returned, with no view of which series that number was counted within.
    /// A book that keeps its own series name and takes another series' position
    /// is filed at the wrong place in the series it is really in, and nothing
    /// about the result looks wrong enough to notice.
    /// </remarks>
    public class AudioBookMergeTests
    {
        private static readonly DateTime Released = new(2026, 5, 28, 0, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void DifferentSeriesDisagree()
        {
            Assert.True(AudioBookMetadataService.SeriesDisagree(
                "The Dresden Files", "Dresden Files Graphic Novels"));
        }

        [Fact]
        public void CaseAndSurroundingSpaceAreNotDisagreement()
        {
            Assert.False(AudioBookMetadataService.SeriesDisagree("Codex Alera", "  codex alera "));
        }

        /// <summary>A provider naming no series has contradicted nothing.</summary>
        [Fact]
        public void AMissingNameIsNotDisagreement()
        {
            Assert.False(AudioBookMetadataService.SeriesDisagree("Codex Alera", null));
            Assert.False(AudioBookMetadataService.SeriesDisagree("Codex Alera", "   "));
        }

        /// <summary>Nor has an item that had no series to begin with.</summary>
        [Fact]
        public void AnItemWithoutASeriesTakesWhatIsOffered()
        {
            Assert.False(AudioBookMetadataService.SeriesDisagree(null, "Codex Alera"));
            Assert.False(AudioBookMetadataService.SeriesDisagree(string.Empty, "Codex Alera"));
        }

        /// <summary>
        /// The merge itself, not only the helper: the helper was right and the
        /// place that used it still let another series' number through.
        /// </summary>
        private static AudioBook Merge(
            string ownSeries,
            int? ownIndex,
            string incomingSeries,
            int? incomingIndex,
            bool replaceData = false)
        {
            var target = new MetadataResult<AudioBook>
            {
                Item = new AudioBook { Name = "A Book", SeriesName = ownSeries, IndexNumber = ownIndex }
            };
            var source = new MetadataResult<AudioBook>
            {
                Item = new AudioBook { Name = "A Book", SeriesName = incomingSeries, IndexNumber = incomingIndex }
            };

            var mergeData = typeof(AudioBookMetadataService)
                .GetMethod("MergeData", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(mergeData);
            mergeData.Invoke(
                    RuntimeHelpers.GetUninitializedObject(typeof(AudioBookMetadataService)),
                    new object[] { source, target, Array.Empty<MetadataField>(), replaceData, false });

            return target.Item;
        }

        /// <summary>
        /// Having no position is not evidence that two differently named series
        /// count alike. A book in "Primary series" with no position, offered
        /// position 7 of "Different anthology", used to become Primary series 7.
        /// </summary>
        [Fact]
        public void AnUnknownPositionIsNotFilledFromADisagreeingSeries()
        {
            var merged = Merge("Primary series", null, "Different anthology", 7);

            Assert.Equal("Primary series", merged.SeriesName);
            Assert.Null(merged.IndexNumber);
        }

        /// <summary>A position already held is still kept, which is the older fix.</summary>
        [Fact]
        public void AKnownPositionSurvivesADisagreeingSeries()
        {
            var merged = Merge("Primary series", 3, "Different anthology", 7);

            Assert.Equal("Primary series", merged.SeriesName);
            Assert.Equal(3, merged.IndexNumber);
        }

        /// <summary>And a position the same series supplies is still welcome.</summary>
        [Fact]
        public void TheSameSeriesMayStillSupplyAMissingPosition()
        {
            var merged = Merge("Codex Alera", null, "codex alera", 4);

            Assert.Equal(4, merged.IndexNumber);
        }

        [Fact]
        public void ALeadingArticleDoesNotChangeTheSeries()
        {
            Assert.False(AudioBookMetadataService.SeriesDisagree("The Dresden Files", "Dresden Files"));
            var merged = Merge("The Dresden Files", null, "Dresden Files", 15);
            Assert.Equal(15, merged.IndexNumber);
        }

        [Fact]
        public void AnEmptyReplacementKeepsTheSeriesAndPosition()
        {
            var merged = Merge("Dresden Files", 15, string.Empty, null, replaceData: true);
            Assert.Equal("Dresden Files", merged.SeriesName);
            Assert.Equal(15, merged.IndexNumber);
        }

        /// <summary>Replacing outright takes both together, as before.</summary>
        [Fact]
        public void ReplacingTakesTheSeriesAndItsPositionTogether()
        {
            var merged = Merge("Primary series", 3, "Different anthology", 7, replaceData: true);

            Assert.Equal("Different anthology", merged.SeriesName);
            Assert.Equal(7, merged.IndexNumber);
        }

        // MARK: a tag's year against the catalogue's release date

        private static AudioBook MergeDates(
            DateTime? ownDate,
            int? ownYear,
            DateTime? incoming,
            bool replaceData = false,
            bool mergeMetadataSettings = true)
        {
            var target = new MetadataResult<AudioBook>
            {
                Item = new AudioBook { Name = "A Book", PremiereDate = ownDate, ProductionYear = ownYear }
            };
            var source = new MetadataResult<AudioBook>
            {
                Item = new AudioBook { Name = "A Book", PremiereDate = incoming, ProductionYear = incoming?.Year }
            };

            var mergeData = typeof(AudioBookMetadataService)
                .GetMethod("MergeData", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(mergeData);
            mergeData.Invoke(
                    RuntimeHelpers.GetUninitializedObject(typeof(AudioBookMetadataService)),
                    new object[] { source, target, Array.Empty<MetadataField>(), replaceData, mergeMetadataSettings });

            return target.Item;
        }

        /// <summary>
        /// Death Has Joined the Party, tagged 2000 and released 2026-05-28. A full
        /// refresh put the tag year back, because the fill-only merge keeps any
        /// year the book already holds.
        /// </summary>
        [Fact]
        public void ACatalogueDateReplacesATagYearFarFromIt()
        {
            var merged = MergeDates(new DateTime(2000, 1, 1), 2000, Released);

            Assert.Equal(Released, merged.PremiereDate);
            Assert.Equal(2026, merged.ProductionYear);
        }

        /// <summary>A print year against an audio release is not an error.</summary>
        [Fact]
        public void ATagYearCloseToTheReleaseIsKept()
        {
            var merged = MergeDates(new DateTime(2025, 1, 1), 2025, Released);

            Assert.Equal(new DateTime(2025, 1, 1), merged.PremiereDate);
            Assert.Equal(2025, merged.ProductionYear);
        }

        /// <summary>A whole date is somebody's statement of the day, not a tag's bare year.</summary>
        [Fact]
        public void AFullDateOnTheBookIsKept()
        {
            var merged = MergeDates(new DateTime(1965, 8, 1), 1965, Released);

            Assert.Equal(new DateTime(1965, 8, 1), merged.PremiereDate);
            Assert.Equal(1965, merged.ProductionYear);
        }

        /// <summary>
        /// The pass that fills the provider's result from the book runs with
        /// mergeMetadataSettings off. There the tag year is the source, and it
        /// must not overwrite the catalogue's date.
        /// </summary>
        [Fact]
        public void TheTagYearNeverOverwritesTheCatalogueDate()
        {
            var merged = MergeDates(Released, 2026, new DateTime(2000, 1, 1), mergeMetadataSettings: false);

            Assert.Equal(Released, merged.PremiereDate);
            Assert.Equal(2026, merged.ProductionYear);
        }

        [Fact]
        public void NoCatalogueDateChangesNothing()
        {
            var merged = MergeDates(new DateTime(2000, 1, 1), 2000, null);

            Assert.Equal(new DateTime(2000, 1, 1), merged.PremiereDate);
            Assert.Equal(2000, merged.ProductionYear);
        }

        // MARK: the lookup the catalogue search is given

        private static SongInfo UpdateLookup(AudioBook probed, SongInfo lookup, MetadataRefreshOptions options)
        {
            var update = typeof(AudioBookMetadataService)
                .GetMethod("UpdateLookupInfo", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(update);
            var result = update.Invoke(
                RuntimeHelpers.GetUninitializedObject(typeof(AudioBookMetadataService)),
                new object[] { probed, lookup, options });
            return Assert.IsType<SongInfo>(result);
        }

        private static MetadataRefreshOptions Options()
            => (MetadataRefreshOptions)RuntimeHelpers.GetUninitializedObject(typeof(MetadataRefreshOptions));

        /// <summary>
        /// A copy of The Infinite Extent added on 2026-09-24 was searched as
        /// "The Infinite Extent" by nobody: the lookup was taken before the
        /// prober had read a single tag.
        /// </summary>
        [Fact]
        public void TheLookupCarriesWhatTheProberRead()
        {
            var probed = new AudioBook
            {
                Name = "The Infinite Extent: Bobiverse, Book 6",
                Artists = new[] { "Dennis E. Taylor" },
                AlbumArtists = new[] { "Dennis E. Taylor" },
                Album = "The Infinite Extent"
            };

            var lookup = UpdateLookup(probed, new SongInfo { Name = "The Infinite Extent" }, Options());

            Assert.Equal("The Infinite Extent: Bobiverse, Book 6", lookup.Name);
            Assert.Equal(new[] { "Dennis E. Taylor" }, lookup.Artists);
            Assert.Equal(new[] { "Dennis E. Taylor" }, lookup.AlbumArtists);
            Assert.Equal("The Infinite Extent", lookup.Album);
        }

        /// <summary>Nothing the prober found leaves the lookup as it was.</summary>
        [Fact]
        public void AnUnprobedBookLeavesTheLookupAlone()
        {
            var lookup = UpdateLookup(
                new AudioBook(),
                new SongInfo { Name = "A Name", Artists = new[] { "An Author" } },
                Options());

            Assert.Equal("A Name", lookup.Name);
            Assert.Equal(new[] { "An Author" }, lookup.Artists);
        }

        /// <summary>Identifying carries somebody's chosen result, which the tags must not replace.</summary>
        [Fact]
        public void IdentifyingKeepsTheChosenResult()
        {
            var options = Options();
            options.SearchResult = new RemoteSearchResult { Name = "The Right Book" };

            var lookup = UpdateLookup(
                new AudioBook { Name = "The Wrong Book" },
                new SongInfo { Name = "The Right Book" },
                options);

            Assert.Equal("The Right Book", lookup.Name);
        }

        /// <summary>A book with no year at all is filled by the base merge, as before.</summary>
        [Fact]
        public void AnEmptyDateIsFilledAsBefore()
        {
            var merged = MergeDates(null, null, Released);

            Assert.Equal(Released, merged.PremiereDate);
            Assert.Equal(2026, merged.ProductionYear);
        }
    }
}
