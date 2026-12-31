using System.Collections.Generic;
using MediaBrowser.Common.Configuration;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Registers what the chapter comparisons came to under its key.
    /// </summary>
    public class AudibleChapterShapeConfigurationStore : IConfigurationFactory
    {
        /// <summary>
        /// The key the records are stored under.
        /// </summary>
        public const string Key = "audiblechapters";

        /// <inheritdoc />
        public IEnumerable<ConfigurationStore> GetConfigurations()
        {
            return new[]
            {
                new ConfigurationStore
                {
                    Key = Key,
                    ConfigurationType = typeof(AudibleChapterShapeConfiguration)
                }
            };
        }
    }
}
