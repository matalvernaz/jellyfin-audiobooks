#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Providers.MediaInfo;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Decides which Audible book, if any, a local file is.
    /// </summary>
    /// <remarks>
    /// Kept apart from the HTTP so the judgement can be tested without a network,
    /// because the judgement is the whole risk. An ASIN is exact and needs no
    /// opinion; a title search does, and a wrong answer silently retitles a book,
    /// gives it another author's name, and files it in a series it is not in.
    /// A blind listener has no glance to catch that with.
    ///
    /// So this refuses far more readily than it guesses. Every rejection leaves
    /// the book exactly as its own tags describe it, which is where it started.
    /// </remarks>
    public static partial class AudnexusMatch
    {
        /// <summary>
        /// How far apart two runtimes may be and still be the same recording.
        /// </summary>
        /// <remarks>
        /// Editions differ by their intro and outro stings and by how silence at
        /// the ends was trimmed, which is minutes on a long book, not seconds.
        /// Beyond this they are different recordings and Audible's chapter
        /// offsets would land in the wrong places.
        /// </remarks>
        public const double RuntimeTolerance = 0.03;

        /// <summary>
        /// The first year the catalogue uses as a placeholder rather than a date.
        /// </summary>
        /// <remarks>
        /// Audible lists a volume that is announced and not yet published as
        /// released on 2200-01-01. That is not a year to show anybody, and a
        /// book given it would sort after everything ever written.
        /// </remarks>
        public const int PlaceholderYear = 2100;

        /// <summary>
        /// Words that describe a file rather than a book, and only get in the way.
        /// </summary>
        /// <remarks>
        /// "dramatized" is deliberately NOT here. Audible lists "Summer Knight"
        /// and "Summer Knight [Dramatized Adaptation]" separately and they are
        /// different recordings; stripping the word makes them the same title,
        /// which turns a clean match into an ambiguous one and refuses both.
        /// </remarks>
        private static readonly string[] _noiseWords =
        [
            "unabridged", "abridged", "audiobook", "audio book", "audible",
            "mp3", "m4b", "complete"
        ];

        [GeneratedRegex(@"\b(B0[A-Z0-9]{8})\b", RegexOptions.CultureInvariant)]
        private static partial Regex AsinPattern();

        [GeneratedRegex(@"^\s*\d+(\.\d+)?\s*[-–—.)]?\s+(?=\p{L})", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingNumberPattern();

        [GeneratedRegex(@"[^\p{L}\p{Nd}\s]", RegexOptions.CultureInvariant)]
        private static partial Regex NonWordPattern();

        [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
        private static partial Regex WhitespacePattern();

        [GeneratedRegex(@"\s+\([^()\r\n]+\)\s*$", RegexOptions.CultureInvariant)]
        private static partial Regex TrailingParentheticalPattern();

        [GeneratedRegex(@"[\s,]+(?:Ph\.?\s?D|M\.?\s?D|Ed\.?\s?D|Psy\.?\s?D|D\.?\s?Phil)\.?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex DegreePattern();

        /// <summary>
        /// A catalogue release date, or null where it is only a placeholder.
        /// </summary>
        /// <param name="value">The date as decoded.</param>
        /// <returns>The date, or null.</returns>
        public static DateTime? ReleaseDate(DateTime? value)
            => value is { Year: < PlaceholderYear } ? value : null;

        /// <summary>
        /// Audible's <c>release_date</c> as a date, or null where it is missing,
        /// malformed or a placeholder.
        /// </summary>
        /// <param name="value">The field as Audible writes it: yyyy-MM-dd.</param>
        /// <returns>Midnight UTC on that day, or null.</returns>
        public static DateTime? ReleaseDate(string value)
            => DateTime.TryParseExact(
                    value?.Trim(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed)
                ? ReleaseDate(parsed)
                : null;

        /// <summary>
        /// Finds an Audible ASIN already known for this book.
        /// </summary>
        /// <param name="providerIds">Provider ids already on the item.</param>
        /// <param name="path">The item's path, which often carries one in brackets.</param>
        /// <returns>The ASIN, or null.</returns>
        public static string FindAsin(IReadOnlyDictionary<string, string> providerIds, string path)
        {
            if (providerIds is not null
                && providerIds.TryGetValue(AudnexusBookProvider.ProviderKey, out var known)
                && !string.IsNullOrWhiteSpace(known))
            {
                return known.Trim();
            }

            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            var match = AsinPattern().Match(path);
            return match.Success ? match.Value : null;
        }

        /// <summary>
        /// Reduces a title to the words that identify it.
        /// </summary>
        /// <param name="value">The raw title.</param>
        /// <returns>The comparable form, possibly empty.</returns>
        public static string Normalise(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var text = value.ToLowerInvariant();

            // A leading number is where the file sat in a folder, not part of
            // the title: "2 Wayward Moon", "08 The Eyes of Texas". Nearly half
            // of this library is named that way and none of it would ever match
            // a catalogue otherwise. Only stripped when words follow it, so a
            // title that really is a number survives.
            text = LeadingNumberPattern().Replace(text, string.Empty);

            // A bracketed ASIN is a filing convention, not part of the title.
            text = AsinPattern().Replace(text, " ");

            // Apostrophes join a word, they do not separate one: turning them
            // into spaces makes "Wizard's" and "Wizards" different titles.
            text = text.Replace("'", string.Empty, StringComparison.Ordinal)
                       .Replace("\u2019", string.Empty, StringComparison.Ordinal);

            text = NonWordPattern().Replace(text, " ");

            foreach (var noise in _noiseWords)
            {
                text = Regex.Replace(text, @"\b" + Regex.Escape(noise) + @"\b", " ", RegexOptions.CultureInvariant);
            }

            return WhitespacePattern().Replace(text, " ").Trim();
        }

        /// <summary>
        /// Reduces a title to the words Audible's catalogue can find it by.
        /// </summary>
        /// <param name="value">The raw title.</param>
        /// <returns>The term to search on, possibly empty.</returns>
        /// <remarks>
        /// Audible's search is literal where <see cref="TitlesAgree"/> is
        /// forgiving, and a tag-derived title that carries the subtitle inline
        /// finds nothing at all: "Furies of Calderon: The Codex Alera: Book One
        /// (Unabridged)" returns no results, while "Furies of Calderon" returns
        /// that one book. Everything after the first colon is the subtitle
        /// Audible itself appends, written into the file by whoever tagged it,
        /// so dropping it asks the question the catalogue can answer.
        ///
        /// A leading track number goes for the reason <see cref="Normalise"/>
        /// strips one: it records where the file sat in a folder, not what the
        /// book is called.
        ///
        /// Case, apostrophes and the remaining punctuation are kept. This is a
        /// query, not a comparison — Audible handles them, and stripping them
        /// only loses the search engine information it can use.
        /// </remarks>
        public static string SearchTitle(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var colon = value.IndexOf(':', StringComparison.Ordinal);
            var text = colon > 0 ? value[..colon] : value;

            text = LeadingNumberPattern().Replace(text, string.Empty);

            return WhitespacePattern().Replace(text, " ").Trim();
        }

        /// <summary>
        /// Reduces an author name to the words Audible's catalogue can find it by.
        /// </summary>
        /// <param name="value">The raw name, as the tags carry it.</param>
        /// <returns>The name to search on; the input unchanged when there is nothing to strip.</returns>
        /// <remarks>
        /// The same problem as <see cref="SearchTitle"/>, on the field next to
        /// it. Some taggers write the series into the artist tag — "Michael G. Manning
        /// (Mageborn Universe)", "Michael G. Manning (Champions of the Dawning
        /// Dragons #1)" — and Audible matches the author literally, so those
        /// return nothing at all while the bare name returns the one right book.
        ///
        /// Only ONE trailing parenthetical goes, and only when it is balanced,
        /// unnested, preceded by whitespace, and leaves something behind. A
        /// parenthesis inside the name is part of it ("John (Jack) Smith"), and a
        /// name that is nothing but a parenthetical ("(Anonymous)") has no bare
        /// form to fall back to. Whitespace is trimmed on both sides of the
        /// removal because tags also arrive with a stray carriage return.
        ///
        /// Returns the input unchanged rather than an empty string when there is
        /// no work to do, so a caller can tell "cleaned" from "was already clean"
        /// and skip a second identical request.
        /// </remarks>
        public static string SearchAuthor(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            var text = value.Trim();
            var stripped = TrailingParentheticalPattern().Replace(text, string.Empty).Trim();
            if (stripped.Length == 0)
            {
                stripped = text;
            }

            // A tag packing several people is searched by the first of them, and
            // without a degree after the name, which Audible spells its own way:
            // "Temple Grandin Ph.D., Veronica Zysk, Sean Barron" and "Temple
            // Grandin Ph.D." both return nothing where "Temple Grandin" returns
            // the book, filed under "Temple Grandin PhD" (2026-09-24). The match
            // still reads every name the tag carries.
            var first = AudioBookTagParser.SplitNames(stripped).FirstOrDefault() ?? stripped;
            var bare = DegreePattern().Replace(first, string.Empty).Trim();

            return bare.Length == 0 ? first : bare;
        }

        /// <summary>
        /// Whether two titles are the same book.
        /// </summary>
        /// <param name="local">The local title.</param>
        /// <param name="remote">The title Audible carries.</param>
        /// <returns><c>true</c> when they identify the same book.</returns>
        /// <remarks>
        /// Compares the main title — everything before the first colon — because
        /// that is exactly where Audible appends a subtitle a local file rarely
        /// has: "Wizard's First Rule" against "Wizard's First Rule: Sword of
        /// Truth, Book 1".
        ///
        /// Deliberately NOT a prefix test. "The Fall" is a prefix of "The Fall of
        /// Hyperion" and they are different books; no length threshold separates
        /// that from the subtitle case, because the difference is not length, it
        /// is whether the extra words are part of the title or an annotation
        /// after it.
        /// </remarks>
        public static bool TitlesAgree(string local, string remote)
        {
            var a = Normalise(local);
            var b = Normalise(remote);

            if (a.Length == 0 || b.Length == 0)
            {
                return false;
            }

            return string.Equals(a, b, StringComparison.Ordinal)
                || string.Equals(MainTitle(local), MainTitle(remote), StringComparison.Ordinal);
        }

        /// <summary>
        /// The part of a title before its subtitle, normalised.
        /// </summary>
        /// <param name="value">The raw title.</param>
        /// <returns>The comparable main title.</returns>
        private static string MainTitle(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var colon = value.IndexOf(':', StringComparison.Ordinal);
            return Normalise(colon > 0 ? value[..colon] : value);
        }

        /// <summary>
        /// Whether a local author name appears among the remote ones.
        /// </summary>
        /// <param name="local">Author names from the local tags.</param>
        /// <param name="remote">Authors Audible lists.</param>
        /// <returns><c>true</c> when at least one name part is shared.</returns>
        /// <remarks>
        /// Names are compared whole rather than word by word, because one shared
        /// word is routinely a first name: "John South" and "John North" share
        /// "john", and that was enough to attach another author's ASIN, narrator,
        /// series and cover to a book whose title happened to coincide.
        ///
        /// The tolerance that matters is still kept. Local tags carry
        /// "Goodkind, Terry", "Terry Goodkind" and "Goodkind" interchangeably,
        /// so comparison is order-free, punctuation-free, and a name given as a
        /// single word agrees when that word appears in the other. What it now
        /// asks is that two multi-word names share at least two words, which
        /// "Goodkind, Terry" and "Terry Goodkind" do and the two Johns do not.
        ///
        /// Initials fall out of the length filter before any of this, so
        /// "A. N. Other" compares as the single word "other" and still agrees
        /// with "Other, A. N.".
        /// </remarks>
        public static bool AuthorsAgree(IEnumerable<string> local, IEnumerable<AudnexusPerson> remote)
        {
            var remoteNames = (remote ?? Array.Empty<AudnexusPerson>())
                .Select(p => SignificantWords(p?.Name))
                .Where(w => w.Count > 0)
                .ToArray();

            if (remoteNames.Length == 0)
            {
                return false;
            }

            var localNames = (local ?? Array.Empty<string>())
                .Select(SignificantWords)
                .Where(w => w.Count > 0)
                .ToArray();

            return localNames.Any(l => remoteNames.Any(r => NamesAgree(l, r)));
        }

        /// <summary>
        /// The words of one name that carry identity, lowercased and unpunctuated.
        /// </summary>
        /// <param name="name">A name as either side wrote it.</param>
        /// <returns>Its significant words; empty where there are none.</returns>
        private static HashSet<string> SignificantWords(string name)
            => Normalise(name)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length > 2)
                .ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// Whether two prepared names are the same person.
        /// </summary>
        /// <param name="left">One name's significant words.</param>
        /// <param name="right">The other's.</param>
        /// <returns><c>true</c> where they agree.</returns>
        private static bool NamesAgree(HashSet<string> left, HashSet<string> right)
        {
            // A name given as one word is a surname standing alone, which is how
            // plenty of tags are written. It agrees when it appears in the other.
            if (left.Count == 1 || right.Count == 1)
            {
                return left.Overlaps(right);
            }

            // Otherwise two words have to agree, so a shared first name alone is
            // not a match. Order never enters into it, which is what lets
            // "Goodkind, Terry" meet "Terry Goodkind".
            return left.Count(right.Contains) >= 2;
        }

        /// <summary>
        /// Picks the one candidate that is convincingly this book, or none.
        /// </summary>
        /// <param name="title">The local title.</param>
        /// <param name="authors">Local author names, from the tags.</param>
        /// <param name="candidates">What Audible's catalogue returned.</param>
        /// <returns>The chosen ASIN, or null to leave the book alone.</returns>
        /// <remarks>
        /// Requires the title AND an author to agree. Title alone matches every
        /// reissue, box set and differently narrated edition of a popular book;
        /// author alone matches an author's whole catalogue. Two agreeing
        /// candidates is not a tie to be broken, it is an admission that this
        /// cannot tell them apart, so it takes neither.
        /// </remarks>
        public static string Choose(
            string title,
            IEnumerable<string> authors,
            IReadOnlyList<AudibleProduct> candidates)
        {
            if (candidates is null || candidates.Count == 0)
            {
                return null;
            }

            var authorList = authors?.ToArray() ?? Array.Empty<string>();

            var agreed = candidates
                .Where(c => TitlesAgree(title, c.Title) && AuthorsAgree(authorList, c.Authors))
                .Select(c => c.Asin)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToArray();

            return agreed.Length == 1 ? agreed[0] : null;
        }

        /// <summary>
        /// Whether a remote runtime is close enough to the local one to be the same recording.
        /// </summary>
        /// <param name="localTicks">The local item's runtime, in ticks.</param>
        /// <param name="remoteMinutes">The runtime Audible reports, in minutes.</param>
        /// <returns><c>true</c> when they agree within <see cref="RuntimeTolerance"/>.</returns>
        /// <remarks>
        /// Answers false when either is missing. This gates whether Audible's
        /// chapter offsets may be laid over a local file, and an unknown length
        /// is not permission.
        /// </remarks>
        public static bool RuntimesAgree(long? localTicks, int? remoteMinutes)
        {
            if (localTicks is not > 0 || remoteMinutes is not > 0)
            {
                return false;
            }

            var localMinutes = TimeSpan.FromTicks(localTicks.Value).TotalMinutes;
            var difference = Math.Abs(localMinutes - remoteMinutes.Value);

            return difference / remoteMinutes.Value <= RuntimeTolerance;
        }

        /// <summary>
        /// Turns an Audible series position into a sortable number, if it is one.
        /// </summary>
        /// <param name="position">The position as Audible writes it.</param>
        /// <returns>The whole number, or null when it is not one.</returns>
        /// <remarks>
        /// Audible uses "0.5" for a prequel novella and "1-4" for an omnibus.
        /// Jellyfin's IndexNumber is an integer, so a fractional or ranged
        /// position has no honest representation and is left unset rather than
        /// rounded into the wrong place in a series.
        /// </remarks>
        public static int? ParseSeriesPosition(string position)
        {
            if (string.IsNullOrWhiteSpace(position))
            {
                return null;
            }

            return int.TryParse(position.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                && value >= 0
                ? value
                : null;
        }
    }
}
