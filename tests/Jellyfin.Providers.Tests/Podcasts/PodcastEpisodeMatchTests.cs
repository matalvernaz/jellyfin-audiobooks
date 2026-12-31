using System;
using System.Collections.Generic;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Which feed entry a local file is, across the spellings downloaders and tag editors leave.
    /// </summary>
    public class PodcastEpisodeMatchTests
    {
        private static readonly PodcastFeedEpisode _withMe = new() { Title = "With me, even when you're not", Guid = "a" };
        private static readonly PodcastFeedEpisode _different = new() { Title = "Different back then", Guid = "b" };
        private static readonly PodcastFeedEpisode _airlocked = new() { Title = "Airlocked", Guid = "c" };
        private static readonly PodcastFeedEpisode _soil = new() { Title = "1.1 | What Is Fixed To The Soil", Guid = "d" };
        private static readonly PodcastFeedEpisode _mag100 = new() { Title = "MAG 100 – I Guess You Had To Be There", Guid = "e" };
        private static readonly PodcastFeedEpisode _making158 = new() { Title = "Making MAG 158 - Building the Panopticon", Guid = "f" };
        private static readonly PodcastFeedEpisode _supposition = new() { Title = "Supposition", Guid = "g" };
        private static readonly PodcastFeedEpisode _dream = new() { Title = "SCP-4004: “A Dream Come True”", Guid = "h" };
        private static readonly PodcastFeedEpisode _qa = new() { Title = "Q&A", Guid = "q" };
        private static readonly PodcastFeedEpisode _trailerOne = new() { Title = "Trailer", Guid = "t1" };
        private static readonly PodcastFeedEpisode _trailerTwo = new() { Title = "Trailer", Guid = "t2" };
        private static readonly PodcastFeedEpisode _pc272 = new() { Title = "Episode 272: \"Is this Y'all?\"", Guid = "p" };

        private static readonly IReadOnlyList<PodcastFeedEpisode> _feed = new[]
        {
            _withMe, _different, _airlocked, _soil, _mag100, _making158, _supposition, _dream, _qa, _trailerOne, _trailerTwo, _pc272
        };

        public static TheoryData<string, string, string, string?> Cases => new()
        {
            // stem, name the file is known by, podcast, expected guid
            { "S1 E1 _ With me, even when you_re not", "The Fitzroy Diaries", "The Fitzroy Diaries", "a" },
            { "S1 E2 _ Different back then", "S1 E2 _ Different back then", "The Fitzroy Diaries", "b" },
            { "103 _ Airlocked", "103 _ Airlocked", "Eos 10", "c" },
            { "Episode 1.1 _ What is fixed to the soil", "Episode 1.1 _ What is fixed to the soil", "Dear Bastard", "d" },
            { "MAG 100 - I Guess You Had To Be There", "I Guess You Had To Be There", "The Magnus Archives", "e" },
            { "Building the Panopticon - Making MAG 158 ", "Making Mag 158 - Building the Panopticon", "The Magnus Archives", "f" },
            { "03 Supposition - Tin Can", "03 Supposition - Tin Can", "Tin Can", "g" },
            { "2026-07-02 - SCP-4004： “A Dream Come True”", "2026-07-02 - SCP-4004： “A Dream Come True”", "SCP Archives", "h" },
            { "SCP-4004-ADreamComeTrue", "SCP-4004-ADreamComeTrue", "SCP Archives", "h" },
            { "SCP-4004-“A-Dream-Come-True”", "SCP-4004: “A Dream Come True”", "SCP Archives", "h" },
            { "Q&A", "Q&A", "Any Show", "q" },
            // The fetcher's own dated name, with a tag title that says nothing (rehearsal 2026-09-30).
            { "2026-09-25 - Episode 272： ＂Is this Y'all？＂", "PC20-272-2026-09-25", "Podcasting 2.0", "p" },
            { "Trailer", "Trailer", "Any Show", null },
            { "Q&A Special Edition Extended", "Q&A Special Edition Extended", "Any Show", null },
            { "Something Not In The Feed At All", "Something Not In The Feed At All", "Any Show", null },
            { "Airlocked Commentary Track Special", "Airlocked Commentary Track Special", "Eos 10", null },
        };

        [Theory]
        [MemberData(nameof(Cases))]
        public void TheFileIsItsEntry(string stem, string name, string podcast, string? expectedGuid)
        {
            var match = new PodcastEpisodeMatch(_feed, podcast);

            var found = match.Find(stem, name);

            Assert.Equal(expectedGuid, found?.Guid);
        }

        [Fact]
        public void AnEmptyFeedMatchesNothing()
        {
            var match = new PodcastEpisodeMatch(Array.Empty<PodcastFeedEpisode>(), "Show");

            Assert.Null(match.Find("Anything", "Anything"));
            Assert.Null(match.Find(null, null));
        }

        /// <summary>Two entries with one title are told apart by the date in the file's name, or by the one not yet taken.</summary>
        [Fact]
        public void EntriesSharingATitleAreToldApartByDateOrByWhatIsTaken()
        {
            var one = new PodcastFeedEpisode { Title = "Trailer", Guid = "t1", PublishedAt = new DateTime(2026, 9, 1, 14, 0, 0, DateTimeKind.Utc) };
            var two = new PodcastFeedEpisode { Title = "Trailer", Guid = "t2", PublishedAt = new DateTime(2026, 10, 1, 9, 30, 0, DateTimeKind.Utc) };
            var match = new PodcastEpisodeMatch(new[] { one, two }, "Show");

            Assert.Equal("t2", match.Find("2026-10-01 - Trailer", "Trailer")?.Guid);
            Assert.Equal("t1", match.Find("2026-09-01 - Trailer", null)?.Guid);
            Assert.Null(match.Find("Trailer", "Trailer"));
            Assert.Null(match.Find("2026-11-11 - Trailer", "Trailer"));
            Assert.Equal("t1", match.Find("Trailer", "Trailer", new HashSet<PodcastFeedEpisode> { two })?.Guid);
            Assert.Null(match.Find("Trailer", "Trailer", new HashSet<PodcastFeedEpisode> { one, two }));
        }

        [Fact]
        public void AnEntryIsFoundByItsIdOrItsAudioAddress()
        {
            var entry = new PodcastFeedEpisode { Title = "X", Guid = "urn:x", EnclosureUrl = "https://example.invalid/x.mp3" };
            var match = new PodcastEpisodeMatch(new[] { entry }, "Show");

            Assert.Same(entry, match.ById(" urn:x "));
            Assert.Same(entry, match.ById("https://example.invalid/x.mp3"));
            Assert.Null(match.ById("urn:y"));
            Assert.Null(match.ById(null));
        }

        /// <summary>A letter with no plain decomposition is matched by its everyday spelling.</summary>
        [Fact]
        public void EthIsADWhenTheFileWasNamedWithOne()
        {
            var dirteen = new PodcastFeedEpisode { Title = "SCP-7795: Ð is for Ðirteen", Guid = "d" };
            var match = new PodcastEpisodeMatch(new[] { dirteen, _airlocked }, "SCP Archives");

            Assert.Equal("d", match.Find("SCP-7795-D-is-for-Dirteen", null)?.Guid);
        }

        /// <summary>A feed title inside a longer file name is a different episode, not a decorated one.</summary>
        [Fact]
        public void ContainmentIsNotAMatch()
        {
            var feed = new[]
            {
                new PodcastFeedEpisode { Title = "The Long Night", Guid = "x" },
                new PodcastFeedEpisode { Title = "The Long Night Part Two", Guid = "y" },
            };
            var match = new PodcastEpisodeMatch(feed, "Show");

            Assert.Equal("y", match.Find("07 - The Long Night Part Two", null)?.Guid);
            Assert.Equal("x", match.Find("06 - The Long Night", null)?.Guid);
            Assert.Null(match.Find("The Long Night Extended Directors Cut", null));
        }

        [Fact]
        public void ATitleThatFitsOnlyAnotherFilesEntryGivesWayToTheNextClue()
        {
            // Midnight Burger, 2026-10-06: Shift Notes renamed "Chapter 38 -
            // Welcome to the Triad" fit the show's own Chapter 38 by file name,
            // and the chapter's own file held it.
            var chapter = new PodcastFeedEpisode { Title = "Chapter 38: Welcome to the Triad", Guid = "ch38" };
            var drop = new PodcastFeedEpisode { Title = "Patreon Drop! Shift Notes Chapter 38: Welcome to the Triad", Guid = "sn38" };
            var match = new PodcastEpisodeMatch(new[] { chapter, drop }, "Midnight Burger");

            Assert.Equal("ch38", match.Find("Chapter 38 - Welcome to the Triad", "Patreon Drop! Shift Notes Chapter 38: Welcome to the Triad")?.Guid);
            Assert.Equal("sn38", match.Find("Chapter 38 - Welcome to the Triad", "Patreon Drop! Shift Notes Chapter 38: Welcome to the Triad", entry => entry == chapter)?.Guid);

            // With nothing else to go by, it is nobody's.
            Assert.Null(match.Find("Chapter 38 - Welcome to the Triad", null, entry => entry == chapter));
            Assert.Null(match.Find("Chapter 38 - Welcome to the Triad", null, new HashSet<PodcastFeedEpisode> { chapter }));
        }
    }
}
