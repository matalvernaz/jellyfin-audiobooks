using System;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.LibraryNotices;
using Xunit;

namespace Jellyfin.Providers.Tests.LibraryNotices
{
    /// <summary>
    /// What makes a thing in the library the same thing again (the notifications plan, Part 4, 2026-10-31): a show by
    /// each of its names, an episode by its season and number, a film by its TMDB and IMDb ids, a book by its ASIN and ISBN.
    /// </summary>
    public class LibraryNoticeKeysTests
    {
        /// <summary>A show goes by its TVDB id, its TMDB id and its title with its year, all three.</summary>
        [Fact]
        public void AShowGoesByEveryNameItHas()
        {
            var show = new Series { Name = "Bluey", ProductionYear = 2018 };
            show.SetProviderId(MetadataProvider.Tvdb, "353546");
            show.SetProviderId(MetadataProvider.Tmdb, " 82728 ");

            Assert.Equal(new[] { "tvdb:353546", "tmdb:82728", "title:bluey|2018" }, LibraryNoticeKeys.ShowNames(show));
        }

        /// <summary>Punctuation, spacing and case never make a title another show; a show with no year still has a name.</summary>
        [Fact]
        public void ATitleIsItsLettersAndDigits()
        {
            Assert.Equal("title:marvelsagentsofshield|2013", LibraryNoticeKeys.TitleName("Marvel's Agents of S.H.I.E.L.D.", 2013));
            Assert.Equal("title:marvelsagentsofshield|2013", LibraryNoticeKeys.TitleName("MARVEL'S AGENTS OF SHIELD", 2013));
            Assert.Equal("title:severance|", LibraryNoticeKeys.TitleName("Severance", null));
            Assert.Null(LibraryNoticeKeys.TitleName(" - ", 2020));
        }

        /// <summary>A file holding several episodes is every number from its first to its last.</summary>
        [Fact]
        public void AFileHoldingSeveralEpisodesIsEveryNumberInIt()
        {
            var episode = new Episode { ParentIndexNumber = 2, IndexNumber = 3, IndexNumberEnd = 5 };

            Assert.Equal(new[] { 3, 4, 5 }, LibraryNoticeKeys.EpisodeNumbers(episode));
        }

        /// <summary>An episode with no season or no number is nothing that can be known again.</summary>
        [Fact]
        public void AnEpisodeWithoutASeasonOrANumberHasNoNumbers()
        {
            Assert.Empty(LibraryNoticeKeys.EpisodeNumbers(new Episode { ParentIndexNumber = null, IndexNumber = 4 }));
            Assert.Empty(LibraryNoticeKeys.EpisodeNumbers(new Episode { ParentIndexNumber = 1, IndexNumber = null }));
            Assert.Equal(new[] { 0 }, LibraryNoticeKeys.EpisodeNumbers(new Episode { ParentIndexNumber = 0, IndexNumber = 0 }));
        }

        /// <summary>A range read backwards, or wider than a file can hold, is its first number only.</summary>
        [Fact]
        public void ARangeReadWrongIsItsFirstNumber()
        {
            Assert.Equal(new[] { 7 }, LibraryNoticeKeys.EpisodeNumbers(new Episode { ParentIndexNumber = 1, IndexNumber = 7, IndexNumberEnd = 6 }));
            Assert.Equal(new[] { 1 }, LibraryNoticeKeys.EpisodeNumbers(new Episode { ParentIndexNumber = 1, IndexNumber = 1, IndexNumberEnd = 1 + LibraryNoticeKeys.MostEpisodesInOneFile }));
            Assert.Equal(LibraryNoticeKeys.MostEpisodesInOneFile, LibraryNoticeKeys.EpisodeNumbers(new Episode { ParentIndexNumber = 1, IndexNumber = 1, IndexNumberEnd = LibraryNoticeKeys.MostEpisodesInOneFile }).Count);
        }

        /// <summary>An episode's number is kept under each of its show's names, so the show is known by any of them.</summary>
        [Fact]
        public void AnEpisodeIsItsNumberUnderEachName()
        {
            Assert.Equal(
                new[] { "episode tvdb:1 3 5", "episode title:bluey|2018 3 5" },
                LibraryNoticeKeys.EpisodeKeys(new[] { "tvdb:1", "title:bluey|2018" }, 3, 5));
        }

        /// <summary>A film is its TMDB and IMDb ids; one with neither has nothing to be known by.</summary>
        [Fact]
        public void AFilmIsItsTmdbAndImdbIds()
        {
            var film = new Movie { Name = "Dune" };
            film.SetProviderId(MetadataProvider.Tmdb, "438631");
            film.SetProviderId(MetadataProvider.Imdb, "tt1160419");

            Assert.Equal(new[] { "film tmdb:438631", "film imdb:tt1160419" }, LibraryNoticeKeys.FilmKeys(film));
            Assert.Empty(LibraryNoticeKeys.FilmKeys(new Movie { Name = "Home video" }));
        }

        /// <summary>A book is its ASIN and its ISBN, the ISBN by its digits whatever hyphens it was written with.</summary>
        [Fact]
        public void ABookIsItsAsinAndIsbn()
        {
            var book = new AudioBook { Name = "Project Hail Mary" };
            book.SetProviderId("Audible", "B08G9PRS1K");
            book.SetProviderId("ISBN", "978-0-593-13520-4");

            Assert.Equal(new[] { "book asin:b08g9prs1k", "book isbn:9780593135204" }, LibraryNoticeKeys.BookKeys(book));
            Assert.Empty(LibraryNoticeKeys.BookKeys(new AudioBook { Name = "Untagged" }));
        }
    }
}
