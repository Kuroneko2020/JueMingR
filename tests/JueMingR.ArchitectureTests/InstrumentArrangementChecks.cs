using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using JueMingR.Features.Instruments;

namespace JueMingR.ArchitectureTests
{
    internal static partial class InstrumentMusicChecks
    {
        private static readonly int[] Soloists = { 508, 507, 1305, 494 };
        private static readonly int[] Guitars = { 4057, 4372, 4715 };

        // Fixtures use absolute ticks at PPQ 100. Stable ordering lets us
        // specify same-tick release/restrike and conductor events explicitly.
        private sealed class Track
        {
            private readonly List<KeyValuePair<int, byte[]>> messages = new List<KeyValuePair<int, byte[]>>();

            internal void Add(int tick, params byte[] bytes)
            {
                messages.Add(new KeyValuePair<int, byte[]>(tick, bytes));
            }

            internal void Note(int tick, int length, int key, int velocity, int channel = 0)
            {
                Add(tick, (byte)(144 + channel), (byte)key, (byte)velocity);
                Add(tick + length, (byte)(128 + channel), (byte)key, 0);
            }

            internal byte[] End(int tick)
            {
                Add(tick, 255, 47, 0);
                var bytes = new List<byte>();
                int last = 0;
                foreach (var message in messages.OrderBy(pair => pair.Key))
                {
                    int delta = message.Key - last;
                    Require(delta < 16384, "fixture delta exceeds two bytes");
                    if (delta >= 128) bytes.Add((byte)(128 | (delta >> 7)));
                    bytes.Add((byte)(delta & 127));
                    bytes.AddRange(message.Value);
                    last = message.Key;
                }
                return bytes.ToArray();
            }
        }

        private static void MixedVoice()
        {
            // Same track, same channel. The upper line holds through the
            // offbeats. Treating every onset as melodic inserts false leaps.
            var mix = new Track();
            var alternating = new Track();
            var lowLead = new Track();
            var first = new Track();
            var second = new Track();
            for (int i = 0; i < 16; i++)
            {
                int key = 68 + 2 * (i % 4);
                mix.Note(i * 100, 90, key, 106);
                mix.Note(i * 100, 30, 40, 54);
                mix.Note(i * 100 + 50, 30, 47, 54);
                alternating.Note(i * 100, 45, key, 106);
                alternating.Note(i * 100 + 50, 15, 40, 54);
                lowLead.Note(i * 100, 45, key - 24, 106);
                lowLead.Note(i * 100 + 50, 15, 76, 54);
                (i < 8 ? first : second).Note(i * 100, 90, key, 106);
            }
            var polyphony = InstrumentSong.Parse(File(mix.End(1600)));
            var separated = InstrumentSong.Parse(File(alternating.End(1600)));
            var reversed = InstrumentSong.Parse(File(lowLead.End(1600)));
            var relay = InstrumentSong.Parse(File(first.End(1600), second.End(1600)));

            // Conversely, one isolated low note occupying a whole beat
            // must not be discarded as if it were interleaved backing.
            var leap = new Track();
            leap.Note(0, 40, 40, 54);
            for (int i = 0; i < 9; i++) leap.Note(i * 150, 135, i == 4 ? 50 : 72, 90);
            var solo = InstrumentSong.Parse(File(leap.End(1350)));
            var drone = new Track();
            drone.Note(0, 1350, 87, 42);
            for (int i = 0; i < 9; i++) drone.Note(i * 150, 135, i == 4 ? 50 : 72, 90);
            var sustained = InstrumentSong.Parse(File(drone.End(1350)));
            foreach (int type in Soloists)
            {
                var line = polyphony.Find(type);
                Require(line.Adapted && line.Events.Select(e => e.SourceUs).SequenceEqual(
                    Enumerable.Range(0, 16).Select(i => i * 500000L)), "keep the held voice through offbeats " + type);
                for (int i = 1; i < line.Events.Count; i++)
                    Require(Math.Sign(line.Events[i].Pitch - line.Events[i - 1].Pitch) == (i % 4 == 0 ? -1 : 1),
                        "keep the direction of the leading voice " + type);
                Require(relay.Find(type).Events.Select(e => e.SourceUs).SequenceEqual(line.Events.Select(e => e.SourceUs)),
                    "do not lose a phrase when its track changes " + type);
                Require(separated.Find(type).Events.Select(e => e.SourceUs).SequenceEqual(line.Events.Select(e => e.SourceUs)),
                    "recognize alternating registers even without physical overlap " + type);
                var low = PulseAttacks(reversed.Find(type), 16, 500000, 225000);
                for (int i = 1; i < low.Length; i++)
                    Require(Math.Sign(low[i].Pitch - low[i - 1].Pitch) == (i % 4 == 0 ? -1 : 1),
                        "a weak high offbeat cannot displace a low solo in the same channel " + type);
                var jump = PulseAttacks(solo.Find(type), 9, 750000, 675000);
                Require(jump[4].SourceUs == 3000000 &&
                    jump[3].Pitch > jump[4].Pitch && jump[4].Pitch < jump[5].Pitch,
                    "a wide solo leap does not create a missing beat " + type);
                var below = PulseAttacks(sustained.Find(type), 9, 750000, 675000);
                Require(below[3].Pitch > below[4].Pitch && below[4].Pitch < below[5].Pitch,
                    "a sustained high drone cannot erase a later solo leap " + type);
            }
        }

