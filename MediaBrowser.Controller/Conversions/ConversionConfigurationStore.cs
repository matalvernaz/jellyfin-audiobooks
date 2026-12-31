using System;
using MediaBrowser.Common.Configuration;

namespace MediaBrowser.Controller.Conversions
{
    /// <summary>
    /// The smaller copies' configuration under its key, refusing values out of range: the configuration API answers 400
    /// with the reason, and nothing is saved.
    /// </summary>
    public class ConversionConfigurationStore : ConfigurationStore, IValidatingConfiguration
    {
        /// <summary>
        /// The key the configuration is stored under, and the name of its file.
        /// </summary>
        public const string StoreKey = "echofinconversions";

        /// <summary>
        /// Initializes a new instance of the <see cref="ConversionConfigurationStore"/> class.
        /// </summary>
        public ConversionConfigurationStore()
        {
            Key = StoreKey;
            ConfigurationType = typeof(ConversionConfiguration);
        }

        /// <inheritdoc />
        public void Validate(object oldConfig, object newConfig)
        {
            var configuration = newConfig as ConversionConfiguration ?? throw new ArgumentException("Expected the smaller copies' configuration.", nameof(newConfig));
            if (configuration.Problem() is { } problem)
            {
                throw new ArgumentException(problem, nameof(newConfig));
            }
        }
    }
}
