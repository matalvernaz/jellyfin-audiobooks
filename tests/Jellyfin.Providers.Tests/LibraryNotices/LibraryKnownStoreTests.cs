using System;
using System.IO;
using System.Linq;
using MediaBrowser.Providers.LibraryNotices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Providers.Tests.LibraryNotices
{
    /// <summary>
    /// The record of what the library has had: it outlives a restart, it is written whole, and a record of another
    /// shape is put aside (never deleted) and begun again, since all of it can be had again from the library.
    /// </summary>
    public sealed class LibraryKnownStoreTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "libraryknown-" + Guid.NewGuid().ToString("N"));

        public LibraryKnownStoreTests()
        {
            Directory.CreateDirectory(_folder);
        }

        private string FilePath => Path.Combine(_folder, LibraryKnownStore.FileName);

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        /// <summary>What is noted is known after a restart, and only what is noted.</summary>
        [Fact]
        public void WhatIsNotedIsKnownAfterARestart()
        {
            var store = new LibraryKnownStore(FilePath, NullLogger.Instance);
            store.Load();
            Assert.Equal(2, store.Note(new[] { "film tmdb:1", "episode tvdb:2 1 1" }));
            Assert.Equal(0, store.Note(new[] { "film tmdb:1" }));
            store.Save();

            var again = new LibraryKnownStore(FilePath, NullLogger.Instance);
            Assert.Equal(2, again.Load());
            Assert.True(again.AnyKnown(new[] { "film imdb:tt9", "film tmdb:1" }));
            Assert.False(again.AnyKnown(new[] { "film tmdb:2" }));
        }

        /// <summary>The file is written whole and sorted, and no half-written copy is left beside it.</summary>
        [Fact]
        public void TheRecordIsWrittenWholeAndSorted()
        {
            var store = new LibraryKnownStore(FilePath, NullLogger.Instance);
            store.Load();
            store.Note(new[] { "show tvdb:9", "book asin:b1", "film tmdb:5" });
            store.Save();

            Assert.Equal(new[] { "book asin:b1", "film tmdb:5", "show tvdb:9" }, File.ReadAllLines(FilePath));
            Assert.False(File.Exists(FilePath + ".saving"));
        }

        /// <summary>
        /// A record with a line it never writes (cut short, written over) is put aside, kept, and begun again empty;
        /// the server fills it again from the library before anything is weighed.
        /// </summary>
        [Fact]
        public void ARecordOfAnotherShapeIsPutAsideAndBegunAgain()
        {
            File.WriteAllLines(FilePath, new[] { "film tmdb:1", "garbage\u0000line" });

            var store = new LibraryKnownStore(FilePath, NullLogger.Instance);

            Assert.Equal(0, store.Load());
            Assert.False(store.AnyKnown(new[] { "film tmdb:1" }));
            Assert.False(File.Exists(FilePath));
            var aside = Assert.Single(Directory.GetFiles(_folder, LibraryKnownStore.FileName + ".unreadable-*"));
            Assert.Contains("film tmdb:1", File.ReadAllLines(aside));
        }

        /// <summary>Nothing is answered before the record is read: weighing before it would call everything new.</summary>
        [Fact]
        public void NothingIsAnsweredBeforeTheRecordIsRead()
        {
            var store = new LibraryKnownStore(FilePath, NullLogger.Instance);

            Assert.Throws<InvalidOperationException>(() => store.AnyKnown(new[] { "film tmdb:1" }));
            Assert.Throws<InvalidOperationException>(() => store.Note(new[] { "film tmdb:1" }));
            Assert.Equal(0, Directory.GetFiles(_folder).Length);
        }
    }
}
