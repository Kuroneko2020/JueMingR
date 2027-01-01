using System;
using System.Collections.Generic;
using System.Threading;
using Note = JueMingR.Features.Instruments.MidiReader.Note;

namespace JueMingR.Features.Instruments
{
    // Worker-local voice separation. The three readings favour connections,
    // exposed notes and articulation respectively. Compare whole paths in
    // source time; a busier hand does not earn more time by reattacking.
    internal static class MelodyReduction
    {
        private enum Reading { Connected, Exposed, Expressive }

        private struct Evidence
        {
            internal int Motion;
            internal int Masked;
            internal int Above, Rival;
            internal bool Overlap;
        }

        internal static List<Note> Extract(List<Note> notes, CancellationToken token)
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

            var evidence = Context(notes, token);
            var previous = new int[notes.Count];
            var score = new int[notes.Count];
            var path = new List<int>();
            var line = new List<Note>();
            long best = long.MinValue;
            for (Reading style = Reading.Connected; style <= Reading.Expressive; style++)
            {
                Trace(notes, evidence, style, previous, score, path, token);
                long value = Evaluate(notes, evidence, path, token);
                if (value <= best) continue;
                best = value;
                line.Clear();
                foreach (int index in path) line.Add(notes[index]);
            }
            return line;
        }

        // Link likely neighbours in both directions. Physical overlap and
        // track identity help separate simultaneous lines in a piano roll,
        // including a single track and channel. Links are soft evidence.
        private static int[] Neighbours(List<Note> notes, int direction, CancellationToken token)
        {
            var link = new int[notes.Count];
            var last = new int[128];
            for (int k = 0; k < last.Length; k++) last[k] = -1;
            for (int i = direction > 0 ? 0 : notes.Count - 1; i >= 0 && i < notes.Count;)
            {
                int first = i;
                do
                {
                    if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                    Note n = notes[i];
                    int nearest = -1, best = 55;
                    for (int k = Math.Max(0, n.Key - 12); k <= Math.Min(127, n.Key + 12); k++)
                    {
                        int candidate = last[k];
                        if (candidate < 0) continue;
                        Note other = notes[candidate];
                        Note a = direction > 0 ? other : n, b = direction > 0 ? n : other;
                        long gap = b.Start - a.End;
                        if (gap > 900000 || gap < -120000 || b.Quarter - a.Quarter > 5) continue;
                        int cost = 3 * Math.Abs(k - n.Key) + (a.Voice == b.Voice ? 0 : 16) +
                            Math.Abs(a.Velocity - b.Velocity) / 4 + (int)(Math.Abs(gap) / 30000);
                        if (cost < best) { best = cost; nearest = candidate; }
                    }
                    link[i] = nearest;
                    i += direction;
                } while (i >= 0 && i < notes.Count && notes[i].Start == notes[first].Start);
                for (int j = first; j != i; j += direction) last[notes[j].Key] = j;
            }
            return link;
        }

        private static Evidence[] Context(List<Note> notes, CancellationToken token)
        {
            var before = Neighbours(notes, 1, token);
            var after = Neighbours(notes, -1, token);
            var evidence = new Evidence[notes.Count];
            for (int i = 0; i < notes.Count; i++)
            {
                // Distinguish varied melodic movement from a drone or an
                // alternating two-key ostinato. Neither is excluded outright.
                int mask = 1 << (notes[i].Key % 12);
                int left = i, right = i;
                for (int d = 0; d < 3; d++)
                {
                    if (left >= 0) left = before[left];
                    if (right >= 0) right = after[right];
                    if (left >= 0) mask |= 1 << (notes[left].Key % 12);
                    if (right >= 0) mask |= 1 << (notes[right].Key % 12);
                }
                while ((mask &= mask - 1) != 0) evidence[i].Motion++;
            }

            // All physically held keys participate, including simultaneous
            // attacks. Ignore pedal tails and don't let an indefinitely held
            // drone mask later sections. The fixed MIDI domain bounds scans.
            var active = new int[128];
            for (int i = 0; i < notes.Count;)
            {
                int first = i;
                do
                {
                    int key = notes[i].Key, last = active[key] - 1;
                    if (last < 0 || notes[last].Start != notes[i].Start || notes[last].End < notes[i].End)
                        active[key] = i + 1;
                    i++;
                } while (i < notes.Count && notes[i].Start == notes[first].Start);
                for (int j = first; j < i; j++)
                {
                    if ((j & 127) == 0) token.ThrowIfCancellationRequested();
                    Note note = notes[j];
                    long middle = note.Start + Math.Min(350000, (note.End - note.Start) / 2);
                    for (int k = 0; k < active.Length; k++)
                    {
                        int p = active[k] - 1;
                        if (p < 0 || k == note.Key) continue;
                        Note other = notes[p];
                        // A simultaneous key competes even if released
                        // before this note's midpoint. For earlier attacks
                        // insist on physical, recent overlap.
                        bool brief = other.End <= middle;
                        if (other.Start != note.Start && (brief || note.Quarter - other.Quarter >= 4)) continue;
                        if (Math.Abs(k - note.Key) >= 7) evidence[j].Overlap = true;
                        int motion = Math.Min(2, evidence[p].Motion);
                        if (brief && motion == 0) continue;
                        int contrast = other.Velocity - note.Velocity;
                        int extra = other.End - other.Start > note.End - note.Start + 80000 ? 12 : 0;
                        int salience = contrast + extra + 12 * (motion - Math.Min(2, evidence[j].Motion));
                        evidence[j].Rival = Math.Max(evidence[j].Rival, salience);
                        if (!brief && k - note.Key >= 7)
                        {
                            // A sustained upper line is strong evidence, but
                            // weaker high ornaments must not evict a bass solo.
                            int exposed = 8 + 7 * motion;
                            salience += Math.Max(exposed / 2, exposed + Math.Min(0, contrast + extra));
                            evidence[j].Above = Math.Max(evidence[j].Above, salience);
                        }
                        evidence[j].Masked = Math.Max(evidence[j].Masked, salience);
                    }
                }
            }
            return evidence;
        }

