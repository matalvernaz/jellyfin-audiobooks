using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ATL;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Extensions;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging;
using static Jellyfin.Extensions.StringExtensions;

namespace MediaBrowser.Providers.MediaInfo
{
    /// <summary>
    /// Probes audio files for metadata.
    /// </summary>
    public class AudioFileProber
    {
        /// <summary>
        /// The earliest year a tag's date or year is believed; below it the tag is an editor's empty value.
        /// </summary>
        private const int EarliestPlausibleTagYear = 1000;

        private const char InternalValueSeparator = '\u001F';

        /// <summary>
        /// The fewest words an untimed lyrics tag can hold and still be a transcript rather than notes.
        /// </summary>
        /// <remarks>
        /// Four hundred words is under three minutes of speech. The longest show
        /// notes found on this server ran to about 250; the shortest transcript
        /// of a real episode would be several thousand.
        /// </remarks>
        private const int FewestTranscriptWords = 400;

        private readonly IMediaEncoder _mediaEncoder;
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger<AudioFileProber> _logger;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly LyricResolver _lyricResolver;
        private readonly ILyricManager _lyricManager;
        private readonly IMediaStreamRepository _mediaStreamRepository;
        private readonly IChapterManager _chapterManager;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudioFileProber"/> class.
        /// </summary>
        /// <param name="logger">Instance of the <see cref="ILogger"/> interface.</param>
        /// <param name="mediaSourceManager">Instance of the <see cref="IMediaSourceManager"/> interface.</param>
        /// <param name="mediaEncoder">Instance of the <see cref="IMediaEncoder"/> interface.</param>
        /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
        /// <param name="lyricResolver">Instance of the <see cref="LyricResolver"/> interface.</param>
        /// <param name="lyricManager">Instance of the <see cref="ILyricManager"/> interface.</param>
        /// <param name="mediaStreamRepository">Instance of the <see cref="IMediaStreamRepository"/>.</param>
        /// <param name="chapterManager">Instance of the <see cref="IChapterManager"/> interface.</param>
        public AudioFileProber(
            ILogger<AudioFileProber> logger,
            IMediaSourceManager mediaSourceManager,
            IMediaEncoder mediaEncoder,
            ILibraryManager libraryManager,
            LyricResolver lyricResolver,
            ILyricManager lyricManager,
            IMediaStreamRepository mediaStreamRepository,
            IChapterManager chapterManager)
        {
            _mediaEncoder = mediaEncoder;
            _libraryManager = libraryManager;
            _logger = logger;
            _mediaSourceManager = mediaSourceManager;
            _lyricResolver = lyricResolver;
            _lyricManager = lyricManager;
            _mediaStreamRepository = mediaStreamRepository;
            _chapterManager = chapterManager;
            ATL.Settings.DisplayValueSeparator = InternalValueSeparator;
            ATL.Settings.UseFileNameWhenNoTitle = false;
            ATL.Settings.ID3v2_separatev2v3Values = false;
        }

