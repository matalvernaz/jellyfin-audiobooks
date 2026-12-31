using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The one judgement in the podcast provider: which listing a local title is.
    /// </summary>
    public class PodcastTitleMatchTests
    {
        [Theory]
        [InlineData("SCP Archives", "SCPARCHIVES")]
        [InlineData("SCPArchives", "SCPARCHIVES")]
        [InlineData("scp-archives", "SCPARCHIVES")]
        [InlineData("Café Noir", "CAFENOIR")]
        [InlineData("SCP-7795: Ð is for Ðirteen", "SCP7795DISFORDIRTEEN")]
        [InlineData("Ærøskøbing Straße, Þór & Łódź", "AEROSKOBINGSTRASSETHORLODZ")]
        [InlineData("  ", "")]
        [InlineData(null, "")]
        public void SpellingsThatAreNotDifferencesAreRemoved(string? title, string expected)
        {
            Assert.Equal(expected, PodcastTitleMatch.Normalise(title));
        }

        /// <summary>The downloader's folder name and the feed's title are the same podcast.</summary>
        [Fact]
        public void TheExactTitleIsTaken()
        {
            var listing = new ItunesPodcast { CollectionId = 1, CollectionName = "SCP Archives", FeedUrl = "https://example.invalid/scp" };

            Assert.Same(listing, PodcastTitleMatch.Choose("SCPArchives", new[] { listing }));
        }

        /// <summary>A translation of the show is another show, however close its name.</summary>
        [Fact]
        public void ANearTitleIsRefused()
        {
            var german = new ItunesPodcast { CollectionId = 2, CollectionName = "Das Magnus-Archiv" };
            var spanish = new ItunesPodcast { CollectionId = 3, CollectionName = "Archivos Magnus Español" };

            Assert.Null(PodcastTitleMatch.Choose("The Magnus Archives", new[] { german, spanish }));
        }

        /// <summary>Two listings with one title: the one that has published longest is the original.</summary>
        [Fact]
        public void AmongExactTitlesTheOneWithMostEpisodesWins()
        {
            var rehost = new ItunesPodcast { CollectionId = 4, CollectionName = "Wooden Overcoats", TrackCount = 12 };
            var original = new ItunesPodcast { CollectionId = 5, CollectionName = "Wooden Overcoats", TrackCount = 40 };
            var uncounted = new ItunesPodcast { CollectionId = 6, CollectionName = "Wooden Overcoats" };

            Assert.Same(original, PodcastTitleMatch.Choose("Wooden Overcoats", new[] { rehost, original, uncounted }));
        }

        [Fact]
        public void NothingMatchesNothing()
        {
            Assert.Null(PodcastTitleMatch.Choose(string.Empty, new[] { new ItunesPodcast { CollectionName = "Anything" } }));
            Assert.Null(PodcastTitleMatch.Choose("Anything", null));
        }
    }
}
