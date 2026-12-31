#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Emby.Naming.AudioBook;

namespace Emby.Server.Implementations.Library.Resolvers.Audio
{
    /// <summary>
    /// Decides whether a group of numbered files is one book or several.
    /// </summary>
    /// <remarks>
    /// The naming layer groups files in a folder that differ only by a number,
    /// and it cannot tell "parts of one book" from "books of one series" —
    /// both look exactly like that. Upstream never had to care, because it threw
    /// every multi-file group away.
    ///
    /// Keeping them makes the difference matter: grouping a series turns fifteen
    /// novels into one item and hides fourteen of them. Hit on a real library,
    /// where the whole of The Wheel of Time collapsed into a single 462-hour
    /// "book".
    ///
    /// The signal is the shape of the name around its numbers. Each run of digits
    /// is replaced by a placeholder and the results are compared, so two names
    /// match only when they agree on the words, on how many numbers they carry,
    /// and on where those numbers sit.
    ///
    /// Deleting the digits instead is not enough: "01 - Dungeon Life" and
    /// "02 - Dungeon Life 2" both reduce to the same words, and they are two
    /// different books. Keeping a placeholder separates them, while still
    /// matching "CD1 - 01" against "CD2 - 01", which is one book on two discs.
    ///
    /// Deliberately biased toward answering no. A false no is the behaviour
    /// before any of this existed — each file its own item, which is merely
    /// untidy. A false yes hides books.
    /// </remarks>
    public static class AudioBookGrouping
    {
        /// <summary>
        /// Whether these files are parts of a single book.
        /// </summary>
        /// <param name="files">The files the naming layer grouped together.</param>
        /// <returns><c>true</c> if they are one book.</returns>
        public static bool IsOneBook(IReadOnlyList<AudioBookFileInfo> files)
        {
            ArgumentNullException.ThrowIfNull(files);

            if (files.Count <= 1)
            {
                return true;
            }

            string first = null;

            foreach (var file in files)
            {
                var stem = Shape(System.IO.Path.GetFileNameWithoutExtension(file.Path));

                if (first is null)
                {
                    first = stem;
                }
                else if (!string.Equals(first, stem, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Whether every file has a name of its own. Two files that share a
        /// name and differ only by container -- "Cultivation.m4b" beside
        /// "Cultivation.mp3" -- are two copies of one recording, never two
        /// parts of it.
        /// </summary>
        /// <param name="files">The files under consideration.</param>
        /// <returns><c>true</c> if no two files share a name.</returns>
        public static bool HaveDistinctNames(IReadOnlyList<AudioBookFileInfo> files)
        {
            ArgumentNullException.ThrowIfNull(files);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                if (!seen.Add(System.IO.Path.GetFileNameWithoutExtension(file.Path)))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The files in the order their names put them, reading each run of
        /// digits as a number so that "Nation 9" precedes "Nation 10".
        /// </summary>
        /// <remarks>
        /// For files the naming layer could not number -- or numbered wrongly,
        /// as "WINDSWEPT01P01" became part 1 because of the "pt" inside
        /// "SWEPT" -- the name is the only evidence of order there is.
        /// </remarks>
        /// <param name="files">The files of one book.</param>
        /// <returns>The same files, in name order.</returns>
        public static IReadOnlyList<AudioBookFileInfo> OrderByName(IReadOnlyList<AudioBookFileInfo> files)
        {
            ArgumentNullException.ThrowIfNull(files);
            return files.OrderBy(f => System.IO.Path.GetFileName(f.Path), NaturalNameComparer.Instance).ToArray();
        }

        /// <summary>
        /// A file name with every run of digits replaced by a placeholder, for
        /// comparing against its siblings.
        /// </summary>
        /// <remarks>
        /// Files named only by their number reduce to the placeholder alone and
        /// all agree on that, which is the right answer: they carry no evidence
        /// of being different books.
        /// </remarks>
        private static string Shape(string name)
        {
            const char NumberPlaceholder = '#';

            var builder = new StringBuilder(name.Length);
            var lastWasSpace = false;
            var inNumber = false;

            foreach (var c in name)
            {
                if (char.IsDigit(c))
                {
                    if (!inNumber)
                    {
                        builder.Append(NumberPlaceholder);
                        inNumber = true;
                        lastWasSpace = false;
                    }

                    continue;
                }

                inNumber = false;

                // Everything that only ever separates a number from a title is
                // noise, and normalising it lets "Title-01" match "Title - 02".
                if (char.IsWhiteSpace(c) || c == '-' || c == '_' || c == '.' || c == ',')
                {
                    if (!lastWasSpace && builder.Length > 0)
                    {
                        builder.Append(' ');
                        lastWasSpace = true;
                    }

                    continue;
                }

                builder.Append(c);
                lastWasSpace = false;
            }

            return builder.ToString().Trim();
        }
    }
}
