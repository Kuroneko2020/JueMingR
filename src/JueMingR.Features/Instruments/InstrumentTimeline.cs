using System;

namespace JueMingR.Features.Instruments
{
    // The local player's one playback session owns this cursor. Only accepted
    // world updates advance it; pauses never build up a wall-clock backlog.
    public sealed class InstrumentTimeline
    {
        private readonly InstrumentSong song;
        private InstrumentVersion version;
        private int next;
        private double positionUs, anchorUs;
        private long steps;
        private long consumedThrough = -1;

        public InstrumentTimeline(InstrumentSong song)
        {
            this.song = song ?? throw new ArgumentNullException(nameof(song));
        }

        public double Progress => positionUs / song.DurationUs;
        public long DurationUs => version == null ? song.DurationUs : version.DurationUs;
        public long ElapsedUs => (long)Math.Round(Progress * DurationUs);
        public bool Finished => positionUs >= song.DurationUs && !Due;
        private bool Due => version != null && next < version.Events.Count &&
            Read(next).SourceUs <= positionUs + .00001;

#if DEBUG
        public long EventReads { get; private set; }
#endif
        private InstrumentEvent Read(int index)
        {
#if DEBUG
            EventReads++;
#endif
            return version.Events[index];
        }

        public void Switch(InstrumentVersion target)
        {
            // The host pauses with empty hands. Do not lose the previous
            // version's time display, or accidentally bind a different song.
            if (target == null || !target.Playable || ReferenceEquals(target, version) ||
                !ReferenceEquals(song.Find(target.ItemType), target)) return;
            version = target;
            anchorUs = positionUs;
            steps = 0;
            // Switching twice without advancing (including via a version
            // with a rest here) must not skip an unconfirmed, off-grid note.
            Locate(consumedThrough + 1);
        }

        public void Seek(double ratio)
        {
            if (double.IsNaN(ratio) || double.IsInfinity(ratio)) return;
            positionUs = Math.Round(Math.Min(1, Math.Max(0, ratio)) * song.DurationUs);
            anchorUs = positionUs;
            steps = 0;
            // An explicit seek starts a new interval, including its left edge.
            consumedThrough = (long)positionUs - 1;
            Locate((long)positionUs);
        }

        private void Locate(long startUs)
        {
            int lo = 0, hi = version == null ? 0 : version.Events.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (Read(mid).SourceUs < startUs) lo = mid + 1;
                else hi = mid;
            }
            next = lo;
        }

        public bool TryPeek(out InstrumentEvent action)
        {
            if (Due) { action = Read(next); return true; }
            action = default(InstrumentEvent);
            return false;
        }

        // Confirm only after the host has observed the actual strike. During
        // a blocked use the same action stays due, even across many updates.
        public void Confirm()
        {
            if (Due) consumedThrough = Read(next++).SourceUs;
        }

        public void Step()
        {
            if (version == null || Due || Finished) return;
            consumedThrough = (long)Math.Floor(positionUs + .00001);
            // Derive time from total steps since the last handoff, without
            // rounding every step or adding the delay of an unconfirmed hit.
            double delta = ++steps * 1000000d * song.DurationUs / (60d * version.DurationUs);
            positionUs = Math.Min(song.DurationUs, anchorUs + delta);
        }
    }
}