        /// <summary>
        /// Probes the specified item for metadata.
        /// </summary>
        /// <param name="item">The item to probe.</param>
        /// <param name="options">The <see cref="MetadataRefreshOptions"/>.</param>
        /// <param name="cancellationToken">The <see cref="CancellationToken"/>.</param>
        /// <typeparam name="T">The type of item to resolve.</typeparam>
        /// <returns>A <see cref="Task"/> probing the item for metadata.</returns>
        public async Task<ItemUpdateType> Probe<T>(
            T item,
            MetadataRefreshOptions options,
            CancellationToken cancellationToken)
            where T : Audio
        {
            var path = item.Path;
            var protocol = item.PathProtocol ?? MediaProtocol.File;

            if (!item.IsShortcut || options.EnableRemoteContentProbe)
            {
                if (item.IsShortcut)
                {
                    path = item.ShortcutPath;
                    protocol = _mediaSourceManager.GetPathProtocol(path);
                }

                var result = await _mediaEncoder.GetMediaInfo(
                    new MediaInfoRequest
                    {
                        MediaType = DlnaProfileType.Audio,
                        ExtractChapters = item is AudioBook,
                        MediaSource = new MediaSourceInfo
                        {
                            Path = path,
                            Protocol = protocol
                        }
                    },
                    cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                await FetchAsync(item, result, options, cancellationToken).ConfigureAwait(false);
            }

            return ItemUpdateType.MetadataImport;
        }

        /// <summary>
        /// Fetches the specified audio.
        /// </summary>
        /// <param name="audio">The <see cref="Audio"/>.</param>
        /// <param name="mediaInfo">The <see cref="Model.MediaInfo.MediaInfo"/>.</param>
        /// <param name="options">The <see cref="MetadataRefreshOptions"/>.</param>
        /// <param name="cancellationToken">The <see cref="CancellationToken"/>.</param>
        /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        private async Task FetchAsync(
            Audio audio,
            Model.MediaInfo.MediaInfo mediaInfo,
            MetadataRefreshOptions options,
            CancellationToken cancellationToken)
        {
            audio.Container = mediaInfo.Container;
            audio.TotalBitrate = mediaInfo.Bitrate;

            // A stacked book's length is the sum of its parts, and
            // AudioBookAggregate below is what computes it. Writing part one's
            // length here and correcting it there only works when the
            // correction comes: a part that will not probe makes the aggregate
            // decline to restate a total it cannot compute, and part one's
            // length was then left standing as the whole book's. Thirty minutes
            // became ten, and UserDataManager marks a book played against it.
            if (audio is not AudioBook { IsStacked: true })
            {
                audio.RunTimeTicks = mediaInfo.RunTimeTicks;
            }

            // Add external lyrics first to prevent the lrc file get overwritten on first scan
            var mediaStreams = new List<MediaStream>(mediaInfo.MediaStreams);
            AddExternalLyrics(audio, mediaStreams, options);
            var tryExtractEmbeddedLyrics = mediaStreams.All(s => s.Type != MediaStreamType.Lyric);

            if (!audio.IsLocked)
            {
                await FetchDataFromTags(audio, mediaInfo, options, tryExtractEmbeddedLyrics).ConfigureAwait(false);
                if (tryExtractEmbeddedLyrics)
                {
                    AddExternalLyrics(audio, mediaStreams, options);
                }
            }

            audio.HasLyrics = mediaStreams.Any(s => s.Type == MediaStreamType.Lyric);

            _mediaStreamRepository.SaveMediaStreams(audio.Id, mediaStreams, cancellationToken);

            if (audio is AudioBook { IsStacked: true } stackedBook)
            {
                // Sets RunTimeTicks to the whole book rather than part one, and
                // lays every part's chapters onto one timeline.
                var chapters = await AudioBookAggregate
                    .AggregateAsync(stackedBook, mediaInfo, _libraryManager, _chapterManager, _mediaEncoder, _logger, cancellationToken)
                    .ConfigureAwait(false);
                if (chapters.Count > 0 && (!audio.IsLocked || _chapterManager.GetChapters(audio.Id).Count == 0))
                {
                    _chapterManager.SaveChapters(audio, chapters);
                }
            }
            else if (audio is AudioBook && mediaInfo.Chapters is { Length: > 0 }
                && (!audio.IsLocked || _chapterManager.GetChapters(audio.Id).Count == 0))
            {
                _chapterManager.SaveChapters(audio, mediaInfo.Chapters);
            }
        }

        /// <summary>
        /// Fetches data from the tags.
        /// </summary>
        /// <param name="audio">The <see cref="Audio"/>.</param>
        /// <param name="mediaInfo">The <see cref="Model.MediaInfo.MediaInfo"/>.</param>
        /// <param name="options">The <see cref="MetadataRefreshOptions"/>.</param>
        /// <param name="tryExtractEmbeddedLyrics">Whether to extract embedded lyrics to lrc file. </param>
        private async Task FetchDataFromTags(Audio audio, Model.MediaInfo.MediaInfo mediaInfo, MetadataRefreshOptions options, bool tryExtractEmbeddedLyrics)
        {
            var libraryOptions = _libraryManager.GetLibraryOptions(audio);
            Track track = new Track(audio.Path);

            if (track.MetadataFormats
                .All(mf => string.Equals(mf.ShortName, "ID3v1", StringComparison.OrdinalIgnoreCase)))
            {
                _logger.LogWarning("File {File} only has ID3v1 tags, some fields may be truncated", audio.Path);
            }

            // We should never use the property setter of the ATL.Track class.
            // That setter is meant for its own tag parser and external editor usage and will have unwanted side effects
            // For example, setting the Year property will also set the Date property, which is not what we want here.
            // To properly handle fallback values, we make a clone of those fields when valid.
            var trackTitle = (string.IsNullOrEmpty(track.Title) ? mediaInfo.Name : track.Title)?.Trim();
            var trackAlbum = (string.IsNullOrEmpty(track.Album) ? mediaInfo.Album : track.Album)?.Trim();
            var trackYear = track.Year is null or 0 ? mediaInfo.ProductionYear ?? mediaInfo.ContainerCreationDate?.Year : track.Year;
            var trackTrackNumber = track.TrackNumber is null or 0 ? mediaInfo.IndexNumber : track.TrackNumber;
            var trackDiscNumber = track.DiscNumber is null or 0 ? mediaInfo.ParentIndexNumber : track.DiscNumber;

            // Some users may use a misbehaved tag editor that writes a null character in the tag when not allowed by the standard.
            trackTitle = GetSanitizedStringTag(trackTitle, audio.Path);
            trackAlbum = GetSanitizedStringTag(trackAlbum, audio.Path);
            var trackAlbumArtist = GetSanitizedStringTag(track.AlbumArtist, audio.Path);
            var trackArist = GetSanitizedStringTag(track.Artist, audio.Path);
            var trackComposer = GetSanitizedStringTag(track.Composer, audio.Path);
            var trackGenre = GetSanitizedStringTag(track.Genre, audio.Path);

            if (audio.SupportsPeople && !audio.LockedFields.Contains(MetadataField.Cast))
            {
                var people = new List<PersonInfo>();
                string[]? albumArtists = null;
                if (libraryOptions.PreferNonstandardArtistsTag)
                {
                    TryGetSanitizedAdditionalFields(track, "ALBUMARTISTS", out var albumArtistsTagString);
                    if (albumArtistsTagString is not null)
                    {
                        albumArtists = albumArtistsTagString.Split(InternalValueSeparator);
                    }
                }

                if (albumArtists is null || albumArtists.Length == 0)
                {
                    albumArtists = string.IsNullOrEmpty(trackAlbumArtist) ? [] : trackAlbumArtist.Split(InternalValueSeparator);
                }

                if (libraryOptions.UseCustomTagDelimiters)
                {
                    albumArtists = albumArtists.SelectMany(a => SplitWithCustomDelimiter(a, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist)).ToArray();
                }

                string[]? performers = null;
                if (libraryOptions.PreferNonstandardArtistsTag)
                {
                    TryGetSanitizedAdditionalFields(track, "ARTISTS", out var artistsTagString);
                    if (artistsTagString is not null)
                    {
                        performers = artistsTagString.Split(InternalValueSeparator);
                    }
                }

                if (performers is null || performers.Length == 0)
                {
                    performers = string.IsNullOrEmpty(trackArist) ? [] : trackArist.Split(InternalValueSeparator);
                }

                if (libraryOptions.UseCustomTagDelimiters)
                {
                    performers = performers.SelectMany(p => SplitWithCustomDelimiter(p, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist)).ToArray();
                }

                string[] composers = string.IsNullOrEmpty(trackComposer) ? [] : trackComposer.Split(InternalValueSeparator);

                if (libraryOptions.UseCustomTagDelimiters)
                {
                    composers = composers.SelectMany(c => SplitWithCustomDelimiter(c, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist)).ToArray();
                }

                var isAudioBook = audio is AudioBook;

                if (isAudioBook)
                {
                    // For audiobooks: AlbumArtists/Performers = Author, NARRATOR tag = Narrator,
                    // ILLUSTRATOR tag = Illustrator, Composer = fallback Narrator, other performers = Cast.
                    // If album_artist is missing, fall back to artist/performers for the author role.
                    var authorSource = albumArtists.Length > 0 ? albumArtists : performers;
                    var authorNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    // One tag value can pack several people; see SplitNames.
                    foreach (var author in authorSource.SelectMany(AudioBookTagParser.SplitNames))
                    {
                        if (!string.IsNullOrWhiteSpace(author))
                        {
                            authorNames.Add(author.Trim());
                            PeopleHelper.AddPerson(people, new PersonInfo
                            {
                                Name = author.Trim(),
                                Type = PersonKind.Author
                            });
                        }
                    }

                    TryGetFirstSanitizedAdditionalField(
                        track, out var narratorTag, "NARRATOR", "READER");
                    string[] narratorNames = !string.IsNullOrWhiteSpace(narratorTag)
                        ? narratorTag.Split(InternalValueSeparator)
                        : string.IsNullOrWhiteSpace(trackComposer)
                            ? []
                            : trackComposer.Split(InternalValueSeparator);
                    if (libraryOptions.UseCustomTagDelimiters)
                    {
                        narratorNames = narratorNames
                            .SelectMany(n => SplitWithCustomDelimiter(
                                n,
                                libraryOptions.GetCustomTagDelimiters(),
                                libraryOptions.DelimiterWhitelist))
                            .ToArray();
                    }

                    foreach (var narrator in narratorNames.SelectMany(AudioBookTagParser.SplitNames).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(narrator))
                        {
                            PeopleHelper.AddPerson(people, new PersonInfo
                            {
                                Name = narrator,
                                Type = PersonKind.Narrator
                            });
                        }
                    }

                    TryGetFirstSanitizedAdditionalField(
                        track, out var illustratorTag, "ILLUSTRATOR");
                    var illustratorNames = string.IsNullOrWhiteSpace(illustratorTag)
                        ? []
                        : illustratorTag.Split(InternalValueSeparator);
                    if (libraryOptions.UseCustomTagDelimiters)
                    {
                        illustratorNames = illustratorNames
                            .SelectMany(i => SplitWithCustomDelimiter(
                                i,
                                libraryOptions.GetCustomTagDelimiters(),
                                libraryOptions.DelimiterWhitelist))
                            .ToArray();
                    }

                    foreach (var illustrator in illustratorNames.Trimmed().Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(illustrator))
                        {
                            PeopleHelper.AddPerson(people, new PersonInfo
                            {
                                Name = illustrator,
                                Type = PersonKind.Illustrator
                            });
                        }
                    }

                    // Any performers not already listed as authors get added as cast.
                    // Split the same way, or a packed artist tag no longer matches
                    // the authors it was split into and comes back as one actor.
                    foreach (var performer in performers.SelectMany(AudioBookTagParser.SplitNames))
                    {
                        if (!string.IsNullOrWhiteSpace(performer) && !authorNames.Contains(performer.Trim()))
                        {
                            PeopleHelper.AddPerson(people, new PersonInfo
                            {
                                Name = performer.Trim(),
                                Type = PersonKind.Actor
                            });
                        }
                    }
                }
                else
                {
                    // Standard music track handling
                    foreach (var albumArtist in albumArtists)
                    {
                        if (!string.IsNullOrWhiteSpace(albumArtist))
                        {
                            PeopleHelper.AddPerson(people, new PersonInfo
                            {
                                Name = albumArtist,
                                Type = PersonKind.AlbumArtist
                            });
                        }
                    }

                    foreach (var performer in performers)
                    {
                        if (!string.IsNullOrWhiteSpace(performer))
                        {
                            PeopleHelper.AddPerson(people, new PersonInfo
                            {
                                Name = performer,
                                Type = PersonKind.Artist
                            });
                        }
                    }

                    foreach (var composer in composers)
                    {
                        if (!string.IsNullOrWhiteSpace(composer))
                        {
                            PeopleHelper.AddPerson(people, new PersonInfo
                            {
                                Name = composer,
                                Type = PersonKind.Composer
                            });
                        }
                    }
                }

                _libraryManager.UpdatePeople(audio, people);

                if (options.ReplaceAllMetadata && performers.Length != 0)
                {
                    audio.Artists = performers;
                }
                else if (!options.ReplaceAllMetadata
                         && (audio.Artists is null || audio.Artists.Count == 0))
                {
                    audio.Artists = performers;
                }

                if (albumArtists.Length == 0)
                {
                    // Album artists not provided, fall back to performers (artists).
                    albumArtists = performers;
                }

                if (options.ReplaceAllMetadata && albumArtists.Length != 0)
                {
                    audio.AlbumArtists = albumArtists;
                }
                else if (!options.ReplaceAllMetadata
                         && (audio.AlbumArtists is null || audio.AlbumArtists.Count == 0))
                {
                    audio.AlbumArtists = albumArtists;
                }
            }

