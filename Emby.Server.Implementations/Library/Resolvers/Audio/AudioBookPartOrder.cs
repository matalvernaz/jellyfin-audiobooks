#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.AudioBook;

namespace Emby.Server.Implementations.Library.Resolvers.Audio
{
    /// <summary>
    /// Decides the order the files of a split audiobook play in.
    /// </summary>
    /// <remarks>
    /// Order is the whole correctness story for a book in 238 parts: it fixes
    /// which file plays next, where every later chapter falls on the book's
    /// timeline, and what a resume point means. Lexical filename order is not
    /// enough on its own — "part 10" sorts before "part 2" — so numbering found
    /// in the name is compared numerically and the filename is only the
    /// tie-breaker.
    /// </remarks>
    public static class AudioBookPartOrder
    {
        /// <summary>
        /// Sorts the files of one book into playing order.
        /// </summary>
        /// <param name="files">The files belonging to a single book.</param>
        /// <returns>The same files, ordered.</returns>
        public static IReadOnlyList<AudioBookFileInfo> Sort(IReadOnlyList<AudioBookFileInfo> files)
        {
            ArgumentNullException.ThrowIfNull(files);

            return files
                .OrderBy(i => i.ChapterNumber ?? int.MaxValue)
                .ThenBy(i => i.PartNumber ?? int.MaxValue)
                .ThenBy(i => Path.GetFileName(i.Path), StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }
}
