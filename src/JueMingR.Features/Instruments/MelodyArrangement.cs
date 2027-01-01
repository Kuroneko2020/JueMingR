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
                    empty[i] = new InstrumentPart { Failure = "无旋律" };
                return empty;
            }

            var line = MelodyReduction.Extract(pitched, token);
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

        private struct Mark
        {
            internal int Weight, Tier;
            internal bool Start, Rest, Theme, Turn;
            internal int Model;
        }

        private static Mark[] Analyse(List<Note> line, CancellationToken token)
        {
            var marks = new Mark[line.Count];
            var patterns = new SortedDictionary<long, int>();
            int first = 0, principal = -1;
            for (int i = 0; i < line.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                Note note = line[i], previous = principal < 0 ? note : line[principal];
                bool ornament = Ornament(line, i);
                bool rest = i == 0 || (!ornament && (principal < 0 || BreakInPulse(line, principal, i)));
                // Meter is a soft phrase cue. Only genuine breaks release
                // the pitch-direction constraint across the boundary.
                bool turn = i + 1 < line.Count && (note.Key - previous.Key) * (line[i + 1].Key - note.Key) < 0;
                bool boundary = Math.Abs(note.Key - previous.Key) >= 7 ||
                    (principal > 0 && note.Start - previous.End >= 150000 &&
                    note.Quarter - previous.Quarter > 1.5 * (previous.Quarter - line[principal - 1].Quarter));
                bool start = rest || (!ornament && boundary && note.Accent == 3 && note.Quarter - line[first].Quarter >= 8);
                if (start) first = i;
                if (!ornament) principal = i;
                int weight = 12 + note.Velocity / 5 + note.Accent * 6 +
                    (int)Math.Min(20, (note.End - note.Start) / 20000);
                marks[i] = new Mark { Weight = weight + (turn ? 13 : 0), Start = start, Rest = rest,
                    Turn = turn, Model = i, Tier = ornament ? 3 : 2 };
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
                    // A transposed first statement still marks the theme,
                    // but reuse actual pitch targets from the same register.
                    int model = original;
                    if (line[i].Key != line[original].Key)
                    {
                        long exact = pattern | ((long)(line[i].Key + 1) << 48);
                        if (!patterns.TryGetValue(exact, out model))
                        {
                            patterns.Add(exact, i);
                            model = i;
                        }
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        marks[i - k].Theme = marks[original - k].Theme = true;
                        if (i - model >= 4) marks[i - k].Model = model - k;
                    }
                }
            }
            for (int i = 0; i < line.Count; i++)
            {
                bool end = i + 1 == line.Count || marks[i + 1].Start;
                marks[i].Weight = Math.Min(100, marks[i].Weight + (marks[i].Theme ? 8 : 0) +
                    (marks[i].Start ? 20 : 0) + (end && marks[i].Tier != 3 ? 23 : 0));
                if (marks[i].Tier == 3) marks[i].Weight = Math.Max(1, marks[i].Weight / 3);
            }
            for (int at = 0; at < line.Count;)
            {
                token.ThrowIfCancellationRequested();
                int end = at + 1;
                while (end < line.Count && !marks[end].Start) end++;
                ReducePhrase(line, marks, at, end);
                at = end;
            }
            return marks;
        }

        // Silence between short articulations is still real silence.
        // A regular pulse keeps the melodic connection across that silence;
        // neither this decision nor pitch fitting changes physical releases.
        private static bool BreakInPulse(List<Note> line, int prior, int current)
        {
            Note a = line[prior], b = line[current];
            long silence = b.Start - a.End;
            double spacing = b.Quarter - a.Quarter;
            if (silence < 180000 || (silence < 450000 && spacing < 1.5)) return false;
            if (spacing <= 1.125 && silence < 1200000) return false;
            if (spacing > 2) return true;
            bool regularBefore = prior > 0 && Math.Abs(a.Quarter - line[prior - 1].Quarter - spacing) < .125;
            bool regularAfter = current + 1 < line.Count && Math.Abs(line[current + 1].Quarter - b.Quarter - spacing) < .125;
            return !regularBefore && !regularAfter;
        }

        // Build nested reductions. First peel off short decorations, then
        // find characteristic turns and accents in the remaining line. The
        // skeleton keeps the main extrema, cadence and a representative of
        // each rhythmic group. Candidates retain their original onset and
        // key-up; the scheduler chooses how many layers the item can carry.
        private static void ReducePhrase(List<Note> line, Mark[] marks, int first, int end)
        {
            // A grace note before a rest or a pickup must not inherit the
            // status of a cadence merely because it is adjacent to silence.
            while (first < end && marks[first].Tier == 3) first++;
            if (first == end) return;
            if (marks[end - 1].Tier == 3)
            {
                while (marks[end - 1].Tier == 3) end--;
                marks[end - 1].Weight = Math.Min(100, marks[end - 1].Weight + 23);
            }
            int low = first, high = first;
            for (int i = first + 1; i < end; i++)
            {
                Note n = line[i];
                if (marks[i].Tier == 3) continue;
                if (n.Key < line[low].Key) low = i;
                if (n.Key > line[high].Key) high = i;
            }
            marks[first].Tier = marks[end - 1].Tier = marks[low].Tier = marks[high].Tier = 0;
            int previous = first;
            for (int i = first + 1; i + 1 < end; i++)
            {
                if (marks[i].Tier == 3) continue;
                int next = i + 1;
                while (next + 1 < end && marks[next].Tier == 3) next++;
                Note n = line[i];
                int arrival = n.Key - line[previous].Key, departure = line[next].Key - n.Key;
                bool turn = arrival * departure < 0;
                double beat = line[next].Quarter - n.Quarter;
                bool syncopation = marks[i].Theme && beat > 1.5 * (n.Quarter - line[previous].Quarter);
                bool characteristic = turn || n.Accent >= 2 || Math.Abs(arrival) >= 5 || beat >= 1 || syncopation;
                if (characteristic && marks[i].Tier != 0) marks[i].Tier = 1;
                if (turn && !marks[i].Turn) marks[i].Weight = Math.Min(100, marks[i].Weight + 13);
                previous = i;
            }

            int anchor = first;
            double group = line[first].Quarter;
            for (int i = first + 1; i < end; i++)
            {
                if (marks[i].Tier == 3) continue;
                if (line[i].Quarter - group >= 2)
                {
                    marks[anchor].Tier = 0;
                    group = line[i].Quarter;
                    anchor = i;
                }
                else if (marks[i].Weight > marks[anchor].Weight) anchor = i;
            }
            marks[anchor].Tier = 0;
        }

        private static bool Ornament(List<Note> line, int i)
        {
            Note n = line[i], a = i == 0 ? n : line[i - 1], b = i + 1 == line.Count ? n : line[i + 1];
            long duration = n.End - n.Start;
            if (duration <= 140000 &&
                ((n.Start - a.Start < 160000 && a.Velocity > n.Velocity + 24) ||
                 (b.Start - n.Start < 160000 && b.Velocity > n.Velocity + 24))) return true;
            if (i == 0 || i + 1 == line.Count) return false;
            // The interior of a brief roll may touch only other weak taps.
            // Require stronger music on both sides, so a quiet repeated
            // rhythm extending through the passage remains available.
            if (duration <= 140000 && StrongEdge(line, i, -1) && StrongEdge(line, i, 1)) return true;
            bool shortNote = b.Quarter - n.Quarter <= .375 || b.Start - n.Start < 140000;
            if (!shortNote || duration > 170000) return false;
            bool weak = n.Velocity + 13 < Math.Max(a.Velocity, b.Velocity);
            bool light = duration * 2 < Math.Max(a.End - a.Start, b.End - b.Start);
            bool nearby = Math.Abs(n.Key - a.Key) <= 2 && Math.Abs(n.Key - b.Key) <= 2;
            return (weak && (light || n.Accent < 2)) ||
                (nearby && light && n.Accent < 2 && n.Velocity <= Math.Max(a.Velocity, b.Velocity));
        }

        private static bool StrongEdge(List<Note> line, int i, int direction)
        {
            Note center = line[i];
            for (int d = 1; d <= 8; d++)
            {
                int j = i + direction * d;
                if (j < 0 || j >= line.Count) break;
                Note other = line[j];
                if (Math.Abs(center.Start - other.Start) > 500000 ||
                    Math.Abs(center.Quarter - other.Quarter) > 1) break;
                if (other.Velocity >= center.Velocity + 24) return true;
                if (other.End - other.Start > 140000) break;
            }
            return false;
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
                    cost += (long)weight[key] * (RangeCost(spill) * 2 + Math.Abs((key - low) % step));
                }
                if (cost < best) { best = cost; origin = low; }
            }
            return origin;
        }

        // A single extreme attack must not transpose the rest of a phrase
        // out of its natural range. Cap its influence on register selection.
        private static int RangeCost(int spill) => Math.Min(144, spill * spill);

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
                        cost += (long)marks[i].Weight * RangeCost(spill);
                    }
                    if (cost < best) { best = cost; origin = candidate; }
                }
                tuning.Local |= origin != tuning.Origin;
                int outside = 0;
                for (int i = first; i < end; i++)
                    if (Math.Abs(line[i].Key - origin - 12) > 12) outside++;
                bool compress = high - low > 24 && outside * 12 > end - first;
                for (int i = first; i < end; i++)
                {
                    tuning.Origins[i] = origin;
                    int exact = Math.Max(0, Math.Min(24, line[i].Key - origin));
                    // In over-wide phrases compare interval fidelity with a
                    // compressed outline that reserves room for both peaks.
                    target[i] = !compress ? exact :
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
                            if (change == 0 && delta != 0 && marks[i].Tier != 3 && marks[i - 1].Tier != 3)
                            {
                                trial += 34 + marks[i].Weight / 3;
                                // Retain the arrival at a peak and its release
                                // even when a longer run must share some bands.
                                if (marks[i].Turn || marks[i - 1].Turn || i + 1 == n || marks[i + 1].Start)
                                    trial += 48;
                            }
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
            string summary = axe ? "旋律轮廓" : reduced ? "提取主旋律" : "主旋律";
            if (tuning.Local) summary += "，分句移调";
            else if (shift != 0 && !axe) summary += (shift > 0 ? "，升" : "，降") + Math.Abs(shift) + "个半音";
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
                part.Hits.Add(new PartHit(action, weight, pitch != line[i].Key - tuning.Origins[i],
                    line[i].Key, marks[i].Tier, line[i].End, marks[i].Start && marks[i].Tier != 3, marks[i].Model));
            }
            return part;
        }
    }
}
