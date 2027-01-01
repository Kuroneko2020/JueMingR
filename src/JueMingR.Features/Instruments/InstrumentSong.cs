using System;
using System.Collections.Generic;
using System.Threading;

namespace JueMingR.Features.Instruments
{
    // SourceUs always addresses the imported timeline. Screen coordinates
    // and the right to use an item are deliberately decided at the last hop.
    public readonly struct InstrumentEvent
    {
        public readonly long SourceUs;
        public readonly int Index;
        public readonly float Pitch;

        internal InstrumentEvent(long sourceUs, int index, float pitch = 0f)
        {
            SourceUs = sourceUs;
            Index = index;
            Pitch = pitch;
        }
    }

    public sealed class InstrumentVersion
    {
        public int ItemType { get; }
        public bool Playable => Events.Count != 0;
        public bool Adapted { get; }
        public string Reason { get; }
        public long DurationUs { get; }

        // The worker publishes one ordered read-only view. Seeking and
        // switching versions never modify the library's cached events.
        public IReadOnlyList<InstrumentEvent> Events { get; }

        internal InstrumentVersion(int itemType, string reason, InstrumentEvent[] events = null,
            long durationUs = 0, bool adapted = false)
        {
            ItemType = itemType;
            Reason = reason;
            Events = Array.AsReadOnly(events ?? Array.Empty<InstrumentEvent>());
            DurationUs = durationUs;
            Adapted = adapted;
        }
    }

    public sealed class InstrumentSong
    {
        public const int MaximumBytes = 4 * 1024 * 1024;
        public long DurationUs { get; }
        public IReadOnlyList<InstrumentVersion> Versions { get; }

        private InstrumentSong(long durationUs, InstrumentVersion[] versions)
        {
            DurationUs = durationUs;
            Versions = Array.AsReadOnly(versions);
        }

        public InstrumentVersion Find(int itemType)
        {
            for (int i = 0; i < Versions.Count; i++)
                if (Versions[i].ItemType == itemType) return Versions[i];
            return null;
        }

        // One bounded parse per source revision on the library worker. Nothing
        // reaches the UI until all eight results describe that same revision.
        public static InstrumentSong Parse(byte[] source, CancellationToken cancellation = default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            if (source == null || source.Length == 0) throw new FormatException("MIDI 文件为空。");
            if (source.Length > MaximumBytes) throw new FormatException("MIDI 文件不能超过 4 MB。");
            var score = MidiReader.Read(source, cancellation);
            var versions = InstrumentArrangement.Create(score, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return new InstrumentSong(score.DurationUs, versions);
        }
    }
}
