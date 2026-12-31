using System;
using System.Collections.Generic;
using MediaBrowser.Providers.Books.Audnexus;
using Xunit;

namespace Jellyfin.Providers.Tests.Audnexus
{
    /// <summary>
    /// Which Audible book a local file is, and — more often — the refusal to say.
    /// </summary>
    /// <remarks>
    /// A wrong match retitles a book, credits another author and files it in a
    /// series it is not in, and a listener who cannot see the shelf has nothing
    /// to catch it with. So most of these assert that a plausible-looking
    /// candidate is rejected.
    /// </remarks>
    public class AudnexusMatchTests
    {
        private static AudibleProduct Product(string asin, string title, params string[] authors)
        {
            var people = new List<AudnexusPerson>();
            foreach (var a in authors)
            {
                people.Add(new AudnexusPerson { Name = a });
            }

            return new AudibleProduct { Asin = asin, Title = title, Authors = people };
        }

        // MARK: finding an ASIN we already have

        [Fact]
        public void AsinInProviderIdsWins()
        {
            var ids = new Dictionary<string, string> { ["Audible"] = "B002V0QK4C" };
            Assert.Equal("B002V0QK4C", AudnexusMatch.FindAsin(ids, "/media/whatever [B0DMQF1C91].m4b"));
        }

        [Fact]
        public void AsinIsReadFromTheFilename()
        {
            Assert.Equal(
                "B0DMQF1C91",
                AudnexusMatch.FindAsin(null, "/media/books/Backup Is Three Hours Away [B0DMQF1C91]/x.m4b"));
        }

        [Fact]
        public void NoAsinAnywhereIsNull()
        {
            Assert.Null(AudnexusMatch.FindAsin(null, "/media/books/Some Book/Some Book.m4b"));
        }

        // MARK: titles

        [Fact]
        public void PunctuationAndCaseDoNotMatter()
        {
            Assert.True(AudnexusMatch.TitlesAgree("Wizard's First Rule", "Wizards First Rule"));
        }

        /// <summary>Local files are routinely named without the subtitle.</summary>
        [Fact]
        public void ASubtitleOnOneSideStillAgrees()
        {
            Assert.True(AudnexusMatch.TitlesAgree(
                "Wizard's First Rule", "Wizard's First Rule: Sword of Truth, Book 1"));
        }

        [Fact]
        public void EditionNoiseIsIgnored()
        {
            Assert.True(AudnexusMatch.TitlesAgree("Dune (Unabridged)", "Dune"));
        }

        /// <summary>A prefix that short is half the library.</summary>
        [Fact]
        public void AShortPrefixIsNotAMatch()
        {
            Assert.False(AudnexusMatch.TitlesAgree("The Fall", "The Fall of Hyperion"));
        }

        [Fact]
        public void DifferentBooksDoNotAgree()
        {
            Assert.False(AudnexusMatch.TitlesAgree("The Great Hunt", "The Eye of the World"));
        }

        // MARK: what we ask the catalogue

        /// <summary>
        /// The whole reason this exists: Audible answers the second of these
        /// with the book and the first with nothing at all.
        /// </summary>
        [Fact]
        public void TheSubtitleIsNotPartOfTheQuestion()
        {
            Assert.Equal(
                "Furies of Calderon",
                AudnexusMatch.SearchTitle("Furies of Calderon: The Codex Alera: Book One (Unabridged)"));
        }

        /// <summary>Apostrophes and case are a search engine's business, not ours.</summary>
        [Fact]
        public void TheWordsAreLeftAsTheyWereWritten()
        {
            Assert.Equal(
                "Academ's Fury",
                AudnexusMatch.SearchTitle("Academ's Fury: The Codex Alera: Book Two (Unabridged)"));
        }

        [Fact]
        public void ATitleWithoutASubtitleIsAskedAsItIs()
        {
            Assert.Equal("Ascension", AudnexusMatch.SearchTitle("Ascension"));
        }

        [Fact]
        public void ALeadingTrackNumberIsNotPartOfTheTitle()
        {
            Assert.Equal("The Eyes of Texas", AudnexusMatch.SearchTitle("08 The Eyes of Texas"));
        }

        /// <summary>A title that really is a number has to survive.</summary>
        [Fact]
        public void ATitleThatIsANumberIsKept()
        {
            Assert.Equal("1984", AudnexusMatch.SearchTitle("1984"));
        }

        [Fact]
        public void NothingToAskIsEmpty()
        {
            Assert.Equal(string.Empty, AudnexusMatch.SearchTitle(null));
            Assert.Equal(string.Empty, AudnexusMatch.SearchTitle("   "));
        }

        // MARK: authors

        [Fact]
        public void SurnameAloneIsEnough()
        {
            Assert.True(AudnexusMatch.AuthorsAgree(
                new[] { "Goodkind" }, new[] { new AudnexusPerson { Name = "Terry Goodkind" } }));
        }