        private static void RepeatedBass()
        {
            // Same material in two tracks, one channel or two channels.
            // Four softer bass attacks occur during each held lead note.
            for (int layout = 0; layout < 3; layout++)
            {
                var bass = new Track();
                var lead = layout == 0 ? new Track() : bass;
                for (int i = 0; i < 64; i++) bass.Note(i * 50, 45, 48, 68);
                for (int i = 0; i < 16; i++)
                    lead.Note(i * 200, 190, 74 - 2 * Math.Abs(i % 4 - 2), 106, layout == 2 ? 1 : 0);
                byte[] low = bass.End(3200);
                if (layout == 0)
                {
                    // In isolation this is a legitimate single-note pulse.
                    var pulse = InstrumentSong.Parse(File(low)).Find(508);
                    Require(pulse.Events.Count == 64 && pulse.Events.Select(e => e.Pitch).Distinct().Count() == 1,
                        "do not drop repeated notes from a solo");
                }
                var song = InstrumentSong.Parse(layout == 0 ? File(low, lead.End(3200)) : File(low));
                foreach (int type in Soloists)
                {
                    var line = song.Find(type);
                    Require(line.DurationUs == 16000000,
                        "a faster repeated bass must not replace or slow the lead " + layout + "/" + type);
                    var primary = PulseAttacks(line, 16, 1000000, 950000);
                    for (int i = 0; i < primary.Length; i++)
                    {
                        var hit = primary[i];
                        Require(hit.SourceUs == i * 1000000L && (i == 0 ||
                            Math.Sign(hit.Pitch - primary[i - 1].Pitch) == ((i - 1) % 4 < 2 ? 1 : -1)),
                            "retain the sustained upper contour " + layout + "/" + type);
                    }
                }
            }
        }

        private static void RepeatedContour()
        {
            var sweep = new Track();
            // Thirty semitones up and down, then a full bar of silence.
            // A single octave fold reverses the run at the edge of the range.
            for (int copy = 0; copy < 2; copy++)
                for (int i = 0; i < 21; i++)
                    sweep.Note(copy * 2500 + i * 100, 80, 50 + 3 * (10 - Math.Abs(10 - i)), 96);
            var song = InstrumentSong.Parse(File(sweep.End(4600)));
            foreach (int type in Soloists)
            {
                var line = song.Find(type);
                var events = line.Events;
                Require(line.Adapted && events.Count == 42 && events[21].SourceUs == 12500000,
                    "play both wide phrases, separated by the source rest " + type);
                for (int i = 0; i < 21; i++)
                {
                    Require(events[i].Pitch == events[i + 21].Pitch && events[i].Pitch >= -1 && events[i].Pitch <= 1,
                        "repeat the contour within the playable register " + type);
                    if (i > 0) Require(i <= 10 ? events[i].Pitch > events[i - 1].Pitch : events[i].Pitch < events[i - 1].Pitch,
                        "compress a playable sweep without reversing or flattening its direction " + type);
                }
            }
        }