            // A book's title tag often names the file rather than the book --
            // "Part 01", or a catalogue code -- and the book's name sits in the
            // album tag. Only the book itself: a part is named for what it is,
            // and the parts list would otherwise read as the book's name
            // repeated.
            if (audio is AudioBook book && book.OwnerId.IsEmpty())
            {
                trackTitle = AudioBookTagParser.ChooseTitle(trackTitle, trackAlbum, audio.Path, !audio.IsInMixedFolder);
            }

            // A podcast episode's title tag is often the show's name stamped on
            // every file. The file's own name is the title then.
            if (audio is PodcastEpisode titledEpisode)
            {
                trackTitle = PodcastEpisodeName.ChooseTitle(trackTitle, titledEpisode.PodcastEntity?.Name, trackAlbum, audio.Path);
            }

            // An episode its feed has already named keeps the feed's title, date
            // and numbers through a re-probe: the file is the same file, and its
            // tags did not get better. A stored transcript is what re-probes an
            // episode, and the tag title took the feed's back (rehearsal
            // 2026-09-30). A refresh that replaces all metadata runs the feed
            // provider again after this, so it may take the tags first.
            var feedNamed = audio is PodcastEpisode matchedEpisode
                && matchedEpisode.HasProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey)
                && !options.ReplaceAllMetadata;

