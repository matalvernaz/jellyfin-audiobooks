using System;

namespace MediaBrowser.Controller.Conversions
{
    /// <summary>
    /// The sentence a refused or failed smaller copy gives the listener.
    /// </summary>
    public static class ConversionReason
    {
        /// <summary>
        /// The message an <see cref="ArgumentException"/> was made with, without the " (Parameter 'name')" .NET adds to
        /// its <see cref="Exception.Message"/> when a parameter is named: that part is for a developer, and it was reaching
        /// the listener as the end of the sentence.
        /// </summary>
        /// <param name="exception">The refusal.</param>
        /// <returns>The sentence.</returns>
        public static string Of(ArgumentException exception)
        {
            ArgumentNullException.ThrowIfNull(exception);

            var message = exception.Message;
            if (string.IsNullOrEmpty(exception.ParamName))
            {
                return message;
            }

            // Worked out rather than written here, so it matches however the runtime words it.
            var suffix = new ArgumentException(string.Empty, exception.ParamName).Message;
            return message.EndsWith(suffix, StringComparison.Ordinal) ? message[..^suffix.Length] : message;
        }
    }
}
