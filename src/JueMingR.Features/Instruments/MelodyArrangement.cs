using System;
using System.Collections.Generic;
using System.Threading;
using Note = JueMingR.Features.Instruments.MidiReader.Note;

namespace JueMingR.Features.Instruments
{
    // Import worker only. The voice, phrase boundaries and source times are
    // shared by all four renderings. Scheduling owns thinning and tempo.
    internal static class MelodyArrangement
    {
        internal static InstrumentPart[] Create(List<Note> pitched, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (pitched.Count == 0)
            {
                var empty = new InstrumentPart[4];
                for (int i = 0; i < empty.Length; i++)
                    empty[i] = new InstrumentPart { Failure = "没有可演奏的旋律" };
                return empty;
            }

            var line = Extract(pitched, token);
            bool reduced = line.Count < pitched.Count;
            var marks = Analyse(line, token);
            int scale = Scale(line, marks);
            var bands = Arrange(line, marks, scale, 2, token);
            var chromatic = Arrange(line, marks, scale, 1, token);
            return new[] {
                Render(line, marks, bands, 508, reduced, token),
                Render(line, marks, bands, 507, reduced, token),
                Render(line, marks, bands, 1305, reduced, token),
                Render(line, marks, chromatic, 494, reduced, token)
            };
        }

        // Compare paths ending at different attacks, including paths that
        // let a held note continue across intervening accompaniment. All
        // simultaneous notes read the same previous frontier. Fixed width
        // bounds both dense chords and long runs to O(width * notes).
        private static List<Note> Extract(List<Note> notes, CancellationToken token)
        {
            bool layered = false;
            for (int i = 1; i < notes.Count; i++)
            {
                Note a = notes[i - 1], b = notes[i];
                if (a.Start == b.Start || a.Voice != b.Voice ||
                    (a.Key != b.Key && a.End > b.Start + Math.Max(80000, (b.Start - a.Start) / 2)) ||
                    (i >= 3 && Alternating(notes[i - 3], notes[i - 2], a, b)))
                {
                    layered = true;
                    break;
                }
            }
            // Even a very large leap in an unaccompanied line is musical
            // evidence. Pedal tails alone don't make it polyphonic.
            if (!layered) return notes;

            const int width = 16;
            var previous = new int[notes.Count];
            var score = new int[notes.Count];
            var frontier = new int[width];
            var next = new int[width];
            var recent = new Note[128];
            Note held = null;
            int count = 0;
            for (int i = 0; i < notes.Count;)
            {
                long time = notes[i].Start;
                // Keep one salient held key as context. Include the entire
                // onset before scoring any candidate. Ignore pedal tails and
                // don't let an indefinitely held drone mask later sections.
                if (held != null && (held.End <= time || notes[i].Quarter - held.Quarter >= 4)) held = null;
                int start = i;
                for (int j = start; j < notes.Count && notes[j].Start == time; j++)
                {
                    if ((j & 255) == 0) token.ThrowIfCancellationRequested();
                    if (held == null || Prominence(notes[j]) > Prominence(held)) held = notes[j];
                }
                Array.Copy(frontier, next, count);
                int size = count;
                do
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    Note note = notes[i];
                    int parent = -1, best = 0;
                    for (int j = 0; j < count; j++)
                    {
                        int p = frontier[j];
                        int value = score[p] - Transition(notes[p], note);
                        if (value > best) { parent = p; best = value; }
                    }
                    previous[i] = parent;
                    score[i] = best + AttackCredit(note, recent[note.Key], held);
                    int slot = size;
                    while (slot > 0 && score[i] > score[next[slot - 1]])
                    {
                        if (slot < width) next[slot] = next[slot - 1];
                        slot--;
                    }
                    if (slot < width)
                    {
                        next[slot] = i;
                        if (size < width) size++;
                    }
                    i++;
                } while (i < notes.Count && notes[i].Start == time);
                for (int j = start; j < i; j++) recent[notes[j].Key] = notes[j];
                var swap = frontier;
                frontier = next;
                next = swap;
                count = size;
            }

            var line = new List<Note>();
            for (int p = frontier[0]; p >= 0; p = previous[p]) line.Add(notes[p]);
            line.Reverse();
            return line;
        }

