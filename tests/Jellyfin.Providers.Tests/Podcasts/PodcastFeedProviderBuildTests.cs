using System;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// What a podcast is given from its feed, and from the catalogue where the feed is silent.
    /// </summary>
    public class PodcastFeedProviderBuildTests
    {
        [Fact]
        public void TheFeedIsPreferredAndTheCatalogueFillsGaps()
        {
            var feed = new PodcastFeed
            {
                Title = "The Magnus Archives",
                Description = "A weekly horror fiction anthology podcast.",
                Author = "Rusty Quill",
                Link = "https://rustyquill.com/the-magnus-archives",
                IsSerial = true,
                Categories = new[] { "Fiction", "Drama" },
                Episodes = new[]
                {
                    new PodcastFeedEpisode { PublishedAt = new DateTime(2016, 3, 30, 12, 0, 0, DateTimeKind.Utc) },
                    new PodcastFeedEpisode { PublishedAt = new DateTime(2016, 3, 24, 6, 0, 0, DateTimeKind.Utc) }
                }
            };
            var listing = new ItunesPodcast
            {
                CollectionId = 1131532370,
                CollectionName = "The Magnus Archives (catalogue spelling)",
                ArtistName = "Someone Else",
                Genres = new[] { "Podcasts", "Fiction", "Science Fiction" }
            };

            var item = PodcastFeedProvider.Build(feed, listing, "https://feeds.acast.com/public/shows/magnus");

            Assert.Null(item.Name);
            Assert.Equal("The Magnus Archives", item.OriginalTitle);
            Assert.Equal("A weekly horror fiction anthology podcast.", item.Overview);
            Assert.Equal(new[] { "Rusty Quill" }, item.Studios);
            Assert.Equal(new[] { "Fiction", "Drama" }, item.Genres);
            Assert.Equal(new DateTime(2016, 3, 24, 6, 0, 0, DateTimeKind.Utc), item.PremiereDate);
            Assert.Equal(2016, item.ProductionYear);
            Assert.Equal("https://rustyquill.com/the-magnus-archives", item.HomePageUrl);
            Assert.Contains(PodcastFeedProvider.SerialTag, item.Tags);
            Assert.Equal("https://feeds.acast.com/public/shows/magnus", item.ProviderIds[PodcastFeedProvider.FeedProviderKey]);
            Assert.Equal("1131532370", item.ProviderIds[PodcastFeedProvider.ItunesProviderKey]);
        }

        /// <summary>A feed that could not be fetched still leaves the catalogue's answer, minus the genre on everything.</summary>
        [Fact]
        public void TheCatalogueAloneStillNamesAndFilesIt()
        {
            var listing = new ItunesPodcast
            {
                CollectionId = 7,
                CollectionName = "Wooden Overcoats",
                ArtistName = "Wooden Overcoats Ltd",
                Genres = new[] { "Podcasts", "Comedy", "Fiction" },
                FeedUrl = "https://example.invalid/overcoats"
            };

            var item = PodcastFeedProvider.Build(null, listing, listing.FeedUrl);

            Assert.Null(item.Name);
            Assert.Equal("Wooden Overcoats", item.OriginalTitle);
            Assert.Null(item.Overview);
            Assert.Equal(new[] { "Wooden Overcoats Ltd" }, item.Studios);
            Assert.Equal(new[] { "Comedy", "Fiction" }, item.Genres);
            Assert.Null(item.PremiereDate);
            Assert.DoesNotContain(PodcastFeedProvider.SerialTag, item.Tags);
            Assert.Equal("7", item.ProviderIds[PodcastFeedProvider.ItunesProviderKey]);
        }
    }
}
