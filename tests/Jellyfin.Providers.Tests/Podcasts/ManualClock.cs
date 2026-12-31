using System;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>A clock the test moves by hand.</summary>
    internal sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now;

        public ManualClock(DateTime now)
        {
            _now = new DateTimeOffset(now, TimeSpan.Zero);
        }

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
