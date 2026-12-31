using System;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// One of the server's own notices about something in the library, which opens that thing when tapped.
    /// </summary>
    /// <remarks>
    /// Shaped like a new-episode notification (the item and the server, no kind), so the app opens it as it opens one of
    /// those; unlike a notice from another service, nothing in it is taken from outside the server.
    /// </remarks>
    public class ItemNotice
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ItemNotice"/> class.
        /// </summary>
        /// <param name="title">The notification's title.</param>
        /// <param name="body">The notification's text.</param>
        /// <param name="itemId">The library item a tap opens.</param>
        /// <param name="threadId">What the device groups it under.</param>
        public ItemNotice(string title, string body, Guid itemId, string threadId)
        {
            Title = title;
            Body = body;
            ItemId = itemId;
            ThreadId = threadId;
        }

        /// <summary>
        /// Gets the notification's title.
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Gets the notification's text.
        /// </summary>
        public string Body { get; }

        /// <summary>
        /// Gets the library item a tap opens.
        /// </summary>
        public Guid ItemId { get; }

        /// <summary>
        /// Gets what the device groups it under: a show's id, or the kind of notice.
        /// </summary>
        public string ThreadId { get; }
    }
}
