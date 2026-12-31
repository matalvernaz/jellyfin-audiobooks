using System;

namespace MediaBrowser.Model.Conversions
{
    /// <summary>
    /// What the silent notification to the phone that asked says about a smaller copy: which one, and where it has got to.
    /// </summary>
    /// <param name="ConversionId">The copy.</param>
    /// <param name="ItemId">The film or episode it is a copy of.</param>
    /// <param name="State">Ready, or Failed.</param>
    public sealed record ConversionNotice(Guid ConversionId, Guid ItemId, ConversionState State);
}
