using System;
using System.Collections.Generic;
using System.Threading;
using Note = JueMingR.Features.Instruments.MidiReader.Note;

namespace JueMingR.Features.Instruments
{
    internal sealed class InstrumentArrangement
    {
        private readonly long duration;
        private readonly long sourceActivity;
        private const long MaxActiveGapUs = 2000000;
        private readonly CancellationToken cancel;
        private readonly List<Note> pitched = new List<Note>();
        private readonly List<Note> percussion = new List<Note>();

        private InstrumentArrangement(MidiReader score, CancellationToken token)
        {
            duration = score.DurationUs;
            cancel = token;
            long previous = -1;
            foreach (Note note in score.Notes)
            {
                if (note.Start >= duration) continue;
                (note.Drum ? percussion : pitched).Add(note);
                // Compare the whole score with each retained part on the
                // same source clock. Simultaneous hits add no time. Credit
                // at most two seconds between attacks so a long rest or a
                // dangling note cannot establish a sustained part.
                if (previous >= 0) sourceActivity += Math.Min(note.Start - previous, MaxActiveGapUs);
                previous = note.Start;
            }
        }

        internal static InstrumentVersion[] Create(MidiReader score, CancellationToken token)
        {
            var source = new InstrumentArrangement(score, token);
            var melody = source.Melody();
            var chords = source.Chords();
            return new[] {
                source.Tune(melody, 508, 60, 2), source.Tune(melody, 507, 72, 2),
                source.Tune(melody, 1305, 60, 2), source.Guitar(chords, 4057),
                source.Guitar(chords, 4372), source.Guitar(chords, 4715),
                source.Drums(), source.Tune(melody, 494, 60, 1)
            };
        }

        private sealed class Voice
        {
            internal int Score, Attacks;
            internal long Last = -1;
        }

        // Prefer a sustained, distinct line over repeated simultaneous chord
        // tones. Keep its rests instead of filling them with another part.
        private List<Note> Melody()
        {
            var voices = new Dictionary<int, Voice>();
            foreach (Note n in pitched)
            {
                Voice voice;
                if (!voices.TryGetValue(n.Voice, out voice)) voices.Add(n.Voice, voice = new Voice());
                if (n.Start == voice.Last) continue;
                voice.Last = n.Start;
                voice.Attacks++;
                voice.Score += 50 + n.Velocity + (int)Math.Min(120, (n.End - n.Start) / 3000)
                    + Math.Max(0, 50 - Math.Abs(n.Key - 72) * 2);
            }
            int selected = -1;
            double best = 0;
            foreach (var voice in voices)
            {
                double score = voice.Value.Score / Math.Sqrt(voice.Value.Attacks);
                if (score > best) { selected = voice.Key; best = score; }
            }
            var line = new List<Note>();
            int winner = int.MinValue;
            foreach (Note n in pitched)
            {
                if (n.Voice != selected) continue;
                if (line.Count == 0 || line[line.Count - 1].Start != n.Start)
                {
                    line.Add(n);
                    winner = int.MinValue;
                }
                int previous = line.Count == 1 ? 72 : line[line.Count - 2].Key;
                int score = n.Velocity + (int)Math.Min(80, (n.End - n.Start) / 5000) - 3 * Math.Abs(previous - n.Key);
                if (score > winner) { winner = score; line[line.Count - 1] = n; }
            }
            return line;
        }

