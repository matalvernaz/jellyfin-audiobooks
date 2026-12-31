using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// Fetches podcast episodes from their feeds into their folders, and keeps each podcast's standing order.
    /// </summary>
    public interface IPodcastFetcher
    {
        /// <summary>
        /// Places an order for a feed: the podcast's folder and item are created if the library lacks them, and fetching starts.
        /// </summary>
        /// <param name="feedUrl">The feed's address.</param>
        /// <param name="title">The podcast's name, or null to take the feed's.</param>
        /// <param name="backfill">How much of the back catalogue to fetch first: "all", "latest:N", "first:N", empty for new entries only, or null for the first download: the latest episode, or a serial show's first.</param>
        /// <param name="organize">Whether a podcast new to the library is sorted into folders by season and series, worked out from its feed.</param>
        /// <param name="skipTrailers">Whether a new order keeps the show's trailers and announcements out, sorted or not; a show already here keeps its routes.</param>
        /// <param name="addedBy">Who is adding the show, kept on a new order so they may stop following it or remove it; null for nobody in particular.</param>
        /// <param name="keyholder">Whether the person adding it is a keyholder: only a keyholder's add of a show already here follows it again, and only a keyholder's show may move into a folder of its name already here.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The podcast's standing and progress.</returns>
        /// <exception cref="System.ArgumentException">The address is not a readable podcast feed, or a listener's show would move into a folder already here.</exception>
        /// <exception cref="System.InvalidOperationException">There is no podcasts library to put it in.</exception>
        Task<PodcastFetchStatus> SubscribeAsync(string feedUrl, string? title, string? backfill, bool organize, bool skipTrailers, Guid? addedBy, bool keyholder, CancellationToken cancellationToken);

        /// <summary>
        /// Starts an import of the shows an OPML file lists: each feed is read and, if it is not here yet, ordered, one at a time in the background.
        /// </summary>
        /// <param name="opml">The file's text.</param>
        /// <param name="backfill">How much of each new show's back catalogue to fetch first: "all", "latest:N", "first:N", empty for new entries only, or null for each show's first download.</param>
        /// <param name="organize">Whether each show new to the library is sorted into folders by season and series.</param>
        /// <param name="skipTrailers">Whether each show new to the library keeps its trailers and announcements out.</param>
        /// <param name="owner">Who started it: only they or a keyholder may read it, and the shows it adds are theirs.</param>
        /// <param name="keyholder">Whether a keyholder started it.</param>
        /// <returns>The import as it starts, with an id to ask about it again.</returns>
        /// <exception cref="System.ArgumentException">The text is not an OPML file with feeds in it, is too large, or the backfill is not a choice.</exception>
        /// <exception cref="System.InvalidOperationException">An import is already being read.</exception>
        PodcastImportStatus StartImport(string opml, string? backfill, bool organize, bool skipTrailers, Guid? owner, bool keyholder);

        /// <summary>
        /// How far an import has got.
        /// </summary>
        /// <param name="importId">The import's id.</param>
        /// <param name="asker">Who is asking.</param>
        /// <param name="keyholder">Whether a keyholder is asking.</param>
        /// <returns>The import, or null when the server no longer has it or it is not the asker's to read.</returns>
        PodcastImportStatus? ImportStatus(string importId, Guid? asker, bool keyholder);

        /// <summary>
        /// A show's standing as the person asking may know it: whether it is followed, and whether they may change that or remove it.
        /// </summary>
        /// <param name="podcast">The show.</param>
        /// <param name="userId">Who is asking.</param>
        /// <param name="keyholder">Whether a keyholder is asking.</param>
        /// <returns>The standing, with no feed address in it.</returns>
        PodcastStanding Standing(Podcast podcast, Guid userId, bool keyholder);

        /// <summary>
        /// Searches Apple's podcast directory by name, for anyone looking for a show to add.
        /// </summary>
        /// <param name="term">What to look for.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The shows found, each marked when it is already here; empty when nothing was found or the directory did not answer.</returns>
        Task<System.Collections.Generic.IReadOnlyList<PodcastSearchResult>> SearchAsync(string term, CancellationToken cancellationToken);

        /// <summary>
        /// Reads a feed nobody has added yet, to say what the show is and what adding it would download first.
        /// </summary>
        /// <param name="feedUrl">The feed's address.</param>
        /// <param name="skipTrailers">Whether the add being previewed keeps the show's trailers and announcements out. It is read as an add sorted into folders, as everyone's add from the app is: what its routes keep out is not what it downloads first.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The preview, or null when the feed could not be read.</returns>
        /// <exception cref="System.ArgumentException">The address is not a web address, or plainly a mistake.</exception>
        Task<PodcastPreview?> PreviewFeedAsync(string feedUrl, bool skipTrailers, CancellationToken cancellationToken);

        /// <summary>
        /// Removes a show (its order, its library item and its folder) when the person asking is a keyholder or added it,
        /// its folder is inside the podcasts library, every audio file in the folder is one the server fetched for it,
        /// and nobody is playing it. A fetch of the show under way is waited for, but only briefly.
        /// </summary>
        /// <param name="podcast">The show.</param>
        /// <param name="userId">Who is asking.</param>
        /// <param name="keyholder">Whether a keyholder is asking.</param>
        /// <param name="someoneIsPlaying">Whether anyone is playing the show now. Asked after any fetch of it has finished, just before anything is removed: somebody may start listening while the removal waits.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>What became of it; anything but <see cref="PodcastRemovalOutcome.Removed"/> removed nothing.</returns>
        Task<PodcastRemovalOutcome> RemoveAsync(Podcast podcast, Guid userId, bool keyholder, Func<bool> someoneIsPlaying, CancellationToken cancellationToken);

        /// <summary>
        /// Changes who a show counts as added by, for a keyholder: that person may then stop following it and remove it.
        /// Takes effect at once, with no restart. The show must still be in the library and have an order; none is made for it.
        /// </summary>
        /// <remarks>
        /// Waits its turn with a removal or a fetch of the same show, briefly, as a removal does, so a show is never handed to
        /// somebody while it is being removed, and a removal asked for after the change is judged by who added it now.
        /// </remarks>
        /// <param name="podcast">The show.</param>
        /// <param name="userId">The account it is to count as added by, already checked to exist; or null for nobody.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>What became of it; anything but <see cref="PodcastHandOverOutcome.Changed"/> changed nothing.</returns>
        Task<PodcastHandOverOutcome> SetAddedByAsync(Podcast podcast, Guid? userId, CancellationToken cancellationToken);

        /// <summary>
        /// Changes a podcast's standing order.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="subscribed">Whether new entries are fetched from now on, or null to leave as is.</param>
        /// <param name="backfill">How much of the back catalogue to fetch now, or null to leave as is.</param>
        /// <param name="keep">How many of the newest episodes to keep (0 for all), or null to leave as is.</param>
        /// <param name="routes">Where new episodes are filed (empty for the podcast's own folder), or null to leave as is.</param>
        /// <param name="feeds">The feeds episodes come from, in the order they are preferred (empty for the feed the podcast is identified by, alone), or null to leave as is.</param>
        /// <param name="heldBy">Which episode holds which feed entry under a name of its own (empty for none), or null to leave as is.</param>
        /// <param name="skipTrailers">Whether the show's trailers and announcements are kept out, applied after <paramref name="routes"/>, or null to leave as is.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The podcast's standing and progress.</returns>
        /// <exception cref="System.ArgumentException">A route is not one that can be followed, a feed is not one that can be read, or a held entry is on no feed or its episode is not in the podcast's folder.</exception>
        Task<PodcastFetchStatus> SetSubscriptionAsync(Podcast podcast, bool? subscribed, string? backfill, int? keep, PodcastRoute[]? routes, PodcastFeedSource[]? feeds, PodcastHeldBy[]? heldBy, bool? skipTrailers, CancellationToken cancellationToken);

        /// <summary>
        /// What the next fetch of a podcast would download and where each file would go, without downloading anything.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="followed">Whether to work it out as if the podcast were followed (true) or not (false); null for as it is.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The preview.</returns>
        Task<PodcastFetchPreview> PreviewAsync(Podcast podcast, bool? followed, CancellationToken cancellationToken);

        /// <summary>
        /// Every entry a podcast's feeds list, with whether it is here, kept out, or coming, for a listener to choose from.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="userId">The listener asking, whose own requests are marked; empty for nobody.</param>
        /// <param name="held">True for held entries only, false for those not held; null for both.</param>
        /// <param name="folder">The folder, relative to the podcast's own (empty for the podcast's own), entries must be filed in; null for any.</param>
        /// <param name="excluded">False to leave out entries a rule keeps out, true for those only; null for both.</param>
        /// <param name="keyholder">Whether a keyholder is asking. Anyone else is never given an entry a rule keeps out that is not here, whatever <paramref name="excluded"/> says.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The entries, newest first; empty when no feed could be read.</returns>
        Task<System.Collections.Generic.IReadOnlyList<PodcastFeedEntrySummary>> EntriesAsync(Podcast podcast, System.Guid userId, bool? held, string? folder, bool? excluded, bool keyholder, CancellationToken cancellationToken);

        /// <summary>
        /// One feed entry's show notes.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="entryId">The entry's id.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The notes, or null when no feed of the podcast lists the entry.</returns>
        Task<PodcastEntryNotes?> NotesAsync(Podcast podcast, string entryId, CancellationToken cancellationToken);

        /// <summary>
        /// Asks for particular entries by id, each optionally with its folder and name, and starts a fetch.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="entries">The entries.</param>
        /// <param name="askedBy">The user asking, remembered with each entry; empty for an API key, whose ask keeps the episode until anyone has played it.</param>
        /// <param name="keyholder">Whether a keyholder is asking: only a keyholder may ask for an entry a rule keeps out.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The podcast's standing and progress.</returns>
        /// <exception cref="System.ArgumentException">An entry is in none of the podcast's feeds, is here already, is kept out by a rule and the asker is not a keyholder, or its place cannot be used.</exception>
        Task<PodcastFetchStatus> AskForAsync(Podcast podcast, System.Collections.Generic.IReadOnlyList<PodcastWantedEntry> entries, System.Guid askedBy, bool keyholder, CancellationToken cancellationToken);

        /// <summary>
        /// A podcast's standing and progress: what its feed lists, what its folder holds, what is still to come.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The status.</returns>
        Task<PodcastFetchStatus> StatusAsync(Podcast podcast, CancellationToken cancellationToken);

        /// <summary>
        /// Fetches one podcast's due entries in the background; returns at once.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="retryGivenUp">Whether entries given up on after repeated failures are tried again this time.</param>
        void FetchSoon(Podcast podcast, bool retryGivenUp = false);

        /// <summary>
        /// Fetches one podcast's due entries and waits for them.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task that completes when the pass is over.</returns>
        Task FetchAsync(Podcast podcast, CancellationToken cancellationToken);

        /// <summary>
        /// Fetches every podcast's due entries, one podcast after another.
        /// </summary>
        /// <param name="progress">Progress, in percent.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task that completes when the pass is over.</returns>
        Task FetchAllAsync(System.IProgress<double> progress, CancellationToken cancellationToken);
    }
}