        // A fixed-width frontier keeps alternative lines across intervening
        // accompaniment without a quadratic search over prior attacks.
        private static void Trace(List<Note> notes, Evidence[] evidence, Reading style, int[] previous,
            int[] score, List<int> path, CancellationToken token)
        {
            const int width = 16;
            var frontier = new int[width];
            var next = new int[width];
            int count = 0;
            for (int i = 0; i < notes.Count;)
            {
                long time = notes[i].Start;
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
                        Note prior = notes[p];
                        int value = score[p] - Transition(prior, note);
                        if (style == Reading.Connected && note.Start - prior.End < 450000)
                        {
                            // In polyphony a jump to a different register
                            // followed immediately by the opposite jump can
                            // be two independent voices interleaved. Compare
                            // a path that can leave that other hand alone.
                            if (evidence[i].Overlap || evidence[p].Overlap)
                                value -= Math.Max(0, Math.Abs(note.Key - prior.Key) - 9) * 3;
                            int from = previous[p];
                            if (from >= 0 && evidence[p].Overlap)
                                value -= Excursion(notes[from], prior, note);
                        }
                        if (value > best) { parent = p; best = value; }
                    }
                    previous[i] = parent;
                    score[i] = best + Credit(note, evidence[i], style);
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
                var swap = frontier;
                frontier = next;
                next = swap;
                count = size;
            }

            path.Clear();
            for (int p = frontier[0]; p >= 0; p = previous[p]) path.Add(p);
            path.Reverse();
        }

        private static int Excursion(Note left, Note middle, Note right)
        {
            int enter = middle.Key - left.Key, leave = right.Key - middle.Key;
            if (enter * leave >= 0 || middle.Start - left.End >= 450000 || right.Start - middle.End >= 450000)
                return 0;
            return Math.Min(150, Math.Max(0, Math.Min(Math.Abs(enter), Math.Abs(leave)) - 9) * 8);
        }

        private static int Credit(Note note, Evidence e, Reading style)
        {
            int value = Prominence(note) + 5 * Math.Min(2, e.Motion);
            int mask = e.Masked;
            if (style == Reading.Exposed) mask += e.Above;
            if (style == Reading.Expressive)
            {
                // This reading compares the hands without presuming that
                // a higher competing key is more important.
                mask = e.Rival + e.Rival / 2;
                value += (note.Velocity - 72) / 2;
            }
            int reduction = Math.Min(95, 2 * mask);
            return Math.Max(1, value * (100 - reduction) / 100);
        }

        private static long Evaluate(List<Note> notes, Evidence[] evidence, List<int> path, CancellationToken token)
        {
            long score = 0;
            for (int i = 0; i < path.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                Note n = notes[path[i]];
                Evidence e = evidence[path[i]];
                // Give short articulations some space, but never count
                // overlapping durations or a long silence as extra melody.
                long span = Math.Min(1400000, n.End - n.Start + 180000);
                if (i + 1 < path.Count) span = Math.Min(span, notes[path[i + 1]].Start - n.Start);
                int value = 65 + n.Velocity / 2 + 11 * Math.Min(2, e.Motion) - Math.Min(95, e.Masked + e.Above / 2);
                if (i > 0)
                {
                    Note prior = notes[path[i - 1]];
                    if (n.Start - prior.End < 300000)
                        value -= Math.Min(75, Math.Max(0, Math.Abs(n.Key - prior.Key) - 6) * 3);
                    if (e.Overlap && i + 1 < path.Count)
                    {
                        Note next = notes[path[i + 1]];
                        int turn = Excursion(prior, n, next);
                        value -= turn;
                        if (turn > 0)
                        {
                            // On a competing out-and-back gesture, even one
                            // leg beyond the entire native range is guaranteed
                            // to lose interval information. Charge that loss
                            // over at least one attack slot, even for a tap.
                            int reach = Math.Max(Math.Abs(n.Key - prior.Key), Math.Abs(next.Key - n.Key));
                            score -= 8L * Math.Max(0, reach - 24) * Math.Max(220000, span);
                        }
                    }
                }
                score += value * span;
            }
            return score;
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

        private static bool Supporting(Note backing, Note lead)
        {
            return Math.Abs(lead.Key - backing.Key) >= 14 && (lead.Velocity - backing.Velocity >= 15 ||
                lead.End - lead.Start > 2 * (backing.End - backing.Start));
        }

        private static int Prominence(Note n)
        {
            // Key-down duration carries more evidence than pedal resonance.
            // Scale the attack bonus by duration too, or repeated short bass
            // strokes win on event count alone.
            int register = Math.Min(13, Math.Abs(n.Key - 72) / 4);
            int attack = 12 + n.Velocity / 3 + n.Accent * 2 - register;
            int duration = (int)Math.Min(400, (n.End - n.Start) / 1000);
            return Math.Max(4, attack * (200 + duration) / 600 +
                (int)Math.Min(54, (n.End - n.Start) / 8000) +
                (int)Math.Min(5, (n.SoundEnd - n.End) / 40000));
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
    }
}
