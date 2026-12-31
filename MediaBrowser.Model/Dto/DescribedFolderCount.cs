using System;

namespace MediaBrowser.Model.Dto;

/// <summary>
/// How much of one folder's contents is audio described.
/// </summary>
public class DescribedFolderCount
{
    /// <summary>
    /// Gets or sets the folder id.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Gets or sets how many of its countable descendants carry a described track.
    /// </summary>
    public int DescribedCount { get; set; }

    /// <summary>
    /// Gets or sets how many countable descendants it has at all.
    /// </summary>
    public int TotalCount { get; set; }
}