        private static void LocalBurst()
        {
            var track = new Track();
            for (int i = 0; i < 32; i++)
            {
                track.Note(i * 100, i == 9 ? 15 : 70, 60, 104);
                track.Note(i * 100, 15, i % 2 == 0 ? 36 : 38, 104, 9);
            }
            // A brief weak roll occupies just one beat of an otherwise easy
            // pulse. Preserve the surrounding accents at their original rate.
            for (int tick = 920; tick < 1000; tick += 20)
            {
                track.Note(tick, 10, 62, 35);
                track.Note(tick, 10, 42, 35, 9);
            }
            var song = InstrumentSong.Parse(File(track.End(3200)));
            foreach (int type in Soloists.Concat(new[] { 4673 }))
            {
                var version = song.Find(type);
                Require(version.DurationUs == 16000000 && version.Adapted,
                    "a brief burst must not stretch the entire part " + type);
                var retained = version.Events.Where(e => e.SourceUs % 500000 == 0).ToArray();
                Require(retained.Length == 32, "retain the main pulse on either side of the burst " + type);
                if (type == 4673)
                    for (int i = 0; i < retained.Length; i++)
                        Require(retained[i].Index == (i % 2 == 0 ? 0 : 4), "retain kick and snare accents");
            }

            // A 25 ms grace chord precedes each later downbeat by 100 ms.
            // Neither strike spacing nor the extra harmonic change warrants
            // moving the whole bar accent onto the much weaker pickup.
            var blocks = new Track();
            for (int i = 0; i < 32; i++)
            {
                foreach (int key in new[] { 48, 52, 55 }) blocks.Note(i * 100, 60, key, 96);
                if (i != 0 && i % 4 == 0)
                    foreach (int key in new[] { 55, 59, 62 }) blocks.Note(i * 100 - 20, 5, key, 15);
            }
            var backing = InstrumentSong.Parse(File(blocks.End(3200)));
            foreach (int type in Guitars)
            {
                var part = backing.Find(type);
                Require(part.DurationUs == 16000000 && part.Events.Count == 32 && part.Events.All(e => e.Index == 3) &&
                    part.Events.Select(e => e.SourceUs).SequenceEqual(Enumerable.Range(0, 32).Select(i => i * 500000L)),
                    "weak chord changes must not displace the downbeat " + type);
            }
        }

        private static void FastAlternation()
        {
            // Keeping every second attack would turn this movement into
            // repetitions of a single note for the entire eight seconds.
            var figure = new Track();
            for (int i = 0; i < 64; i++) figure.Note(i * 25, 20, 60 + i % 2 * 6, 92);
            var song = InstrumentSong.Parse(File(figure.End(1600)));
            foreach (int type in Soloists)
            {
                var part = song.Find(type);
                for (int half = 0; half < 2; half++)
                    Require(part.Events.Where(e => e.SourceUs / 4000000 == half)
                        .Select(e => e.Pitch).Distinct().Count() == 2,
                        "simplifying a fast alternation must preserve both pitches " + type);
            }

            // The same thinning risk applies to changes of chord and drum
            // timbre. At half the rate, all attacks fit without adaptation.
            foreach (int spacing in new[] { 25, 50 })
            {
                var blocks = new Track();
                for (int i = 0; i < 64; i++)
                {
                    int root = i % 2 == 0 ? 48 : 55;
                    foreach (int interval in new[] { 0, 4, 7 })
                        blocks.Note(i * spacing, spacing - 5, root + interval, 95);
                    blocks.Note(i * spacing, spacing - 5, i % 2 == 0 ? 36 : 38, 95, 9);
                }
                var backing = InstrumentSong.Parse(File(blocks.End(64 * spacing)));
                foreach (int type in Guitars.Concat(new[] { 4673 }))
                {
                    var part = backing.Find(type);
                    if (spacing == 50)
                        Require(part.Events.Count == 64 && part.DurationUs == backing.DurationUs,
                            "retain every playable chord and drum attack at the slower rate " + type);
                    for (int half = 0; half < 2; half++)
                    {
                        var indices = part.Events.Where(e => e.SourceUs * 2 / backing.DurationUs == half)
                            .Select(e => e.Index);
                        Require(indices.Contains(0) && indices.Contains(type == 4673 ? 4 : 3),
                            "preserve changes of chord and drum timbre in both halves " + type);
                    }
                }
            }
        }