            if (!feedNamed && !audio.LockedFields.Contains(MetadataField.Name) && !string.IsNullOrEmpty(trackTitle))
            {
                audio.Name = trackTitle;
            }

            if (options.ReplaceAllMetadata)
            {
                audio.Album = trackAlbum;
                if (audio is not AudioBook)
                {
                    audio.IndexNumber = trackTrackNumber;
                    audio.ParentIndexNumber = trackDiscNumber;
                }
            }
            else
            {
                audio.Album ??= trackAlbum;
                if (audio is not AudioBook)
                {
                    audio.IndexNumber ??= trackTrackNumber;
                    audio.ParentIndexNumber ??= trackDiscNumber;
                }
            }

            // A podcast episode no feed has named takes its day from its tag or
            // its file name and from nowhere else, so the tag decides it outright
            // here: a tag holding only a year gives no day at all. ATL reads
            // "2019" as 1 January 2019, and a show's extras then sat among its
            // episodes as though they had come out on New Year's Day (2026-10-05).
            var podcastDated = !feedNamed && audio is PodcastEpisode && !audio.IsLocked;
            if (podcastDated)
            {
                audio.PremiereDate = PodcastEpisodeTagDate(track.Date, track.Year);
            }
            else if (!feedNamed && track.Date is { Year: >= EarliestPlausibleTagYear })
            {
                // A date in the year 1 is a tag editor's empty value, not a date.
                audio.PremiereDate = track.Date;
            }

            if (!feedNamed && trackYear is >= EarliestPlausibleTagYear)
            {
                var year = trackYear.Value;
                audio.ProductionYear = year;

                // ATL library handles such fallback this with its own internal logic, but we also need to handle it here for the ffprobe fallbacks.
                if (!audio.PremiereDate.HasValue && !podcastDated)
                {
                    try
                    {
                        audio.PremiereDate = new DateTime(year, 01, 01);
                    }
                    catch (ArgumentOutOfRangeException ex)
                    {
                        _logger.LogError(ex, "Error parsing YEAR tag in {File}. '{TagValue}' is an invalid year", audio.Path, trackYear);
                    }
                }
            }

            if (!feedNamed && audio is PodcastEpisode numberedEpisode)
            {
                ApplyPodcastNumbering(numberedEpisode);
            }

