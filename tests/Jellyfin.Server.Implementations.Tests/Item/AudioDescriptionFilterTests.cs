using System;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.MatchCriteria;
using Jellyfin.Server.Implementations.Item;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// What counts as an audio-described track, run against the SQLite provider so the LIKE and
/// replace() translation is exercised rather than the predicate evaluated in memory.
/// </summary>
public sealed class AudioDescriptionFilterTests : SqliteDbTestFixture
{
    private const string MovieType = "MediaBrowser.Controller.Entities.Movies.Movie";
    private const string SeriesType = "MediaBrowser.Controller.Entities.TV.Series";
    private const string EpisodeType = "MediaBrowser.Controller.Entities.TV.Episode";

    /// <summary>
    /// Gets the titles a described track is written with. The bracketed and hyphenated forms are
    /// common in titles written by a tool; "AD" alone is what many files carry.
    /// </summary>
    public static TheoryData<string> DescribedTitles { get; } = new()
    {
        "AD",
        "ad",
        "AD 5.1",
        "Eng AD",
        "AD-English",
        "English (AD)",
        "English [AD]",
        "Audio Description",
        "AUDIO DESCRIPTION",
        "English Audio Descriptive",
        "Described Video",
        "Narration"
    };

    /// <summary>
    /// Gets titles that merely contain the letters. A substring test would claim every one of these,
    /// which is the whole reason the separators are substituted before the search.
    /// </summary>
    public static TheoryData<string> OtherTitles { get; } = new()
    {
        "English",
        "Stereo",
        "Surround",
        "Commentary",
        "Commentary by Dennis Dugan",
        "Radio Edit",
        "Adventure",
        "Bad Audio",
        "Road"
    };

