using System;
using System.Collections.Generic;
using System.Threading;
using Note = JueMingR.Features.Instruments.MidiReader.Note;

namespace JueMingR.Features.Instruments
{
    internal static class InstrumentArrangement
    {
        internal static InstrumentVersion[] Create(MidiReader score, CancellationToken token)
        {
            var pitched = new List<Note>();
            var percussion = new List<Note>();
            foreach (Note note in score.Notes)
            {
                token.ThrowIfCancellationRequested();
                if (note.Start < score.DurationUs) (note.Drum ? percussion : pitched).Add(note);
            }

            var melody = MelodyArrangement.Create(pitched, token);
            var chords = HarmonyArrangement.Create(pitched, token);
            var rhythm = new ArrangementRhythm(score, token);
            // The three guitars share native chord regions and pacing. Share
            // only the immutable result, never item identity or use permission.
            var backing = rhythm.Schedule(chords, ArrangementRhythm.Role.Chords);
            return new[]
            {
                rhythm.Schedule(melody[0]).For(508),
                rhythm.Schedule(melody[1]).For(507),
                rhythm.Schedule(melody[2], ArrangementRhythm.Role.Axe).For(1305),
                backing.For(4057), backing.For(4372), backing.For(4715),
                rhythm.Schedule(Drums(percussion, token), ArrangementRhythm.Role.Drums).For(4673),
                rhythm.Schedule(melody[3]).For(494)
            };
        }

        private static int DrumIndex(int key)
        {
            switch (key)
            {
                case 35: case 36: return 0;
                case 45: return 1;
                case 47: case 48: return 2;
                case 50: return 3;
                case 37: case 38: case 39: case 40: return 4;
                case 41: case 43: return 5;
                case 42: case 44: return 6;
                case 46: return 7;
                case 49: case 52: case 55: case 57: return 8;
                case 51: case 53: case 59: return 9;
                default: return -1;
            }
        }

        private static InstrumentPart Drums(List<Note> percussion, CancellationToken token)
        {
            var part = new InstrumentPart();
            foreach (Note drum in percussion)
            {
                token.ThrowIfCancellationRequested();
                int index = DrumIndex(drum.Key);
                if (index < 0) continue;
                // A kick or snare anchors the rhythm. Preserve stronger beats
                // both for simultaneous notes and in the later tempo search.
                int weight = 10 + drum.Velocity / 3 + drum.Accent * 8 + (index == 0 || index == 4 ? 24 : 0);
                var hit = new PartHit(new InstrumentEvent(drum.Start, index), weight);
                int last = part.Hits.Count - 1;
                if (last < 0 || part.Hits[last].Action.SourceUs != drum.Start) part.Hits.Add(hit);
                else if (weight > part.Hits[last].Weight) part.Hits[last] = hit;
            }
            if (part.Hits.Count == 0) part.Failure = "没有可用的打击声部";
            part.Adapted = percussion.Count != part.Hits.Count;
            part.Summary = part.Adapted ? "提取主要鼓点" : "保留鼓点";
            return part;
        }
    }
}