        private static void BrokenChords()
        {
            var backing = new Track();
            var scale = new Track();
            var legato = new Track();
            var thirds = new Track();
            // Consecutive broken triads with no physical overlap and no
            // pedal. The control has identical density but only scalar motion.
            int[] intervals = { 0, 4, 7, 4 };
            for (int i = 0; i < 64; i++)
            {
                int tick = i * 50 + (i < 32 ? 0 : 800);
                backing.Note(tick, 40, (i < 32 ? 48 : 43) + intervals[i % 4], i % 4 == 0 ? 100 : 72);
                scale.Note(tick, 40, 60 + Math.Abs(8 - i % 16), i % 4 == 0 ? 100 : 72);
                // A 10 ms finger overlap does not create a sustained voice.
                legato.Note(i * 25, 27, 60 + Math.Abs(8 - i % 16), 90);
                // Unlike chromatic neighbours, this pair fits a major
                // chord, but the overlap is only 10 ms and there is no pedal.
                thirds.Note(i * 25, 27, 60 + 4 * (i % 2), 90);
            }
            var song = InstrumentSong.Parse(File(backing.End(4000)));
            var solo = InstrumentSong.Parse(File(scale.End(4000)));
            var overlap = InstrumentSong.Parse(File(legato.End(1620)));
            var alternating = InstrumentSong.Parse(File(thirds.End(1620)));
            foreach (int type in Guitars)
            {
                // Absence of harmonic evidence now rules out accompaniment,
                // but a guitar can still render the single voice as a solo.
                RequireGuitarSolo(solo.Find(type));
                RequireGuitarSolo(overlap.Find(type));
                RequireGuitarSolo(alternating.Find(type));
                Require(!solo.Find(type).Events.Any(e => e.SourceUs >= 8000000 && e.SourceUs < 12000000),
                    "a guitar solo must keep a written rest " + type);
                var part = song.Find(type);
                Require(part.Playable && part.Adapted && part.DurationUs == song.DurationUs && part.Reason.Contains("伴奏"),
                    "infer an accompaniment from recurring broken triads " + type);
                Require(!part.Events.Any(e => e.SourceUs >= 8000000 && e.SourceUs < 12000000),
                    "do not strum through the written rest " + type);
                for (int bar = 0; bar < 10; bar++)
                {
                    if (bar == 4 || bar == 5) continue;
                    Require(part.Events.Any(e => e.SourceUs / 2000000 == bar && e.Index == (bar < 4 ? 3 : 0)),
                        "follow C and G across each active bar " + type);
                }
            }
        }