        private InstrumentVersion Tune(List<Note> line, int type, int low, int step)
        {
            if (line.Count == 0) return new InstrumentVersion(type, "没有可演奏的旋律");
            // Compare whole-line shifts using a bounded histogram, independent
            // of track length. Octave displacement costs more than rounding.
            var frequencies = new int[128];
            foreach (Note note in line) frequencies[note.Key]++;
            int shift = 0, best = int.MaxValue;
            for (int offset = low - 127; offset <= low + 24; offset++)
            {
                int cost = Math.Abs(offset);
                for (int k = 0; k < 128; k++)
                {
                    int distance = k + offset - low;
                    cost += frequencies[k] * (Math.Max(0, Math.Abs(distance - 12) - 12) * 8 + Math.Abs(distance % step) * 4);
                }
                if (cost < best) { best = cost; shift = offset; }
            }
            var actions = new List<InstrumentEvent>(line.Count);
            int replaced = 0;
            foreach (Note note in line)
            {
                cancel.ThrowIfCancellationRequested();
                int distance = note.Key + shift - low, value = distance;
                while (value < 0) value += 12;
                while (value > 24) value -= 12;
                int index = (value + step / 2) / step;
                if (index * step != distance) replaced++;
                actions.Add(new InstrumentEvent(note.Start, index, (index * step - 12) / 12f));
            }
            bool axe = type == 1305;
            string summary = axe ? "吉他斧按旋律高低演奏" : "主旋律";
            if (shift != 0) summary += (shift > 0 ? "升" : "降") + Math.Abs(shift) + "个半音";
            if (replaced > 0) summary += "，替换" + replaced + "音";
            if (line.Count < pitched.Count) summary += "，单声部";
            return Finish(type, actions, summary, axe || replaced != 0 || line.Count < pitched.Count);
        }

        // Indices follow the native inner-to-outer chord regions. Use only
        // triads evidenced by the source, never invent backing for a solo.
        private static readonly int[] Roots = { 7, 9, 11, 0, 2, 4 };
        private static readonly bool[] Minor = { false, true, true, false, false, true };
        private struct Chord
        {
            internal long Time;
            internal int Root;
            internal bool Minor;
        }

        private List<Chord> Chords()
        {
            var result = new List<Chord>();
            var releases = pitched.ToArray();
            Array.Sort(releases, (a, b) => a.End.CompareTo(b.End));
            int[] sounding = new int[128];
            int end = 0;
            for (int i = 0; i < pitched.Count;)
            {
                cancel.ThrowIfCancellationRequested();
                long time = pitched[i].Start;
                // Include held notes at each attack. A fast non-overlapping
                // solo must never become a chord just because its notes are
                // close in time. Zero-length taps add no harmonic evidence.
                while (end < releases.Length && releases[end].End <= time)
                {
                    Note released = releases[end++];
                    if (released.End > released.Start) sounding[released.Key]--;
                }
                int attacks = 0;
                do
                {
                    Note note = pitched[i++];
                    if (note.End > time) { sounding[note.Key]++; attacks |= 1 << (note.Key % 12); }
                }
                while (i < pitched.Count && pitched[i].Start == time);
                if (attacks == 0) continue;
                int mask = 0, bass = -1;
                for (int key = 0; key < 128; key++)
                    if (sounding[key] > 0) { if (bass < 0) bass = key % 12; mask |= 1 << (key % 12); }
                for (int offset = 0; offset < 12; offset++)
                {
                    int root = (bass + offset) % 12;
                    if ((mask & (1 << root)) == 0 || (mask & (1 << ((root + 7) % 12))) == 0) continue;
                    bool major = (mask & (1 << ((root + 4) % 12))) != 0;
                    bool minor = (mask & (1 << ((root + 3) % 12))) != 0;
                    if (major == minor) continue;
                    int triad = (1 << root) | (1 << ((root + 7) % 12)) | (1 << ((root + (minor ? 3 : 4)) % 12));
                    if ((triad & attacks) == 0) continue;
                    result.Add(new Chord { Time = time, Root = root, Minor = minor });
                    break;
                }
            }
            return result;
        }

        private static int ChordIndex(Chord chord, int offset)
        {
            int root = (chord.Root + offset + 12) % 12;
            for (int i = 0; i < Roots.Length; i++)
                if (Roots[i] == root && Minor[i] == chord.Minor) return i;
            return -1;
        }

