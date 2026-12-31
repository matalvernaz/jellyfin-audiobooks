using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Reads the chapters a feed publishes for an episode, from either of the two places feeds put them.
    /// </summary>
    /// <remarks>
    /// Many shows publish chapters in the feed rather than inside the audio file:
    /// a Podcasting 2.0 JSON document linked by <c>podcast:chapters</c>, or a
    /// Podlove Simple Chapters list written into the entry itself. Either becomes
    /// the same list, sorted, one chapter per start, and without the entries the
    /// JSON marks as not for the table of contents (those are image changes, not
    /// places to go).
    /// </remarks>
    public static class PodcastChapters
    {
        /// <summary>
        /// Reads a Podcasting 2.0 JSON chapters document.
        /// </summary>
        /// <param name="json">The document.</param>
        /// <returns>The chapters in order; empty when the document holds none or cannot be read.</returns>
        public static IReadOnlyList<PodcastChapter> ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return Array.Empty<PodcastChapter>();
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("chapters", out var list)
                    || list.ValueKind != JsonValueKind.Array)
                {
                    return Array.Empty<PodcastChapter>();
                }

                var found = new List<PodcastChapter>();
                foreach (var chapter in list.EnumerateArray())
                {
                    if (chapter.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (chapter.TryGetProperty("toc", out var toc) && toc.ValueKind == JsonValueKind.False)
                    {
                        continue;
                    }

                    var start = Seconds(chapter, "startTime");
                    if (start is null)
                    {
                        continue;
                    }

                    var title = chapter.TryGetProperty("title", out var name) && name.ValueKind == JsonValueKind.String
                        ? name.GetString()
                        : null;
                    found.Add(new PodcastChapter(TimeSpan.FromSeconds(start.Value), title?.Trim() ?? string.Empty));
                }

                return Normalise(found);
            }
            catch (JsonException)
            {
                return Array.Empty<PodcastChapter>();
            }
        }

        /// <summary>
        /// Puts chapters in order, keeps one per start time, and names any that came without a title.
        /// </summary>
        /// <param name="chapters">The chapters as found.</param>
        /// <returns>The chapters, ready to save.</returns>
        public static IReadOnlyList<PodcastChapter> Normalise(IEnumerable<PodcastChapter> chapters)
        {
            ArgumentNullException.ThrowIfNull(chapters);

            var ordered = chapters
                .Where(chapter => chapter.Start >= TimeSpan.Zero)
                .GroupBy(chapter => chapter.Start)
                .Select(group => group.First())
                .OrderBy(chapter => chapter.Start)
                .ToList();

            return ordered
                .Select((chapter, index) => string.IsNullOrWhiteSpace(chapter.Title)
                    ? new PodcastChapter(chapter.Start, "Chapter " + (index + 1).ToString(CultureInfo.InvariantCulture))
                    : chapter)
                .ToList();
        }

        private static double? Seconds(JsonElement chapter, string property)
        {
            if (!chapter.TryGetProperty(property, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && PodcastFeedParser.PlausibleSeconds(number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                return PodcastFeedParser.ParseDuration(value.GetString())?.TotalSeconds;
            }

            return null;
        }
    }
}
