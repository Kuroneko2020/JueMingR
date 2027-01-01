using System;
using System.Collections.Generic;
using System.Threading;

namespace JueMingR.Features.Instruments
{
    // A native guitar attack stops the preceding chord. Choose a single
    // line on the worker; never layer extra uses under the melody.
    internal static class GuitarArrangement
    {
        // Low root components of vanilla 1.4.6.2 Item_135/136/138/137/133/134:
        // Em, G, Am, Bm, C, D. These are register cues, not monophonic pitches.
        // E.g. Em also has a strong higher B. Neither the brightest partial
        // nor the radial region number alone describes perceived height.
        private static readonly int[] Height = { 0, 3, 5, 7, 8, 10 };
        private static readonly int[] Region = { 5, 0, 1, 2, 3, 4 };

        internal static InstrumentPart Create(InstrumentPart melody, InstrumentPart harmony, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (harmony.HarmonyOnly) return harmony;
            List<PartHit> line = melody.Hits;
            int low = 128, high = -1;
            for (int i = 0; i < line.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                low = Math.Min(low, line[i].SourceKey);
                high = Math.Max(high, line[i].SourceKey);
            }
            // A tiny flourish with no room for a second attack cannot carry
            // a solo. A single real block chord is still useful on its own.
            if (low >= high || line[line.Count - 1].Action.SourceUs - line[0].Action.SourceUs < 130000)
                return harmony.Hits.Count != 0 ? harmony : new InstrumentPart { Failure = "缺少旋律或和弦" };

            var backing = Context(line, harmony.Hits, token);
            var ranks = new byte[line.Count];
            var trace = new byte[line.Count * 6];
            var previous = new int[6];
            var current = new int[6];
            // First solve the contour. Use that complete rendering as a soft
            // reference for recurring motifs, including within the same phrase.
            bool repeated = false;
            for (int pass = 0; pass < 2; pass++)
            {
                int first = 0;
                while (first < line.Count)
                {
                    token.ThrowIfCancellationRequested();
                    int end = first, bottom = 128, top = -1;
                    do
                    {
                        PartHit note = line[end];
                        repeated |= note.Model >= 0 && note.Model < end;
                        if (note.Tier <= 1)
                        {
                            bottom = Math.Min(bottom, note.SourceKey);
                            top = Math.Max(top, note.SourceKey);
                        }
                        end++;
                    }
                    while (end < line.Count && !line[end].StartsPhrase);
                    // A detached single pitch has no register of its own.
                    // Keep its contour linked to the preceding attack while
                    // retaining the full written gap between source times.
                    bool ownRegister = bottom < top;
                    if (!ownRegister) { bottom = low; top = high; }
                    int width = Math.Max(10, top - bottom);
                    for (int i = first; i < end; i++)
                    {
                        if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                        PartHit hit = line[i];
                        // Tenths of a semitone. Fit the structural notes to
                        // the register; an outlying grace note may touch a rail.
                        int target = 50 + (2 * hit.SourceKey - top - bottom) * 50 / width;
                        target = Math.Max(0, Math.Min(100, target));
                        int strength = 4 - hit.Tier;
                        int reference = pass > 0 && hit.Model >= 0 && hit.Model < i ? ranks[hit.Model] : -1;
                        bool reset = i == 0 || ownRegister && hit.StartsPhrase &&
                            hit.Action.SourceUs - line[i - 1].HeldUntilUs >= 350000;
                        int delta = reset ? 0 : hit.SourceKey - line[i - 1].SourceKey;
                        for (int r = 0; r < 6; r++)
                        {
                            int local = Math.Abs(target - Height[r] * 10) * strength;
                            if (reference >= 0) local += 30 * Math.Abs(reference - r);
                            int chord = backing[i];
                            if (chord >= 0 && Region[r] != chord)
                                local += HarmonyArrangement.Related(chord, Region[r]) ? 5 : 12;
                            int best = int.MaxValue, from = 0;
                            if (i == 0) best = 0;
                            else for (int p = 0; p < 6; p++)
                            {
                                // Prefer a repeated region over reversing a
                                // run. Spend the available steps at landmarks.
                                int move = Height[r] - Height[p];
                                if (!reset && (delta * move < 0 || delta == 0 && move != 0)) continue;
                                int cost = previous[p];
                                if (!reset)
                                {
                                    cost += Math.Abs(move * 10 - delta * 100 / width);
                                    if (delta != 0 && move == 0)
                                        cost += 10 + strength * 12 + (i == end - 1 ? 36 : 0);
                                }
                                if (cost < best) { best = cost; from = p; }
                            }
                            trace[i * 6 + r] = (byte)from;
                            current[r] = best + local;
                        }
                        var swap = previous;
                        previous = current;
                        current = swap;
                    }
                    first = end;
                }
                int rank = 0;
                for (int r = 1; r < 6; r++) if (previous[r] < previous[rank]) rank = r;
                for (int i = line.Count - 1; i >= 0; i--)
                {
                    ranks[i] = (byte)rank;
                    rank = trace[i * 6 + rank];
                }
                if (!repeated) break;
            }

            var result = new InstrumentPart { Adapted = true, Summary = "和弦独奏" };
            for (int i = 0; i < line.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                PartHit note = line[i];
                var action = new InstrumentEvent(note.Action.SourceUs, Region[ranks[i]]);
                result.Hits.Add(new PartHit(action, note.Weight, false, note.SourceKey, note.Tier,
                    note.HeldUntilUs, note.StartsPhrase, note.Model));
            }
            return result;
        }

        // A nearby chord can resolve ambiguous choices, but must not drag
        // the entire line to one region or persist across a long rest.
        private static int[] Context(List<PartHit> line, List<PartHit> harmony, CancellationToken token)
        {
            var context = new int[line.Count];
            int next = 0;
            for (int i = 0; i < line.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                long time = line[i].Action.SourceUs;
                while (next < harmony.Count && harmony[next].Action.SourceUs <= time) next++;
                context[i] = next != 0 && time - harmony[next - 1].Action.SourceUs <= 750000
                    ? harmony[next - 1].Action.Index : -1;
            }
            return context;
        }
    }
}