        private InstrumentVersion Guitar(List<Chord> chords, int type)
        {
            if (chords.Count == 0) return new InstrumentVersion(type, "没有可辨认的和弦");
            int shift = 0, best = -1;
            for (int offset = -5; offset <= 6; offset++)
            {
                cancel.ThrowIfCancellationRequested();
                int count = 0;
                foreach (Chord chord in chords) if (ChordIndex(chord, offset) >= 0) count++;
                if (count > best || count == best && Math.Abs(offset) < Math.Abs(shift)) { best = count; shift = offset; }
            }
            var actions = new List<InstrumentEvent>(best);
            foreach (Chord chord in chords)
            {
                int index = ChordIndex(chord, shift);
                if (index >= 0) actions.Add(new InstrumentEvent(chord.Time, index));
            }
            string summary = "提取和弦";
            if (shift != 0) summary += (shift > 0 ? "升" : "降") + Math.Abs(shift) + "个半音";
            if (best < chords.Count) summary += "，省略" + (chords.Count - best) + "处";
            return Finish(type, actions, summary, best < chords.Count);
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

        private InstrumentVersion Drums()
        {
            var actions = new List<InstrumentEvent>();
            int best = 0;
            foreach (Note drum in percussion)
            {
                int index = DrumIndex(drum.Key);
                if (index < 0) continue;
                int weight = drum.Velocity + (index == 0 || index == 4 ? 64 : 0);
                if (actions.Count == 0 || actions[actions.Count - 1].SourceUs != drum.Start)
                {
                    actions.Add(new InstrumentEvent(drum.Start, index));
                    best = weight;
                }
                else if (weight > best)
                {
                    actions[actions.Count - 1] = new InstrumentEvent(drum.Start, index);
                    best = weight;
                }
            }
            if (actions.Count == 0) return new InstrumentVersion(4673, "没有可用的打击声部");
            int skipped = percussion.Count - actions.Count;
            return Finish(4673, actions, skipped == 0 ? "保留鼓点" : "保留主要鼓点，省略" + skipped + "音", skipped != 0);
        }

        private InstrumentVersion Finish(int type, List<InstrumentEvent> actions, string summary, bool adapted)
        {
            // Budget a neutral step after the base animation. The host must
            // still wait for real release, animation, mana and use eligibility.
            long interval = (type == 1305 ? 24L : 13L) * 1000000;
            long shortest = interval, activity = 0;
            int count = 0;
            for (int i = 0; i < actions.Count; i++)
            {
                if (count > 0)
                {
                    // Keep the common factor of 60 until the final duration.
                    long delta = actions[i].SourceUs - actions[count - 1].SourceUs;
                    long gap = delta * 60;
                    // A tightly packed ornament cannot demand an arbitrarily
                    // slow entire song. Keep the attack and omit the extra hit.
                    if (gap * 4 < interval) continue;
                    activity += Math.Min(delta, MaxActiveGapUs);
                    shortest = Math.Min(shortest, gap);
                }
                actions[count++] = actions[i];
            }
            // Judge actual triggers after thinning. A short demonstration
            // may consist of one hit. On a longer timeline that same hit
            // leaves only silence. For multiple hits require both weak local
            // evidence and little coverage of an active score to reject a
            // part. Recurrent sparse backing need not match melody density.
            const long longScoreUs = 4 * MaxActiveGapUs;
            bool fragment = count < 4 || activity < MaxActiveGapUs;
            if ((count == 1 && duration >= longScoreUs) ||
                (fragment && sourceActivity >= longScoreUs && activity * 4 < sourceActivity))
            {
                string reason = type == 4673 ? "鼓点零散，无法形成节奏" :
                    type == 4057 || type == 4372 || type == 4715 ? "和弦零散，无法形成伴奏" : "旋律片段过短";
                return new InstrumentVersion(type, reason);
            }
            if (count < actions.Count)
            {
                summary += "，合并" + (actions.Count - count) + "处密音";
                actions.RemoveRange(count, actions.Count - count);
                adapted = true;
            }
            long length = (duration * interval + shortest - 1) / shortest;
            if (shortest < interval)
            {
                summary += "，速度" + (shortest * 100 / interval) + "%";
                adapted = true;
            }
            return new InstrumentVersion(type, summary, actions.ToArray(), length, adapted);
        }
    }
}
