using System.Collections.Generic;
using MediaBrowser.Common.Configuration;

namespace MediaBrowser.Controller.LibraryNotices
{
    /// <summary>
    /// Registers the library notices' configuration with the server's configuration store.
    /// </summary>
    public class LibraryNoticeConfigurationFactory : IConfigurationFactory
    {
        /// <inheritdoc />
        public IEnumerable<ConfigurationStore> GetConfigurations()
        {
            return new ConfigurationStore[] { new LibraryNoticeConfigurationStore() };
        }
    }
}
