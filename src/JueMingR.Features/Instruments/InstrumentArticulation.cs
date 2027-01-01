using System;
using System.Collections.Generic;
using System.Threading;

namespace JueMingR.Features.Instruments
{
    // Worker only. A reattack is an ordinary event on the shared source
    // clock, never a held input or a timer surviving a pause, seek or switch.
    internal static class InstrumentArticulation
    {
        internal static InstrumentEvent[] Apply(int type, InstrumentPart part, InstrumentEvent[] events,
            long sourceDuration, long versionDuration, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // Extra uses of a weapon could spend mana, attack or cut tiles.
            if ((type != 508 && type != 507) || events.Length == 0) return events;

            var hits = part.Hits;
            var scale = (double)versionDuration / sourceDuration;
            // Convert the host's 13-update clearance back to source time,
            // rounding up. Check both neighbours even when the tempo changes.
            long denominator = 60 * versionDuration;
            long clearance = (13000000L * sourceDuration + denominator - 1) / denominator;
            List<InstrumentEvent> expanded = null;
            int next = 0;
            for (int i = 0; i < hits.Count && next < events.Length; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                var hit = hits[i];
                var attack = events[next];
                if (hit.Action.SourceUs != attack.SourceUs) continue;
                expanded?.Add(attack);
                next++;
                if (hit.SourceKey < 0 || hit.Tier == 3) continue;

                // Stop at the next melodic candidate, even one dropped by
                // scheduling. Neither pedal resonance nor an empty interval
                // proves that the player kept the original key depressed.
                long start = attack.SourceUs;
                long boundary = i + 1 < hits.Count ? hits[i + 1].Action.SourceUs : sourceDuration;
                long held = Math.Min(hit.HeldUntilUs, boundary) - start;
                if (held < 2 * clearance) continue;
                double playingUs = held * scale;
                if (playingUs < 550000) continue;
                // Item_26 and Item_35 sample lengths at 44.1 kHz. Pitch is
                // relative in octaves. These are duration estimates only.
                double sampleUs = (type == 508 ? 18880 : 38400) * (1000000d / 44100) * Math.Pow(2, -attack.Pitch);
                if (playingUs < sampleUs + 100000) continue;

                // Prefer the pulse between attacks to small differences in
                // finger release. A real rest ends the subdivision at key-up.
                long gap = boundary - start;
                bool linked = i + 1 < hits.Count && !hits[i + 1].StartsPhrase &&
                    gap - held <= held / 8 && (gap - held) * scale <= 120000;
                long span = linked ? gap : held;
                // At most three new attacks. Bound a dangling key's treatment
                // to the opening seconds rather than re-striking after silence.
                span = Math.Min(span, (long)(4000000 / scale));
                int divisions = 2;
                while (divisions < 4 && span * scale / divisions > sampleUs + 100000 &&
                    span * scale / (divisions + 1) >= 340000) divisions++;
                long spacing = span / divisions;
                if (!linked)
                {
                    // Leave room for the final sample to decay into a rest.
                    // Move to an earlier subdivision, not an arbitrary echo
                    // immediately after the attack of a long bell sample.
                    long latest = held - (long)Math.Ceiling(sampleUs / scale);
                    while (divisions > 2 && spacing * (divisions - 1) > latest)
                        spacing = span / --divisions;
                    for (int grid = divisions + 1; grid <= 4 && spacing * (divisions - 1) > latest; grid++)
                        spacing = span / grid;
                    if (spacing * (divisions - 1) > latest) continue;
                }
                if (spacing < clearance || spacing * scale < 275000 ||
                    held - spacing * (divisions - 1) < clearance) continue;

                if (expanded == null)
                {
                    expanded = new List<InstrumentEvent>(events.Length + 3);
                    for (int j = 0; j < next; j++) expanded.Add(events[j]);
                }
                for (int j = 1; j < divisions; j++)
                    expanded.Add(new InstrumentEvent(start + j * spacing, attack.Index, attack.Pitch));
            }
            // Preserve all original attacks if a future scheduler ever stops
            // producing a strict subsequence of the candidates.
            return expanded == null || next != events.Length ? events : expanded.ToArray();
        }
    }
}
