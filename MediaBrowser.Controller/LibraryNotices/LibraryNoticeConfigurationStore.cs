using System;
using MediaBrowser.Common.Configuration;

namespace MediaBrowser.Controller.LibraryNotices
{
    /// <summary>
    /// The library notices' configuration under its key, refusing values out of range: the configuration API answers 400
    /// with the reason, and nothing is saved.
    /// </summary>
    public class LibraryNoticeConfigurationStore : ConfigurationStore, IValidatingConfiguration
    {
        /// <summary>
        /// The key the configuration is stored under, and the name of its file.
        /// </summary>
        public const string StoreKey = "librarynotices";

        /// <summary>
        /// Initializes a new instance of the <see cref="LibraryNoticeConfigurationStore"/> class.
        /// </summary>
        public LibraryNoticeConfigurationStore()
        {
            Key = StoreKey;
            ConfigurationType = typeof(LibraryNoticeConfiguration);
        }

        /// <inheritdoc />
        public void Validate(object oldConfig, object newConfig)
        {
            var configuration = newConfig as LibraryNoticeConfiguration ?? throw new ArgumentException("Expected the library notices' configuration.", nameof(newConfig));
            if (configuration.Problem() is { } problem)
            {
                throw new ArgumentException(problem, nameof(newConfig));
            }
        }
    }
}