        private static void GuitarRegions()
        {
            // Test every native region, then move the entire set up one
            // semitone. One common transposition still fits all six shapes.
            int[] roots = { 55, 57, 59, 48, 50, 52 };
            int[] thirds = { 4, 3, 3, 4, 4, 3 };
            for (int shift = 0; shift <= 1; shift++)
            {
                var blocks = new Track();
                for (int i = 0; i < roots.Length; i++)
                    foreach (int offset in new[] { 0, thirds[i], 7 })
                        blocks.Note(i * 100, 75, roots[i] + offset + shift, 90);
                var song = InstrumentSong.Parse(File(blocks.End(600)));
                foreach (int type in Guitars)
                    Require(song.Find(type).Events.Select(e => e.Index).SequenceEqual(Enumerable.Range(0, 6)),
                        "preserve the six native chord identities under shared transposition " + type);
            }

            // An omitted fifth still leaves the low root and major third.
            // Contrast recurring pedalled bass notes with one held bass
            // lasting through every upper attack and no pedal at all.
            var pair = new Track();
            var sustained = new Track();
            sustained.Note(0, 2400, 48, 102);
            var upper = new Track();
            upper.Note(0, 2400, 64, 102);
            for (int i = 0; i < 24; i++)
            {
                pair.Add(i * 100, 176, 64, 127);
                pair.Note(i * 100, 40, 48, 102);
                pair.Note(i * 100 + 50, 40, 64, 83);
                pair.Add(i * 100 + 95, 176, 64, 0);
                sustained.Note(i * 100 + 50, 40, 64, 83);
                upper.Note(i * 100 + 50, 40, 48, 83);
            }
            var accompaniment = InstrumentSong.Parse(File(pair.End(2400)));
            var held = InstrumentSong.Parse(File(sustained.End(2400)));
            var mirror = InstrumentSong.Parse(File(upper.End(2400)));
            foreach (int type in Guitars)
            {
                var part = accompaniment.Find(type);
                Require(part.Playable && part.Adapted && part.Events.All(e => e.Index == 3),
                    "infer recurring C major from the pedalled bass and major third " + type);
                Require(held.Find(type).Events.Any(e => e.Index == 3 && e.SourceUs >= 10000000),
                    "a still-held bass supports the third in the last bar " + type);
                Require(mirror.Find(type).Events.Any(e => e.Index == 3 && e.SourceUs >= 10000000),
                    "a still-held third supports bass attacks in the last bar " + type);
            }
        }

        private static void IncompleteBacking()
        {
            // Isolated triads dispersed across a continuously active score,
            // and a complete but very short introduction on that same score.
            byte[] pulse = Pulses(false, 180, 100);
            foreach (int spacing in new[] { 4000, 100 })
            {
                var chords = new Track();
                for (int i = 0; i < 5; i++)
                    foreach (int key in new[] { 48, 52, 55 }) chords.Note(i * spacing, 60, key, 85, 1);
                var song = InstrumentSong.Parse(File(pulse, chords.End(4 * spacing + 100)));
                foreach (int type in Guitars)
                {
                    var part = song.Find(type);
                    Require(!part.Playable && part.DurationUs == 0 && !String.IsNullOrEmpty(part.Reason),
                        "five isolated chords cannot accompany ninety seconds of otherwise unison pulses " + type);
                }
            }

            // Two coherent sections can stand on their own. Their missing
            // middle is active in the score, unlike the rest in BrokenChords.
            var sections = new Track();
            for (int i = 0; i < 80; i++)
                if (i < 28 || i >= 52)
                    foreach (int key in new[] { 48, 52, 55 }) sections.Note(i * 100, 60, key, 85, 1);
            var partial = InstrumentSong.Parse(File(Pulses(false, 80, 100), sections.End(8000)));
            foreach (int type in Guitars)
            {
                var part = partial.Find(type);
                Require(part.Playable && part.Adapted && part.Events.Count == 56 &&
                    !part.Events.Any(e => e.SourceUs >= 14000000 && e.SourceUs < 26000000),
                    "retain the playable sections and mark incomplete coverage " + type);
            }
        }

        private static void TimedAttacks()
        {
            var track = new Track();
            for (int i = 0; i < 48; i++)
            {
                foreach (int key in new[] { 60, 64, 67 }) track.Note(3 + i * 35, 25, key, 90);
                track.Note(3 + i * 35, 20, 36, 100, 9);
            }
            var song = InstrumentSong.Parse(File(track.End(1700)));
            foreach (var version in song.Versions)
            {
                Require(version.Events.Count > 1, "recurring chords and drums produce a usable part " + version.ItemType);
                var cursor = new InstrumentTimeline(song);
                cursor.Switch(version);
                int minimum = version.ItemType == 1305 ? 24 : 13;
                int previous = -minimum, consumed = 0;
                // Run the actual 60 Hz cursor, including the non-frame-aligned
                // start and fractional tempo. Confirm immediately after use.
                long endStep = (version.DurationUs * 60 + 999999) / 1000000;
                for (int step = 0; step <= endStep; step++)
                {
                    if (cursor.TryPeek(out var hit))
                    {
                        Require(step - previous >= minimum && hit.SourceUs == version.Events[consumed++].SourceUs,
                            "timeline schedules ordered attacks within the use budget " + version.ItemType);
                        previous = step;
                        cursor.Confirm();
                        Require(!cursor.TryPeek(out _), "no second attack in the same frame");
                    }
                    cursor.Step();
                }
                Require(cursor.Finished && consumed == version.Events.Count, "consume every planned event once");
            }
        }

