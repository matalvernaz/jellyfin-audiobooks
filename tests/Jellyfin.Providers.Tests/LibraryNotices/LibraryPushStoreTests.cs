using System;
using System.IO;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.LibraryNotices;
using MediaBrowser.Providers.LibraryNotices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Providers.Tests.LibraryNotices
{
    /// <summary>
    /// The library switches' own file: every switch off until turned on, a change touching only the switches it names,
    /// each user's their own, private on disk, and an unreadable file never started over.
    /// </summary>
    public sealed class LibraryPushStoreTests : IDisposable
    {
        private static readonly DateTime _now = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "librarypush-" + Guid.NewGuid().ToString("N"));
        private readonly Guid _alice = Guid.NewGuid();
        private readonly Guid _bob = Guid.NewGuid();

        public LibraryPushStoreTests()
        {
            Directory.CreateDirectory(_folder);
        }

        private string FilePath => Path.Combine(_folder, LibraryPushStore.FileName);

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private LibraryPushStore Store() => new(FilePath, NullLogger.Instance);

        /// <summary>Every switch is off for somebody who never turned one on, and nothing is written for them.</summary>
        [Fact]
        public void EverySwitchIsOffUntilTurnedOn()
        {
            var switches = Store().SwitchesOf(_alice);

            Assert.False(switches.Episodes || switches.Films || switches.Shows || switches.Books || switches.Described);
            Assert.False(File.Exists(FilePath));
        }

        /// <summary>A change sets the switches it names and leaves the others as they were, across a restart.</summary>
        [Fact]
        public void AChangeTouchesOnlyTheSwitchesItNames()
        {
            var store = Store();
            store.Change(_alice, new LibraryPushSwitchesUpdate { Films = true }, _now);
            store.Change(_alice, new LibraryPushSwitchesUpdate { Episodes = true, Books = true }, _now);
            store.Change(_alice, new LibraryPushSwitchesUpdate { Books = false }, _now);

            var switches = Store().SwitchesOf(_alice);

            Assert.True(switches.Films);
            Assert.True(switches.Episodes);
            Assert.False(switches.Books);
            Assert.False(switches.Shows);
            Assert.False(switches.Described);
        }

        /// <summary>One user's switches are theirs alone, and somebody with every switch off is nobody to tell.</summary>
        [Fact]
        public void EachUsersSwitchesAreTheirOwn()
        {
            var store = Store();
            store.Change(_alice, new LibraryPushSwitchesUpdate { Described = true }, _now);
            store.Change(_bob, new LibraryPushSwitchesUpdate { Films = true }, _now);
            store.Change(_bob, new LibraryPushSwitchesUpdate { Films = false }, _now);

            Assert.True(store.SwitchesOf(_alice).Described);
            Assert.False(store.SwitchesOf(_bob).Described);
            var everyone = store.Everyone();
            var only = Assert.Single(everyone);
            Assert.Equal(_alice, only.UserId);
        }

        /// <summary>Users no longer on the server are dropped.</summary>
        [Fact]
        public void UsersNoLongerHereAreDropped()
        {
            var store = Store();
            store.Change(_alice, new LibraryPushSwitchesUpdate { Films = true }, _now);
            store.Change(_bob, new LibraryPushSwitchesUpdate { Films = true }, _now);

            Assert.Equal(1, store.Prune(user => user.Equals(_alice)));
            Assert.Equal(_alice, Assert.Single(Store().Everyone()).UserId);
        }

        /// <summary>The file is private from the start: who wants to hear about what is nobody else's business.</summary>
        [Fact]
        public void TheFileIsPrivate()
        {
            Store().Change(_alice, new LibraryPushSwitchesUpdate { Films = true }, _now);

            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
            }
        }

        /// <summary>
        /// Every episode on its own is kept as the user's choice while their episodes switch is off, and is theirs again
        /// when they turn it on; it sends nothing by itself, so it never makes them somebody who is told anything. With
        /// it off too, the entry goes.
        /// </summary>
        [Fact]
        public void EveryEpisodeOnItsOwnIsKeptWithEverythingElseOff()
        {
            var store = Store();
            store.Change(_alice, new LibraryPushSwitchesUpdate { Episodes = true, EachEpisode = true }, _now);
            store.Change(_alice, new LibraryPushSwitchesUpdate { Episodes = false }, _now);

            Assert.True(Store().SwitchesOf(_alice).EachEpisode);
            Assert.Empty(Store().Everyone());

            store.Change(_alice, new LibraryPushSwitchesUpdate { Episodes = true }, _now);
            var back = Store().SwitchesOf(_alice);
            Assert.True(back.Episodes && back.EachEpisode);
            Assert.True(Assert.Single(Store().Everyone()).EachEpisode);

            // Changed alone, it is saved alone.
            store.Change(_alice, new LibraryPushSwitchesUpdate { EachEpisode = false }, _now);
            Assert.False(Store().SwitchesOf(_alice).EachEpisode);
            Assert.True(Store().SwitchesOf(_alice).Episodes);

            store.Change(_alice, new LibraryPushSwitchesUpdate { Episodes = false }, _now);
            Assert.DoesNotContain(_alice.ToString(), File.ReadAllText(FilePath), StringComparison.Ordinal);
        }

        /// <summary>
        /// A file that cannot be read is left exactly as it is: nothing is answered or saved over it, and it is read
        /// again next time (the podcast switches' rule, review 2026-10-29).
        /// </summary>
        [Fact]
        public void AnUnreadableFileIsLeftAloneAndNothingIsSavedOverIt()
        {
            File.WriteAllText(FilePath, "<LibraryPushState><Users><LibraryPushUser>");
            var store = Store();

            Assert.Throws<PodcastPushUnavailableException>(() => store.SwitchesOf(_alice));
            Assert.Throws<PodcastPushUnavailableException>(() => store.Change(_alice, new LibraryPushSwitchesUpdate { Films = true }, _now));
            Assert.Equal("<LibraryPushState><Users><LibraryPushUser>", File.ReadAllText(FilePath));

            File.Delete(FilePath);
            Assert.False(store.SwitchesOf(_alice).Films);
        }
    }
}
