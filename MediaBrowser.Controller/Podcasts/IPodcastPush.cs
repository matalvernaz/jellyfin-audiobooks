using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// Tells listeners' phones about new podcast episodes: which devices belong to whom, who wants to hear about which show, and the sending.
    /// </summary>
    /// <remarks>
    /// The server sends, so it keeps the per-user, per-show choice; everything
    /// else about a show is on the phone. Kept apart from the podcast orders,
    /// which any signed-in user can read, because device tokens and who listens
    /// to what are nobody else's business.
    /// </remarks>
    public interface IPodcastPush
    {
        /// <summary>
        /// Gets a value indicating whether this server can send notifications: its key is set up and could be read.
        /// Without it the app is told there are none (404), rather than offering a switch that would never ring.
        /// </summary>
        bool IsAvailable { get; }

        /// <summary>
        /// Registers a device, or refreshes it, under a user; a token another user held moves to this one.
        /// </summary>
        /// <param name="userId">The user signed in on the device.</param>
        /// <param name="token">The device's push token, in hexadecimal.</param>
        /// <param name="environment">"production" (TestFlight, App Store) or "sandbox" (a debug install).</param>
        /// <param name="deviceName">What the device calls itself, or null.</param>
        /// <exception cref="ArgumentException">The token is not hexadecimal of a usable length, or the environment is neither.</exception>
        void RegisterDevice(Guid userId, string token, string environment, string? deviceName);

        /// <summary>
        /// Forgets a device of a user's (they signed out on it); a token the user does not hold is left alone.
        /// </summary>
        /// <param name="userId">The user signing out.</param>
        /// <param name="token">The device's push token.</param>
        void RemoveDevice(Guid userId, string token);

        /// <summary>
        /// Whether a user wants to hear about a show's new episodes.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="podcastId">The podcast.</param>
        /// <returns>True when they asked to be told.</returns>
        bool IsNotifying(Guid userId, Guid podcastId);

        /// <summary>
        /// The shows a user wants to hear about, whether or not they can still see them: the caller decides that.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <returns>The podcasts' ids, each once.</returns>
        IReadOnlyList<Guid> ShowsOf(Guid userId);

        /// <summary>
        /// Sets whether a user wants to hear about a show's new episodes.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="podcastId">The podcast.</param>
        /// <param name="notify">True to be told.</param>
        void SetNotifying(Guid userId, Guid podcastId, bool notify);

        /// <summary>
        /// Sends one test notification to each of a user's devices.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>How many were sent, failed, and how many devices were dropped as no longer reachable.</returns>
        Task<PodcastPushTestResult> SendTestAsync(Guid userId, CancellationToken cancellationToken);

        /// <summary>
        /// Puts one notice on each of a user's devices, in the words of another service on this server.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="notice">The notice.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>How many were sent, failed and dropped; null when there is no such user. A disabled user is told nothing.</returns>
        /// <exception cref="ArgumentException">The notice is not one the server sends: its text, kind or data is missing or too long.</exception>
        Task<PushNoticeResult?> NotifyUserAsync(Guid userId, PushNotice notice, CancellationToken cancellationToken);

        /// <summary>
        /// Puts one of the server's own notices about the library on each of a user's devices; a tap opens the item.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="notice">The notice.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>How many were sent, failed and dropped; null when there is no such user. A disabled user is told nothing.</returns>
        Task<PushNoticeResult?> SendItemNoticeAsync(Guid userId, ItemNotice notice, CancellationToken cancellationToken);

        /// <summary>
        /// Wakes the one device that asked for a smaller copy, without showing or sounding anything (Apple's background
        /// notification), to say the copy is ready or has failed; the app then fetches it or says why.
        /// </summary>
        /// <param name="userId">The user who asked.</param>
        /// <param name="token">The asking device's push token: only a device registered to that user is woken.</param>
        /// <param name="notice">Which copy, and where it has got to.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>True when Apple took it; false when it was not sent (no such device of the user's, no key, a disabled account).</returns>
        Task<bool> SendConversionNoticeAsync(Guid userId, string token, ConversionNotice notice, CancellationToken cancellationToken);

        /// <summary>
        /// Tells every user who asked about this show, and can see it, about episodes a fetch pass brought: one notification per device for the lot.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <param name="episodes">The new episodes, as the library holds them.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task that completes when every device has been tried.</returns>
        Task AnnounceAsync(Podcast podcast, IReadOnlyList<PodcastNewEpisode> episodes, CancellationToken cancellationToken);

        /// <summary>
        /// Forgets who wanted to hear about a show: it was removed from the library, and adding it again starts with nobody told.
        /// </summary>
        /// <param name="podcastId">The podcast.</param>
        void ForgetShow(Guid podcastId);
    }
}