        [Fact]
        public void ReversedNamesAgree()
        {
            Assert.True(AudnexusMatch.AuthorsAgree(
                new[] { "Goodkind, Terry" }, new[] { new AudnexusPerson { Name = "Terry Goodkind" } }));
        }

        [Fact]
        public void DifferentAuthorsDoNotAgree()
        {
            Assert.False(AudnexusMatch.AuthorsAgree(
                new[] { "Brandon Sanderson" }, new[] { new AudnexusPerson { Name = "Terry Goodkind" } }));
        }

        /// <summary>
        /// A shared first name is not an author. Two people called John used to
        /// agree, which on a coinciding title attached the wrong ASIN and with
        /// it the wrong narrator, series and cover.
        /// </summary>
        [Fact]
        public void ASharedFirstNameIsNotAgreement()
        {
            Assert.False(AudnexusMatch.AuthorsAgree(
                new[] { "John North" }, new[] { new AudnexusPerson { Name = "John South" } }));
        }

        /// <summary>The same surname on different people is no better.</summary>
        [Fact]
        public void ASharedSurnameAloneIsNotAgreementBetweenTwoFullNames()
        {
            Assert.False(AudnexusMatch.AuthorsAgree(
                new[] { "Alice Goodkind" }, new[] { new AudnexusPerson { Name = "Terry Goodkind" } }));
        }

        /// <summary>Initials drop out before comparison, so this still agrees.</summary>
        [Fact]
        public void InitialsDoNotStopANameAgreeing()
        {
            Assert.True(AudnexusMatch.AuthorsAgree(
                new[] { "A. N. Other" }, new[] { new AudnexusPerson { Name = "Other, A. N." } }));
        }

        /// <summary>And a full name still meets itself.</summary>
        [Fact]
        public void TheSameNameAgrees()
        {
            Assert.True(AudnexusMatch.AuthorsAgree(
                new[] { "Terry Goodkind" }, new[] { new AudnexusPerson { Name = "Terry Goodkind" } }));
        }

        [Fact]
        public void NoRemoteAuthorIsNotAgreement()
        {
            Assert.False(AudnexusMatch.AuthorsAgree(new[] { "Anyone" }, Array.Empty<AudnexusPerson>()));
        }

        // MARK: choosing

        [Fact]
        public void OneAgreeingCandidateIsChosen()
        {
            var chosen = AudnexusMatch.Choose(
                "Wizard's First Rule",
                new[] { "Terry Goodkind" },
                new[]
                {
                    Product("B002V0QK4C", "Wizard's First Rule: Sword of Truth, Book 1", "Terry Goodkind"),
                    Product("BOTHER0001", "The Great Hunt", "Robert Jordan")
                });

            Assert.Equal("B002V0QK4C", chosen);
        }

        /// <summary>
        /// Two equally good answers is not a tie to break, it is an admission
        /// that this cannot tell them apart.
        /// </summary>
        [Fact]
        public void TwoAgreeingCandidatesMeansNoMatch()
        {
            Assert.Null(AudnexusMatch.Choose(
                "Wizard's First Rule",
                new[] { "Terry Goodkind" },
                new[]
                {
                    Product("BFIRST00001", "Wizard's First Rule", "Terry Goodkind"),
                    Product("BSECOND0001", "Wizard's First Rule", "Terry Goodkind")
                }));
        }

        [Fact]
        public void TitleMatchWithWrongAuthorIsRefused()
        {
            Assert.Null(AudnexusMatch.Choose(
                "The Hobbit",
                new[] { "Some Other Person" },
                new[] { Product("BHOBBIT001", "The Hobbit", "J. R. R. Tolkien") }));
        }

        [Fact]
        public void AuthorMatchWithWrongTitleIsRefused()
        {
            Assert.Null(AudnexusMatch.Choose(
                "The Great Hunt",
                new[] { "Terry Goodkind" },
                new[] { Product("B002V0QK4C", "Wizard's First Rule", "Terry Goodkind") }));
        }

        [Fact]
        public void NoCandidatesIsNoMatch()
        {
            Assert.Null(AudnexusMatch.Choose("Anything", new[] { "Anyone" }, Array.Empty<AudibleProduct>()));
        }

        // MARK: runtime, which gates whether chapters may be trusted

        [Fact]
        public void RuntimesWithinToleranceAgree()
        {
            // 2046 minutes, off by ten.
            Assert.True(AudnexusMatch.RuntimesAgree(TimeSpan.FromMinutes(2056).Ticks, 2046));
        }

        [Fact]
        public void RuntimesFarApartDoNotAgree()
        {
            Assert.False(AudnexusMatch.RuntimesAgree(TimeSpan.FromMinutes(1200).Ticks, 2046));
        }