    [Theory]
    [MemberData(nameof(DescribedTitles))]
    public void MatchingMediaOwnerIds_DescribedTitle_MatchesTheItem(string title)
    {
        var item = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, item, MovieType);
            AddAudio(ctx, item, 1, title);
            ctx.SaveChanges();
        }

        using (var ctx = CreateDbContext())
        {
            Assert.Contains(item, Described(ctx));
        }
    }

    [Theory]
    [MemberData(nameof(OtherTitles))]
    public void MatchingMediaOwnerIds_OtherTitle_DoesNotMatchTheItem(string title)
    {
        var item = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, item, MovieType);
            AddAudio(ctx, item, 1, title);
            ctx.SaveChanges();
        }

        using (var ctx = CreateDbContext())
        {
            Assert.DoesNotContain(item, Described(ctx));
        }
    }

    [Fact]
    public void MatchingMediaOwnerIds_UntitledTrack_DoesNotMatchTheItem()
    {
        var item = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, item, MovieType);
            AddAudio(ctx, item, 1, null);
            ctx.SaveChanges();
        }

        using (var ctx = CreateDbContext())
        {
            Assert.DoesNotContain(item, Described(ctx));
        }
    }

    [Fact]
    public void MatchingMediaOwnerIds_DescribedTitleOnASubtitle_DoesNotMatchTheItem()
    {
        var item = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, item, MovieType);
            AddStream(ctx, item, 1, MediaStreamTypeEntity.Subtitle, "Audio Description");
            ctx.SaveChanges();
        }

        using (var ctx = CreateDbContext())
        {
            Assert.DoesNotContain(item, Described(ctx));
        }
    }

    [Fact]
    public void MatchingMediaOwnerIds_OneDescribedTrackAmongMany_MatchesTheItemOnce()
    {
        var item = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, item, MovieType);
            AddAudio(ctx, item, 1, "English");
            AddAudio(ctx, item, 2, "Commentary");
            AddAudio(ctx, item, 3, "Audio Description");
            ctx.SaveChanges();
        }

        using (var ctx = CreateDbContext())
        {
            Assert.Equal(new[] { item }, Described(ctx));
        }
    }

    [Fact]
    public void GetFolderIdsMatching_OneDescribedEpisode_ReportsTheSeries()
    {
        // The partly-described case, which is most of them: a series is reported for one described
        // episode among many, because a listener wants to find the show and be told it is partial
        // rather than have it hidden.
        var series = Guid.NewGuid();
        var described = Guid.NewGuid();
        var plain = Guid.NewGuid();
        var otherSeries = Guid.NewGuid();
        var otherEpisode = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, series, SeriesType, isFolder: true);
            AddItem(ctx, otherSeries, SeriesType, isFolder: true);
            AddItem(ctx, described, EpisodeType);
            AddItem(ctx, plain, EpisodeType);
            AddItem(ctx, otherEpisode, EpisodeType);
            AddAudio(ctx, described, 1, "AD");
            AddAudio(ctx, plain, 1, "English");
            AddAudio(ctx, otherEpisode, 1, "English");
            AddAncestors(ctx, described, series);
            AddAncestors(ctx, plain, series);
            AddAncestors(ctx, otherEpisode, otherSeries);
            ctx.SaveChanges();
        }

        using (var ctx = CreateDbContext())
        {
            var folders = DescendantQueryHelper
                .GetFolderIdsMatching(ctx, new HasAudioDescription())
                .ToHashSet();

            Assert.Contains(series, folders);
            Assert.DoesNotContain(otherSeries, folders);
        }
    }

    [Fact]
    public void GetAudioDescriptionCoverage_PartlyDescribedSeries_CountsBothSides()
    {
        var series = Guid.NewGuid();
        var otherSeries = Guid.NewGuid();
        var described = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var plain = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var elsewhere = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, series, SeriesType, isFolder: true);
            AddItem(ctx, otherSeries, SeriesType, isFolder: true);
            foreach (var id in described)
            {
                AddItem(ctx, id, EpisodeType);
                AddAudio(ctx, id, 1, "AD");
                AddAncestors(ctx, id, series);
            }

            foreach (var id in plain)
            {
                AddItem(ctx, id, EpisodeType);
                AddAudio(ctx, id, 1, "English");
                AddAncestors(ctx, id, series);
            }

            AddItem(ctx, elsewhere, EpisodeType);
            AddAudio(ctx, elsewhere, 1, "AD");
            AddAncestors(ctx, elsewhere, otherSeries);
            ctx.SaveChanges();
        }

        var coverage = CreateBaseItemRepository(new ItemTypeLookup())
            .GetAudioDescriptionCoverage([series, otherSeries])
            .ToDictionary(c => c.Id);

        Assert.Equal(3, coverage[series].DescribedCount);
        Assert.Equal(5, coverage[series].TotalCount);
        Assert.Equal(1, coverage[otherSeries].DescribedCount);
        Assert.Equal(1, coverage[otherSeries].TotalCount);
    }

    /// <summary>
    /// An episode that has not aired is a row in the database and not a file, so counting it would
    /// report a fully described show as partial for the rest of its run.
    /// </summary>
    [Fact]
    public void GetAudioDescriptionCoverage_UnairedEpisode_IsNotCounted()
    {
        var series = Guid.NewGuid();
        var aired = Guid.NewGuid();
        var unaired = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            AddItem(ctx, series, SeriesType, isFolder: true);
            AddItem(ctx, aired, EpisodeType);
            AddAudio(ctx, aired, 1, "Audio Description");
            AddAncestors(ctx, aired, series);
            AddItem(ctx, unaired, EpisodeType, isVirtual: true);
            AddAncestors(ctx, unaired, series);
            ctx.SaveChanges();
        }

        var coverage = CreateBaseItemRepository(new ItemTypeLookup())
            .GetAudioDescriptionCoverage([series]);

        Assert.Equal(1, Assert.Single(coverage).TotalCount);
        Assert.Equal(1, coverage[0].DescribedCount);
    }

    [Fact]
    public void GetAudioDescriptionCoverage_NoFolders_AsksNothing()
    {
        Assert.Empty(CreateBaseItemRepository(new ItemTypeLookup())
            .GetAudioDescriptionCoverage([]));
    }

    private static Guid[] Described(JellyfinDbContext context)
        => DescendantQueryHelper
            .MatchingMediaOwnerIds(context, new HasAudioDescription())
            .ToArray();

    private static void AddItem(
        JellyfinDbContext context, Guid id, string type, bool isFolder = false, bool isVirtual = false)
        => context.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = type,
            Name = type + " " + id,
            IsFolder = isFolder,
            IsVirtualItem = isVirtual
        });

    private static void AddAudio(JellyfinDbContext context, Guid itemId, int streamIndex, string? title)
        => AddStream(context, itemId, streamIndex, MediaStreamTypeEntity.Audio, title);

    private static void AddStream(JellyfinDbContext context, Guid itemId, int streamIndex, MediaStreamTypeEntity type, string? title)
        => context.MediaStreamInfos.Add(new MediaStreamInfo
        {
            ItemId = itemId,
            StreamIndex = streamIndex,
            StreamType = type,
            Title = title,
            Item = null!
        });

    private static void AddAncestors(JellyfinDbContext context, Guid itemId, params Guid[] ancestorIds)
    {
        foreach (var ancestorId in ancestorIds)
        {
            context.AncestorIds.Add(new AncestorId
            {
                ItemId = itemId,
                ParentItemId = ancestorId,
                Item = null!,
                ParentItem = null!
            });
        }
    }
}
