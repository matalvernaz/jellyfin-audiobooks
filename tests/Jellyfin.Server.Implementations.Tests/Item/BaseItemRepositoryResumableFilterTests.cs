using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;
using ItemSortBy = Jellyfin.Data.Enums.ItemSortBy;
using MediaType = Jellyfin.Data.Enums.MediaType;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers the isResumable filter as a resume list asks for it. A Series or a Season is put to the query's own
/// filters on item type and media type before its descendants are weighed, so a list that can return neither
/// reads no folder's descendants.
/// </summary>
public sealed class BaseItemRepositoryResumableFilterTests : SqliteDbTestFixture
{
    private const string MovieType = "MediaBrowser.Controller.Entities.Movies.Movie";
    private const string AudioBookType = "MediaBrowser.Controller.Entities.AudioBook";
    private const string SeriesType = "MediaBrowser.Controller.Entities.TV.Series";
    private const string SeasonType = "MediaBrowser.Controller.Entities.TV.Season";
    private const string EpisodeType = "MediaBrowser.Controller.Entities.TV.Episode";
    private const string FolderType = "MediaBrowser.Controller.Entities.Folder";

    private static readonly DateTime _firstPlay = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // Films, shows and books are each kept in a library of their own.
    private static readonly Guid _filmLibrary = Guid.NewGuid();
    private static readonly Guid _showLibrary = Guid.NewGuid();
    private static readonly Guid _bookLibrary = Guid.NewGuid();

