using System;
using System.Collections.Generic;
using System.Linq;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// One show's new episodes, as one user is told about them.
    /// </summary>
    /// <param name="ShowId">The show's library item.</param>
    /// <param name="ShowName">The show's name.</param>
    /// <param name="Episodes">The new episodes, at least one.</param>
    public sealed record LibraryShowArrivals(Guid ShowId, string ShowName, IReadOnlyList<LibraryArrival> Episodes)
    {
        /// <summary>
        /// Gets how many new episodes they are: a file holding two is two.
        /// </summary>
        public int Count => Episodes.Sum(episode => episode.Count);
    }
}