        // A single channel can alternate two registers without any held
        // keys. Require recurring separation and contrasting articulation
        // so an isolated octave leap stays part of a solo.
        private static bool Alternating(Note a, Note b, Note c, Note d)
        {
            if (d.Quarter - a.Quarter > 2 || Math.Abs(a.Key - c.Key) > 7 || Math.Abs(b.Key - d.Key) > 7)
                return false;
            return (Supporting(a, b) && Supporting(c, d)) || (Supporting(b, a) && Supporting(d, c));
        }

        private static bool Supporting(Note low, Note high)
        {
            return high.Key - low.Key >= 14 && (high.Velocity - low.Velocity >= 15 ||
                high.End - high.Start > 2 * (low.End - low.Start));
        }

        private static int Prominence(Note n)
        {
            // Key-down duration carries more evidence than pedal resonance.
            // Scale the attack bonus by duration too, or repeated short bass
            // strokes win on event count alone.
            int register = Math.Min(29, Math.Max(0, 60 - n.Key) + Math.Abs(n.Key - 72) / 3);
            int attack = 12 + n.Velocity / 3 + n.Accent * 2 - register;
            int duration = (int)Math.Min(400, (n.End - n.Start) / 1000);
            return Math.Max(4, attack * (200 + duration) / 600 +
                (int)Math.Min(54, (n.End - n.Start) / 8000) +
                (int)Math.Min(5, (n.SoundEnd - n.End) / 40000));
        }

        // Several quiet pulses under one stronger held key would otherwise
        // earn the full attack bonus several times while the lead earns it
        // once. Share that credit by occupied time only for a repeated key
        // covered at its midpoint. A solo pulse keeps its full value.
        private static int AttackCredit(Note note, Note last, Note held)
        {
            int value = Prominence(note);
            long length = note.End - note.Start, span = held.End - held.Start;
            if (last != null && note.Quarter - last.Quarter <= 1.5 &&
                held.Key != note.Key && held.Velocity > note.Velocity &&
                span > length && note.Start + length / 2 <= held.End)
                return (int)(value * length / span);
            return value;
        }

        private static int Transition(Note a, Note b)
        {
            long gap = b.Start - a.End;
            if (gap >= 350000) return 0;
            int jump = Math.Abs(b.Key - a.Key);
            int cost = Math.Min(86, Math.Max(0, jump - 5) * 5);
            // A fast excursion suggests an interleaved part. At a slower
            // pulse the same leap can be the only attack for a whole beat.
            // Keep physical overlap and voice changes as separate evidence.
            long elapsed = b.Start - a.Start;
            if (elapsed > 220000) cost = (int)(cost * 220000L / elapsed);
            if (jump == 0) cost += 8;
            if (a.Voice != b.Voice) cost += 46;
            if (jump != 0 && gap < -50000) cost += (int)Math.Min(66, (-gap - 50000) / 3500);
            return cost;
        }

        private struct Mark
        {
            internal int Weight;
            internal bool Start, Rest, Theme;
            internal int Model;
        }