        private static void MeterAndPedal()
        {
            var conductor = new Track();
            conductor.Add(0, 176, 64, 64);
            conductor.Add(0, 185, 64, 127);
            conductor.Add(100, 255, 81, 3, 3, 208, 144);
            conductor.Add(200, 255, 88, 4, 6, 3, 36, 8);
            conductor.Add(280, 176, 64, 63);
            var keys = new Track();
            keys.Note(0, 40, 60, 99);
            keys.Note(0, 40, 61, 99, 1);
            keys.Note(100, 40, 60, 99);
            keys.Note(200, 40, 62, 99);
            keys.Note(350, 40, 64, 99);
            keys.Add(390, 176, 64, 127);
            keys.Note(500, 40, 66, 99);
            keys.Note(540, 20, 36, 99, 9);
            var source = File(conductor.End(600), keys.End(600));
            var song = InstrumentSong.Parse(source);
            Require(song.DurationUs == 1750000 && song.Find(508).Events.Select(e => e.SourceUs)
                .SequenceEqual(new long[] { 0, 500000, 750000, 1125000, 1500000 }),
                "tempo affects the shared clock without moving retriggers or deleting beats");

            var Value = NoteValues(source);
            Require(Value(0, "End") == 200000 && Value(0, "SoundEnd") == 500000 &&
                Value(1, "SoundEnd") == 200000 && Value(2, "End") == 600000 &&
                Value(2, "SoundEnd") == 950000 && Value(3, "SoundEnd") == 950000,
                "pedal is channel-wide across tracks, ending on restrike or release without lengthening key holds");
            Require(Value(4, "SoundEnd") == 1225000 && Value(5, "SoundEnd") == 1750000 &&
                Value(6, "SoundEnd") == 1650000, "a late pedal cannot revive a released key or sustain a drum");
            Require(Value(3, "Accent") == Value(0, "Accent") && Value(4, "Accent") == Value(2, "Accent") &&
                Value(3, "Accent") > Value(4, "Accent") && Value(4, "Accent") > 0 &&
                Value(3, "Accent") == Value(5, "Accent"), "6/8 resets the bar and places the second compound beat");
            Reject(File(new byte[] { 0,255,88,3,6,3,36, 0,144,60,90, 100,255,47,0 }));
        }

        // The player publishes attacks only. Inspect both release clocks
        // and the metric accents before reduction loses that information.
        private static Func<int, string, long> NoteValues(byte[] source)
        {
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            var reader = typeof(InstrumentSong).Assembly.GetType("JueMingR.Features.Instruments.MidiReader", true);
            var score = reader.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { source, CancellationToken.None });
            var notes = (IList)reader.GetField("Notes", instance).GetValue(score);
            return (i, field) => Convert.ToInt64(notes[i].GetType().GetField(field, instance).GetValue(notes[i]));
        }

