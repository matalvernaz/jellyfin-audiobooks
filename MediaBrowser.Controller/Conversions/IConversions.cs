using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Conversions;

namespace MediaBrowser.Controller.Conversions
{
    /// <summary>
    /// Smaller copies of films and episodes, made by the server as real files for EchoFin to download, while streaming
    /// stays at full quality.
    /// </summary>
    /// <remarks>
    /// A copy is per item, version and profile, and the version's file size and modified time, so a replaced file is
    /// made again. It is shared by everyone who asks for it, each holding it until their phone has it. Whether the person
    /// may download the item is the caller's to check, at every request: a held copy is only ever answered to someone
    /// who can still see and download its item.
    /// </remarks>
    public interface IConversions
    {
        /// <summary>
        /// The sizes of copy this server makes; null when it makes none (no folder set, the folder inside a library, or no
        /// hardware encoder), so an app offers none.
        /// </summary>
        /// <returns>The profiles, or null.</returns>
        IReadOnlyList<ConversionProfileInfo>? Profiles();

        /// <summary>
        /// Asks for a copy of one version of a film or episode, or joins the one already made or being made, and holds it
        /// for the user.
        /// </summary>
        /// <param name="user">The user asking, whose access the caller has checked.</param>
        /// <param name="item">The film or episode.</param>
        /// <param name="mediaSourceId">The version.</param>
        /// <param name="profile">How small.</param>
        /// <param name="pushToken">The asking device's push token, to be woken when it is ready, or null.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The copy as the user sees it; Failed with the reason when there is no room for it.</returns>
        /// <exception cref="ArgumentException">The version is not one of the item's, or not a file on the server.</exception>
        /// <exception cref="InvalidOperationException">The server makes no copies.</exception>
        Task<ConversionInfo> RequestAsync(User user, Video item, string mediaSourceId, ConversionProfile profile, string? pushToken, CancellationToken cancellationToken);

        /// <summary>
        /// A copy the user holds.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="conversionId">The copy.</param>
        /// <returns>The copy, or null when the user holds none with that id.</returns>
        ConversionInfo? Get(Guid userId, Guid conversionId);

        /// <summary>
        /// The finished file of a copy the user holds.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="conversionId">The copy.</param>
        /// <returns>The file, or null when the user holds no such copy or it is not ready.</returns>
        ConversionFile? GetFile(Guid userId, Guid conversionId);

        /// <summary>
        /// Records that the user's phone has fetched all of a copy, which starts its keeping time.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="conversionId">The copy.</param>
        void MarkFetched(Guid userId, Guid conversionId);

        /// <summary>
        /// Lets go of the user's hold on a copy: their phone has it, or no longer wants it. A copy nobody holds any more
        /// goes at once; one somebody else still holds stays for them.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="conversionId">The copy.</param>
        /// <returns>True when the user held it.</returns>
        bool Release(Guid userId, Guid conversionId);
    }
}
