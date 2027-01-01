using System;
using System.Collections.Generic;
using System.Threading;

namespace JueMingR.Features.Instruments
{
    // One worker, one source revision. All passes reuse the same bounded
    // scratch arrays. Neither the player nor the library retains this object.
    internal sealed class ArrangementRhythm
    {
        private enum Role { Melody, Chords, Drums }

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
        private readonly int[] layer, selected;

        internal ArrangementRhythm(MidiReader score, CancellationToken token)
        {
            this.score = score;
            this.token = token;
            paths = new Path[score.Notes.Count];
            layer = new int[paths.Length];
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
                // A pair of passing notes can straddle one structural peak.
                // Discount them before scoring changes as well as attacks,
                // otherwise two movement bonuses can buy away the peak.
                int weight = hits[i].Weight;
                if (hits[i].Tier == 2) weight = weight * 2 / 3;
                if (hits[i].Tier == 3) weight /= 4;
                priorities[i] = new Priority { Weight = Math.Max(1, weight) };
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

        internal Performance Schedule(InstrumentPart part, int type)
        {
            token.ThrowIfCancellationRequested();
            var hits = part.Hits;
            if (hits.Count == 0) return new Performance(part.Failure);

            // Animation plus a neutral step, measured in microseconds times
            // 60. Real eligibility, release and mana stay with the host.
            long budget = (type == 1305 ? 24L : 13L) * 1000000;
            Role role = type == 4673 ? Role.Drums : hits[0].SourceKey >= 0 ? Role.Melody : Role.Chords;
            // Each level is an actual subsequence. The same gesture can be
            // adjacent on the structural line even when interrupted on the
            // detailed one. Preserve everything if it already fits at tempo.
            int levels = 0;
            bool fits = true;
            for (int i = 0; i < hits.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                levels |= 1 << hits[i].Tier;
                selected[i] = i;
                if (i > 0 && (hits[i].Action.SourceUs - hits[i - 1].Action.SourceUs) * 60 < budget) fits = false;
            }
            if (fits) return Grade(part, type, role, hits.Count, budget, budget);

            Rank(hits, role, budget);
            var choice = new Choice();
            for (int tier = 0; tier <= 3; tier++)
                if ((levels & (1 << tier)) != 0) Compare(hits, tier, budget, ref choice);
            return Grade(part, type, role, choice.Count, budget, choice.Speed);
        }

        private struct Choice
        {
            internal int Count;
            internal long Speed;
            internal double Value;
        }

        private void Compare(List<PartHit> hits, int tier, long budget, ref Choice choice)
        {
            int size = 0, intervals = 0, crowded = 0;
            for (int i = 0; i < hits.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                if (hits[i].Tier > tier) continue;
                if (size > 0 && !hits[i].StartsPhrase)
                {
                    long gap = (hits[i].Action.SourceUs - hits[layer[size - 1]].Action.SourceUs) * 60;
                    intervals++;
                    // Count only conflicts a supported tempo could resolve.
                    if (gap < budget && gap * 100 >= budget * 60) crowded++;
                }
                layer[size++] = i;
            }

            // Slowing every phrase for isolated runs is costly. A recurrent
            // pulse that just exceeds the use rate benefits from more leeway.
            double pressure = intervals == 0 ? 0 : (double)crowded / intervals;
            double tempoCost = 2 - 1.65 * pressure;
            for (int percent = 100; percent >= 60; percent -= 5)
            {
                // Embellishments may occupy available space, never demand a
                // slower song than the best arrangement without them.
                long minimum = budget * percent / 100;
                if (tier == 3) minimum = Math.Max(minimum, choice.Speed);
                int end = BestPath(hits, size, minimum);
                long fastest = budget;
                int length = 0;
                for (int i = end; i >= 0; i = paths[i].Previous)
                {
                    int previous = paths[i].Previous;
                    if (previous >= 0)
                        fastest = Math.Min(fastest, (hits[i].Action.SourceUs - hits[previous].Action.SourceUs) * 60);
                    length++;
                }
                double stretch = (double)budget / fastest - 1;
                double value = paths[end].Value / (1 + tempoCost * stretch);
                if (value > choice.Value || value == choice.Value && fastest > choice.Speed)
                {
                    choice.Value = value;
                    choice.Speed = fastest;
                    choice.Count = length;
                    int cursor = length;
                    for (int i = end; i >= 0; i = paths[i].Previous) selected[--cursor] = i;
                }
                if (length == size || tier == 3 && minimum == choice.Speed) break;
            }
        }

        // Weighted interval scheduling with a bonus for preserving successive
        // attacks intact. The last legal predecessor only moves forward. Even
        // thousands of attacks within one cooldown still take one linear pass.
        private int BestPath(List<PartHit> hits, int size, long minimum)
        {
            int legal = -1;
            for (int k = 0; k < size; k++)
            {
                if ((k & 255) == 0) token.ThrowIfCancellationRequested();
                int i = layer[k], neighbor = k == 0 ? -1 : layer[k - 1];
                long time = hits[i].Action.SourceUs;
                while (legal + 1 < k && (time - hits[layer[legal + 1]].Action.SourceUs) * 60 >= minimum) legal++;
                int previous = legal < 0 ? -1 : paths[layer[legal]].Best;
                int value = previous < 0 ? 0 : paths[previous].Value;
                int index = hits[i].Action.Index;
                int motion = 0;
                // Taking every other attack of a fast alternation can turn
                // an entire part into one pitch, chord or drum. Reward real
                // changes of native region, never a repeated pulse.
                if (legal >= 0 && !hits[i].StartsPhrase && hits[neighbor].Action.Index != index)
                {
                    // A weak grace note can offer two changes in place of a
                    // single strong beat. Discount that contrast on both sides.
                    int a = priorities[neighbor].Weight, b = priorities[i].Weight;
                    motion = Math.Max(0, 10 + Math.Min(a, b) - Math.Abs(a - b) / 2);
                    int other = hits[previous].Action.Index == index ? paths[layer[legal]].Other : previous;
                    if (other >= 0 && time - hits[other].Action.SourceUs <= ActiveGapUs &&
                        paths[other].Value + motion > value)
                    {
                        previous = other;
                        value = paths[other].Value + motion;
                    }
                }
                if (legal >= 0 && legal == k - 1 && !hits[i].StartsPhrase &&
                    time - hits[neighbor].Action.SourceUs <= ActiveGapUs)
                {
                    int continuity = hits[i].Tier == 3 || hits[neighbor].Tier == 3 ? 0 : 20;
                    int consecutive = paths[neighbor].Value + motion + continuity;
                    if (consecutive > value) { previous = neighbor; value = consecutive; }
                }
                value += priorities[i].Weight + priorities[i].Downbeat;
                if (hits[i].Tier == 0) value += 40;
                else if (hits[i].Tier == 1) value += 25;
                else if (hits[i].Tier == 2) value += 12;
                if (hits[i].StartsPhrase) value += 18;
                int best = neighbor < 0 ? -1 : paths[neighbor].Best;
                int alternate = neighbor < 0 ? -1 : paths[neighbor].Other;
                if (best < 0 || value > paths[best].Value)
                {
                    if (best >= 0 && hits[best].Action.Index != index) alternate = best;
                    best = i;
                }
                else if (hits[best].Action.Index != index && (alternate < 0 || value > paths[alternate].Value))
                    alternate = i;
                paths[i] = new Path { Previous = previous, Value = value, Best = best, Other = alternate };
            }
            return paths[layer[size - 1]].Best;
        }

        private Performance Grade(InstrumentPart part, int type, Role role, int count, long budget, long speed)
        {
            var hits = part.Hits;
            var events = new InstrumentEvent[count];
            int kept = 0, replaced = 0;
            long weight = 0, retained = 0, anchors = 0, preserved = 0;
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
                if (hit.Tier == 0) anchors += hit.Weight;
                if (kept >= count || selected[kept] != i) continue;
                retained += importance;
                if (hit.Tier == 0) preserved += hit.Weight;
                if (hit.Replaced) replaced++;
                events[kept++] = hit.Action;
            }

            bool melody = role == Role.Melody;
            bool partial;
            if (!CoversScore(events, role, out partial))
                return new Performance(melody ? "旋律零散" :
                    role == Role.Drums ? "鼓点零散" : "和弦零散");
            // Losing many passing notes is acceptable when the recognizable
            // skeleton still spans the score. Repeated attacks added for
            // sample length must never rescue a missing phrase.
            if (melody && retained * 4 < weight && (anchors == 0 || preserved * 2 < anchors) &&
                events[count - 1].SourceUs - events[0].SourceUs >= 4 * ActiveGapUs)
                return new Performance("旋律过密");

            string summary = part.Summary;
            if (replaced > 0) summary += "，替换" + replaced + (melody ? "音" : "处");
            if (count < hits.Count) summary += "，省略" + (hits.Count - count) + "处";
            if (partial) summary += role == Role.Drums ? "，较稀疏" : "，局部稀疏";
            long duration = (score.DurationUs * budget + speed - 1) / speed;
            if (speed < budget)
            {
                long percent = (100 * speed + budget / 2) / budget;
                summary += percent == 100 ? "，略微降速" : "，原速的" + percent + "%";
            }
            // Only the non-weapon harp and bell may rearticulate a held
            // source note. The original selection owns timing and grading.
            if (type == 508 || type == 507)
            {
                events = InstrumentArticulation.Apply(type, part, events, score.DurationUs, duration, token);
                if (events.Length > count) summary += "，长音补弹";
            }
            return new Performance(summary, events, duration, part.Adapted || replaced > 0 ||
                count < hits.Count || partial || speed < budget || events.Length > count);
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
