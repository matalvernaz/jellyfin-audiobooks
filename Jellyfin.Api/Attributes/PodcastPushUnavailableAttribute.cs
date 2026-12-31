using MediaBrowser.Controller.Podcasts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Api.Attributes;

/// <summary>
/// Answers 503 with the reason when the new-episode notification settings cannot be read or saved, rather than the
/// 500 an unhandled error gives: nothing was changed, and trying again later may work.
/// </summary>
public sealed class PodcastPushUnavailableAttribute : ExceptionFilterAttribute
{
    /// <inheritdoc />
    public override void OnException(ExceptionContext context)
    {
        if (context?.Exception is PodcastPushUnavailableException unavailable)
        {
            context.Result = new ObjectResult(unavailable.Message) { StatusCode = StatusCodes.Status503ServiceUnavailable };
            context.ExceptionHandled = true;
        }
    }
}
