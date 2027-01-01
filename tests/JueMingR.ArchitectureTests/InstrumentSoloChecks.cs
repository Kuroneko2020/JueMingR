using System;
using System.Collections.Generic;
using System.Linq;
using JueMingR.Features.Instruments;

namespace JueMingR.ArchitectureTests
{
    internal static partial class InstrumentMusicChecks
    {
        // The fixture, not a reduction result, supplies every required
        // onset and physical release. A repeated attack cannot stand in for
        // a missing beat or move to another pitch, the pedal tail or a rest.
        private static InstrumentEvent[] PulseAttacks(InstrumentVersion part, int beats, long spacing, long held)
        {
            bool acoustic = part.ItemType == 508 || part.ItemType == 507;
            var primary = new InstrumentEvent[beats];
            int next = 0;
            for (int i = 0; i < beats; i++)
            {
                long start = i * spacing;
                Require(next < part.Events.Count && part.Events[next].SourceUs == start,
                    "missing primary attack " + i + " for " + part.ItemType);
                var main = primary[i] = part.Events[next++];
                int repeats = 0;
                while (next < part.Events.Count && part.Events[next].SourceUs < start + spacing)
                {
                    var extra = part.Events[next++];
                    Require(acoustic && ++repeats <= 3 && extra.Index == main.Index && extra.Pitch == main.Pitch &&
                        extra.SourceUs < start + held, "reattack outside the original held key " + part.ItemType);
                }
            }
            Require(next == part.Events.Count, "no extra attacks after the phrase " + part.ItemType);
            for (int i = 1; i < next; i++)
            {
                long delta = part.Events[i].SourceUs - part.Events[i - 1].SourceUs;
                Require(60m * delta * part.DurationUs >= (part.ItemType == 1305 ? 24m : 13m) * 1000000 * beats * spacing,
                    "planned reattack must respect both neighbouring uses " + part.ItemType);
            }
            return primary;
        }

        private static void MovingCounterpart()
        {
            // Move the sustained, expressive line across the accompaniment.
            // A highest-note rule and a most-onsets rule both lose a voice.
            foreach (bool high in new[] { true, false })
            {
                var mix = new Track();
                for (int i = 0; i < 16; i++)
                {
                    int key = (high ? 68 : 44) + 4 * (2 - Math.Abs(2 - i % 4));
                    mix.Note(i * 200, 190, key, 112);
                    for (int j = 0; j < 4; j++)
                        mix.Note(i * 200 + j * 50, 40, (high ? 40 : 72) + (j % 2) * 7, 61);
                }
                var song = InstrumentSong.Parse(File(mix.End(3200)));
                foreach (int type in Soloists)
                {
                    var main = PulseAttacks(song.Find(type), 16, 1000000, 950000);
                    for (int i = 1; i < main.Length; i++)
                        Require(Math.Sign(main[i].Pitch - main[i - 1].Pitch) == ((i - 1) % 4 < 2 ? 1 : -1),
                            "follow the sustained " + (high ? "upper" : "lower") + " voice " + type);
                }
            }
        }

        private static void StructuralPulse()
        {
            // Syncopated peak, then an early return. Grace notes on both
            // sides are individually too close to coexist with the accent.
            var figure = new Track();
            var anchors = new List<long>();
            for (int bar = 0; bar < 6; bar++)
            {
                int start = bar * 400;
                foreach (int offset in new[] { 0, 150, 250 })
                {
                    int tick = start + offset;
                    int key = offset == 150 ? 76 : 68;
                    anchors.Add(tick * 5000L);
                    if (tick > 0) figure.Note(tick - 15, 8, key - 1, 28);
                    figure.Note(tick, 15, key, 112);
                    figure.Note(tick + 20, 8, key + 1, 26);
                }
            }
            var song = InstrumentSong.Parse(File(figure.End(2400)));
            foreach (int type in Soloists)
            {
                var part = song.Find(type);
                Require(part.DurationUs == song.DurationUs && part.Events.Select(e => e.SourceUs).SequenceEqual(anchors),
                    "thin weak neighbours without displacing the syncopation or slowing the pulse " + type);
                for (int i = 1; i < part.Events.Count; i += 3)
                    Require(part.Events[i].Pitch > part.Events[i - 1].Pitch && part.Events[i].Pitch > part.Events[i + 1].Pitch,
                        "retain the peak of the simplified phrase " + type);
            }
        }

