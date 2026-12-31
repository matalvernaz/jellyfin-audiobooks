#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Audio;
using Emby.Naming.AudioBook;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.IO;

namespace Emby.Server.Implementations.Library.Resolvers.Audio
{
    /// <summary>
    /// Class AudioResolver.
    /// </summary>
    public class AudioResolver : ItemResolver<MediaBrowser.Controller.Entities.Audio.Audio>, IMultiItemResolver
    {
        private readonly NamingOptions _namingOptions;

        public AudioResolver(NamingOptions namingOptions)
        {
            _namingOptions = namingOptions;
        }

        /// <summary>
        /// Gets the priority.
        /// </summary>
        /// <value>The priority.</value>
        public override ResolverPriority Priority => ResolverPriority.Fifth;

        public MultiItemResolverResult ResolveMultiple(
            Folder parent,
            List<FileSystemMetadata> files,
            CollectionType? collectionType,
            IDirectoryService directoryService)
        {
            var result = ResolveMultipleInternal(parent, files, collectionType);

            if (result is not null)
            {
                foreach (var item in result.Items)
                {
                    SetInitialItemValues((MediaBrowser.Controller.Entities.Audio.Audio)item, null);
                }
            }

            return result;
        }

        private MultiItemResolverResult ResolveMultipleInternal(
            Folder parent,
            List<FileSystemMetadata> files,
            CollectionType? collectionType)
        {
            if (collectionType == CollectionType.books)
            {
                return ResolveMultipleAudio(parent, files, true);
            }

            return null;
        }

        /// <summary>
        /// Resolves the specified args.
        /// </summary>
        /// <param name="args">The args.</param>
        /// <returns>Entities.Audio.Audio.</returns>
        protected override MediaBrowser.Controller.Entities.Audio.Audio Resolve(ItemResolveArgs args)
        {
            // Return audio if the path is a file and has a matching extension

            var collectionType = args.GetCollectionType();

            var isBooksCollectionType = collectionType == CollectionType.books;

            if (args.IsDirectory)
            {
                if (!isBooksCollectionType)
                {
                    return null;
                }

                return FindAudioBook(args, false);
            }

            if (AudioFileParser.IsAudioFile(args.Path, _namingOptions))
            {
                var extension = Path.GetExtension(args.Path.AsSpan());

                if (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase))
                {
                    // if audio file exists of same name, return null
                    return null;
                }

                var isMixedCollectionType = collectionType is null;

                // For conflicting extensions, give priority to videos
                if (isMixedCollectionType && VideoResolver.IsVideoFile(args.Path, _namingOptions))
                {
                    return null;
                }

                MediaBrowser.Controller.Entities.Audio.Audio item = null;

                var isMusicCollectionType = collectionType == CollectionType.music;
                var isPodcastsCollectionType = collectionType == CollectionType.podcasts;

                // Use regular audio type for mixed libraries, owned items and music
                if (isMixedCollectionType ||
                    args.Parent is null ||
                    isMusicCollectionType)
                {
                    item = new MediaBrowser.Controller.Entities.Audio.Audio();
                }
                else if (isBooksCollectionType)
                {
                    item = new AudioBook();
                }
                else if (isPodcastsCollectionType)
                {
                    // Every audio file anywhere under a podcasts library is an
                    // episode, however deep the podcast files it: a season
                    // folder or an "Album 03" folder is still that podcast.
                    // Without this arm the file fell through with a null item
                    // and vanished from the library without a log line.
                    item = new MediaBrowser.Controller.Entities.Audio.PodcastEpisode();
                }

                if (item is not null)
                {
                    item.IsShortcut = extension.Equals(".strm", StringComparison.OrdinalIgnoreCase);

                    item.IsInMixedFolder = true;
                }

                return item;
            }

            return null;
        }

        private AudioBook FindAudioBook(ItemResolveArgs args, bool parseName)
        {
            // TODO: Allow GetMultiDiscMovie in here
            var result = ResolveMultipleAudio(args.Parent, args.GetActualFileSystemChildren(), parseName);

            if (result is null || result.Items.Count != 1 || result.Items[0] is not AudioBook item)
            {
                return null;
            }

            // If we were supporting this we'd be checking filesFromOtherItems
            item.IsInMixedFolder = false;
            item.Name = Path.GetFileName(item.ContainingFolderPath);
            return item;
        }

