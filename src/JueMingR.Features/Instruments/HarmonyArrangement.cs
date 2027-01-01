using System;
using System.Collections.Generic;
using System.Threading;
using Note = JueMingR.Features.Instruments.MidiReader.Note;

namespace JueMingR.Features.Instruments
{
    // All three guitars share the same six native regions. Infer in the
    // source key first, so an unavailable chord cannot erase a whole phrase.
    internal static class HarmonyArrangement
    {
        // 0..11 major, 12..23 minor. Inner to outer: G, Am, Bm, C, D, Em.
        private static readonly int[] Native = { 7, 21, 23, 0, 2, 16 };
        private const int Window = 12;
        private const int Silence = 24;

        private struct Attack
        {
            internal long Time;
            internal double Quarter;
            internal int Struck, Held, Lower, Pedal, Bass, Floor, Top, Ceiling, Accent, Strength;
            internal int BelowTop, AboveBass, InnerLead, Background;
            internal bool Break;
        }

        private struct Path
        {
            internal int Score, Start, Chord;
        }

        internal static InstrumentPart Create(List<Note> pitched, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var distribution = new int[12];
            var attacks = ReadAttacks(pitched, distribution, token);
            var chords = Segment(attacks, Scale(distribution), token);
            var map = new int[24];
            int shift = Fit(chords, map, token);
            var part = Strum(attacks, chords, map, shift, token);
            if (part.Hits.Count == 0) part.Failure = "无可用和弦";
            else
            {
                part.HarmonyOnly = OnlyBacking(attacks, chords, token);
                part.Summary = part.Adapted ? "推断和弦伴奏" : "和弦伴奏";
                if (shift != 0) part.Summary += (shift > 0 ? "，升" : "，降") + Math.Abs(shift) + "个半音";
            }
            return part;
        }

        private static int Bit(int key) => 1 << (key % 12);
        private static int Third(int chord) => (chord + (chord < 12 ? 4 : 3)) % 12;
        private static int Mask(int chord) => Bit(chord) | Bit(Third(chord)) | Bit(chord + 7);
        private static bool Several(int mask) => (mask & (mask - 1)) != 0;

        // A clean sequence of blocks or arpeggios has no independent line
        // to extract. Check the voicing: an independent moving line
        // against a fixed pitch may use only tones of the same triad.
        private static bool OnlyBacking(List<Attack> attacks, int[] chords, CancellationToken token)
        {
            var tops = new int[128];
            var bottoms = new int[128];
            var inner = new int[1 << 12]; // Indexed by the remaining pitch classes.
            int outside = -1;
            for (int i = 0; i < attacks.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                Attack a = attacks[i];
                int mask = chords[i] == Silence ? 0 : Mask(chords[i]);
                // A moving middle voice can be doubled by the unchanged
                // pitch classes above and below it. Compare absolute keys.
                if (a.InnerLead != 0 && (a.Struck != mask || a.Background == mask))
                {
                    if (inner[a.Background] != 0 && inner[a.Background] != a.InnerLead) return false;
                    inner[a.Background] = a.InnerLead;
                }
                // A spread triad is still a block. Where removing one
                // outer voice leaves the chord intact, check its movement.
                if (a.Bass < a.Ceiling && (a.Struck != mask || a.AboveBass == mask))
                {
                    if (bottoms[a.Ceiling] != 0 && bottoms[a.Ceiling] != a.Bass + 1) return false;
                    bottoms[a.Ceiling] = a.Bass + 1; // Key zero is valid.
                }
                if (a.Top > a.Floor && (a.Struck != mask || a.BelowTop == mask))
                {
                    if (tops[a.Floor] != 0 && tops[a.Floor] != a.Top) return false;
                    tops[a.Floor] = a.Top;
                }
                if ((a.Struck & ~mask) == 0) continue;
                // A single repeated key between isolated chords is not a solo.
                if (outside >= 0 && outside != a.Top) return false;
                outside = a.Top;
            }
            return true;
        }

        internal static bool Related(int left, int right) => Several(Mask(Native[left]) & Mask(Native[right]));

