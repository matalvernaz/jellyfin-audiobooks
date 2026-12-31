using System;
using System.Collections.Generic;
using System.Linq;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Sorting;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library.LibraryManager;

/// <summary>
/// Covers reading the Person of many names at once: every name is answered as GetPerson answers it,
/// and the repository is asked once however many names there are.
/// </summary>
[Collection("LibraryManagerTests")]
public sealed class GetPeopleByNamesTests : IDisposable
{
    private const string UnusableName = "A name the file system refuses";

    private static readonly string[] _twoKnownAndOneUnknown = ["Ada Lovelace", "Grace Hopper", "Nobody Known"];
    private static readonly string[] _oneNameSpelledTwoWays = ["Ada Lovelace", "ADA LOVELACE"];
    private static readonly string[] _oneNameTwice = ["Ada Lovelace", "Ada Lovelace"];
    private static readonly string[] _oneName = ["Ada Lovelace"];
    private static readonly string[] _unusableNameThenAGoodOne = [UnusableName, "Ada Lovelace"];

    private readonly Emby.Server.Implementations.Library.LibraryManager _libraryManager;
    private readonly Mock<IItemRepository> _itemRepository;
    private readonly Dictionary<Guid, BaseItem> _stored = [];
    private readonly List<IReadOnlyList<Guid>> _batchesAskedFor = [];
    private readonly ServerConfiguration _configuration = new();
    private readonly IServerConfigurationManager? _previousConfigurationManager;
    private readonly IFileSystem? _previousFileSystem;

