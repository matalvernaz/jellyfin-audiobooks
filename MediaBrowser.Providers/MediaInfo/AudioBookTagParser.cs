using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace MediaBrowser.Providers.MediaInfo
{
    /// <summary>
    /// Interprets the audiobook series fields exposed by ATL without assigning
    /// ordinary audio track numbers any audiobook meaning.
    /// </summary>
    internal static partial class AudioBookTagParser
    {
        /// <summary>
        /// Words that number a position but name no series. A grouping of just
        /// "Book 3" or "Part 2" carries a position and nothing else; taken at its
        /// word it made a series literally called "Book" or "Part", which every
        /// book tagged that way then joined. "Book" alone was refused before;
        /// the rest of its kind were not (audit 2026-09-23, fork lane).
        /// </summary>
        private static readonly HashSet<string> _positionWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "Book", "Part", "Volume", "Vol", "Vol."
        };

        /// <summary>
        /// Resolves explicit series tags, falling back to an audiobook's content
        /// grouping only when a position is known — from the grouping itself or
        /// from an explicit part — because a grouping without one names a
        /// franchise rather than a reading order.
        /// </summary>
        /// <param name="seriesName">The SERIES or movement-name value.</param>
        /// <param name="seriesPart">The SERIES-PART or movement-index value.</param>
        /// <param name="grouping">The content-group value.</param>
        /// <returns>A normalized series name and its whole-number position.</returns>
        internal static (string? Name, int? Index) ParseSeries(
            string? seriesName,
            string? seriesPart,
            string? grouping)
        {
            var name = Clean(seriesName);
            var index = ParsePosition(seriesPart);
            if (name is not null)
            {
                return (name, index);
            }

            var group = Clean(grouping);
            if (group is null)
            {
                return (null, index);
            }

            var lastSpace = group.LastIndexOf(' ', StringComparison.Ordinal);
            if (lastSpace > 0)
            {
                var groupedIndex = ParsePosition(group[(lastSpace + 1)..]);
                if (groupedIndex.HasValue)
                {
                    var groupedName = group[..lastSpace].TrimEnd();
                    if (groupedName.EndsWith(" Book", StringComparison.OrdinalIgnoreCase))
                    {
                        groupedName = groupedName[..^5].TrimEnd();
                    }

                    groupedName = groupedName.TrimEnd(' ', '#');
                    if (groupedName.Length > 0 && !_positionWords.Contains(groupedName))
                    {
                        return (groupedName, index ?? groupedIndex);
                    }
                }
            }

            // A grouping with no position anywhere names a franchise, not a
            // reading order — "Mageborn Universe" spans four separate series —
            // and adopting it invents a series while splitting the real one in
            // two. A trailing number ("Dresden Files 10", handled above) or an
            // explicit SERIES-PART is the evidence that a grouping is a series;
            // without either, no series is the honest answer.
            return index.HasValue && !_positionWords.Contains(group)
                ? (group, index) : (null, index);
        }

        /// <summary>
        /// The people one author or narrator tag names, where it packs several
        /// into one string.
        /// </summary>
        /// <param name="value">One tag value, as the file carries it.</param>
        /// <returns>Each name, trimmed; the value itself where it names one person.</returns>
        /// <remarks>
        /// Audible-derived files write co-authors as "Rachel Aaron, Travis Bach"
        /// and cast lists the same way, and the value became one person nobody
        /// is called (2026-09-24). A semicolon never appears inside a name, so it
        /// always separates. A comma often does appear inside one -- "Goodkind,
        /// Terry", "Graphic Audio, LLC", "Le Guin, Ursula K." -- so it separates
        /// only when every part reads as a whole name on its own: two words or
        /// more, the last not an initial. That leaves "TheFirstDefier, JF Brink"
        /// as it is, which is the price of never splitting a surname from its
        /// given names.
        /// </remarks>
        internal static IEnumerable<string> SplitNames(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                yield break;
            }

            foreach (var group in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = group.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length > 1 && Array.TrueForAll(parts, IsWholeName))
                {
                    foreach (var part in parts)
                    {
                        yield return part;
                    }
                }
                else
                {
                    yield return group;
                }
            }
        }

        private static bool IsWholeName(string part)
        {
            var words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length >= 2 && !IsInitial(words[^1]);
        }

        private static bool IsInitial(string word)
            => word.TrimEnd('.').Length == 1;

        /// <summary>
        /// The name a book should carry, given what its first file is tagged.
        /// </summary>
        /// <param name="title">The file's title tag, or the title ffprobe read.</param>
        /// <param name="album">The file's album tag.</param>
        /// <param name="path">The file's path.</param>
        /// <param name="folderIsTheBook">Whether the containing folder holds this book alone.</param>
        /// <returns>The title where it names the book; otherwise the album, or the folder's name.</returns>
        /// <remarks>
        /// A ripped book's title tag names the file, not the book: "Part 01",
        /// "Track 1", or a catalogue code such as "STORMLIGHT0301P01", usually
        /// the file's own name. The book's name is in the album tag, and the
        /// resolver had already named the item after its folder before the
        /// tags overwrote it. Measured on the live library on 2026-09-28: of
        /// 2,414 Graphic Audio rows, 1,493 were named by a code and 368 by a
        /// part label, so most of that library read as a list of parts.
        ///
        /// Biased toward keeping the title: a real title that happens to be one
        /// word ("Curses"), that carries a digit ("Catch-22"), or that is a
        /// year ("1984") stays, and a lowercase run such as
        /// "lawlessfrontiersample" is untidy rather than wrong. The album
        /// replaces the title only when it is a name of its own; the folder
        /// only for a part label, and only where the folder is the book's.
        /// </remarks>
        internal static string? ChooseTitle(string? title, string? album, string? path, bool folderIsTheBook)
        {
            var name = Clean(title);
            if (name is null)
            {
                return null;
            }

            var isLabel = IsPartLabel(name);
            if (!isLabel && !IsCatalogueCode(name))
            {
                return name;
            }

            var bookName = Clean(album);
            if (bookName is not null
                && !IsPartLabel(bookName)
                && !string.Equals(bookName, name, StringComparison.OrdinalIgnoreCase))
            {
                return bookName;
            }

            if (isLabel && folderIsTheBook && !string.IsNullOrEmpty(path))
            {
                var folder = Clean(Path.GetFileName(Path.GetDirectoryName(path)));
                if (folder is not null && !IsPartLabel(folder))
                {
                    return folder;
                }
            }

            return name;
        }

        /// <summary>
        /// Whether a value only numbers a file: "Part 01", "Track 1", "CD2", "Disk 3",
        /// "3 of 6", or a bare number of up to three digits. Four digits are
        /// left alone because "1984" and "2001" are titles.
        /// </summary>
        /// <param name="value">The tag value.</param>
        /// <returns>True when the value is a part label.</returns>
        internal static bool IsPartLabel(string value)
            => PartLabelPattern().IsMatch(value);

        /// <summary>
        /// Whether a title reads as a catalogue code rather than words: no
        /// spaces, no lowercase, at least one letter, and either a digit in it
        /// ("OL045P01", "NB00") or six or more characters ("ITRAVELBYNIGHT").
        /// "1984" has no letter and "Catch-22" has lowercase, so both stay
        /// titles. Usually the code is also the file's name, but not always:
        /// "COLTER02P01" was the title of "01- killers of cimarron .mp3", and
        /// no book in the library is called anything of this shape.
        /// </summary>
        /// <param name="title">The title tag.</param>
        /// <returns>True when the title is a catalogue code.</returns>
        internal static bool IsCatalogueCode(string title)
            => CodePattern().IsMatch(title) && (DigitPattern().IsMatch(title) || title.Length >= 6);

        [GeneratedRegex(@"^(?:track|part|pt|chapter|ch|disc|disk|cd|side)?[\s\-_.#]*(?:\d{1,3}(?:\s*of\s*\d+)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex PartLabelPattern();

        [GeneratedRegex(@"\d", RegexOptions.CultureInvariant)]
        private static partial Regex DigitPattern();

        [GeneratedRegex(@"^(?=.*[A-Z])[A-Z0-9_\-]+$", RegexOptions.CultureInvariant)]
        private static partial Regex CodePattern();

        private static int? ParsePosition(string? value)
            => int.TryParse(
                value?.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var position)
                && position >= 0
                ? position
                : null;

        private static string? Clean(string? value)
        {
            var clean = value?.Trim();
            return string.IsNullOrEmpty(clean) ? null : clean;
        }
    }
}