        private MultiItemResolverResult ResolveMultipleAudio(Folder parent, IEnumerable<FileSystemMetadata> fileSystemEntries, bool parseName)
        {
            var files = new List<FileSystemMetadata>();
            var leftOver = new List<FileSystemMetadata>();

            // Loop through each child file/folder and see if we find a video
            foreach (var child in fileSystemEntries)
            {
                if (child.IsDirectory)
                {
                    leftOver.Add(child);
                }
                else if (Path.GetExtension(child.Name.AsSpan()).Equals(".cue", StringComparison.OrdinalIgnoreCase))
                {
                    // A cue sheet names a rip's track layout; it is not audio.
                    // NamingOptions lists .cue as an audio extension, and the
                    // single-file Resolve path above already drops it — but this
                    // path fed it to the list resolver, where a cue named
                    // differently from its recording became a zero-length
                    // phantom book beside the real one.
                    leftOver.Add(child);
                }
                else
                {
                    files.Add(child);
                }
            }

            var resolver = new AudioBookListResolver(_namingOptions);
            var resolverResult = resolver.Resolve(files).ToList();

            var result = new MultiItemResolverResult
            {
                ExtraFiles = leftOver,
                Items = new List<BaseItem>()
            };

            var isInMixedFolder = resolverResult.Count > 1 || (parent is not null && parent.IsTopParent);

            foreach (var resolvedItem in resolverResult)
            {
                // A book split across files is one book. Upstream discards these
                // groups because jellyfin-web cannot build a play queue from its
                // book list view; that constraint does not apply here.
                if (resolvedItem.Files.Count == 0 && resolvedItem.Extras.Count == 0 && resolvedItem.AlternateVersions.Count == 0)
                {
                    continue;
                }

                IReadOnlyList<AudioBookFileInfo> orderedFiles;
                if (resolvedItem.Extras.Count > 0 || resolvedItem.AlternateVersions.Count > 0)
                {
                    // The naming layer files what it cannot number as an extra
                    // or an alternate version of the one file it keeps. In a
                    // books library that reading is almost always wrong: "Good
                    // Omens - 01 - 10" through "- 10 - 10" carry no part number
                    // it recognises, and "WINDSWEPT01P01" through "P07" all
                    // read as part 1 because of the "pt" inside "SWEPT". Either
                    // way the folder is one book and every file is a part of it.
                    // Files that share a name and differ only by container are
                    // real alternates and are left alone, as is any folder whose
                    // names do not agree on a shape. The parsed numbers are the
                    // very thing that went wrong here, so the name decides the order.
                    var everyFile = resolvedItem.Files
                        .Concat(resolvedItem.AlternateVersions)
                        .Concat(resolvedItem.Extras)
                        .ToList();
                    if (everyFile.Count < 2
                        || !AudioBookGrouping.HaveDistinctNames(everyFile)
                        || !AudioBookGrouping.IsOneBook(everyFile))
                    {
                        continue;
                    }

                    orderedFiles = AudioBookGrouping.OrderByName(everyFile);
                }
                else
                {
                    orderedFiles = AudioBookPartOrder.Sort(resolvedItem.Files);
                }

                // A folder of numbered files is not always one book — a series
                // lives in one too, and grouping that hides every volume but the
                // first. When the evidence does not say one book, each file is
                // its own, which is what this resolver did before.
                if (!AudioBookGrouping.IsOneBook(orderedFiles))
                {
                    foreach (var file in orderedFiles)
                    {
                        result.Items.Add(new AudioBook
                        {
                            Path = file.Path,
                            IsInMixedFolder = isInMixedFolder,
                            ProductionYear = resolvedItem.Year,
                            Name = Path.GetFileNameWithoutExtension(file.Path)
                        });
                    }

                    continue;
                }

                var firstMedia = orderedFiles[0];

                var libraryItem = new AudioBook
                {
                    Path = firstMedia.Path,
                    IsInMixedFolder = isInMixedFolder,
                    ProductionYear = resolvedItem.Year,
                    Name = parseName ?
                        resolvedItem.Name :
                        Path.GetFileNameWithoutExtension(firstMedia.Path),
                    AdditionalParts = orderedFiles.Skip(1).Select(i => i.Path).ToArray()
                };

                result.Items.Add(libraryItem);
            }

            result.ExtraFiles.AddRange(files.Where(i => !ContainsFile(resolverResult, i)));

            return result;
        }

        private static bool ContainsFile(IEnumerable<AudioBookInfo> result, FileSystemMetadata file)
        {
            return result.Any(i => ContainsFile(i, file));
        }

        private static bool ContainsFile(AudioBookInfo result, FileSystemMetadata file)
        {
            return result.Files.Any(i => ContainsFile(i, file)) ||
                result.AlternateVersions.Any(i => ContainsFile(i, file)) ||
                result.Extras.Any(i => ContainsFile(i, file));
        }

        private static bool ContainsFile(AudioBookFileInfo result, FileSystemMetadata file)
        {
            return string.Equals(result.Path, file.FullName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
