using System.Collections.Generic;
using MediaBrowser.Providers.Books.Audnexus;
using Xunit;

namespace Jellyfin.Providers.Tests.Audnexus
{
    /// <summary>
    /// Which cover a product record offers, for the books audnex.us does not carry.
    /// </summary>
    /// <remarks>
    /// The metadata already fell back to Audible's own product record and the
    /// cover did not, so those books had no artwork at all even though the
    /// record in hand carried one.
    /// </remarks>
    public class AudibleProductImageTests
    {
        [Fact]
        public void TheLargestCoverIsTaken()
        {
            var product = new AudibleProduct
            {
                ProductImages = new Dictionary<string, string>
                {
                    ["500"] = "https://example.invalid/500.jpg",
                    ["1024"] = "https://example.invalid/1024.jpg",
                    ["252"] = "https://example.invalid/252.jpg",
                }
            };

            Assert.Equal("https://example.invalid/1024.jpg", product.LargestImage);
        }

        /// <summary>Order in the dictionary decides nothing; the number does.</summary>
        [Fact]
        public void TheLastEntryIsNotAssumedToBeTheLargest()
        {
            var product = new AudibleProduct
            {
                ProductImages = new Dictionary<string, string>
                {
                    ["1024"] = "https://example.invalid/1024.jpg",
                    ["500"] = "https://example.invalid/500.jpg",
                }
            };

            Assert.Equal("https://example.invalid/1024.jpg", product.LargestImage);
        }

        [Fact]
        public void NoImagesIsNull()
        {
            Assert.Null(new AudibleProduct().LargestImage);
            Assert.Null(new AudibleProduct { ProductImages = new Dictionary<string, string>() }.LargestImage);
        }

        /// <summary>An entry with no URL is not a cover.</summary>
        [Fact]
        public void BlankEntriesAreSkipped()
        {
            var product = new AudibleProduct
            {
                ProductImages = new Dictionary<string, string>
                {
                    ["1024"] = "   ",
                    ["500"] = "https://example.invalid/500.jpg",
                }
            };

            Assert.Equal("https://example.invalid/500.jpg", product.LargestImage);
        }
    }
}
