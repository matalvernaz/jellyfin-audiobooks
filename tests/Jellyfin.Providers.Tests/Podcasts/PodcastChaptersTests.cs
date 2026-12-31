using System;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// What a feed's chapter document becomes.
    /// </summary>
    public class PodcastChaptersTests
    {
        [Fact]
        public void JsonChaptersAreReadInOrderWithoutTheHiddenOnes()
        {
            const string Json = """
                {"version":"1.2.0","chapters":[
                  {"startTime":600,"title":"Interview"},
                  {"startTime":0,"title":"Intro","img":"https://example.invalid/a.jpg"},
                  {"startTime":30.5,"toc":false,"img":"https://example.invalid/b.jpg"},
                  {"startTime":"00:20:00","title":"Outro"},
                  {"startTime":1500}
                ]}
                """;

            var chapters = PodcastChapters.ParseJson(Json);

            Assert.Equal(new[] { "Intro", "Interview", "Outro", "Chapter 4" }, chapters.Select(chapter => chapter.Title));
            Assert.Equal(
                new[] { TimeSpan.Zero, TimeSpan.FromSeconds(600), TimeSpan.FromMinutes(20), TimeSpan.FromSeconds(1500) },
                chapters.Select(chapter => chapter.Start));
        }

        [Fact]
        public void TwoChaptersAtTheSameStartKeepTheFirst()
        {
            var chapters = PodcastChapters.Normalise(new[]
            {
                new PodcastChapter(TimeSpan.FromSeconds(10), "B"),
                new PodcastChapter(TimeSpan.FromSeconds(10), "C"),
                new PodcastChapter(TimeSpan.FromSeconds(-1), "Before"),
                new PodcastChapter(TimeSpan.Zero, "A"),
            });

            Assert.Equal(new[] { "A", "B" }, chapters.Select(chapter => chapter.Title));
        }

        /// <summary>A start that cannot be a time is left out, and does not take the document down with it.</summary>
        [Fact]
        public void AnImpossibleStartIsLeftOut()
        {
            var chapters = PodcastChapters.ParseJson("{\"chapters\":[{\"startTime\":1e309,\"title\":\"Bad\"},{\"startTime\":5,\"title\":\"Good\"},{\"startTime\":\"1e309\",\"title\":\"Also bad\"},{\"startTime\":-1,\"title\":\"Negative\"}]}");

            var only = Assert.Single(chapters);
            Assert.Equal("Good", only.Title);
            Assert.Equal(TimeSpan.FromSeconds(5), only.Start);
        }

        [Fact]
        public void SomethingThatIsNotAChapterDocumentIsEmpty()
        {
            Assert.Empty(PodcastChapters.ParseJson("<html>"));
            Assert.Empty(PodcastChapters.ParseJson("{\"chapters\":\"none\"}"));
            Assert.Empty(PodcastChapters.ParseJson(null));
        }
    }
}
