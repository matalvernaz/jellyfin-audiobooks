#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Decides which catalogue listing, if any, a local podcast is.
    /// </summary>
    /// <remarks>
    /// Exact title only, after spelling differences that are not differences
    /// at all are removed: the downloader writes "SCPArchives" for "SCP
    /// Archives", and a tag may say "scp-archives". Anything looser would file
    /// "The Magnus Archives" under one of its translations, and a listener who
    /// cannot glance at the artwork would not know until the description was
    /// read out in German. A refusal costs nothing: the folder keeps its own
    /// name and its downloader's NFO.
    /// </remarks>
    public static class PodcastTitleMatch
    {
        /// <summary>
        /// Letters that decomposition leaves alone but a downloader or a tag editor spells with plain ones.
        /// </summary>
        /// <remarks>
        /// "Ð is for Ðirteen" was filed as "D-is-for-Dirteen" and never matched:
        /// eth is a letter of its own, not a D with a mark, so stripping marks
        /// does nothing to it. These are the ones with an everyday plain spelling.
        /// </remarks>
        private static readonly Dictionary<char, string> _plainSpellings = new()
        {
            ['Ð'] = "D", ['ð'] = "d", ['Đ'] = "D", ['đ'] = "d",
            ['Þ'] = "TH", ['þ'] = "th",
            ['Ø'] = "O", ['ø'] = "o",
            ['Æ'] = "AE", ['æ'] = "ae",
            ['Œ'] = "OE", ['œ'] = "oe",
            ['ß'] = "ss",
            ['Ł'] = "L", ['ł'] = "l",
        };

        /// <summary>
        /// A title reduced to what two spellings of it share: its letters and digits, without accents or case.
        /// </summary>
        /// <param name="title">The title.</param>
        /// <returns>The reduced form; empty for no title.</returns>
        public static string Normalise(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var decomposed = title.Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(decomposed.Length);
            foreach (var character in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }

                if (_plainSpellings.TryGetValue(character, out var plain))
                {
                    builder.Append(plain.ToUpperInvariant());
                }
                else if (char.IsLetterOrDigit(character))
                {
                    builder.Append(char.ToUpperInvariant(character));
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// The listing a title is, or null when no listing has exactly that title.
        /// </summary>
        /// <param name="title">The local podcast's title.</param>
        /// <param name="candidates">What the catalogue offered for it.</param>
        /// <returns>The matching listing with the most episodes, or null.</returns>
        /// <remarks>
        /// Several listings can share one exact title: a show re-hosted, or a
        /// feed that moved. The one with the most episodes is the one that
        /// has been publishing longest, which is the original in every case
        /// this was checked against.
        /// </remarks>
        public static ItunesPodcast Choose(string title, IEnumerable<ItunesPodcast> candidates)
        {
            var wanted = Normalise(title);
            if (wanted.Length == 0 || candidates is null)
            {
                return null;
            }

            ItunesPodcast best = null;
            foreach (var candidate in candidates)
            {
                if (candidate is null
                    || !string.Equals(Normalise(candidate.CollectionName), wanted, StringComparison.Ordinal))
                {
                    continue;
                }

                if (best is null || (candidate.TrackCount ?? 0) > (best.TrackCount ?? 0))
                {
                    best = candidate;
                }
            }

            return best;
        }
    }
}
