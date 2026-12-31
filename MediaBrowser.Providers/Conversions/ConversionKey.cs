using System;
using MediaBrowser.Model.Conversions;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// What makes two requests the same smaller copy: the item, its version, the profile, and the version's file as it
    /// is on disk now (its size and modified time), so a file that was replaced (a describing service's rewrite, an
    /// upgrade) is made again rather than served from the copy of the old one.
    /// </summary>
    /// <param name="ItemId">The film or episode.</param>
    /// <param name="MediaSourceId">The version, lower case.</param>
    /// <param name="Profile">How small.</param>
    /// <param name="SourceSize">The version's file size in bytes.</param>
    /// <param name="SourceModified">The version's file's last write time, UTC.</param>
    public readonly record struct ConversionKey(Guid ItemId, string MediaSourceId, ConversionProfile Profile, long SourceSize, DateTime SourceModified)
    {
        /// <summary>
        /// The key of a copy.
        /// </summary>
        /// <param name="record">The copy.</param>
        /// <returns>Its key.</returns>
        public static ConversionKey Of(ConversionRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);

            return Make(record.ItemId, record.MediaSourceId, record.Profile, record.SourceSize, record.SourceModified);
        }

        /// <summary>
        /// A key, with the version id in the one case and the time in UTC, so ids written differently are the same copy.
        /// </summary>
        /// <param name="itemId">The film or episode.</param>
        /// <param name="mediaSourceId">The version.</param>
        /// <param name="profile">How small.</param>
        /// <param name="sourceSize">The file size.</param>
        /// <param name="sourceModified">The file's last write time.</param>
        /// <returns>The key.</returns>
        public static ConversionKey Make(Guid itemId, string mediaSourceId, ConversionProfile profile, long sourceSize, DateTime sourceModified)
        {
            var source = (mediaSourceId ?? string.Empty).Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
            var modified = sourceModified.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(sourceModified, DateTimeKind.Utc) : sourceModified.ToUniversalTime();
            return new ConversionKey(itemId, source, profile, sourceSize, modified);
        }
    }
}