        private static List<Attack> ReadAttacks(List<Note> notes, int[] distribution, CancellationToken token)
        {
            var result = new List<Attack>(notes.Count);
            // At an onset only the last release per key matters. Duplicates,
            // overlapping tracks and octave doublings cannot multiply a vote.
            var release = new long[128];
            var ring = new long[128];
            for (int i = 0; i < notes.Count;)
            {
                token.ThrowIfCancellationRequested();
                Note first = notes[i];
                var a = new Attack { Time = first.Start, Quarter = first.Quarter, Bass = 128 };
                int strongest = 0, other = 0, lead = 0;
                do
                {
                    Note n = notes[i++];
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    if (n.End <= n.Start) continue;
                    // Track the pitch classes strictly inside each edge.
                    // Onset input order is not guaranteed to be low to high.
                    if (a.Struck != 0 && n.Key != a.Top) a.BelowTop |= Bit(Math.Min(n.Key, a.Top));
                    if (a.Struck != 0 && n.Key != a.Bass) a.AboveBass |= Bit(Math.Max(n.Key, a.Bass));
                    a.Struck |= Bit(n.Key);
                    a.Accent = Math.Max(a.Accent, n.Accent);
                    a.Bass = Math.Min(a.Bass, n.Key);
                    a.Top = Math.Max(a.Top, n.Key);
                    int sustain = (int)Math.Min(5, (n.End - n.Start) / 100000);
                    // With a sustained bed, a staccato lead may be short
                    // on every beat. Check its attack level independently.
                    if (n.Velocity > strongest)
                    {
                        if (strongest != 0) a.Background |= Bit(lead);
                        other = strongest;
                        strongest = n.Velocity;
                        lead = n.Key;
                    }
                    else
                    {
                        other = Math.Max(other, n.Velocity);
                        a.Background |= Bit(n.Key);
                    }
                    a.Strength = Math.Max(a.Strength, 8 + n.Velocity / 24 + sustain + n.Accent * 2);
                    release[n.Key] = Math.Max(release[n.Key], n.End);
                    // A forgotten pedal must not establish harmony indefinitely.
                    ring[n.Key] = Math.Max(ring[n.Key], Math.Min(n.SoundEnd, n.End + 1500000));
                }
                while (i < notes.Count && notes[i].Start == a.Time);
                if (a.Struck == 0) continue;
                if (lead > a.Bass && lead < a.Top && strongest - other >= 16)
                    a.InnerLead = lead;
                // Count even brief simultaneous attacks. For earlier keys,
                // ignore incidental overlaps during a legato handoff.
                a.Held = a.Struck;
                a.Floor = a.Bass;
                a.Ceiling = a.Top;
                for (int k = 0; k < 128; k++)
                {
                    if (release[k] > a.Time)
                    {
                        if (release[k] - a.Time < 50000) continue;
                        a.Held |= Bit(k);
                        a.Floor = Math.Min(a.Floor, k);
                        a.Ceiling = Math.Max(a.Ceiling, k);
                        if (k < a.Bass && a.Lower == 0) a.Lower = Bit(k);
                    }
                    else if (ring[k] > a.Time) a.Pedal |= Bit(k);
                }
                for (int k = 0; k < 12; k++)
                    if ((a.Struck & Bit(k)) != 0) distribution[k] += a.Strength;
                if (result.Count != 0)
                {
                    Attack last = result[result.Count - 1];
                    a.Break = a.Quarter - last.Quarter > 2 || a.Time - last.Time > 1600000;
                }
                result.Add(a);
            }
            return result;
        }

        // Major and relative minor share a pitch collection. This weak prior
        // breaks ties for missing thirds without prohibiting borrowed chords.
        private static int Scale(int[] distribution)
        {
            int best = -1, scale = 0;
            for (int i = 0; i < 12; i++)
            {
                int mask = 0, score = 0;
                foreach (int chord in Native) mask |= Mask(Transpose(chord, i));
                for (int k = 0; k < 12; k++)
                    if ((mask & Bit(k)) != 0) score += distribution[k];
                if (score > best) { best = score; scale = mask; }
            }
            return scale;
        }