        private static Mark[] Analyse(List<Note> line, CancellationToken token)
        {
            var marks = new Mark[line.Count];
            var patterns = new SortedDictionary<long, int>();
            int first = 0;
            for (int i = 0; i < line.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                Note note = line[i], previous = i > 0 ? line[i - 1] : note;
                bool rest = i == 0 || note.Start - previous.End >= 450000 ||
                    (note.Quarter - previous.Quarter >= 1.5 && note.Start - previous.End >= 180000);
                // Meter is a soft phrase cue. Only genuine breaks release
                // the pitch-direction constraint across the boundary.
                bool turn = i + 1 < line.Count && (note.Key - previous.Key) * (line[i + 1].Key - note.Key) < 0;
                bool boundary = Math.Abs(note.Key - previous.Key) >= 7 ||
                    (i > 1 && note.Start - previous.End >= 150000 &&
                    note.Quarter - previous.Quarter > 1.5 * (previous.Quarter - line[i - 2].Quarter));
                bool start = rest || (boundary && note.Accent == 3 && note.Quarter - line[first].Quarter >= 8);
                if (start) first = i;
                int weight = 12 + note.Velocity / 5 + note.Accent * 6 +
                    (int)Math.Min(20, (note.End - note.Start) / 20000);
                marks[i] = new Mark { Weight = weight + (turn ? 13 : 0), Start = start, Rest = rest, Model = i };
                if (i - first < 3) continue;

                // Four attacks, signed intervals and quantised inter-onset
                // beats. Transposed recurrences get rhythmic priority too.
                long pattern = 0;
                bool moves = false;
                for (int k = i - 2; k <= i; k++)
                {
                    int interval = line[k].Key - line[k - 1].Key;
                    moves |= interval != 0;
                    int rhythm = (int)Math.Min(255, Math.Round((line[k].Quarter - line[k - 1].Quarter) * 12));
                    pattern = (pattern << 16) | (long)((interval + 127) * 256 + rhythm);
                }
                if (!moves) continue;
                int original;
                if (!patterns.TryGetValue(pattern, out original)) patterns.Add(pattern, i);
                else if (i - original >= 4)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        marks[i - k].Theme = marks[original - k].Theme = true;
                        if (line[i].Key == line[original].Key) marks[i - k].Model = original - k;
                    }
                }
            }
            for (int i = 0; i < line.Count; i++)
            {
                bool end = i + 1 == line.Count || marks[i + 1].Start;
                marks[i].Weight = Math.Min(100, marks[i].Weight + (marks[i].Theme ? 8 : 0) +
                    (marks[i].Start ? 20 : 0) + (end ? 23 : 0));
            }
            return marks;
        }

        // Pick the best supported diatonic collection (including its relative
        // minor). It only breaks near ties when approximating missing notes.
        private static int Scale(List<Note> line, Mark[] marks)
        {
            var histogram = new int[12];
            for (int i = 0; i < line.Count; i++) histogram[line[i].Key % 12] += marks[i].Weight;
            int best = -1, scale = 0;
            for (int root = 0; root < 12; root++)
            {
                const int major = 0xAB5;
                int mask = ((major << root) | (major >> (12 - root))) & 4095;
                int score = 0;
                for (int k = 0; k < 12; k++)
                    if ((mask & (1 << k)) != 0) score += histogram[k];
                if (score > best) { best = score; scale = mask; }
            }
            return scale;
        }

        private sealed class Tuning
        {
            internal int Origin;
            internal bool Local;
            internal byte[] Semitones;
            internal int[] Origins;
        }

        // Origin is the source key assigned to the innermost band. Prefer
        // exact transposition first, then the least weighted displacement.
        private static int Origin(List<Note> line, Mark[] marks, int step)
        {
            var weight = new int[128];
            for (int i = 0; i < line.Count; i++) weight[line[i].Key] += marks[i].Weight;
            int origin = 60;
            long best = long.MaxValue;
            for (int low = -24; low <= 127; low++)
            {
                long cost = Math.Abs(60 - low) + (low % 12 == 0 ? 0 : 10);
                for (int key = 0; key < 128; key++)
                {
                    int spill = Math.Max(0, Math.Abs(key - low - 12) - 12);
                    cost += (long)weight[key] * (spill * spill * 2 + Math.Abs((key - low) % step));
                }
                if (cost < best) { best = cost; origin = low; }
            }
            return origin;
        }

        private static Tuning Arrange(List<Note> line, Mark[] marks, int scale, int step, CancellationToken token)
        {
            int n = line.Count;
            var tuning = new Tuning { Origin = Origin(line, marks, step), Semitones = new byte[n], Origins = new int[n] };
            var target = new int[n];
            for (int first = 0; first < n;)
            {
                token.ThrowIfCancellationRequested();
                int end = first + 1, low = line[first].Key, high = low;
                while (end < n && !marks[end].Start)
                {
                    low = Math.Min(low, line[end].Key);
                    high = Math.Max(high, line[end].Key);
                    end++;
                }
                int origin = tuning.Origin;
                long best = long.MaxValue;
                // Preserve the shared key across sections. Move a phrase by
                // octaves only when its register would otherwise clip.
                for (int octave = -11; octave <= 11; octave++)
                {
                    int candidate = tuning.Origin + 12 * octave;
                    long cost = Math.Abs(octave) * 120;
                    for (int i = first; i < end; i++)
                    {
                        int spill = Math.Max(0, Math.Abs(line[i].Key - candidate - 12) - 12);
                        cost += (long)marks[i].Weight * spill * spill;
                    }
                    if (cost < best) { best = cost; origin = candidate; }
                }
                tuning.Local |= origin != tuning.Origin;
                for (int i = first; i < end; i++)
                {
                    tuning.Origins[i] = origin;
                    int exact = Math.Max(0, Math.Min(24, line[i].Key - origin));
                    // In over-wide phrases compare interval fidelity with a
                    // compressed outline that reserves room for both peaks.
                    target[i] = high - low <= 24 ? exact :
                        (int)Math.Round((line[i].Key - low) * 24.0 / (high - low));
                    if (marks[i].Model != i) target[i] = target[marks[i].Model];
                }
                first = end;
            }

            // Viterbi over the native pitch grid. Only two cost rows and a
            // byte per backpointer survive, even for the 65,536-note limit.
            // A plateau can be unavoidable; reversing a connected interval
            // to fit the range is never necessary.
            int count = 24 / step + 1;
            var path = new byte[n * count];
            var before = new long[count];
            var after = new long[count];
            int winner = 0;
            for (int i = 0; i < n; i++)
            {
                if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                int delta = i == 0 ? 0 : line[i].Key - line[i - 1].Key;
                int exact = Math.Max(0, Math.Min(24, line[i].Key - tuning.Origins[i]));
                int current = 0;
                for (int j = 0; j < count; j++)
                {
                    int value = j * step;
                    int prior = winner;
                    long cost = before[prior];
                    if (!marks[i].Rest)
                    {
                        cost = long.MaxValue;
                        int minimum = delta <= 0 ? j : 0;
                        int maximum = delta >= 0 ? j : count - 1;
                        for (int p = minimum; p <= maximum; p++)
                        {
                            int change = (j - p) * step;
                            long trial = before[p] + 5 * Math.Abs(delta - change);
                            if (change == 0 && delta != 0) trial += 34 + marks[i].Weight / 3;
                            if (trial < cost) { cost = trial; prior = p; }
                        }
                    }
                    int pitchClass = (value + tuning.Origins[i] + 144) % 12;
                    int distance = Math.Abs(value - target[i]);
                    after[j] = cost + distance * (5 + marks[i].Weight / 15) +
                        3 * Math.Abs(value - exact) + ((scale & (1 << pitchClass)) == 0 ? 2 : 0);
                    path[i * count + j] = (byte)prior;
                    if (after[j] < after[current]) current = j;
                }
                winner = current;
                var swap = before;
                before = after;
                after = swap;
            }
            for (int i = n - 1; i >= 0; i--)
            {
                tuning.Semitones[i] = (byte)(winner * step);
                winner = path[i * count + winner];
            }
            return tuning;
        }

        private static InstrumentPart Render(List<Note> line, Mark[] marks, Tuning tuning, int item,
            bool reduced, CancellationToken token)
        {
            bool axe = item == 1305;
            int shift = (item == 507 ? 72 : 60) - tuning.Origin;
            string summary = axe ? "按旋律起伏打节奏" : reduced ? "提取主旋律" : "主旋律";
            if (tuning.Local) summary += "，分句调整音区";
            else if (shift != 0 && !axe) summary += (shift > 0 ? "升" : "降") + Math.Abs(shift) + "个半音";
            var part = new InstrumentPart { Adapted = reduced || axe || tuning.Local, Summary = summary };
            part.Hits.Capacity = line.Count;
            for (int i = 0; i < line.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                int pitch = tuning.Semitones[i];
                int index = item == 494 ? pitch : pitch / 2;
                var action = new InstrumentEvent(line[i].Start, index, (pitch - 12) / 12f);
                int weight = marks[i].Weight;
                if (axe) weight = Math.Min(100, weight * 4 / 5 + line[i].Accent * 8);
                part.Hits.Add(new PartHit(action, weight, pitch != line[i].Key - tuning.Origins[i]));
            }
            return part;
        }
    }
}
