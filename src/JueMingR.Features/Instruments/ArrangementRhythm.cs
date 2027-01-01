using System;
using System.Collections.Generic;
using System.Threading;

namespace JueMingR.Features.Instruments
{
    // One worker, one source revision. All passes reuse the same bounded
    // scratch arrays. Neither the player nor the library retains this object.
    internal sealed class ArrangementRhythm
    {
        internal enum Role { Melody, Axe, Chords, Drums }

        internal readonly struct Performance
        {
            private readonly string reason;
            private readonly InstrumentEvent[] events;
            private readonly long duration;
            private readonly bool adapted;

            internal Performance(string reason, InstrumentEvent[] events = null, long duration = 0, bool adapted = false)
            {
                this.reason = reason;
                this.events = events;
                this.duration = duration;
                this.adapted = adapted;
            }

            internal InstrumentVersion For(int type) => new InstrumentVersion(type, reason, events, duration, adapted);
        }

        private struct Path
        {
            internal int Previous, Value; // Best sequence ending on this attack.
            internal int Best, Other; // Prefix winner and runner at a different pitch, chord or drum.
        }

        private const long ActiveGapUs = 2000000;
        private readonly MidiReader score;
        private readonly CancellationToken token;
        private readonly Path[] paths;
        private readonly Priority[] priorities;
        private readonly int[] selected;

        internal ArrangementRhythm(MidiReader score, CancellationToken token)
        {
            this.score = score;
            this.token = token;
            paths = new Path[score.Notes.Count];
            selected = new int[paths.Length];
            priorities = new Priority[paths.Length];
        }

        // Weigh source prominence separately from a change of chord
        // or drum. A short quiet ornament can be a complete triad too.
        private struct Priority
        {
            internal int Weight, Downbeat, Strength;
        }

        private void Rank(List<PartHit> hits, Role role, long budget)
        {
            bool drums = role == Role.Drums;
            bool backing = drums || role == Role.Chords;
            int source = 0;
            for (int i = 0; i < hits.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                priorities[i] = new Priority { Weight = hits[i].Weight };
                if (!backing) continue;
                long time = hits[i].Action.SourceUs;
                while (source < score.Notes.Count && score.Notes[source].Start <= time)
                {
                    var note = score.Notes[source++];
                    if (note.Start != time || note.Drum != drums || !drums && note.End <= note.Start) continue;
                    // Drum note-offs often encode only the pad trigger.
                    // For harmony measure key-down time, not pedal resonance.
                    int span = drums ? 1 : 80 + (int)Math.Min(240, (note.End - note.Start) / 1000);
                    priorities[i].Strength = Math.Max(priorities[i].Strength, note.Velocity * span);
                    // Repeated three-attack skips would drift across bar lines.
                    if (note.Accent == 3) priorities[i].Downbeat = 25;
                }
            }
            if (!backing) return;

            // Sliding maximum among attacks that conflict at source speed.
            // Reuse the selection buffer as a decreasing queue before the
            // first tempo pass. A whole soft passage keeps its usual weight.
            int head = 0, tail = 0, next = 0;
            for (int i = 0; i < hits.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                long time = hits[i].Action.SourceUs;
                while (next < hits.Count && (hits[next].Action.SourceUs - time) * 60 < budget)
                {
                    while (head < tail && priorities[selected[tail - 1]].Strength <= priorities[next].Strength) tail--;
                    selected[tail++] = next++;
                }
                while ((time - hits[selected[head]].Action.SourceUs) * 60 >= budget) head++;
                int peak = priorities[selected[head]].Strength;
                int strength = priorities[i].Strength * 2;
                if (strength >= peak) continue;
                priorities[i].Weight = Math.Max(1, priorities[i].Weight * strength / peak);
                priorities[i].Downbeat = priorities[i].Downbeat * strength / peak;
            }
        }

