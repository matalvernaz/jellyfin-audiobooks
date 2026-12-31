using System;
using System.Collections.Generic;
using System.IO;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Whether the copies' folder is safely apart from every library, so no library scan ever finds a smaller copy and
    /// lists it as another version, and no copy is ever written over a library's own files. Paths only: nothing on disk
    /// is read, so asking can never wait on a network share.
    /// </summary>
    public static class ConversionFolders
    {
        /// <summary>
        /// What is wrong with a copies' folder, in a sentence; null when nothing is.
        /// </summary>
        /// <param name="folder">The copies' folder.</param>
        /// <param name="libraryFolders">Every library's folders.</param>
        /// <returns>The problem, or null.</returns>
        public static string? Problem(string folder, IEnumerable<string> libraryFolders)
        {
            ArgumentNullException.ThrowIfNull(libraryFolders);

            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            {
                return "the copies' folder must be a full path";
            }

            var copies = Normal(folder);
            foreach (var library in libraryFolders)
            {
                if (string.IsNullOrWhiteSpace(library) || !Path.IsPathFullyQualified(library))
                {
                    continue;
                }

                var normal = Normal(library);
                if (copies.StartsWith(normal, StringComparison.Ordinal) || normal.StartsWith(copies, StringComparison.Ordinal))
                {
                    return "the copies' folder " + folder + " is inside the library folder " + library + ", or holds it";
                }
            }

            return null;
        }

        /// <summary>
        /// A folder as a full path ending in one separator, with "." and ".." worked out, so a prefix test is a folder test.
        /// The root keeps the one separator it has.
        /// </summary>
        private static string Normal(string folder)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));
            return full.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : full + Path.DirectorySeparatorChar;
        }
    }
}