        /// <summary>An unknown length is not permission to lay chapters over a file.</summary>
        [Fact]
        public void AMissingRuntimeIsNotAgreement()
        {
            Assert.False(AudnexusMatch.RuntimesAgree(null, 2046));
            Assert.False(AudnexusMatch.RuntimesAgree(TimeSpan.FromMinutes(600).Ticks, null));
        }

        // MARK: series position

        [Fact]
        public void WholeNumberPositionsParse()
        {
            Assert.Equal(3, AudnexusMatch.ParseSeriesPosition("3"));
            Assert.Equal(12, AudnexusMatch.ParseSeriesPosition(" 12 "));
        }

        /// <summary>
        /// A prequel novella at 0.5 and an omnibus at 1-4 have no honest integer,
        /// and rounding either puts a book in the wrong place in a series.
        /// </summary>
        [Fact]
        public void FractionalAndRangedPositionsAreLeftUnset()
        {
            Assert.Null(AudnexusMatch.ParseSeriesPosition("0.5"));
            Assert.Null(AudnexusMatch.ParseSeriesPosition("1-4"));
            Assert.Null(AudnexusMatch.ParseSeriesPosition(string.Empty));
            Assert.Null(AudnexusMatch.ParseSeriesPosition(null));
        }

        /// <summary>
        /// The measured failure: a ripper writes the series into the artist tag
        /// and Audible, matching the author literally, answers with nothing.
        /// </summary>
        [Theory]
        [InlineData("Michael G. Manning (Mageborn Universe)", "Michael G. Manning")]
        [InlineData("Michael G. Manning (Champions of the Dawning Dragons #1)", "Michael G. Manning")]
        [InlineData("Susan Cooper  (The Dark Is Rising Sequence)", "Susan Cooper")]
        public void SearchAuthorDropsOneTrailingParenthetical(string tagged, string expected)
        {
            Assert.Equal(expected, AudnexusMatch.SearchAuthor(tagged));
        }

        /// <summary>
        /// Tags arrive with stray control characters; a trailing carriage return
        /// is as good at emptying a search result as a parenthetical is.
        /// </summary>
        [Fact]
        public void SearchAuthorTrimsSurroundingWhitespace()
        {
            Assert.Equal("Michael G. Manning", AudnexusMatch.SearchAuthor("Michael G. Manning\r"));
            Assert.Equal("Michael G. Manning", AudnexusMatch.SearchAuthor("  Michael G. Manning (Mageborn Universe)\r\n"));
        }

        /// <summary>
        /// A parenthesis inside a name is part of the name, and a name that is
        /// nothing but a parenthetical has no barer form to fall back to. Both
        /// keep the query that at least names somebody.
        /// </summary>
        [Theory]
        [InlineData("John (Jack) Smith")]
        [InlineData("(Anonymous)")]
        [InlineData("Terry Goodkind")]
        [InlineData("Goodkind, Terry")]
        public void SearchAuthorLeavesEverythingElseAlone(string name)
        {
            Assert.Equal(name, AudnexusMatch.SearchAuthor(name));
        }

        /// <summary>
        /// Audible matches the author literally. A tag packing several people, or
        /// a degree Audible spells otherwise, found nothing: "Temple Grandin
        /// Ph.D., Veronica Zysk, Sean Barron" is filed under "Temple Grandin PhD".
        /// </summary>
        [Theory]
        [InlineData("Rachel Aaron, Travis Bach", "Rachel Aaron")]
        [InlineData("Temple Grandin Ph.D., Veronica Zysk, Sean Barron", "Temple Grandin")]
        [InlineData("Temple Grandin Ph.D.", "Temple Grandin")]
        [InlineData("Edie Skye; H.P. Holo", "Edie Skye")]
        [InlineData("Jane Smith, M.D.", "Jane Smith")]
        public void SearchAuthorAsksForTheFirstPersonByName(string tagged, string expected)
        {
            Assert.Equal(expected, AudnexusMatch.SearchAuthor(tagged));
        }

        /// <summary>
        /// Returned unchanged rather than emptied, so the caller can tell a
        /// cleaned name from one that needed no cleaning and skip a second
        /// identical request — and never issues an author-less search by accident.
        /// </summary>
        [Fact]
        public void SearchAuthorPassesNothingThrough()
        {
            Assert.Null(AudnexusMatch.SearchAuthor(null));
            Assert.Equal("   ", AudnexusMatch.SearchAuthor("   "));
        }

        [Theory]
        [InlineData("2026-05-28", 2026, 5, 28)]
        [InlineData(" 2024-02-09 ", 2024, 2, 9)]
        public void AudiblesReleaseDateIsADay(string value, int year, int month, int day)
        {
            Assert.Equal(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc), AudnexusMatch.ReleaseDate(value));
        }

        [Theory]
        [InlineData("2200-01-01")]
        [InlineData("2026")]
        [InlineData("not a date")]
        [InlineData("")]
        public void APlaceholderOrMalformedDateIsNoDate(string value)
        {
            Assert.Null(AudnexusMatch.ReleaseDate(value));
        }
    }
}