        private static void IsolatedPeak()
        {
            // Unlike the grace notes in StructuralPulse, both neighbouring
            // pitches are nearly as strong as the peak. Their 300 ms gap
            // fits a harp, so counting retained notes alone loses the apex.
            var track = new Track();
            for (int i = 0; i < 16; i++) track.Note(i * 100, i == 8 ? 25 : 55, i == 8 ? 68 : 60, 82);
            track.Note(770, 25, 66, 78);
            track.Note(830, 25, 66, 78);
            var song = InstrumentSong.Parse(File(track.End(1600)));
            foreach (int type in Soloists)
            {
                var line = song.Find(type);
                Require(line.DurationUs == song.DurationUs && line.Events.Select(e => e.SourceUs)
                    .SequenceEqual(Enumerable.Range(0, 16).Select(i => i * 500000L)),
                    "keep the isolated peak on its downbeat instead of the two passing notes " + type);
                Require(line.Events[8].Pitch > line.Events[7].Pitch && line.Events[8].Pitch > line.Events[9].Pitch,
                    "the main pulse must still rise and fall " + type);
            }
        }

        private static void RequireGuitarSolo(InstrumentVersion part)
        {
            Require(part.Playable && part.Adapted && part.Reason.Contains("独奏") &&
                part.Events.Select(e => e.Index).Distinct().Count() > 1,
                "render a distinct melodic contour without claiming backing evidence " + part.ItemType);
        }

        // G, Am, Bm, C, D, Em in radial order. The low component of
        // Em falls below G, so radius alone cannot test pitch direction.
        private static readonly int[] GuitarHeight = { 1, 2, 3, 4, 5, 0 };

        private static void GuitarSolo()
        {
            var rank = GuitarHeight;
            foreach (bool chord in new[] { false, true })
            {
                var phrase = new Track();
                for (int i = 0; i < 26; i++)
                {
                    // Seven pitches up and back. Six chord samples require
                    // repeating a rung, never deleting the upper endpoint.
                    int phase = i % 13;
                    phrase.Note(i * 100, 85, 68 + 2 * (6 - Math.Abs(6 - phase)), 108);
                    if (chord)
                        foreach (int key in new[] { 48, 52, 55 }) phrase.Note(i * 100, 60, key, 50);
                }
                var song = InstrumentSong.Parse(File(phrase.End(2600)));
                foreach (int type in Guitars)
                {
                    var part = song.Find(type);
                    RequireGuitarSolo(part);
                    var line = PulseAttacks(part, 26, 500000, 425000);
                    var shape = line.Select(e => rank[e.Index]).ToArray();
                    for (int i = 1; i < 13; i++)
                    {
                        Require(i <= 6 ? shape[i] >= shape[i - 1] : shape[i] <= shape[i - 1],
                            "preserve the direction across guitar regions " + type);
                        Require(shape[i] == shape[i + 13], "repeat the guitar phrase consistently " + type);
                    }
                    Require(shape[6] > shape[5] && shape[6] > shape[7] && shape[0] == shape[13],
                        "keep the turning point over static harmony " + type);
                }
            }

            // Even when every moving note belongs to the block chord,
            // replaying the same backing on every beat erases the solo.
            int[] offsets = { 0, 4, 7, 4 };
            foreach (bool high in new[] { true, false })
            {
                var shared = new Track();
                for (int i = 0; i < 16; i++)
                {
                    foreach (int key in new[] { 48, 52, 55 }) shared.Note(i * 100, 80, high ? key : key + 24, 62);
                    shared.Note(i * 100, 90, (high ? 72 : 48) + offsets[i % 4], 108);
                }
                var staticHarmony = InstrumentSong.Parse(File(shared.End(1600)));
                foreach (int type in Guitars)
                {
                    var part = staticHarmony.Find(type);
                    RequireGuitarSolo(part);
                    var line = PulseAttacks(part, 16, 500000, 450000);
                    for (int i = 1; i < line.Length; i++)
                        Require(Math.Sign(rank[line[i].Index] - rank[line[i - 1].Index]) == ((i - 1) % 4 < 2 ? 1 : -1),
                            "a moving outer voice must survive even over a single pitch collection " + type);
                }
            }

            // Both extremes stay put. Only the louder middle track moves,
            // and all its keys are already present in the backing chord.
            var pad = new Track();
            var middle = new Track();
            for (int i = 0; i < 32; i++)
            {
                foreach (int key in new[] { 48, 52, 55, 84 }) pad.Note(i * 100, 60, key, 50);
                middle.Note(i * 100, 90, 60 + offsets[i % 4], 108);
            }
            var inner = InstrumentSong.Parse(File(pad.End(3200), middle.End(3200)));
            foreach (int type in Guitars)
            {
                var part = inner.Find(type);
                RequireGuitarSolo(part);
                var line = PulseAttacks(part, 32, 500000, 450000);
                for (int i = 1; i < line.Length; i++)
                    Require(Math.Sign(rank[line[i].Index] - rank[line[i - 1].Index]) == ((i - 1) % 4 < 2 ? 1 : -1),
                        "fixed outer voices cannot hide a moving inner solo " + type);
            }

            // Conversely, changing the spacing of a three-note chord does
            // not add an independent voice above or below that chord.
            var spread = new Track();
            for (int i = 0; i < 16; i++)
            {
                spread.Note(i * 100, 80, 48, 86);
                spread.Note(i * 100, 80, i % 2 == 0 ? 52 : 64, 86);
                spread.Note(i * 100, 80, i % 2 == 0 ? 67 : 55, 86);
            }
            var voicing = InstrumentSong.Parse(File(spread.End(1600)));
            foreach (int type in Guitars)
            {
                var part = voicing.Find(type);
                Require(part.Reason.Contains("伴奏") && part.Events.Count == 16 && part.Events.All(e => e.Index == 3),
                    "open and closed voicings retain the same C chord " + type);
            }
        }

