using System;
using System.Collections.Generic;

namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// The describing service's report that audio description was added to some items.
/// </summary>
public class DescribedNoticeRequest
{
    /// <summary>
    /// Gets or sets the items now described, by id. With <see cref="Paths"/>, at most 500 in all.
    /// </summary>
    public IReadOnlyList<Guid>? ItemIds { get; set; }

    /// <summary>
    /// Gets or sets the items now described, by the path of their file as the server sees it; for a describing service,
    /// which knows its files and not the library's ids. With <see cref="ItemIds"/>, at most 500 in all.
    /// </summary>
    public IReadOnlyList<string>? Paths { get; set; }

    /// <summary>
    /// Gets or sets what to tell people, in one sentence of at most 600 characters.
    /// </summary>
    public string? Summary { get; set; }
}