        private static void ChannelStops()
        {
            var single = new Track();
            single.Note(0, 500, 64, 92);
            single.Add(50, 176, 120, 0);
            var stopped = InstrumentSong.Parse(File(single.End(600)));
            foreach (int type in new[] { 508, 507 })
                Require(stopped.Find(type).Events.Single().SourceUs == 0 && stopped.Find(type).DurationUs == 3000000,
                    "All Sound Off cancels reattacks without shortening the score");

            foreach (byte control in new byte[] { 120, 123, 124, 125, 126, 127 })
            {
                // An explicit stop 250 ms into a nominal 2.5 s key press
                // wins over the late NoteOff. A controller on another track
                // still owns that channel, never the neighbouring channel.
                var commands = new Track();
                commands.Add(0, 176, 64, 127);
                commands.Add(50, 176, control, 0);
                commands.Add(450, 176, 64, 0);
                byte[] conductor = commands.End(650);
                var keys = new Track();
                keys.Note(0, 500, 64, 92);
                keys.Note(600, 20, 64, 92);
                byte[] source = File(conductor, keys.End(650));
                var song = InstrumentSong.Parse(source);
                foreach (int type in new[] { 508, 507 })
                    Require(song.Find(type).Events.Select(e => e.SourceUs).SequenceEqual(new long[] { 0, 3000000 }),
                        "no reattack after channel stop CC" + control + " on " + type);
                var value = NoteValues(source);
                long tail = control == 120 ? 250000 : 2250000;
                Require(value(0, "End") == 250000 && value(0, "SoundEnd") == tail,
                    "All Sound Off silences even a pedal tail, All Notes Off releases the key");
                var other = new Track();
                other.Note(0, 500, 64, 92, 1);
                var isolated = InstrumentSong.Parse(File(conductor, other.End(650)));
                Require(isolated.Find(508).Events.Count > 1 && isolated.Find(507).Events.Count > 1,
                    "a stop on another channel cannot truncate a held key");
            }

            // The old key can have an explicit delayed release, or none.
            // The same-key notes after the stop need their own releases.
            foreach (bool lateRelease in new[] { false, true })
            foreach (bool twice in new[] { false, true })
            {
                var keys = new Track();
                keys.Add(0, 144, 60, 96);
                keys.Add(50, 176, 123, 0);
                keys.Note(50, 70, 60, 96);
                if (lateRelease) keys.Add(80, 128, 60, 0);
                if (twice) keys.Note(150, 60, 60, 96);
                var value = NoteValues(File(keys.End(600)));
                Require(value(0, "End") == 250000 && value(1, "End") == 600000 &&
                    (!twice || value(2, "End") == 1050000),
                    "a missing or late release cannot steal the same-tick restrike's own release");
            }

            var shortKeys = new Track();
            shortKeys.Add(0, 144, 60, 95);
            shortKeys.Add(50, 176, 123, 0);
            shortKeys.Note(100, 20, 60, 95);
            shortKeys.Note(520, 20, 60, 95);
            var detached = InstrumentSong.Parse(File(shortKeys.End(940)));
            foreach (int type in new[] { 508, 507 })
                Require(detached.Find(type).Events.Select(e => e.SourceUs).SequenceEqual(
                    new long[] { 0, 500000, 2600000 }), "missing pre-stop release cannot fill later rests " + type);

            var ordered = new Track();
            ordered.Add(0, 176, 64, 127);
            ordered.Note(0, 20, 60, 90);
            ordered.Note(50, 80, 61, 90);
            ordered.Add(50, 176, 120, 0);
            ordered.Note(50, 80, 62, 90);
            ordered.Add(60, 176, 121, 0);
            ordered.Add(70, 176, 122, 0);
            var at = NoteValues(File(ordered.End(200)));
            Require(at(0, "End") == 100000 && at(0, "SoundEnd") == 250000 &&
                at(1, "End") == 250000 && at(2, "End") == 650000,
                "stop a pedal tail and earlier same-tick keys only, controller reset is not a key release");
        }

        private static void NoteLimit()
        {
            // A maximum-size unison consumes one onset. The extra message
            // is still below the event/byte limits, isolating the note cap.
            var bytes = new List<byte>(3 * 65536 + 8) { 0,144,60,90 };
            byte[] unison = { 0,60,90 };
            for (int i = 1; i < 65536; i++) bytes.AddRange(unison);
            bytes.AddRange(new byte[] { 100,255,47,0 });
            var song = InstrumentSong.Parse(File(bytes.ToArray()));
            Require(song.Find(508).Events.Count == 1 && !song.Find(4057).Playable,
                "maximum simultaneous unison neither multiplies attacks nor invents harmony");
            bytes.InsertRange(bytes.Count - 4, unison);
            Reject(File(bytes.ToArray()));
        }
    }
}
