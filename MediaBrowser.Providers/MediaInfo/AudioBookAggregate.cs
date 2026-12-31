#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.MediaInfo
{
    /// <summary>
    /// Works out what a book split across several files runs for, and where its
    /// chapters fall on one timeline.
    /// </summary>
    /// <remarks>
    /// Kept apart from <see cref="AudioFileProber"/> deliberately: that file is
    /// actively changing upstream, so the whole of this lives here and its call
    /// site there is one line.
    ///
    /// A part with no chapters of its own still becomes one chapter, because a
    /// book of 238 files whose parts carry no chapter data is otherwise a single
    /// undifferentiated timeline with nothing to navigate by.
    /// </remarks>
    public static class AudioBookAggregate
    {
        /// <summary>
        /// Sums the runtime of every part and lays their chapters end to end.
        /// </summary>
        /// <param name="audioBook">The book, whose <see cref="BaseItem.Path"/> is part one.</param>
        /// <param name="firstPart">Already-probed media info for part one.</param>
        /// <param name="libraryManager">Used to find the items the parts were refreshed into.</param>
        /// <param name="chapterManager">Used to read the chapters those parts were probed for.</param>
        /// <param name="mediaEncoder">Used to probe a part that has no item to read from.</param>
        /// <param name="logger">Used to say when a part's length could not be read.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The chapters of the whole book, in order.</returns>
        public static async Task<IReadOnlyList<ChapterInfo>> AggregateAsync(
            AudioBook audioBook,
            Model.MediaInfo.MediaInfo firstPart,
            ILibraryManager libraryManager,
            IChapterManager chapterManager,
            IMediaEncoder mediaEncoder,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(audioBook);
            ArgumentNullException.ThrowIfNull(firstPart);
            ArgumentNullException.ThrowIfNull(libraryManager);
            ArgumentNullException.ThrowIfNull(chapterManager);
            ArgumentNullException.ThrowIfNull(mediaEncoder);
            ArgumentNullException.ThrowIfNull(logger);

            var chapters = new List<ChapterInfo>();
            var offset = 0L;
            var unreadableParts = false;

            AppendPart(chapters, firstPart.Chapters, audioBook.Path, offset);
            if (firstPart.RunTimeTicks is > 0)
            {
                offset += firstPart.RunTimeTicks.Value;
            }
            else
            {
                logger.LogWarning(
                    "No runtime for the first part of {Book}; not restating its length",
                    audioBook.Name);
                unreadableParts = true;
            }

            foreach (var (id, path) in audioBook.GetAdditionalPartIds().Zip(audioBook.AdditionalParts))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Every part was refreshed as an item of its own immediately
                // before this runs, so its length and chapters are already
                // known. Reading them back rather than probing again is what
                // keeps a 238-part book from being ffprobed twice per scan.
                var part = libraryManager.GetItemById<AudioBook>(id);
                if (part is not null && !string.IsNullOrWhiteSpace(part.Album)
                    && !string.IsNullOrWhiteSpace(audioBook.Album)
                    && !string.Equals(part.Album.Trim(), audioBook.Album.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogWarning("Book {Book} includes part {Path} tagged as a different title: {Album}", audioBook.Name, path, part.Album);
                }

                if (part?.RunTimeTicks > 0)
                {
                    AppendPart(chapters, chapterManager.GetChapters(part.Id), path, offset);
                    offset += part.RunTimeTicks.Value;
                    continue;
                }

                var info = await mediaEncoder.GetMediaInfo(
                    new MediaInfoRequest
                    {
                        MediaType = DlnaProfileType.Audio,
                        ExtractChapters = true,
                        MediaSource = new MediaSourceInfo { Path = path, Protocol = MediaProtocol.File }
                    },
                    cancellationToken).ConfigureAwait(false);

                AppendPart(chapters, info.Chapters, path, offset);

                // A part whose length could not be read contributes nothing to
                // the running offset. Guessing one would shift every later
                // chapter and the resume point with them -- but so does
                // pretending the book is the sum of the parts that did read.
                // A short RunTimeTicks makes UserDataManager mark the book
                // played before it ends and leaves the client's timeline
                // finishing before the audio does, both silently. Better to
                // leave the total alone and say so.
                if (info.RunTimeTicks is null or <= 0)
                {
                    logger.LogWarning(
                        "No runtime for {Path}; leaving {Book} at its previous length rather than shortening it",
                        path,
                        audioBook.Name);
                    unreadableParts = true;
                    continue;
                }

                offset += info.RunTimeTicks.Value;
            }

            if (unreadableParts)
            {
                // Empty, not the partial list. The caller saves whatever comes
                // back, and a timeline missing one part's length puts every
                // chapter after it at a time the audio never reaches -- part
                // three lands on top of part two. Saying nothing leaves the
                // chapters already stored where they are, which is the same
                // reasoning as leaving the total alone.
                return Array.Empty<ChapterInfo>();
            }

            audioBook.RunTimeTicks = offset;
            return chapters;
        }

        private static void AppendPart(
            List<ChapterInfo> chapters,
            IReadOnlyList<ChapterInfo> partChapters,
            string partPath,
            long offset)
        {
            if (partChapters is { Count: > 0 })
            {
                foreach (var chapter in partChapters)
                {
                    chapters.Add(new ChapterInfo
                    {
                        Name = chapter.Name,
                        StartPositionTicks = offset + chapter.StartPositionTicks
                    });
                }

                return;
            }

            chapters.Add(new ChapterInfo
            {
                Name = System.IO.Path.GetFileNameWithoutExtension(partPath),
                StartPositionTicks = offset
            });
        }
    }
}
