using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Books.Audnexus;
using Xunit;

namespace Jellyfin.Providers.Tests.Audnexus
{
    /// <summary>
    /// Verifies that fields already decoded from Audnexus survive the provider
    /// boundary and become ordinary Jellyfin metadata.
    /// </summary>
    public class AudnexusBookProviderTests
    {
        [Fact]
        public void BuildCarriesAudiobookEditionMetadata()
        {
            var item = AudnexusBookProvider.Build(new AudnexusBook
            {
                Asin = "B002V1L9VU",
                Title = "Small Favor",
                Subtitle = "The Dresden Files, Book 10",
                Summary = "A summary",
                Language = "english",
                FormatType = "Unabridged",
                PublisherName = "Penguin Audio",
                ReleaseDate = new DateTime(2008, 4, 1),
                SeriesPrimary = new AudnexusSeries
                {
                    Name = "The Dresden Files",
                    Position = "10"
                }
            });

            Assert.Equal("The Dresden Files, Book 10", item.Tagline);
            Assert.Equal("english", item.OriginalLanguage);
            Assert.Contains("Unabridged", item.Tags);
            Assert.Contains("Penguin Audio", item.Studios);
            Assert.Equal("The Dresden Files", item.SeriesName);
            Assert.Equal(10, item.IndexNumber);
            Assert.Equal("B002V1L9VU", item.GetProviderId("Audible"));
        }

        // MARK: the series audnex.us did not have

        private static AudibleProduct Product(string series, string sequence)
            => new AudibleProduct
            {
                Asin = "B0C66HKCXX",
                Title = "A Summoner Awakens: Origins",
                Series = new List<AudibleSeries>
                {
                    new AudibleSeries { Title = series, Sequence = sequence }
                }
            };

        /// <summary>
        /// audnex.us carries no series for book one of one often enough that
        /// this is the normal state, not an edge case.
        /// </summary>
        [Fact]
        public void AudibleFillsASeriesAudnexusDidNotHave()
        {
            var item = new AudioBook();

            AudnexusBookProvider.ApplySeries(item, Product("A Summoner Awakens", "1"));

            Assert.Equal("A Summoner Awakens", item.SeriesName);
            Assert.Equal("A Summoner Awakens", item.SeriesPresentationUniqueKey);
            Assert.Equal(1, item.IndexNumber);
        }

        [Fact]
        public void APositionFillsInBesideASeriesAlreadyNamed()
        {
            var item = new AudioBook { SeriesName = "The Codex Alera" };

            AudnexusBookProvider.ApplySeries(item, Product("the codex alera", "3"));

            Assert.Equal("The Codex Alera", item.SeriesName);
            Assert.Equal(3, item.IndexNumber);
        }

        /// <summary>A sequence counted within another series is a different number.</summary>
        [Fact]
        public void APositionFromADifferentSeriesIsRefused()
        {
            var item = new AudioBook { SeriesName = "The Dresden Files" };

            AudnexusBookProvider.ApplySeries(item, Product("Dresden Files Graphic Novels", "2"));

            Assert.Equal("The Dresden Files", item.SeriesName);
            Assert.Null(item.IndexNumber);
        }

        [Fact]
        public void AKnownPositionIsNotOverwritten()
        {
            var item = new AudioBook { SeriesName = "Codex Alera", IndexNumber = 6 };

            AudnexusBookProvider.ApplySeries(item, Product("Codex Alera", "1"));

            Assert.Equal(6, item.IndexNumber);
        }

        /// <summary>"0.5" and "1-4" have no honest integer, same as everywhere else.</summary>
        [Fact]
        public void AFractionalPositionLeavesTheIndexUnset()
        {
            var item = new AudioBook();

            AudnexusBookProvider.ApplySeries(item, Product("Iron Druid Chronicles", "0.5"));

            Assert.Equal("Iron Druid Chronicles", item.SeriesName);
            Assert.Null(item.IndexNumber);
        }

        /// <summary>
        /// Audible files an anthology in its own series and in the collection
        /// that reprinted it, and leads with whichever it pleases.
        /// </summary>
        [Fact]
        public void ThePositionIsReadFromTheSeriesAlreadyNamed()
        {
            var item = new AudioBook { SeriesName = "Unfettered" };

            AudnexusBookProvider.ApplySeries(item, new AudibleProduct
            {
                Asin = "B00E7EY6WM",
                Title = "Unfettered",
                Series = new List<AudibleSeries>
                {
                    new AudibleSeries { Title = "Tales by Masters of Fantasy", Sequence = "1" },
                    new AudibleSeries { Title = "Unfettered", Sequence = "2" }
                }
            });

            Assert.Equal("Unfettered", item.SeriesName);
            Assert.Equal(2, item.IndexNumber);
        }

        [Fact]
        public void NoCatalogueRecordChangesNothing()
        {
            var item = new AudioBook { SeriesName = "Cradle" };

            AudnexusBookProvider.ApplySeries(item, null);
            AudnexusBookProvider.ApplySeries(item, new AudibleProduct { Asin = "B0DMQF1C91" });

            Assert.Equal("Cradle", item.SeriesName);
            Assert.Null(item.IndexNumber);
        }

        // MARK: the release date the fallback used to drop

        /// <summary>
        /// Divine Agreements, Master Class 6 and two more came through the
        /// catalogue fallback on 2026-08-27 and kept their files' year 2000,
        /// because the fallback carried an ASIN and a publisher and no date.
        /// </summary>
        [Fact]
        public void TheCatalogueFallbackCarriesTheReleaseDate()
        {
            var item = AudnexusBookProvider.BuildFromProduct(new AudibleProduct
            {
                Asin = "B0CV8455MP",
                Title = "Divine Agreements",
                ReleaseDate = "2024-02-09"
            });

            Assert.Equal(new DateTime(2024, 2, 9, 0, 0, 0, DateTimeKind.Utc), item.PremiereDate);
            Assert.Equal(2024, item.ProductionYear);
            Assert.Equal("B0CV8455MP", item.GetProviderId("Audible"));
        }

        [Fact]
        public void AnAnnouncedVolumeGetsNoDateFromTheFallback()
        {
            var item = AudnexusBookProvider.BuildFromProduct(new AudibleProduct
            {
                Asin = "B0HFKBM5M2",
                ReleaseDate = "2200-01-01"
            });

            Assert.Null(item.PremiereDate);
            Assert.Null(item.ProductionYear);
        }

        [Fact]
        public void AnAnnouncedVolumeGetsNoDateFromAudnex()
        {
            var item = AudnexusBookProvider.Build(new AudnexusBook
            {
                Asin = "B0HFKBM5M2",
                Title = "Announced",
                ReleaseDate = new DateTime(2200, 1, 1)
            });

            Assert.Null(item.PremiereDate);
            Assert.Null(item.ProductionYear);
        }

        /// <summary>The field name Audible actually sends, not a guess at it.</summary>
        [Fact]
        public void TheReleaseDateIsReadFromTheCatalogueJson()
        {
            var product = System.Text.Json.JsonSerializer.Deserialize<AudibleProduct>(
                "{\"asin\":\"B0H37HZGBT\",\"title\":\"Death Has Joined the Party\",\"release_date\":\"2026-05-28\"}");

            Assert.NotNull(product);
            Assert.Equal("2026-05-28", product.ReleaseDate);
        }
    }
}