            if (!audio.LockedFields.Contains(MetadataField.Genres))
            {
                var genres = string.IsNullOrEmpty(trackGenre) ? [] : trackGenre.Split(InternalValueSeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                if (libraryOptions.UseCustomTagDelimiters)
                {
                    genres = genres.SelectMany(g => SplitWithCustomDelimiter(g, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist)).ToArray();
                }

                genres = genres.Trimmed().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                if (options.ReplaceAllMetadata || audio.Genres is null || audio.Genres.Length == 0 || audio.Genres.All(string.IsNullOrWhiteSpace))
                {
                    audio.Genres = genres;
                }
            }

            // Audiobook-specific metadata. Ordinary music track/disc numbers
            // stay out of this block: IndexNumber is the book's series order.
            if (audio is AudioBook audioBook)
            {
                if (!audio.LockedFields.Contains(MetadataField.Overview))
                {
                    var trackLongDescription = GetSanitizedStringTag(
                        track.LongDescription, audio.Path);
                    var trackDescription = GetSanitizedStringTag(track.Description, audio.Path);
                    var trackComment = GetSanitizedStringTag(track.Comment, audio.Path);
                    var overview = !string.IsNullOrWhiteSpace(trackLongDescription)
                        ? trackLongDescription
                        : !string.IsNullOrWhiteSpace(trackDescription)
                            ? trackDescription
                            : trackComment;

                    if (!string.IsNullOrWhiteSpace(overview)
                        && (options.ReplaceAllMetadata || string.IsNullOrEmpty(audio.Overview)))
                    {
                        audio.Overview = overview;
                    }
                }

                // Publisher → Studio
                var trackPublisher = GetSanitizedStringTag(track.Publisher, audio.Path);
                if (!string.IsNullOrWhiteSpace(trackPublisher)
                    && (options.ReplaceAllMetadata || audio.Studios is null || audio.Studios.Length == 0))
                {
                    audio.SetStudios(new[] { trackPublisher! });
                }

                TryGetFirstSanitizedAdditionalField(
                    track, out var subtitle, "SUBTITLE");
                if (!string.IsNullOrWhiteSpace(subtitle)
                    && (options.ReplaceAllMetadata || string.IsNullOrWhiteSpace(audio.Tagline)))
                {
                    audio.Tagline = subtitle.Trim();
                }

                var trackLanguage = GetSanitizedStringTag(track.Language, audio.Path);
                if (!string.IsNullOrWhiteSpace(trackLanguage)
                    && (options.ReplaceAllMetadata || string.IsNullOrWhiteSpace(audio.OriginalLanguage)))
                {
                    audio.OriginalLanguage = trackLanguage
                        .Split(InternalValueSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .FirstOrDefault();
                }

                var taggedSeriesName = GetSanitizedStringTag(track.SeriesTitle, audio.Path);
                if (string.IsNullOrWhiteSpace(taggedSeriesName))
                {
                    TryGetFirstSanitizedAdditionalField(
                        track, out taggedSeriesName, "SERIES", "MVNM");
                }

                // A malformed atom table makes ATL yield no fields at all, so a
                // series the file plainly states is only reachable through ffprobe.
                if (string.IsNullOrWhiteSpace(taggedSeriesName))
                {
                    taggedSeriesName = GetSanitizedStringTag(mediaInfo.SeriesName, audio.Path);
                }

                var taggedSeriesPart = GetSanitizedStringTag(track.SeriesPart, audio.Path);
                if (string.IsNullOrWhiteSpace(taggedSeriesPart))
                {
                    TryGetFirstSanitizedAdditionalField(
                        track, out taggedSeriesPart, "SERIES-PART", "MVIN");
                }

                if (string.IsNullOrWhiteSpace(taggedSeriesPart))
                {
                    taggedSeriesPart = GetSanitizedStringTag(mediaInfo.SeriesPart, audio.Path);
                }

                var hasExplicitSeriesName = !string.IsNullOrWhiteSpace(taggedSeriesName);
                var hasExplicitSeriesPart = !string.IsNullOrWhiteSpace(taggedSeriesPart);
                var series = AudioBookTagParser.ParseSeries(
                    taggedSeriesName,
                    taggedSeriesPart,
                    GetSanitizedStringTag(track.Group, audio.Path));
                if (!string.IsNullOrWhiteSpace(series.Name)
                    && (string.IsNullOrWhiteSpace(audioBook.SeriesName)
                        || (hasExplicitSeriesName && options.ReplaceAllMetadata)))
                {
                    audioBook.SeriesName = series.Name;
                    audioBook.SeriesPresentationUniqueKey = series.Name;
                }

                if (series.Index.HasValue
                    && (!audioBook.IndexNumber.HasValue
                        || (hasExplicitSeriesPart && options.ReplaceAllMetadata)))
                {
                    audioBook.IndexNumber = series.Index;
                }

                TryGetFirstSanitizedAdditionalField(
                    track, out var audibleId, "AUDIBLE_ASIN", "ASIN");
                if (!string.IsNullOrWhiteSpace(audibleId)
                    && (options.ReplaceAllMetadata
                        || string.IsNullOrWhiteSpace(audio.GetProviderId("Audible"))))
                {
                    audio.SetProviderId("Audible", audibleId.Trim());
                }

                TryGetFirstSanitizedAdditionalField(track, out var isbn, "ISBN");
                if (!string.IsNullOrWhiteSpace(isbn)
                    && (options.ReplaceAllMetadata
                        || string.IsNullOrWhiteSpace(audio.GetProviderId("ISBN"))))
                {
                    audio.SetProviderId("ISBN", isbn.Trim());
                }
            }

            TryGetSanitizedAdditionalFields(track, "REPLAYGAIN_TRACK_GAIN", out var trackGainTag);

            if (trackGainTag is not null)
            {
                if (trackGainTag.EndsWith("db", StringComparison.OrdinalIgnoreCase))
                {
                    trackGainTag = trackGainTag[..^2].Trim();
                }

                if (float.TryParse(trackGainTag, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
                {
                    audio.NormalizationGain = value;
                }
            }

            if (audio.AlbumEntity is not null && !audio.AlbumEntity.NormalizationGain.HasValue)
            {
                TryGetSanitizedAdditionalFields(track, "REPLAYGAIN_ALBUM_GAIN", out var trackAlbumGainTag);

                if (trackAlbumGainTag is not null)
                {
                    if (trackAlbumGainTag.EndsWith("db", StringComparison.OrdinalIgnoreCase))
                    {
                        trackAlbumGainTag = trackAlbumGainTag[..^2].Trim();
                    }

                    if (float.TryParse(trackAlbumGainTag, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
                    {
                        audio.AlbumEntity.NormalizationGain = value;
                    }
                }
            }

            if (options.ReplaceAllMetadata || !audio.TryGetProviderId(MetadataProvider.MusicBrainzArtist, out _))
            {
                if ((TryGetSanitizedAdditionalFields(track, "MUSICBRAINZ_ARTISTID", out var musicBrainzArtistTag)
                     || TryGetSanitizedAdditionalFields(track, "MusicBrainz Artist Id", out musicBrainzArtistTag))
                    && !string.IsNullOrEmpty(musicBrainzArtistTag))
                {
                    var id = GetFirstMusicBrainzId(musicBrainzArtistTag, libraryOptions.UseCustomTagDelimiters, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist);
                    audio.TrySetProviderId(MetadataProvider.MusicBrainzArtist, id);
                }
            }

            if (options.ReplaceAllMetadata || !audio.TryGetProviderId(MetadataProvider.MusicBrainzAlbumArtist, out _))
            {
                if ((TryGetSanitizedAdditionalFields(track, "MUSICBRAINZ_ALBUMARTISTID", out var musicBrainzReleaseArtistIdTag)
                     || TryGetSanitizedAdditionalFields(track, "MusicBrainz Album Artist Id", out musicBrainzReleaseArtistIdTag))
                    && !string.IsNullOrEmpty(musicBrainzReleaseArtistIdTag))
                {
                    var id = GetFirstMusicBrainzId(musicBrainzReleaseArtistIdTag, libraryOptions.UseCustomTagDelimiters, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist);
                    audio.TrySetProviderId(MetadataProvider.MusicBrainzAlbumArtist, id);
                }
            }

            if (options.ReplaceAllMetadata || !audio.TryGetProviderId(MetadataProvider.MusicBrainzAlbum, out _))
            {
                if ((TryGetSanitizedAdditionalFields(track, "MUSICBRAINZ_ALBUMID", out var musicBrainzReleaseIdTag)
                     || TryGetSanitizedAdditionalFields(track, "MusicBrainz Album Id", out musicBrainzReleaseIdTag))
                    && !string.IsNullOrEmpty(musicBrainzReleaseIdTag))
                {
                    var id = GetFirstMusicBrainzId(musicBrainzReleaseIdTag, libraryOptions.UseCustomTagDelimiters, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist);
                    audio.TrySetProviderId(MetadataProvider.MusicBrainzAlbum, id);
                }
            }

            if (options.ReplaceAllMetadata || !audio.TryGetProviderId(MetadataProvider.MusicBrainzReleaseGroup, out _))
            {
                if ((TryGetSanitizedAdditionalFields(track, "MUSICBRAINZ_RELEASEGROUPID", out var musicBrainzReleaseGroupIdTag)
                     || TryGetSanitizedAdditionalFields(track, "MusicBrainz Release Group Id", out musicBrainzReleaseGroupIdTag))
                    && !string.IsNullOrEmpty(musicBrainzReleaseGroupIdTag))
                {
                    var id = GetFirstMusicBrainzId(musicBrainzReleaseGroupIdTag, libraryOptions.UseCustomTagDelimiters, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist);
                    audio.TrySetProviderId(MetadataProvider.MusicBrainzReleaseGroup, id);
                }
            }

            if (options.ReplaceAllMetadata || !audio.TryGetProviderId(MetadataProvider.MusicBrainzTrack, out _))
            {
                if ((TryGetSanitizedAdditionalFields(track, "MUSICBRAINZ_RELEASETRACKID", out var trackMbId)
                     || TryGetSanitizedAdditionalFields(track, "MusicBrainz Release Track Id", out trackMbId))
                    && !string.IsNullOrEmpty(trackMbId))
                {
                    var id = GetFirstMusicBrainzId(trackMbId, libraryOptions.UseCustomTagDelimiters, libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist);
                    audio.TrySetProviderId(MetadataProvider.MusicBrainzTrack, id);
                }
            }

            if (options.ReplaceAllMetadata || !audio.TryGetProviderId(MetadataProvider.MusicBrainzRecording, out _))
            {
                if ((TryGetSanitizedAdditionalFields(track, "MUSICBRAINZ_TRACKID", out var recordingMbId)
                     || TryGetSanitizedAdditionalFields(track, "MusicBrainz Track Id", out recordingMbId))
                    && !string.IsNullOrEmpty(recordingMbId))
                {
                    audio.TrySetProviderId(MetadataProvider.MusicBrainzRecording, recordingMbId);
                }
                else if (TryGetSanitizedUFIDFields(track, out var owner, out var identifier) && !string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(identifier))
                {
                    // If tagged with MB Picard, the format is 'http://musicbrainz.org\0<recording MBID>'
                    if (owner.Contains("musicbrainz.org", StringComparison.OrdinalIgnoreCase))
                    {
                        audio.TrySetProviderId(MetadataProvider.MusicBrainzRecording, identifier);
                    }
                }
            }

            // Save extracted lyrics if they exist,
            // and if the audio doesn't yet have lyrics.
            // ATL supports both SRT and LRC formats as synchronized lyrics, but we only want to save LRC format.
            var supportedLyrics = track.Lyrics.Where(l => l.Format != LyricsInfo.LyricsFormat.SRT).ToList();
            var candidateSynchronizedLyric = supportedLyrics.FirstOrDefault(l => l.Format is not LyricsInfo.LyricsFormat.UNSYNCHRONIZED and not LyricsInfo.LyricsFormat.OTHER && l.SynchronizedLyrics is not null);
            var candidateUnsynchronizedLyric = supportedLyrics.FirstOrDefault(l => l.Format is LyricsInfo.LyricsFormat.UNSYNCHRONIZED or LyricsInfo.LyricsFormat.OTHER && l.UnsynchronizedLyrics is not null);
            var lyrics = candidateSynchronizedLyric is not null ? candidateSynchronizedLyric.FormatSynch() : candidateUnsynchronizedLyric?.UnsynchronizedLyrics;
            if (!string.IsNullOrWhiteSpace(lyrics)
                && (tryExtractEmbeddedLyrics || options.ReplaceAllMetadata)
                && !(audio is PodcastEpisode && LooksLikeShowNotes(lyrics)))
            {
                await _lyricManager.SaveLyricAsync(audio, "lrc", lyrics).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The day a podcast episode's tag says it came out, or null where it gives no day.
        /// </summary>
        /// <param name="tagDate">The tag's date as ATL read it.</param>
        /// <param name="tagYear">The tag's year as ATL read it.</param>
        /// <returns>The date, or null for no date, a year alone, or a tag editor's empty value in the year 1.</returns>
        /// <remarks>
        /// ATL reads a tag holding only a year as midnight on 1 January of it, and
        /// <c>Track</c> does not say which it was (the per-format readers do, and
        /// are not reachable from it). So midnight on 1 January of the tag's own
        /// year is taken for a bare year. A file genuinely tagged with that instant
        /// loses its day and keeps its year, which is the cheaper mistake.
        /// </remarks>
        internal static DateTime? PodcastEpisodeTagDate(DateTime? tagDate, int? tagYear)
        {
            if (tagDate is not { Year: >= EarliestPlausibleTagYear } date)
            {
                return null;
            }

            var bareYear = date.Month == 1 && date.Day == 1 && date.TimeOfDay == TimeSpan.Zero
                && (tagYear is null or 0 || tagYear == date.Year);
            return bareYear ? null : date;
        }

        /// <summary>
        /// Whether a podcast file's lyrics tag holds its show notes rather than words to follow.
        /// </summary>
        /// <param name="lyrics">The tag's text.</param>
        /// <returns>True for show notes.</returns>
        /// <remarks>
        /// Publishers' encoders copy the episode description into the lyrics
        /// tag, HTML and all; 80 of the 226 lyric files on this server were
        /// that, and 55 more were the same notes as plain text with a cast
        /// list, enough lines to pass for a transcript and nowhere near enough
        /// words. Served as lyrics they read as one line of markup, and they
        /// stand in the way of the transcript the feed may offer. A transcript
        /// is timed, or it is many hundreds of words of plain text; notes are a
        /// few paragraphs, often marked up, and short.
        /// </remarks>
        internal static bool LooksLikeShowNotes(string lyrics)
        {
            var text = lyrics.Trim();
            if (text.StartsWith('<', StringComparison.Ordinal))
            {
                return true;
            }

            if (text.Contains("<p>", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<br", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<a ", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var lines = text.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)).ToList();
            if (lines.Any(IsTimedLine))
            {
                return false;
            }

            if (lines.Count < 8)
            {
                return true;
            }

            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            return words < FewestTranscriptWords;
        }

        private static bool IsTimedLine(string line)
        {
            // An LRC time stamp: [mm:ss.xx] or [mm:ss] at the start of the line.
            var trimmed = line.TrimStart();
            return trimmed.Length >= 6
                && trimmed[0] == '['
                && char.IsDigit(trimmed[1])
                && char.IsDigit(trimmed[2])
                && trimmed[3] == ':'
                && char.IsDigit(trimmed[4])
                && char.IsDigit(trimmed[5]);
        }

        /// <summary>
        /// Numbers and dates a podcast episode from its file name, which outranks its tags.
        /// </summary>
        /// <param name="episode">The episode, already given what its tags said.</param>
        /// <remarks>
        /// The tags in podcast files are whatever the publisher's encoder left:
        /// "track 1" on every bonus file, a bare year, no season. The name the file
        /// was given is the order the person who filed it meant, so a number or a
        /// date found there replaces the tag's, and a season folder ("Album 67",
        /// "Series 2") names the season when the file does not. What the feed says
        /// later replaces both; see <see cref="PodcastEpisodeFeedProvider"/>.
        /// </remarks>
        private static void ApplyPodcastNumbering(PodcastEpisode episode)
        {
            var folder = System.IO.Path.GetDirectoryName(episode.Path);
            var podcast = episode.PodcastEntity;
            var folderName = podcast is not null && folder is not null && !string.Equals(folder, podcast.Path, StringComparison.Ordinal)
                ? System.IO.Path.GetFileName(folder)
                : null;

            var numbering = PodcastEpisodeName.ParseFile(episode.Path, folderName);
            if (numbering.Episode.HasValue)
            {
                episode.IndexNumber = numbering.Episode;
            }

            if (numbering.Season.HasValue)
            {
                episode.ParentIndexNumber = numbering.Season;
            }

            if (numbering.Date.HasValue)
            {
                episode.PremiereDate = numbering.Date;
                episode.ProductionYear = numbering.Date.Value.Year;
            }
        }

        private void AddExternalLyrics(
            Audio audio,
            List<MediaStream> currentStreams,
            MetadataRefreshOptions options)
        {
            var startIndex = currentStreams.Count == 0 ? 0 : (currentStreams.Select(i => i.Index).Max() + 1);
            var externalLyricFiles = _lyricResolver.GetExternalStreams(audio, startIndex, options.DirectoryService, false);

            audio.LyricFiles = externalLyricFiles.Select(i => i.Path).Distinct().ToArray();
            if (externalLyricFiles.Count > 0)
            {
                currentStreams.Add(externalLyricFiles[0]);
            }
        }

        private List<string> SplitWithCustomDelimiter(string val, char[] tagDelimiters, string[] whitelist)
        {
            var items = new List<string>();
            var temp = val;
            foreach (var whitelistItem in whitelist)
            {
                if (string.IsNullOrWhiteSpace(whitelistItem))
                {
                    continue;
                }

                var originalTemp = temp;
                temp = temp.Replace(whitelistItem, string.Empty, StringComparison.OrdinalIgnoreCase);

                if (!string.Equals(temp, originalTemp, StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(whitelistItem);
                }
            }

            var items2 = temp.Split(tagDelimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).DistinctNames();
            items.AddRange(items2);

            return items;
        }

        // MusicBrainz IDs are multi-value tags, so we need to split them
        // However, our current provider can only have one single ID, which means we need to pick the first one
        private string? GetFirstMusicBrainzId(string tag, bool useCustomTagDelimiters, char[] tagDelimiters, string[] whitelist)
        {
            var val = tag.Split(InternalValueSeparator).FirstOrDefault();
            if (val is not null && useCustomTagDelimiters)
            {
                val = SplitWithCustomDelimiter(val, tagDelimiters, whitelist).FirstOrDefault();
            }

            return val;
        }

        private string? GetSanitizedStringTag(string? tag, string filePath)
        {
            if (string.IsNullOrEmpty(tag))
            {
                return null;
            }

            var result = tag.TruncateAtNull();
            if (result.Length != tag.Length)
            {
                _logger.LogWarning("Audio file {File} contains a null character in its tag, but this is not allowed by its tagging standard. All characters after the null char will be discarded. Please fix your file", filePath);
            }

            return result;
        }

        private bool TryGetSanitizedAdditionalFields(Track track, string field, out string? value)
        {
            var hasField = TryGetAdditionalFieldWithFallback(track, field, out value);
            value = GetSanitizedStringTag(value, track.Path);
            return hasField;
        }

        private bool TryGetFirstSanitizedAdditionalField(
            Track track,
            out string? value,
            params string[] fields)
        {
            foreach (var field in fields)
            {
                if (TryGetSanitizedAdditionalFields(track, field, out value)
                    && !string.IsNullOrWhiteSpace(value))
                {
                    return true;
                }
            }

            value = null;
            return false;
        }

        private bool TryGetSanitizedUFIDFields(Track track, out string? owner, out string? identifier)
        {
            var hasField = TryGetAdditionalFieldWithFallback(track, "UFID", out string? value);
            if (hasField && !string.IsNullOrEmpty(value))
            {
                string[] parts = value.Split('\0');
                if (parts.Length == 2)
                {
                    owner = GetSanitizedStringTag(parts[0], track.Path);
                    identifier = GetSanitizedStringTag(parts[1], track.Path);
                    return true;
                }
            }

            owner = null;
            identifier = null;
            return false;
        }

        // Build the explicit mka-style fallback key (e.g., ARTISTS -> track.artists, "MusicBrainz Artist Id" -> track.musicbrainz_artist_id)
        private static string GetMkaFallbackKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return key;
            }

            var normalized = key.Trim().Replace(' ', '_').ToLowerInvariant();
            return "track." + normalized;
        }

        // First try the normal key exactly; if missing, try the mka-style fallback key.
        private bool TryGetAdditionalFieldWithFallback(Track track, string key, out string? value)
        {
            // Prefer the normal key (as-is, case-sensitive)
            if (track.AdditionalFields.TryGetValue(key, out value))
            {
                return true;
            }

            // Fallback to mka-style: "track." + lower-case(original key)
            var fallbackKey = GetMkaFallbackKey(key);
            if (track.AdditionalFields.TryGetValue(fallbackKey, out value))
            {
                return true;
            }

            // Tag containers do not agree on key casing. ATL preserves custom
            // keys, so a lowercase NARRATOR or ISBN must not disappear merely
            // because another format surfaced it in uppercase.
            foreach (var field in track.AdditionalFields)
            {
                if (string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(field.Key, fallbackKey, StringComparison.OrdinalIgnoreCase))
                {
                    value = field.Value;
                    return true;
                }
            }

            value = null;
            return false;
        }
    }
}