        private static void ShortSemitones()
        {
            // Repeated staccato notes leave 460 ms of silence between them.
            // Independent rounding at each new attack collapses this pair.
            foreach (int step in new[] { 0, 1 })
            {
                var keys = new Track();
                for (int i = 0; i < 16; i++) keys.Note(i * 100, 8, 60 + step * (i % 2), 90);
                var song = InstrumentSong.Parse(File(keys.End(1600)));
                foreach (int type in Soloists.Concat(Guitars))
                {
                    var part = song.Find(type);
                    bool guitar = Guitars.Contains(type);
                    if (guitar && step == 0)
                    {
                        Require(!part.Playable, "a true unison does not imply a guitar tune");
                        continue;
                    }
                    var line = PulseAttacks(part, 16, 500000, 40000);
                    var heights = line.Select(e => guitar ? GuitarHeight[e.Index] : e.Index).ToArray();
                    for (int i = 1; i < heights.Length; i++)
                        Require(Math.Sign(heights[i] - heights[i - 1]) == (i % 2 == 1 ? step : -step),
                            "retain semitone motion without adding motion to unison " + type);
                }
            }
        }

        private static void ArticulatedHolds()
        {
            // Identical attacks under one long pedal. Only physical key
            // duration differs. Silence after release cannot justify a use.
            foreach (int length in new[] { 40, 500 })
            {
                var keys = new Track();
                keys.Add(0, 176, 64, 127);
                for (int i = 0; i < 8; i++) keys.Note(i * 600, length, 64 + 4 * (i % 3), 96);
                var song = InstrumentSong.Parse(File(keys.End(4800)));
                foreach (int type in Soloists.Concat(Guitars))
                {
                    var part = song.Find(type);
                    Require(part.DurationUs == song.DurationUs, "held notes do not need a tempo change " + type);
                    PulseAttacks(part, 8, 3000000, length * 5000L);
                    bool rearticulated = (type == 508 || type == 507) && length == 500;
                    Require((part.Events.Count > 8) == rearticulated && part.Reason.Contains("长音") == rearticulated,
                        "limit and report extra attacks only for physically held harp and bell notes " + type);
                    if (!rearticulated) continue;
                    Require(part.Events.GroupBy(e => e.SourceUs / 3000000).All(g => g.Count() > 1),
                        "each long held key should receive a reattack " + type);

                    var cursor = new InstrumentTimeline(song);
                    cursor.Switch(part);
                    long repeat = part.Events.First(e => e.SourceUs % 3000000 != 0).SourceUs;
                    cursor.Seek((double)repeat / song.DurationUs);
                    cursor.Switch(song.Find(494));
                    Require(!cursor.TryPeek(out _), "no borrowed attack on a weapon after switching");
                    cursor.Switch(part);
                    Require(cursor.TryPeek(out var hit) && hit.SourceUs == repeat, "pending repeat survives switching");
                    cursor.Confirm();
                    cursor.Switch(song.Find(4057));
                    cursor.Switch(part);
                    Require(!cursor.TryPeek(out _), "a confirmed repeat cannot replay on return");
                }
            }
        }

        private static void LongHolds()
        {
            // Eight 450-second key holds at PPQ 100. VLQ 85 BF 10 is
            // 90,000 ticks. A stuck key must not produce an hour of strums.
            var track = new List<byte>();
            for (int i = 0; i < 8; i++)
                track.AddRange(new byte[] { 0,144,60,96, 133,191,16,128,60,0 });
            track.AddRange(new byte[] { 0,255,47,0 });
            var song = InstrumentSong.Parse(File(track.ToArray()));
            Require(song.DurationUs == 3600000000L, "accept the exact one-hour boundary");
            foreach (int type in Soloists) PulseAttacks(song.Find(type), 8, 450000000, 450000000);
            track[track.Count - 4] = 1;
            Reject(File(track.ToArray()));
        }
    }
}
