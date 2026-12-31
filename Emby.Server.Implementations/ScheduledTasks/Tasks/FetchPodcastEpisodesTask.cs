using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;

namespace Emby.Server.Implementations.ScheduledTasks.Tasks;

/// <summary>
/// Fetches the episodes each followed podcast's feed has published since the last pass.
/// </summary>
public class FetchPodcastEpisodesTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly IPodcastFetcher _fetcher;
    private readonly ILocalizationManager _localization;

    /// <summary>
    /// Initializes a new instance of the <see cref="FetchPodcastEpisodesTask"/> class.
    /// </summary>
    /// <param name="fetcher">The podcast fetcher.</param>
    /// <param name="localization">The localization manager, for the category name.</param>
    public FetchPodcastEpisodesTask(IPodcastFetcher fetcher, ILocalizationManager localization)
    {
        _fetcher = fetcher;
        _localization = localization;
    }

    /// <inheritdoc />
    public string Name => "Fetch new podcast episodes";

    /// <inheritdoc />
    public string Description => "Downloads the episodes each followed podcast's feed has published since the last pass into the podcast's folder, and any back catalogue still on order.";

    /// <inheritdoc />
    public string Category => _localization.GetLocalizedString("TasksLibraryCategory");

    /// <inheritdoc />
    public string Key => "FetchPodcastEpisodes";

    /// <inheritdoc />
    public bool IsHidden => false;

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public bool IsLogged => true;

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromHours(6).Ticks
        };
    }

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        return _fetcher.FetchAllAsync(progress, cancellationToken);
    }
}
