#nullable disable

#pragma warning disable CA1724, CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Controller.Entities
{
    // Deliberately NOT [RequiresSourceSerialisation], unlike every other simple
    // type. That attribute means the item's whole state fits in columns and no
    // data blob is written for it — see BaseItemMapper.TypeRequiresDeserialization
    // — and a split book's list of parts does not fit in a column. Video, which
    // this mirrors, has never carried the attribute for the same reason.
    // Removing it is backwards compatible: the read path falls back to column
    // mapping when the blob is null, so rows written before this still load.
    public class AudioBook : Audio.Audio, IHasSeries, IHasLookupInfo<SongInfo>
    {
        public AudioBook()
        {
            AdditionalParts = Array.Empty<string>();
        }

        /// <summary>
        /// Gets or sets the remaining files of a book split across several, in
        /// playing order, excluding the first which is <see cref="BaseItem.Path"/>.
        /// </summary>
        /// <remarks>
        /// The audio counterpart of <c>Video.AdditionalParts</c>. Serialised into
        /// the item's data blob like every other non-column property, so this
        /// needs no schema change.
        /// </remarks>
        public string[] AdditionalParts { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a scan found the book's parts changed since its length and chapters were last laid out.
        /// </summary>
        /// <remarks>
        /// Saved with the book, not held in memory: the refresh a scan runs next is
        /// made on the book as read back from the database (the folder drops its
        /// cached children first), and an in-memory flag was lost there, leaving a
        /// book whose part came back 23 parts long (rehearsal, 2026-10-09).
        /// </remarks>
        public bool PartsChanged { get; set; }

        /// <summary>
        /// Gets a value indicating whether this book is split across several files.
        /// </summary>
        [JsonIgnore]
        public bool IsStacked => AdditionalParts.Length > 0;

        /// <summary>
        /// Gets a value indicating whether this book owns its remaining parts as items.
        /// </summary>
        /// <remarks>
        /// <see cref="Audio.Audio"/> answers false outright, because a song owns
        /// nothing. A split book does: every part after the first exists as an
        /// item of its own so that it has an id to be streamed by, and an item
        /// with an owner is filtered out of every ordinary query, which is what
        /// keeps one book showing as one row.
        /// </remarks>
        [JsonIgnore]
        protected override bool SupportsOwnedItems => IsStacked && !ParentId.IsEmpty() && IsFileProtocol;

        /// <summary>
        /// Gets a value indicating whether this book looks for extras beside it.
        /// </summary>
        /// <remarks>
        /// It does not, and saying so keeps today's behaviour: audio has never
        /// searched for extras, because <see cref="Audio.Audio"/> owns no items
        /// at all. Turning owned items on for a split book would otherwise walk
        /// its whole directory looking for trailers, once per book, in a folder
        /// that can hold 238 files.
        /// </remarks>
        [JsonIgnore]
        protected override bool SearchesContainingFolderForExtras => false;

        [JsonIgnore]
        public override bool SupportsPositionTicksResume => true;

        [JsonIgnore]
        public override bool SupportsPlayedStatus => true;

        [JsonIgnore]
        public string SeriesPresentationUniqueKey { get; set; }

        [JsonIgnore]
        public string SeriesName { get; set; }

        [JsonIgnore]
        public Guid SeriesId { get; set; }

        public string FindSeriesSortName()
        {
            return SeriesName;
        }

        public string FindSeriesName()
        {
            return SeriesName;
        }

        public string FindSeriesPresentationUniqueKey()
        {
            return SeriesPresentationUniqueKey;
        }

        public override double GetDefaultPrimaryImageAspectRatio()
        {
            return 0;
        }

        public Guid FindSeriesId()
        {
            return SeriesId;
        }

        /// <inheritdoc />
        public override List<string> GetUserDataKeys() => new List<string> { Id.ToString() };

        public override bool CanDownload()
        {
            return IsFileProtocol;
        }

        public override UnratedItem GetBlockUnratedType()
        {
            return UnratedItem.Book;
        }

        /// <summary>
        /// Gets the ids of the parts after the first.
        /// </summary>
        /// <returns>One id per entry in <see cref="AdditionalParts"/>, in playing order.</returns>
        public IEnumerable<Guid> GetAdditionalPartIds()
        {
            return AdditionalParts.Select(i => LibraryManager.GetNewItemId(i, typeof(AudioBook)));
        }

        /// <summary>
        /// Gets the parts after the first, in playing order.
        /// </summary>
        /// <param name="user">The user to apply parental restrictions for, or <c>null</c> to skip restriction checks.</param>
        /// <returns>The parts that currently exist as items.</returns>
        /// <remarks>
        /// Ordered by <see cref="AdditionalParts"/> rather than by sort name,
        /// which is the whole point of <c>AudioBookPartOrder</c>: part 10 sorts
        /// before part 2 by name.
        /// </remarks>
        public IReadOnlyList<AudioBook> GetAdditionalParts(User user = null)
        {
            return GetAdditionalPartIds()
                .Select(i => LibraryManager.GetItemById<AudioBook>(i))
                .Where(i => i is not null && (user is null || i.IsVisible(user)))
                .ToArray();
        }

        /// <inheritdoc />
        public override IEnumerable<FileSystemMetadata> GetDeletePaths()
        {
            if (!IsStacked)
            {
                return base.GetDeletePaths();
            }

            // The item is all of these files. Deleting only the first would leave
            // the rest to regroup into a new book on the next scan. The folder is
            // deliberately not deleted with them: a book is not always alone in
            // one, and part of this library is a single flat directory.
            return base.GetDeletePaths()
                .Concat(AdditionalParts.Select(i => new FileSystemMetadata
                {
                    FullName = i,
                    IsDirectory = false
                }));
        }

        /// <inheritdoc />
        /// <remarks>Once after a scan found the book's parts changed: that refresh reads the whole book again, and saves the book with the mark cleared.</remarks>
        public override bool RequiresRefresh()
        {
            if (PartsChanged)
            {
                PartsChanged = false;
                return true;
            }

            return base.RequiresRefresh();
        }

        /// <inheritdoc />
        internal override ItemUpdateType UpdateFromResolvedItem(BaseItem newItem)
        {
            var updateType = base.UpdateFromResolvedItem(newItem);

            if (newItem is AudioBook newBook
                && !AdditionalParts.SequenceEqual(newBook.AdditionalParts, StringComparer.Ordinal))
            {
                AdditionalParts = newBook.AdditionalParts;
                updateType |= ItemUpdateType.MetadataImport;

                // The refresh a scan runs next is not a full one, and part one's
                // file is unchanged, so the probe would not run: the book kept
                // the old parts' length and chapter timeline until somebody
                // refreshed it by hand (a part that arrived, 2026-10-09).
                PartsChanged = true;
            }

            return updateType;
        }

        /// <inheritdoc />
        protected override async Task<bool> RefreshedOwnedItems(MetadataRefreshOptions options, IReadOnlyList<FileSystemMetadata> fileSystemChildren, CancellationToken cancellationToken)
        {
            var hasChanges = await base.RefreshedOwnedItems(options, fileSystemChildren, cancellationToken).ConfigureAwait(false);

            // Sequentially, unlike Video, which refreshes its two or three parts
            // at once. A book here runs to 238 files and each refresh is an
            // ffprobe.
            var present = new List<string>(AdditionalParts.Length);
            foreach (var path in AdditionalParts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await RefreshPart(options, path, cancellationToken).ConfigureAwait(false))
                {
                    present.Add(path);
                }
            }

            // A part whose file has gone is no part of the book any more, and the
            // probe that follows lays the book out from this list. Left in it,
            // the part was probed as a file and the whole probe failed, keeping
            // the old length and chapters until a scan rewrote the list
            // (Nightmare Realm Summoner, 2026-10-09: two parts moved out, the
            // refresh removed their items and then failed on the first of them).
            if (present.Count != AdditionalParts.Length)
            {
                AdditionalParts = present.ToArray();
                hasChanges = true;
            }

            return hasChanges;
        }

        /// <summary>
        /// Makes sure one part exists as an item this book owns, and refreshes it.
        /// </summary>
        /// <returns><c>false</c> when the part's file is gone (and its item with it); <c>true</c> otherwise.</returns>
        private async Task<bool> RefreshPart(MetadataRefreshOptions options, string path, CancellationToken cancellationToken)
        {
            var newOptions = new MetadataRefreshOptions(options)
            {
                SearchResult = null
            };

            var id = LibraryManager.GetNewItemId(path, typeof(AudioBook));

            if (!FileSystem.FileExists(path))
            {
                if (LibraryManager.GetItemById(id) is AudioBook orphan && orphan.OwnerId.Equals(Id))
                {
                    Logger.LogInformation("Part of {Book} no longer exists, removing {Path}", Name, path);
                    LibraryManager.DeleteItem(orphan, new DeleteOptions { DeleteFileLocation = false });
                }

                return false;
            }

            if (LibraryManager.GetItemById(id) is not AudioBook part)
            {
                // Built rather than resolved: the resolver's whole job for these
                // files is to group them into this book, so asking it to resolve
                // one on its own is asking the wrong question.
                part = new AudioBook
                {
                    Id = id,
                    Path = path,
                    Name = System.IO.Path.GetFileNameWithoutExtension(path),
                    OwnerId = Id,
                    IsInMixedFolder = IsInMixedFolder
                };

                LibraryManager.CreateItem(part, GetParent() as Folder);
                newOptions.ForceSave = true;
            }

            if (part.OwnerId.IsEmpty())
            {
                part.OwnerId = Id;
            }

            await RefreshMetadataForOwnedItem(part, false, newOptions, cancellationToken).ConfigureAwait(false);
            return true;
        }
    }
}
