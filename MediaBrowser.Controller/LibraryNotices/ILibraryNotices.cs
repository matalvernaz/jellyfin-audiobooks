using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.LibraryNotices;

namespace MediaBrowser.Controller.LibraryNotices
{
    /// <summary>
    /// Tells people's phones what the library got, each as they asked: new episodes of shows they are watching, new
    /// films, new TV shows, new audiobooks, and audio description added.
    /// </summary>
    /// <remarks>
    /// The same devices and sender as the podcast notices (<see cref="Podcasts.IPodcastPush"/>); the switches are kept
    /// apart from them, in a file of their own. New means new to the library, never merely a new item: an upgrade, a
    /// re-scan or a rebuilt library is not news. Off by default (<see cref="LibraryNoticeConfiguration.Mode"/>).
    /// </remarks>
    public interface ILibraryNotices
    {
        /// <summary>
        /// Gets a value indicating whether the server offers library notices at all: it can send notifications and the
        /// mode is not Off. Without this the app is told there are none (404), rather than offering switches that do nothing.
        /// </summary>
        bool IsOffered { get; }

        /// <summary>
        /// A user's switches; all off for a user who never turned one on.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <returns>The switches.</returns>
        /// <exception cref="Podcasts.PodcastPushUnavailableException">The switches cannot be read just now.</exception>
        LibraryPushSwitches SwitchesOf(Guid userId);

        /// <summary>
        /// Changes some of a user's switches; the ones the change leaves out keep their values.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="change">The switches to change.</param>
        /// <exception cref="Podcasts.PodcastPushUnavailableException">The switches cannot be read or saved just now.</exception>
        void SetSwitches(Guid userId, LibraryPushSwitchesUpdate change);

        /// <summary>
        /// Tells everyone who asked about audio description, and can see at least one of the items, that it was added.
        /// </summary>
        /// <param name="itemIds">The items now described, by id.</param>
        /// <param name="paths">The items now described, by the path of their file, as the describing service knows them.</param>
        /// <param name="summary">What to tell them, in the describing service's own sentence.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>How many users it was for and how the sending went; null when none of the items is in the library.</returns>
        /// <exception cref="ArgumentException">The summary is empty or too long, or there are no items or too many.</exception>
        Task<LibraryNoticeResult?> AnnounceDescribedAsync(IReadOnlyList<Guid> itemIds, IReadOnlyList<string> paths, string summary, CancellationToken cancellationToken);
    }
}