        // Compare variable-length explanations with leaving an attack bare.
        // Keep one best prefix per boundary. Previous harmony is a soft cue,
        // not a reason to admit a segment that lacks its own evidence.
        private static int[] Segment(List<Attack> attacks, int scale, CancellationToken token)
        {
            int count = attacks.Count;
            var path = new Path[count + 1];
            path[0].Chord = Silence;
            var weight = new int[12];
            var partners = new int[12];
            for (int end = 0; end < count; end++)
            {
                token.ThrowIfCancellationRequested();
                var best = new Path { Score = path[end].Score, Start = end, Chord = Silence };
                Array.Clear(weight, 0, 12);
                Array.Clear(partners, 0, 12);
                int total = 0, bass = 128, struck = 0, pedal = 0, leaps = 0;
                Attack last = attacks[end];
                // Bound both score time and work: huge PPQ, very dense input
                // and long empty stretches never require a tick/beat grid.
                for (int i = end; i >= 0 && end - i < Window; i--)
                {
                    Attack a = attacks[i];
                    if (last.Quarter - a.Quarter > 4 || last.Time - a.Time > 3000000) break;
                    if (i < end)
                    {
                        Attack next = attacks[i + 1];
                        if (next.Break) break;
                        if (Math.Abs(next.Bass - a.Bass) >= 3) leaps++;
                    }
                    bass = Math.Min(bass, a.Bass);
                    struck |= a.Struck;
                    pedal |= a.Pedal;
                    for (int k = 0; k < 12; k++)
                    {
                        if ((a.Struck & Bit(k)) == 0) continue;
                        weight[k] += a.Strength;
                        total += a.Strength;
                        partners[k] |= a.Held;
                    }
                    // Either voice may outlast the lookback. A held note
                    // supports new attacks without replaying its own onset.
                    int local = struck | a.Held;
                    if (!Several(local)) continue;
                    // A scale run may contain all the notes of a triad. A
                    // broken chord without overlap also needs distinct skips,
                    // time to articulate them and a coherent pitch collection.
                    bool broken = leaps >= 2 && last.Quarter - a.Quarter >= (end - i == 2 ? 1 : .5)
                        && last.Time - a.Time >= 120000;
                    for (int c = 0; c < 24; c++)
                    {
                        int root = c % 12, third = Third(c), fifth = (c + 7) % 12;
                        int mask = Mask(c);
                        if (!Several(local & mask) || (a.Struck & mask) == 0 || (last.Struck & mask) == 0) continue;
                        int matched = weight[root] + weight[third] + weight[fifth];
                        int foreign = total - matched;
                        if (matched < 2 * foreign) continue;
                        bool complete = (local & mask) == mask;
                        bool pair = Several(partners[root] & mask) || Several(partners[third] & mask)
                            || Several(partners[fifth] & mask);
                        // A repeated bass/third or bass/fifth figure under
                        // pedal can imply a chord even with one tone missing.
                        bool alternating = leaps >= 3 && foreign == 0 && (pedal & struck & mask) != 0;
                        if (!pair && !(broken && (complete || alternating) && matched >= 4 * foreign)) continue;
                        int score = path[i].Score + 2 * (matched - foreign) - (complete ? 15 : 30);
                        if (a.Lower != 0 ? a.Lower == Bit(root) : bass % 12 == root) score += 6;
                        if ((scale & mask) == mask) score += 3;
                        if (!complete && ((struck | pedal) & mask) == mask) score += 5;
                        int previous = path[i].Chord;
                        if (previous != Silence && !a.Break && previous != c)
                        {
                            int distance = (root + 24 - previous) % 12;
                            score -= (distance == 5 || distance == 7 ? 6 : 10) - a.Accent * 2;
                        }
                        if (score > best.Score) best = new Path { Score = score, Start = i, Chord = c };
                    }
                }
                path[end + 1] = best;
            }
            var result = new int[count];
            for (int end = count; end > 0;)
            {
                Path step = path[end];
                while (end > step.Start) result[--end] = step.Chord;
            }
            return result;
        }