        internal Performance Schedule(InstrumentPart part, Role role = Role.Melody)
        {
            token.ThrowIfCancellationRequested();
            var hits = part.Hits;
            if (hits.Count == 0) return new Performance(part.Failure);

            // Animation plus a neutral step, measured in microseconds times
            // 60. Real eligibility, release and mana stay with the host.
            long budget = (role == Role.Axe ? 24L : 13L) * 1000000;
            Rank(hits, role, budget);
            int count = 0;
            long speed = budget;
            double best = -1;
            for (int percent = 100; percent >= 60; percent -= 5)
            {
                int end = BestPath(hits, budget * percent / 100);
                long fastest = budget;
                int length = 0;
                for (int i = end; i >= 0; i = paths[i].Previous)
                {
                    int previous = paths[i].Previous;
                    if (previous >= 0)
                        fastest = Math.Min(fastest, (hits[i].Action.SourceUs - hits[previous].Action.SourceUs) * 60);
                    length++;
                }
                // Only charge the slowdown actually needed by this sequence.
                // Penalize it across the whole part so an isolated ornament
                // rarely pays, but a sustained faster pulse can be preserved.
                double loss = 1 - (double)fastest / budget;
                double value = paths[end].Value * (1 - .4 * loss * (1 + loss));
                if (value > best)
                {
                    best = value;
                    speed = fastest;
                    count = length;
                    int cursor = count;
                    for (int i = end; i >= 0; i = paths[i].Previous) selected[--cursor] = i;
                }
                if (length == hits.Count) break;
            }
            return Grade(part, role, count, budget, speed);
        }

        // Weighted interval scheduling with a bonus for preserving successive
        // attacks intact. The last legal predecessor only moves forward. Even
        // thousands of attacks within one cooldown still take one linear pass.
        private int BestPath(List<PartHit> hits, long minimum)
        {
            int legal = -1;
            for (int i = 0; i < hits.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                long time = hits[i].Action.SourceUs;
                while (legal + 1 < i && (time - hits[legal + 1].Action.SourceUs) * 60 >= minimum) legal++;
                int previous = legal < 0 ? -1 : paths[legal].Best;
                int value = previous < 0 ? 0 : paths[previous].Value;
                int index = hits[i].Action.Index;
                int motion = 0;
                // Taking every other attack of a fast alternation can turn
                // an entire part into one pitch, chord or drum. Reward real
                // changes of native region, never a repeated pulse.
                if (legal >= 0 && hits[i - 1].Action.Index != index)
                {
                    // A weak grace note can offer two changes in place of a
                    // single strong beat. Discount that contrast on both sides.
                    int a = priorities[i - 1].Weight, b = priorities[i].Weight;
                    motion = Math.Max(0, 10 + Math.Min(a, b) - Math.Abs(a - b) / 2);
                    int other = hits[previous].Action.Index == index ? paths[legal].Other : previous;
                    if (other >= 0 && time - hits[other].Action.SourceUs <= ActiveGapUs &&
                        paths[other].Value + motion > value)
                    {
                        previous = other;
                        value = paths[other].Value + motion;
                    }
                }
                if (legal >= 0 && legal == i - 1 && time - hits[legal].Action.SourceUs <= ActiveGapUs &&
                    paths[legal].Value + motion + 20 > value)
                {
                    previous = legal;
                    value = paths[legal].Value + motion + 20;
                }
                value += 25 + priorities[i].Weight + priorities[i].Downbeat;
                int best = i == 0 ? -1 : paths[i - 1].Best;
                int alternate = i == 0 ? -1 : paths[i - 1].Other;
                if (best < 0 || value > paths[best].Value)
                {
                    if (best >= 0 && hits[best].Action.Index != index) alternate = best;
                    best = i;
                }
                else if (hits[best].Action.Index != index && (alternate < 0 || value > paths[alternate].Value))
                    alternate = i;
                paths[i] = new Path { Previous = previous, Value = value, Best = best, Other = alternate };
            }
            return paths[hits.Count - 1].Best;
        }

