using System.Collections.Generic;
using MediaBrowser.Common.Configuration;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// Registers the podcast fetch configuration under its key.
    /// </summary>
    public class PodcastFetchConfigurationStore : IConfigurationFactory
    {
        /// <summary>
        /// The key the configuration is stored under.
        /// </summary>
        public const string Key = "podcasts";

        /// <inheritdoc />
        public IEnumerable<ConfigurationStore> GetConfigurations()
        {
            return new[]
            {
                new ConfigurationStore
                {
                    Key = Key,
                    ConfigurationType = typeof(PodcastFetchConfiguration)
                }
            };
        }
    }
}
