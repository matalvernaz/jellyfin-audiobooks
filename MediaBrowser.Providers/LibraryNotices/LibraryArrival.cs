using System;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// Something new to the library that a notice can name and open.
    /// </summary>
    /// <param name="ItemId">The library item a tap opens.</param>
    /// <param name="Name">What the notice calls it.</param>
    /// <param name="Released">When it came out (an episode's air date, a film's or a book's release), when known.</param>
    /// <param name="Added">When the item was made in the library.</param>
    /// <param name="Season">An episode's season; null for anything else.</param>
    /// <param name="Number">An episode's first number; null for anything else.</param>
    /// <param name="Count">How many new things it is: a file holding two new episodes is two; anything else is one.</param>
    public sealed record LibraryArrival(Guid ItemId, string Name, DateTime? Released, DateTime Added, int? Season = null, int? Number = null, int Count = 1);
}