    public GetPeopleByNamesTests()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());

        var configurationManager = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configurationManager.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        configurationManager.Setup(c => c.ApplicationPaths.PeoplePath).Returns("/data/metadata/People");
        configurationManager.Setup(c => c.Configuration).Returns(_configuration);

        // The repository answers from _stored both ways, so a test can compare the two reads.
        _itemRepository = fixture.Freeze<Mock<IItemRepository>>();
        _itemRepository
            .Setup(r => r.RetrieveItem(It.IsAny<Guid>()))
            .Returns<Guid>(id => _stored.GetValueOrDefault(id)!);
        _itemRepository
            .Setup(r => r.RetrieveItems(It.IsAny<IReadOnlyList<Guid>>()))
            .Returns<IReadOnlyList<Guid>>(ids =>
            {
                _batchesAskedFor.Add(ids);
                return ids.Where(_stored.ContainsKey).Select(id => _stored[id]).ToArray();
            });

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetValidFilename(It.IsAny<string>())).Returns<string>(name => name);
        fileSystem.Setup(f => f.GetValidFilename(UnusableName)).Throws(new InvalidOperationException("refused"));

        _libraryManager = fixture.Build<Emby.Server.Implementations.Library.LibraryManager>()
            .Do(s => s.AddParts(
                fixture.Create<IEnumerable<IResolverIgnoreRule>>(),
                [],
                fixture.Create<IEnumerable<IIntroProvider>>(),
                fixture.Create<IEnumerable<IBaseItemComparer>>(),
                fixture.Create<IEnumerable<ILibraryPostScanTask>>()))
            .Create();

        // A person's id comes from its path, which BaseItem works out through process-wide statics;
        // restored in Dispose.
        _previousConfigurationManager = BaseItem.ConfigurationManager;
        _previousFileSystem = BaseItem.FileSystem;
        BaseItem.ConfigurationManager = configurationManager.Object;
        BaseItem.FileSystem = fileSystem.Object;
    }

    public void Dispose()
    {
        BaseItem.ConfigurationManager = _previousConfigurationManager!;
        BaseItem.FileSystem = _previousFileSystem!;
    }

    [Fact]
    public void GetPeopleByNames_ManyNames_AsksTheRepositoryOnce()
    {
        var ada = Store("Ada Lovelace");
        var grace = Store("Grace Hopper");

        var people = _libraryManager.GetPeopleByNames(_twoKnownAndOneUnknown);

        Assert.Equal(2, people.Count);
        Assert.Same(ada, people["Ada Lovelace"]);
        Assert.Same(grace, people["Grace Hopper"]);
        Assert.False(people.ContainsKey("Nobody Known"));

        var batch = Assert.Single(_batchesAskedFor);
        Assert.Equal(_twoKnownAndOneUnknown.Select(_libraryManager.GetPersonId).Order(), batch.Order());
        _itemRepository.Verify(r => r.RetrieveItem(It.IsAny<Guid>()), Times.Never);
    }

    [Theory]
    [InlineData("Ada Lovelace")]
    [InlineData("ada lovelace")]
    [InlineData("ADA LOVELACE")]
    [InlineData("Nobody Known")]
    public void GetPeopleByNames_AnyName_IsAnsweredAsGetPersonAnswersIt(string name)
    {
        Store("Ada Lovelace");

        var alone = _libraryManager.GetPerson(name);
        string[] names = [name, "Somebody Else"];
        var together = _libraryManager.GetPeopleByNames(names).GetValueOrDefault(name);

        Assert.Same(alone, together);
    }

    [Fact]
    public void GetPeopleByNames_SpellingsThatShareAPerson_EachGetItAndItIsReadOnce()
    {
        // By-name ids ignore case unless the server is set otherwise, so both spellings are one item.
        var ada = Store("Ada Lovelace");

        var people = _libraryManager.GetPeopleByNames(_oneNameSpelledTwoWays);

        Assert.Same(ada, people["Ada Lovelace"]);
        Assert.Same(ada, people["ADA LOVELACE"]);
        Assert.Single(Assert.Single(_batchesAskedFor));
    }

    [Fact]
    public void GetPeopleByNames_ServerKeepsCaseInByNameIds_SpellingsAreDifferentPeople()
    {
        // With normalised by-name ids switched off the two spellings are two items, and one exists.
        _configuration.EnableNormalizedItemByNameIds = false;
        var ada = Store("Ada Lovelace");

        var people = _libraryManager.GetPeopleByNames(_oneNameSpelledTwoWays);

        Assert.Same(ada, Assert.Single(people).Value);
        Assert.False(people.ContainsKey("ADA LOVELACE"));
        Assert.Equal(2, Assert.Single(_batchesAskedFor).Count);
    }

    [Fact]
    public void GetPeopleByNames_NameAskedForTwice_IsReadOnce()
    {
        Store("Ada Lovelace");

        var people = _libraryManager.GetPeopleByNames(_oneNameTwice);

        Assert.Single(people);
        Assert.Single(Assert.Single(_batchesAskedFor));
    }

    [Fact]
    public void GetPeopleByNames_ItemUnderTheIdIsNotAPerson_IsLeftOut()
    {
        var id = _libraryManager.GetPersonId("Ada Lovelace");
        _stored[id] = new Genre { Id = id, Name = "Ada Lovelace" };

        var people = _libraryManager.GetPeopleByNames(_oneName);

        Assert.Empty(people);
    }

    [Fact]
    public void GetPeopleByNames_NoNames_AsksTheRepositoryNothing()
    {
        var people = _libraryManager.GetPeopleByNames([]);

        Assert.Empty(people);
        Assert.Empty(_batchesAskedFor);
    }

    [Fact]
    public void GetPeopleByNames_NameThatCannotBeUsed_DoesNotCostTheOthersTheirPeople()
    {
        var ada = Store("Ada Lovelace");

        var people = _libraryManager.GetPeopleByNames(_unusableNameThenAGoodOne);

        Assert.Same(ada, Assert.Single(people).Value);
    }

    private Person Store(string name)
    {
        var person = new Person { Id = _libraryManager.GetPersonId(name), Name = name };
        _stored[person.Id] = person;
        return person;
    }
}
