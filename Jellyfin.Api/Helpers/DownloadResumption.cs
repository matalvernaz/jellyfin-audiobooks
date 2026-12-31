using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Api.Helpers;

/// <summary>
/// What lets a client carry on with a download that was cut off instead of fetching the whole file again: the file's
/// strong entity tag, and telling a request that carries on from one that starts.
/// </summary>
public static class DownloadResumption
{
    /// <summary>
    /// Gets a strong entity tag for a file as it is on the disk now: its length and the time it was last written, so a
    /// file replaced or rewritten under the same item gets another one and is never joined to the old one's bytes.
    /// </summary>
    /// <param name="file">The file, links already followed.</param>
    /// <returns>The tag, or null when there is no file to tag.</returns>
    public static EntityTagHeaderValue? EntityTagFor(FileInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);

        if (!file.Exists)
        {
            return null;
        }

        var tag = string.Create(CultureInfo.InvariantCulture, $"\"{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}\"");
        return new EntityTagHeaderValue(tag);
    }

    /// <summary>
    /// Whether a request carries on with a file part of which the client already has: it asks from past the start, and
    /// if it names the file it began with, that is still this one. Otherwise the whole file is sent, which is a start.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="current">The file's entity tag now.</param>
    /// <returns><c>true</c> if the request carries on with a download.</returns>
    public static bool IsContinuation(HttpRequest request, EntityTagHeaderValue? current)
    {
        ArgumentNullException.ThrowIfNull(request);

        var headers = request.GetTypedHeaders();
        if (headers.Range is not { Ranges.Count: 1 } range || range.Ranges.First().From is not > 0)
        {
            return false;
        }

        var began = headers.IfRange?.EntityTag;
        return began is null || (current is not null && began.Compare(current, useStrongComparison: true));
    }
}
