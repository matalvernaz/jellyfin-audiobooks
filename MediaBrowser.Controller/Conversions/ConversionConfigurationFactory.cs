using System.Collections.Generic;
using MediaBrowser.Common.Configuration;

namespace MediaBrowser.Controller.Conversions
{
    /// <summary>
    /// Registers the smaller copies' configuration with the server's configuration store.
    /// </summary>
    public class ConversionConfigurationFactory : IConfigurationFactory
    {
        /// <inheritdoc />
        public IEnumerable<ConfigurationStore> GetConfigurations()
        {
            return new ConfigurationStore[] { new ConversionConfigurationStore() };
        }
    }
}
