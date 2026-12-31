using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

/// <summary>
/// Runs the audiobook aggregate tests on their own, after everything else.
/// </summary>
/// <remarks>
/// They set BaseItem's static LibraryManager, ConfigurationManager and
/// MediaSourceManager, which the TMDb and IMDb URL tests and the subtitle and
/// media-info resolver tests set too, from three different collections. Run
/// beside any of them, each replaced the others' mocks mid-test: on
/// 2026-09-24 four full runs failed three different tests, none of them
/// anything to do with what had changed.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AudioBookAggregateCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "AudioBookAggregate";
}