        private static int Transpose(int chord, int shift) => chord / 12 * 12 + (chord + shift + 12) % 12;

        // Preserve exact triads first. For missing shapes prefer shared
        // tones, then root and quality. Use one mapping per song so the same
        // theme in a later phrase gets the same substitutions.
        private static int Cost(int source, int target)
        {
            if (source == target) return 0;
            int common = Mask(source) & Mask(target);
            int cost = Several(common) ? 8 : common != 0 ? 16 : 24;
            int distance = Math.Abs(source % 12 - target % 12);
            if (distance != 0) cost += 3;
            if (common == 0) cost += Math.Min(distance, 12 - distance);
            if (source / 12 != target / 12) cost += 2;
            return cost;
        }

        private static int Fit(int[] chords, int[] map, CancellationToken token)
        {
            int best = int.MaxValue, shift = 0;
            var candidate = new int[24];
            var costs = new int[24];
            for (int s = -5; s <= 6; s++)
            {
                token.ThrowIfCancellationRequested();
                for (int c = 0; c < 24; c++)
                {
                    int desired = Transpose(c, s);
                    costs[c] = int.MaxValue;
                    for (int j = 0; j < Native.Length; j++)
                    {
                        int loss = Cost(desired, Native[j]);
                        if (loss < costs[c]) { costs[c] = loss; candidate[c] = j; }
                    }
                }
                int total = 0, previous = Silence;
                foreach (int c in chords)
                {
                    if (c != Silence)
                    {
                        total += costs[c];
                        if (previous != Silence && previous != c && candidate[previous] == candidate[c]) total += 8;
                    }
                    previous = c;
                }
                if (total < best || total == best && Math.Abs(s) < Math.Abs(shift))
                {
                    best = total;
                    shift = s;
                    Array.Copy(candidate, map, 24);
                }
            }
            return shift;
        }

        private static InstrumentPart Strum(List<Attack> attacks, int[] chords, int[] map, int shift, CancellationToken token)
        {
            var part = new InstrumentPart();
            int previous = Silence;
            double last = 0;
            for (int i = 0; i < chords.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                Attack a = attacks[i];
                int c = chords[i];
                if (a.Break || c == Silence) previous = Silence;
                if (c == Silence) continue;
                int mask = Mask(c);
                int tones = a.Struck & mask;
                if (tones == 0) continue;
                // A single block chord amid repeated solo notes does not
                // justify extending the accompaniment over those repetitions.
                bool direct = tones == mask;
                if (!Several(a.Held & mask) && !MovingTone(attacks, chords, i, i - 1, mask)
                    && !MovingTone(attacks, chords, i, i + 1, mask)) continue;
                bool change = previous != c;
                bool bass = a.Bass % 12 == c % 12;
                double span = a.Quarter - last;
                // A bass entry can justify an upbeat. Repeated taps under
                // the same held voice should still follow the main pulse.
                bool bassEntry = bass && i > 0 && a.Bass != attacks[i - 1].Bass;
                if (!change && !Several(tones) && span < 1 && (span < .45 || a.Accent < 2 && !bassEntry)) continue;
                int weight = 25 + a.Accent * 6 + a.Strength / 2 + (direct ? 14 : 0)
                    + (change ? 25 : 0) + (bass ? 8 : 0);
                int index = map[c];
                part.Hits.Add(new PartHit(new InstrumentEvent(a.Time, index), Math.Min(100, weight),
                    Native[index] != Transpose(c, shift)));
                if (!direct) part.Adapted = true;
                previous = c;
                last = a.Quarter;
            }
            return part;
        }

        private static bool MovingTone(List<Attack> attacks, int[] chords, int i, int j, int mask)
        {
            if (j < 0 || j >= chords.Length || chords[i] != chords[j] || attacks[Math.Max(i, j)].Break) return false;
            int other = attacks[j].Struck & mask;
            return other != mask && (other & ~attacks[i].Struck) != 0;
        }
    }
}
