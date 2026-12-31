using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers reading several items in one go: each comes back as the single read returns it, and the
/// number of queries does not grow with the number of items asked for. That second half is the point.
/// A page of films carries thousands of people, and reading their items one by one was most of the
/// time such a page took.
/// </summary>
public sealed class BaseItemRepositoryRetrieveItemsTests : SqliteDbTestFixture
{
    private const int PersonCount = 40;

    private readonly QueryPlanRecorder _recorder;
    private readonly BaseItemRepository _repository;
    private readonly Guid[] _people = Enumerable.Range(0, PersonCount).Select(_ => Guid.NewGuid()).ToArray();
    private readonly Guid _movie = Guid.NewGuid();

    public BaseItemRepositoryRetrieveItemsTests()
        : this(new QueryPlanRecorder())
    {
    }

    private BaseItemRepositoryRetrieveItemsTests(QueryPlanRecorder recorder)
        : base(recorder)
    {
        _recorder = recorder;

        var itemTypeLookup = new ItemTypeLookup();
        _repository = CreateBaseItemRepository(itemTypeLookup);

        using var context = CreateDbContext();
        for (var index = 0; index < _people.Length; index++)
        {
            context.BaseItems.Add(CreatePerson(_people[index], itemTypeLookup.BaseItemKindNames[BaseItemKind.Person]!, index));
        }

        context.BaseItems.Add(new BaseItemEntity
        {
            Id = _movie,
            Type = itemTypeLookup.BaseItemKindNames[BaseItemKind.Movie]!,
            Name = "Big Buck Bunny",
            Path = "/movies/Big Buck Bunny/bbb.mp4"
        });
        context.SaveChanges();
    }

    [Fact]
    public void RetrieveItems_ReturnsEachItemAsRetrieveItemDoes()
    {
        var together = _repository.RetrieveItems([.. _people, _movie]).ToDictionary(item => item.Id);

        Assert.Equal(PersonCount + 1, together.Count);
        foreach (var id in _people.Append(_movie))
        {
            var alone = _repository.RetrieveItem(id);
            var item = together[id];

            Assert.NotNull(alone);
            Assert.IsType(alone.GetType(), item);
            Assert.Equal(alone.Name, item.Name);
            Assert.Equal(alone.Path, item.Path);
            Assert.Equal(alone.ProviderIds.OrderBy(pair => pair.Key), item.ProviderIds.OrderBy(pair => pair.Key));
            Assert.Equal(
                alone.ImageInfos.Select(image => (image.Type, image.Path, image.DateModified)),
                item.ImageInfos.Select(image => (image.Type, image.Path, image.DateModified)));
        }
    }

    [Fact]
    public void RetrieveItems_LoadsWhatAPersonIsDrawnFrom()
    {
        var person = Assert.IsType<Person>(Assert.Single(_repository.RetrieveItems([_people[3]])));

        Assert.Equal("Person 3", person.Name);
        Assert.Equal("/metadata/People/P/Person 3/folder.jpg", Assert.Single(person.ImageInfos).Path);
        Assert.Equal("tmdb-3", person.ProviderIds["Tmdb"]);
        Assert.Equal("imdb-3", person.ProviderIds["Imdb"]);
    }

    [Fact]
    public void RetrieveItems_IdWithNoItem_IsLeftOut()
    {
        var found = _repository.RetrieveItems([_people[0], Guid.NewGuid()]);

        Assert.Equal(_people[0], Assert.Single(found).Id);
    }

    [Fact]
    public void RetrieveItems_NoIds_ReturnsNothingWithoutAskingTheDatabase()
    {
        _recorder.Commands.Clear();

        var found = _repository.RetrieveItems([]);

        Assert.Empty(found);
        Assert.Empty(_recorder.Commands);
    }

    [Fact]
    public void RetrieveItems_ManyItems_TakeNoMoreQueriesThanTwo()
    {
        _recorder.Commands.Clear();
        _repository.RetrieveItems(_people[..2]);
        var queriesForTwo = _recorder.Commands.Count;

        _recorder.Commands.Clear();
        var found = _repository.RetrieveItems(_people);
        var queriesForAll = _recorder.Commands.Count;

        _recorder.Commands.Clear();
        foreach (var id in _people)
        {
            _repository.RetrieveItem(id);
        }

        var queriesOneByOne = _recorder.Commands.Count;

        Assert.Equal(PersonCount, found.Count);
        Assert.Equal(queriesForTwo, queriesForAll);
        // The comparison this exists for: one at a time is a query for each item at the very least.
        Assert.True(queriesOneByOne >= PersonCount, $"Expected at least {PersonCount} single reads, saw {queriesOneByOne}.");
        Assert.True(queriesForAll < PersonCount, $"Reading {PersonCount} items together took {queriesForAll} queries.");
    }

    private static BaseItemEntity CreatePerson(Guid id, string typeName, int index)
    {
        var name = FormattableString.Invariant($"Person {index}");
        var person = new BaseItemEntity
        {
            Id = id,
            Type = typeName,
            Name = name,
            Path = "/metadata/People/P/" + name
        };

        person.Images =
        [
            new BaseItemImageInfo
            {
                Id = Guid.NewGuid(),
                ItemId = id,
                Item = person,
                ImageType = ImageInfoImageType.Primary,
                Path = "/metadata/People/P/" + name + "/folder.jpg",
                DateModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(index)
            }
        ];
        person.Provider = new List<BaseItemProvider>
        {
            new() { ItemId = id, Item = person, ProviderId = "Tmdb", ProviderValue = FormattableString.Invariant($"tmdb-{index}") },
            new() { ItemId = id, Item = person, ProviderId = "Imdb", ProviderValue = FormattableString.Invariant($"imdb-{index}") }
        };

        return person;
    }
}