    // Ways of narrowing a resume query that leave no Series or Season able to come back. The first three are
    // written as a list of values or as an exclusion, which SQLite tests only after it has weighed every folder's
    // descendants unless the folder half of the filter holds a copy. The last three are plain comparisons, which
    // SQLite puts a folder to first by itself.
    private static readonly Dictionary<string, Action<InternalItemsQuery>> _leafOnlyQueries = new()
    {
        ["media types"] = q => q.MediaTypes = [MediaType.Video, MediaType.Audio],
        ["item types"] = q => q.IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.AudioBook],
        ["excluded types"] = q => q.ExcludeItemTypes = [BaseItemKind.Series, BaseItemKind.Season],
        ["one media type"] = q => q.MediaTypes = [MediaType.Video],
        ["one item type"] = q => q.IncludeItemTypes = [BaseItemKind.Episode],
        ["no folders"] = q => q.IsFolder = false
    };

    // Ways of narrowing one that still let a Series or a Season come back. The second and the third leave
    // only Seasons able to.
    private static readonly Dictionary<string, Action<InternalItemsQuery>> _folderQueries = new()
    {
        ["nothing narrowed"] = _ => { },
        ["a folder type among others"] = q => q.IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Season],
        ["one excluded type"] = q => q.ExcludeItemTypes = [BaseItemKind.Series],
        ["the folders' media type"] = q => q.MediaTypes = [MediaType.Video, MediaType.Unknown],
        ["folders only"] = q => q.IsFolder = true
    };

    // What sqlite_stat1 holds for a real library of about 87,000 items, for every index on the tables a resume
    // query reads. SQLite plans a query from these statistics, which PRAGMA optimize keeps up to date, and plans
    // the same query quite differently on a database without them.
    private static readonly (string Table, string Index, string Stat)[] _libraryStatistics =
    [
        ("AncestorIds", "IX_AncestorIds_ParentItemId_ItemId", "172066 46 1"),
        ("AncestorIds", "sqlite_autoindex_AncestorIds_1", "172066 4 1"),
        ("BaseItems", "IX_BaseItems_ExtraType_OwnerId", "64 64 8"),
        ("BaseItems", "IX_BaseItems_IsFolder_TopParentId_IsVirtualItem_PresentationUniqueKey_DateCreated", "87100 43550 3630 3484 1 1"),
        ("BaseItems", "IX_BaseItems_MediaType_TopParentId_IsVirtualItem_PresentationUniqueKey", "87100 21775 3226 3111 1"),
        ("BaseItems", "IX_BaseItems_Name", "87100 2"),
        ("BaseItems", "IX_BaseItems_OwnerId", "14032 7"),
        ("BaseItems", "IX_BaseItems_ParentId", "87100 23"),
        ("BaseItems", "IX_BaseItems_Path", "87100 1"),
        ("BaseItems", "IX_BaseItems_PresentationUniqueKey", "87100 1"),
        ("BaseItems", "IX_BaseItems_PrimaryVersionId", "12 1"),
        ("BaseItems", "IX_BaseItems_SeasonId", "87100 92"),
        ("BaseItems", "IX_BaseItems_SeriesId", "87100 525"),
        ("BaseItems", "IX_BaseItems_SeriesName", "87100 157"),
        ("BaseItems", "IX_BaseItems_TopParentId_Id", "87100 6700 1"),
        ("BaseItems", "IX_BaseItems_TopParentId_IsFolder_IsVirtualItem_DateCreated", "87100 6700 3630 3484 1"),
        ("BaseItems", "IX_BaseItems_TopParentId_MediaType_IsVirtualItem_DateCreated", "87100 6700 3226 3111 1"),
        ("BaseItems", "IX_BaseItems_TopParentId_Type_IsVirtualItem", "73132 5626 1742 1742"),
        ("BaseItems", "IX_BaseItems_TopParentId_Type_IsVirtualItem_DateCreated", "87100 6700 2026 2026 1"),
        ("BaseItems", "IX_BaseItems_Type_CleanName", "87100 3484 1"),
        ("BaseItems", "IX_BaseItems_Type_SeriesPresentationUniqueKey_IsFolder_IsVirtualItem", "87100 3484 118 118 118"),
        ("BaseItems", "IX_BaseItems_Type_SeriesPresentationUniqueKey_ParentIndexNumber_IndexNumber", "87100 3484 118 53 5"),
        ("BaseItems", "IX_BaseItems_Type_SeriesPresentationUniqueKey_PresentationUniqueKey_SortName", "87100 3484 118 1 1"),
        ("BaseItems", "IX_BaseItems_Type_TopParentId_Id", "87100 3484 2026 1"),
        ("BaseItems", "IX_BaseItems_Type_TopParentId_IsVirtualItem_PresentationUniqueKey_DateCreated", "87100 3484 2026 2026 1 1"),
        ("BaseItems", "IX_BaseItems_Type_TopParentId_PresentationUniqueKey", "87100 3484 2026 1"),
        ("BaseItems", "IX_BaseItems_Type_TopParentId_SortName", "87100 3484 2026 1"),
        ("BaseItems", "IX_BaseItems_Type_TopParentId_StartDate", "87100 3484 2026 82"),
        ("BaseItems", "sqlite_autoindex_BaseItems_1", "87100 1"),
        ("LinkedChildren", "IX_LinkedChildren_ChildId_ChildType", "407 2 2"),
        ("LinkedChildren", "IX_LinkedChildren_ParentId_ChildType", "407 18 18"),
        ("LinkedChildren", "sqlite_autoindex_LinkedChildren_1", "407 18 1"),
        ("UserData", "IX_UserData_ItemId_UserId_IsFavorite", "4214 3 3 3"),
        ("UserData", "IX_UserData_ItemId_UserId_LastPlayedDate", "4214 3 3 3"),
        ("UserData", "IX_UserData_ItemId_UserId_PlaybackPositionTicks", "4214 3 3 3"),
        ("UserData", "IX_UserData_ItemId_UserId_Played", "4214 3 3 3"),
        ("UserData", "IX_UserData_UserId_IsFavorite_ItemId", "4214 352 264 3"),
        ("UserData", "IX_UserData_UserId_ItemId_LastPlayedDate", "4214 352 3 3"),
        ("UserData", "IX_UserData_UserId_Played_ItemId", "4214 352 176 3"),
        ("UserData", "sqlite_autoindex_UserData_1", "4214 3 3 1")
    ];

    private readonly QueryPlanRecorder _recorder;
    private readonly BaseItemRepository _repository;
    private readonly User _user = new("test", "auth-provider", "reset-provider");
    private readonly User _otherUser = new("other", "auth-provider", "reset-provider");
    private readonly User _idleUser = new("idle", "auth-provider", "reset-provider");

    private readonly Guid _movie = Guid.NewGuid();
    private readonly Guid _playedMovie = Guid.NewGuid();
    private readonly Guid _untouchedMovie = Guid.NewGuid();
    private readonly Guid _movieOfAnotherAccount = Guid.NewGuid();
    private readonly Guid _book = Guid.NewGuid();

    // Both versions are in progress; the alternate was played last.
    private readonly Guid _olderVersion = Guid.NewGuid();
    private readonly Guid _newerVersion = Guid.NewGuid();

    // Only the alternate is in progress.
    private readonly Guid _untouchedPrimary = Guid.NewGuid();
    private readonly Guid _alternateInProgress = Guid.NewGuid();

    private readonly Guid _series = Guid.NewGuid();
    private readonly Guid _season = Guid.NewGuid();
    private readonly Guid _episode = Guid.NewGuid();
    private readonly Guid _untouchedEpisode = Guid.NewGuid();

    // One episode played and one not, with nothing in progress.
    private readonly Guid _halfWatchedSeries = Guid.NewGuid();

    private readonly Guid _playedEpisode = Guid.NewGuid();
    private readonly Guid _unplayedEpisode = Guid.NewGuid();

    private readonly Guid _plainFolder = Guid.NewGuid();

    public BaseItemRepositoryResumableFilterTests()
        : this(new QueryPlanRecorder())
    {
    }

    private BaseItemRepositoryResumableFilterTests(QueryPlanRecorder recorder)
        : base(recorder)
    {
        _recorder = recorder;
        using (var context = CreateDbContext())
        {
            Seed(context);
        }

        _repository = CreateBaseItemRepository(new ItemTypeLookup());
    }

    // What the account has in progress, most recently played first. Of two versions in progress only the
    // one played last counts, and a version comes back under its own id.
    private Guid[] InProgress => [_episode, _alternateInProgress, _newerVersion, _book, _movie];

    private Guid[] ResumableFolders => [_series, _season, _halfWatchedSeries];

    [Fact]
    public void IsResumable_NothingNarrowed_ReturnsItemsInProgressAndResumableFolders()
    {
        Assert.Equal(Sorted([.. InProgress, .. ResumableFolders]), Resumable(_user));
    }

    [Fact]
    public void IsResumable_MediaTypesNamed_ReturnsItemsInProgressOfThoseTypes()
    {
        Assert.Equal(Sorted(InProgress), Resumable(_user, q => q.MediaTypes = [MediaType.Video, MediaType.Audio]));
        Assert.Equal(Sorted(InProgress.Except([_book])), Resumable(_user, q => q.MediaTypes = [MediaType.Video]));
        Assert.Equal([_book], Resumable(_user, q => q.MediaTypes = [MediaType.Audio]));
    }

    [Fact]
    public void IsResumable_LeafTypesNamed_ReturnsItemsInProgressOfThoseTypes()
    {
        Assert.Equal(Sorted([_movie, _newerVersion, _alternateInProgress]), Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Movie]));
        Assert.Equal(Sorted([_episode, _book]), Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Episode, BaseItemKind.AudioBook]));
    }

    [Fact]
    public void IsResumable_FoldersRuledOut_ReturnsItemsInProgress()
    {
        Assert.Equal(Sorted(InProgress), Resumable(_user, q => q.IsFolder = false));
    }

    [Fact]
    public void IsResumable_SeriesAndSeasonsExcluded_ReturnsItemsInProgress()
    {
        Assert.Equal(Sorted(InProgress), Resumable(_user, q => q.ExcludeItemTypes = [BaseItemKind.Series, BaseItemKind.Season]));
    }

    [Fact]
    public void IsResumable_OneResumableFolderKindExcluded_StillReturnsTheOther()
    {
        Assert.Equal(Sorted([.. InProgress, _season]), Resumable(_user, q => q.ExcludeItemTypes = [BaseItemKind.Series]));
        Assert.Equal(Sorted([.. InProgress, _series, _halfWatchedSeries]), Resumable(_user, q => q.ExcludeItemTypes = [BaseItemKind.Season]));
    }

    [Fact]
    public void IsResumable_LeafTypesExcluded_StillReturnsResumableFolders()
    {
        Assert.Equal(Sorted([_episode, _book, .. ResumableFolders]), Resumable(_user, q => q.ExcludeItemTypes = [BaseItemKind.Movie]));
        Assert.Equal(Sorted([_episode, .. ResumableFolders]), Resumable(_user, q => q.ExcludeItemTypes = [BaseItemKind.Movie, BaseItemKind.AudioBook]));
    }

    [Fact]
    public void IsResumable_FolderKindNamed_ReturnsResumableFoldersOfThatKind()
    {
        Assert.Equal(Sorted([_series, _halfWatchedSeries]), Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Series]));
        Assert.Equal([_season], Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Season]));
        Assert.Equal(Sorted([_episode, _season]), Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Episode, BaseItemKind.Season]));
    }

    [Fact]
    public void IsResumable_IncludedTypesNamed_ExcludedTypesAreIgnored()
    {
        // The query only applies its excluded types when no included types are named.
        var resumable = Resumable(_user, q =>
        {
            q.IncludeItemTypes = [BaseItemKind.Series];
            q.ExcludeItemTypes = [BaseItemKind.Series, BaseItemKind.Season];
        });

        Assert.Equal(Sorted([_series, _halfWatchedSeries]), resumable);
    }

    [Fact]
    public void IsResumable_UnknownMediaTypeNamed_ReturnsResumableFolders()
    {
        // A folder is stored with the media type Unknown.
        Assert.Equal(Sorted(ResumableFolders), Resumable(_user, q => q.MediaTypes = [MediaType.Unknown]));
        Assert.Equal(Sorted([.. InProgress.Except([_book]), .. ResumableFolders]), Resumable(_user, q => q.MediaTypes = [MediaType.Video, MediaType.Unknown]));
    }

    [Fact]
    public void IsResumable_MediaTypeNamed_ReturnsAResumableFolderStoredWithIt()
    {
        // Nothing stores a Series as video today. The filter goes by what each row holds all the same, and not
        // by what a folder is expected to hold.
        var videoSeries = Guid.NewGuid();
        using (var context = CreateDbContext())
        {
            AddFolder(context, videoSeries, SeriesType, "Series stored as video", MediaType.Video, _episode);
            context.SaveChanges();
        }

        Assert.Equal(Sorted([.. InProgress.Except([_book]), videoSeries]), Resumable(_user, q => q.MediaTypes = [MediaType.Video]));
        Assert.Equal([_book], Resumable(_user, q => q.MediaTypes = [MediaType.Audio]));
    }

    [Fact]
    public void IsResumable_FoldersOnly_ReturnsResumableFolders()
    {
        Assert.Equal(Sorted(ResumableFolders), Resumable(_user, q => q.IsFolder = true));
    }

    [Fact]
    public void IsResumable_AnotherAccount_ReturnsOnlyItsOwnProgress()
    {
        Assert.Equal([_movieOfAnotherAccount], Resumable(_otherUser, _leafOnlyQueries["media types"]));
    }

    [Fact]
    public void IsResumable_NothingInProgress_ReturnsNothing()
    {
        Assert.Empty(Resumable(_idleUser, _leafOnlyQueries["media types"]));
    }

    [Fact]
    public void IsNotResumable_ReturnsWhatHasNothingInProgress()
    {
        // A version group counts as one item, in progress when any of its versions is; a folder with progress
        // recorded against itself is still not resumable.
        Guid[] expected = [_playedMovie, _untouchedMovie, _movieOfAnotherAccount, _untouchedEpisode, _playedEpisode, _unplayedEpisode, _plainFolder];

        Assert.Equal(Sorted(expected), Sorted(_repository.GetItemIdsList(new InternalItemsQuery(_user) { IsResumable = false })));
    }

    [Fact]
    public void IsResumable_AsAResumeListAsksForIt_CountsAndPagesItemsInProgressNewestFirst()
    {
        _recorder.Commands.Clear();

        var page = _repository.GetItems(ResumeList(_user));

        Assert.Equal(InProgress.Length, page.TotalRecordCount);
        Assert.Equal(InProgress.Take(3), page.Items.Select(i => i.Id));

        // The items in progress are found by the statements that list them, and never read ahead of them: a list
        // put together from two reads could pair what was in progress at one moment with what was at the next.
        Assert.DoesNotContain(_recorder.Commands, c => !c.Sql.Contains("\"BaseItems\"", StringComparison.Ordinal));
    }

    [Fact]
    public void IsResumable_OneShapeOfQueryWithOtherValues_PutsFoldersToEachQuerysOwnValues()
    {
        // EF Core compiles a statement once for a shape of query and runs it again with other values. The copy
        // of a filter that the folder half tests has to take each query's own values, as the filter itself does.
        Assert.Equal(Sorted(InProgress.Except([_book])), Resumable(_user, q => q.MediaTypes = [MediaType.Video]));
        Assert.Equal(Sorted(ResumableFolders), Resumable(_user, q => q.MediaTypes = [MediaType.Unknown]));
        Assert.Equal(Sorted(InProgress.Except([_book])), Resumable(_user, q => q.MediaTypes = [MediaType.Video]));

        Assert.Equal(Sorted(InProgress), Resumable(_user, q => q.MediaTypes = [MediaType.Video, MediaType.Audio]));
        Assert.Equal(Sorted([_book, .. ResumableFolders]), Resumable(_user, q => q.MediaTypes = [MediaType.Audio, MediaType.Unknown]));

        Assert.Equal([_episode], Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Episode]));
        Assert.Equal([_season], Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Season]));

        Assert.Equal(Sorted([_episode, _book]), Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Episode, BaseItemKind.AudioBook]));
        Assert.Equal(Sorted(ResumableFolders), Resumable(_user, q => q.IncludeItemTypes = [BaseItemKind.Series, BaseItemKind.Season]));

        Assert.Equal(Sorted(InProgress), Resumable(_user, q => q.ExcludeItemTypes = [BaseItemKind.Series, BaseItemKind.Season]));
        Assert.Equal(Sorted([_episode, .. ResumableFolders]), Resumable(_user, q => q.ExcludeItemTypes = [BaseItemKind.Movie, BaseItemKind.AudioBook]));
    }

    [Theory]
    [InlineData("media types")]
    [InlineData("item types")]
    [InlineData("excluded types")]
    public void IsResumable_NoFolderCanComeBack_ReadsNoFoldersDescendants(string narrowing)
    {
        var foldersRead = NoteFoldersWhoseDescendantsAreRead();

        var resumable = Resumable(_user, _leafOnlyQueries[narrowing]);

        Assert.NotEmpty(resumable);
        Assert.Empty(foldersRead);
    }

    [Theory]
    [InlineData("one media type")]
    [InlineData("one item type")]
    [InlineData("no folders")]
    public void IsResumable_APlainComparisonRulesFoldersOut_ReadsNoFoldersDescendants(string narrowing)
    {
        // These hold without the folder half's own copy of a filter as well. They are here to show where the
        // copy is needed and where it is not: the folder half takes none of the folders-or-not filter.
        var foldersRead = NoteFoldersWhoseDescendantsAreRead();

        var resumable = Resumable(_user, _leafOnlyQueries[narrowing]);

        Assert.NotEmpty(resumable);
        Assert.Empty(foldersRead);
    }

    [Theory]
    [InlineData("nothing narrowed", true)]
    [InlineData("the folders' media type", true)]
    [InlineData("folders only", true)]
    [InlineData("a folder type among others", false)]
    [InlineData("one excluded type", false)]
    public void IsResumable_AFolderCanComeBack_ReadsTheDescendantsOfThoseFoldersOnly(string narrowing, bool aSeriesCanComeBack)
    {
        var foldersRead = NoteFoldersWhoseDescendantsAreRead();

        Resumable(_user, _folderQueries[narrowing]);

        // Every Series and Season the query's own filters let through is weighed, and no other folder.
        Guid[] expected = aSeriesCanComeBack ? [_series, _season, _halfWatchedSeries] : [_season];
        Assert.Equal(Sorted(expected), Sorted(foldersRead));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsResumable_AsAResumeListAsksForIt_ReadsNoFoldersDescendantsForTheCountOrThePage(bool namesItemTypes)
    {
        // Planned as on a real library. The list that names one media type alone reads none either way, that
        // filter being a plain comparison; the one that names several types and media types is the slow one.
        UseLibraryStatistics();
        var foldersRead = NoteFoldersWhoseDescendantsAreRead();

        var page = _repository.GetItems(ResumeList(_user, namesItemTypes));

        Assert.NotEmpty(page.Items);
        Assert.Empty(foldersRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsResumable_AsAResumeListAsksForIt_FindsItemsInProgressByIdInTheCountAndThePage(bool namesItemTypes)
    {
        UseLibraryStatistics();
        _recorder.Commands.Clear();

        // For the client that names item types, media types and libraries all at once, SQLite reads every item to
        // find the ones in progress once the filter has no folder half beside them, which is why the folder half
        // stays in the statement even when no folder can pass it.
        _repository.GetItems(ResumeList(_user, namesItemTypes));

        Assert.Equal(2, _recorder.Commands.Count);
        foreach (var command in _recorder.Commands)
        {
            var plan = Explain(command);
            Assert.DoesNotContain(plan, line => line.StartsWith("SCAN b ", StringComparison.Ordinal) || line == "SCAN b");
            Assert.Contains(plan, line => line.StartsWith("SEARCH b USING ", StringComparison.Ordinal)
                && (line.EndsWith("(Id=?)", StringComparison.Ordinal) || line.EndsWith(" AND Id=?)", StringComparison.Ordinal)));
        }
    }

    private static Guid[] Sorted(IEnumerable<Guid> ids)
        => ids.Order().ToArray();

    private static void Execute(DbConnection connection, string sql, params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The statements are this class's own; values are bound parameters.
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        command.ExecuteNonQuery();
    }

    // Notes the folders whose descendants are looked up by the statements run from here on. A folder's descendants
    // are looked up in AncestorIds first, so a view of that name stands in front of the table for the connection
    // every test shares, and each row it yields passes through a function that notes the folder the row is under.
    private HashSet<Guid> NoteFoldersWhoseDescendantsAreRead()
    {
        var folders = new HashSet<Guid>();
        using var context = CreateDbContext();
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        connection.CreateFunction<object, int>(
            "descendants_read_of",
            folder =>
            {
                folders.Add(folder is byte[] bytes ? new Guid(bytes) : new Guid((string)folder));
                return 1;
            });
        Execute(connection, "CREATE TEMP VIEW \"AncestorIds\" AS SELECT * FROM main.\"AncestorIds\" WHERE descendants_read_of(\"ParentItemId\") = 1");

        return folders;
    }

    private Guid[] Resumable(User user, Action<InternalItemsQuery>? narrow = null)
    {
        var query = new InternalItemsQuery(user) { IsResumable = true };
        narrow?.Invoke(query);

        return Sorted(_repository.GetItemIdsList(query));
    }

    // A resume list as a client asks /UserItems/Resume for one. Given no parent, the server narrows it to the
    // account's libraries, which it names as top parents. One client names item types and media types; another
    // names a media type alone.
    private static InternalItemsQuery ResumeList(User user, bool namesItemTypes = true)
        => new(user)
        {
            IsResumable = true,
            OrderBy = [(ItemSortBy.DatePlayed, SortOrder.Descending)],
            Recursive = true,
            MediaTypes = namesItemTypes ? [MediaType.Video, MediaType.Audio] : [MediaType.Video],
            IncludeItemTypes = namesItemTypes ? [BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.AudioBook, BaseItemKind.Audio, BaseItemKind.Video] : [],
            TopParentIds = [_filmLibrary, _showLibrary, _bookLibrary],
            IsVirtualItem = false,
            CollapseBoxSetItems = false,
            IncludeOwnedItems = true,
            EnableTotalRecordCount = true,
            Limit = 3
        };

    private string[] Explain(RecordedCommand query)
    {
        using var context = CreateDbContext();
        return QueryPlanRecorder.Explain(context, query);
    }

    // Plans this database's queries as SQLite would plan them on a real library's.
    private void UseLibraryStatistics()
    {
        using var context = CreateDbContext();
        var connection = context.Database.GetDbConnection();

        // ANALYZE creates the table the statistics live in.
        Execute(connection, "ANALYZE");
        Execute(connection, "DELETE FROM sqlite_stat1");
        foreach (var (table, index, stat) in _libraryStatistics)
        {
            Execute(connection, "INSERT INTO sqlite_stat1 (tbl, idx, stat) VALUES (@table, @index, @stat)", ("@table", table), ("@index", index), ("@stat", stat));
        }

        // SQLite only reads its statistics again when it is told to.
        Execute(connection, "ANALYZE sqlite_schema");

        // An index left without statistics would be planned on a guess.
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_schema WHERE type = 'index' AND tbl_name IN ('AncestorIds', 'BaseItems', 'LinkedChildren', 'UserData')";
        using var reader = command.ExecuteReader();
        var indexes = new HashSet<string>();
        while (reader.Read())
        {
            indexes.Add(reader.GetString(0));
        }

        Assert.Equal(_libraryStatistics.Select(s => s.Index).ToHashSet(), indexes);
    }

    private void Seed(JellyfinDbContext context)
    {
        context.Users.AddRange(_user, _otherUser, _idleUser);

        AddLeaf(context, _movie, MovieType, MediaType.Video, "Movie");
        AddProgress(context, _user, _movie, minutesAfterFirstPlay: 0);

        AddLeaf(context, _playedMovie, MovieType, MediaType.Video, "Played movie");
        context.UserData.Add(new UserData
        {
            ItemId = _playedMovie,
            UserId = _user.Id,
            CustomDataKey = _playedMovie.ToString("N"),
            Played = true,
            LastPlayedDate = _firstPlay.AddMinutes(90),
            Item = null!,
            User = null!
        });

        AddLeaf(context, _untouchedMovie, MovieType, MediaType.Video, "Untouched movie");

        AddLeaf(context, _movieOfAnotherAccount, MovieType, MediaType.Video, "Someone else's movie");
        AddProgress(context, _otherUser, _movieOfAnotherAccount, minutesAfterFirstPlay: 80);

        AddLeaf(context, _book, AudioBookType, MediaType.Audio, "Book");
        AddProgress(context, _user, _book, minutesAfterFirstPlay: 10);

        AddLeaf(context, _olderVersion, MovieType, MediaType.Video, "Two versions");
        AddProgress(context, _user, _olderVersion, minutesAfterFirstPlay: 20);
        AddLeaf(context, _newerVersion, MovieType, MediaType.Video, "Two versions 4K", primaryVersionId: _olderVersion);
        AddProgress(context, _user, _newerVersion, minutesAfterFirstPlay: 30);

        AddLeaf(context, _untouchedPrimary, MovieType, MediaType.Video, "Alternate only");
        AddLeaf(context, _alternateInProgress, MovieType, MediaType.Video, "Alternate only 4K", primaryVersionId: _untouchedPrimary);
        AddProgress(context, _user, _alternateInProgress, minutesAfterFirstPlay: 40);

        AddLeaf(context, _episode, EpisodeType, MediaType.Video, "Episode 1");
        AddProgress(context, _user, _episode, minutesAfterFirstPlay: 50);
        AddLeaf(context, _untouchedEpisode, EpisodeType, MediaType.Video, "Episode 2");
        AddFolder(context, _season, SeasonType, "Season 1", _episode, _untouchedEpisode);
        AddFolder(context, _series, SeriesType, "Series", _season, _episode, _untouchedEpisode);

        AddLeaf(context, _playedEpisode, EpisodeType, MediaType.Video, "Half watched 1");
        context.UserData.Add(new UserData
        {
            ItemId = _playedEpisode,
            UserId = _user.Id,
            CustomDataKey = _playedEpisode.ToString("N"),
            Played = true,
            LastPlayedDate = _firstPlay.AddMinutes(95),
            Item = null!,
            User = null!
        });
        AddLeaf(context, _unplayedEpisode, EpisodeType, MediaType.Video, "Half watched 2");
        AddFolder(context, _halfWatchedSeries, SeriesType, "Half watched", _playedEpisode, _unplayedEpisode);

        // A folder that is neither a Series nor a Season is never resumable, whatever it holds, and progress
        // recorded against a folder itself does not make it resumable either.
        AddFolder(context, _plainFolder, FolderType, "Movies", _movie);
        AddProgress(context, _user, _plainFolder, minutesAfterFirstPlay: 99);

        context.SaveChanges();
    }

    private static void AddLeaf(JellyfinDbContext context, Guid id, string type, MediaType mediaType, string name, Guid? primaryVersionId = null)
        => context.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = type,
            Name = name,
            SortName = name,
            MediaType = mediaType.ToString(),

            // An alternate presents under its primary's key, which is what collapses the group in listings.
            PresentationUniqueKey = (primaryVersionId ?? id).ToString("N"),
            PrimaryVersionId = primaryVersionId,
            TopParentId = LibraryOf(type)
        });

    private static void AddFolder(JellyfinDbContext context, Guid id, string type, string name, params Guid[] descendants)
        => AddFolder(context, id, type, name, MediaType.Unknown, descendants);

    private static void AddFolder(JellyfinDbContext context, Guid id, string type, string name, MediaType mediaType, params Guid[] descendants)
    {
        context.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = type,
            Name = name,
            SortName = name,
            MediaType = mediaType.ToString(),
            PresentationUniqueKey = id.ToString("N"),
            IsFolder = true,
            TopParentId = LibraryOf(type)
        });

        // AncestorIds is a closure: one row per ancestor, not just the parent.
        foreach (var descendant in descendants)
        {
            context.AncestorIds.Add(new AncestorId { ItemId = descendant, ParentItemId = id, Item = null!, ParentItem = null! });
        }
    }

    private static Guid LibraryOf(string type)
        => type switch
        {
            SeriesType or SeasonType or EpisodeType => _showLibrary,
            AudioBookType => _bookLibrary,
            _ => _filmLibrary
        };

    private static void AddProgress(JellyfinDbContext context, User user, Guid itemId, int minutesAfterFirstPlay)
        => context.UserData.Add(new UserData
        {
            ItemId = itemId,
            UserId = user.Id,
            CustomDataKey = itemId.ToString("N"),
            PlaybackPositionTicks = TimeSpan.FromMinutes(10).Ticks,
            LastPlayedDate = _firstPlay.AddMinutes(minutesAfterFirstPlay),
            Item = null!,
            User = null!
        });
}
