using System.Linq;
using Emby.Naming.AudioBook;
using Emby.Naming.Common;
using MediaBrowser.Model.IO;
using Xunit;

namespace Jellyfin.Naming.Tests.AudioBook
{
    /// <summary>
    /// Grouping checked against the file layouts that actually break today, taken
    /// verbatim from a real library where 71 folders of parts produce 622 rows.
    /// </summary>
    public class RealLibraryTests
    {
        private readonly NamingOptions _namingOptions = new NamingOptions();

        private static FileSystemMetadata File(string path)
            => new FileSystemMetadata { FullName = path, IsDirectory = false };

        [Fact]
        public void DashNumberedParts_GroupIntoOneBook()
        {
            var files = Enumerable.Range(1, 48)
                .Select(n => File($"/media/books/Jakob H. Greif - Apocalypse Redux, Book One/Apocalypse Redux, Book One - {n:D2}.m4b"))
                .ToList();

            var result = new AudioBookListResolver(_namingOptions).Resolve(files).ToList();

            Assert.Single(result);
            Assert.Equal(48, result[0].Files.Count);
        }

        [Fact]
        public void HyphenNumberedOggParts_GroupIntoOneBook()
        {
            var files = Enumerable.Range(1, 238)
                .Select(n => File($"/media/books/Temple Grandin/Animals in Translation/Animals in Translation-{n:D2}.ogg"))
                .ToList();

            var result = new AudioBookListResolver(_namingOptions).Resolve(files).ToList();

            Assert.Single(result);
            Assert.Equal(238, result[0].Files.Count);
        }

        [Fact]
        public void CdPrefixedParts_GroupIntoOneBook()
        {
            var files = Enumerable.Range(1, 20)
                .Select(n => File($"/media/downloads/Grandin, Temple - Animals in Translation/Animals in Translation CD1 - {n:D2}.ogg"))
                .ToList();

            var result = new AudioBookListResolver(_namingOptions).Resolve(files).ToList();

            Assert.Single(result);
            Assert.Equal(20, result[0].Files.Count);
        }

        [Fact]
        public void ASingleFileBookStaysOneBook()
        {
            var files = new[] { File("/media/books/01 - Storm Front/Storm Front.m4b") };

            var result = new AudioBookListResolver(_namingOptions).Resolve(files).ToList();

            Assert.Single(result);
            Assert.Single(result[0].Files);
        }
    }
}