        private Performance Grade(InstrumentPart part, Role role, int count, long budget, long speed)
        {
            var hits = part.Hits;
            var events = new InstrumentEvent[count];
            int kept = 0, replaced = 0;
            long weight = 0, retained = 0;
            for (int i = 0; i < hits.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                var hit = hits[i];
                // Weight by local span. A dense flourish must not outweigh
                // entire phrases, nor can a long rest inflate one note.
                long time = hit.Action.SourceUs;
                long left = i == 0 ? 0 : time - hits[i - 1].Action.SourceUs;
                long right = i + 1 == hits.Count ? 0 : hits[i + 1].Action.SourceUs - time;
                long importance = hit.Weight * (Math.Min(left, ActiveGapUs) + Math.Min(right, ActiveGapUs));
                weight += importance;
                if (kept >= count || selected[kept] != i) continue;
                retained += importance;
                if (hit.Replaced) replaced++;
                events[kept++] = hit.Action;
            }

            bool melody = role == Role.Melody || role == Role.Axe;
            bool partial;
            if (!CoversScore(events, role, out partial))
                return new Performance(melody ? "旋律片段过短或过于零散" :
                    role == Role.Drums ? "鼓点零散，无法形成节奏" : "和弦零散，无法形成伴奏");
            if (melody && retained * 4 < weight && events[count - 1].SourceUs - events[0].SourceUs >= 4 * ActiveGapUs)
                return new Performance("旋律过密，难以保留主要节奏");

            string summary = part.Summary;
            if (replaced > 0) summary += "，替换" + replaced + (melody ? "音" : "处");
            if (count < hits.Count) summary += "，略去" + (hits.Count - count) + "处密音";
            if (partial) summary += role == Role.Drums ? "，鼓点较疏" : "，部分乐段较疏";
            long duration = (score.DurationUs * budget + speed - 1) / speed;
            if (speed < budget)
            {
                long percent = (100 * speed + budget / 2) / budget;
                summary += percent == 100 ? "，略微降速" : "，约为原速的" + percent + "%";
            }
            return new Performance(summary, events, duration,
                part.Adapted || replaced > 0 || count < hits.Count || partial || speed < budget);
        }

        // Walk the source and the selected part together, comparing attacks
        // on one clock. Long gaps common to both contribute equally, whereas
        // continued source activity during an absent part exposes a hole.
        private bool CoversScore(InstrumentEvent[] events, Role role, out bool partial)
        {
            partial = false;
            if (events.Length == 1 && score.DurationUs >= 4 * ActiveGapUs) return false;
            long active = 0, covered = 0, lastHit = 0, longestHole = 0, previous = -1;
            int next = 0;
            foreach (var note in score.Notes)
            {
                token.ThrowIfCancellationRequested();
                if (note.Start >= score.DurationUs) break;
                if (previous >= 0) active += Math.Min(ActiveGapUs, note.Start - previous);
                previous = note.Start;
                if (next == events.Length || events[next].SourceUs != note.Start) continue;
                long gap = active - lastHit;
                long credit = next == 0 ? 0 : Math.Min(ActiveGapUs, gap);
                covered += credit;
                longestHole = Math.Max(longestHole, gap - credit);
                lastHit = active;
                next++;
            }
            longestHole = Math.Max(longestHole, active - lastHit);
            if (active < 2 * ActiveGapUs) return true;
            // An independently recurring drum part may legitimately leave
            // space between strokes. Do not grant that exception to inferred
            // chords, an isolated opening cluster or a long missing section.
            bool recurring = role == Role.Drums && covered * 6 >= active && longestHole * 6 <= active;
            if ((!recurring && covered * 3 < active) || longestHole * 2 > active) return false;
            partial = covered * 4 < active * 3 || longestHole * 5 > active;
            return true;
        }
    }
}
