using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using JueMingR.Features.Instruments;

namespace JueMingR.ArchitectureTests
{
    internal static partial class InstrumentMusicChecks
    {
        // Structural MIDI fixtures only. No song, audio or game process.
        internal static void Check(List<string> failures)
        {
            try
            {
                TimingAndHandoff();
                Voices();
                IsolatedParts();
                DenseInput();
                RejectInvalid();
                MixedVoice();
                RepeatedBass();
                MovingCounterpart();
                RepeatedContour();
                LocalBurst();
                FastAlternation();
                StructuralPulse();
                IsolatedPeak();
                GuitarSolo();
                ShortSemitones();
                BrokenChords();
                GuitarRegions();
                IncompleteBacking();
                TimedAttacks();
                ArticulatedHolds();
                LongHolds();
                MeterAndPedal();
                ChannelStops();
                NoteLimit();
            }
            catch (Exception ex) { failures.Add("Instrument MIDI: " + ex); }
        }

        private static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        private static byte[] File(params byte[][] tracks)
        {
            var bytes = new List<byte> { 77,84,104,100, 0,0,0,6, 0,(byte)(tracks.Length == 1 ? 0 : 1),
                0,(byte)tracks.Length, 0,100 };
            foreach (byte[] track in tracks)
            {
                bytes.AddRange(new byte[] { 77,84,114,107, (byte)(track.Length >> 24), (byte)(track.Length >> 16),
                    (byte)(track.Length >> 8), (byte)track.Length });
                bytes.AddRange(track);
            }
            return bytes.ToArray();
        }

        private static void TimingAndHandoff()
        {
            // PPQ 100. At tick 100 change 500000 to 250000 us per quarter.
            // The tempo track extends past the final release.
            byte[] tempo = { 100,255,81,3,3,208,144, 129,72,255,47,0 };
            byte[] repeated = { 50,144,60,90, 50,60,90, 25,60,0, 0,60,0, 75,60,90, 10,60,0, 0,255,47,0 };
            var song = InstrumentSong.Parse(File(tempo, repeated));
            var harp = song.Find(508);
            var axe = song.Find(1305);
            Require(song.DurationUs == 1000000 && harp.Events.Select(e => e.SourceUs).SequenceEqual(
                new long[] { 250000, 500000, 750000 }), "shared tempo segments, running status and rests");
            Require(harp.DurationUs == 1000000 && !harp.Adapted && axe.DurationUs == 1600000 && axe.Adapted,
                "24-step axe budget must stretch quarter-second intervals without changing the source");
            Require(!song.Find(4673).Playable && !song.Find(4715).Playable && song.Find(1) == null,
                "a short unison has neither a guitar contour nor drum or chord evidence");
            var cursor = new InstrumentTimeline(song);
            cursor.Switch(harp);
            for (int i = 0; i < 14; i++) cursor.Step();
            Require(!cursor.TryPeek(out _), "respect the rest before the first attack");
            cursor.Step();
            for (int i = 0; i < 200; i++) cursor.Step();
            Require(cursor.TryPeek(out var attack) && attack.SourceUs == 250000 && cursor.ElapsedUs == 250000,
                "a blocked strike must hold its place without accumulating catch-up work");
            cursor.Switch(axe);
            Require(cursor.TryPeek(out var pending) && pending.SourceUs == 250000, "unconfirmed boundary survives switch");
            cursor.Confirm();
            cursor.Switch(harp);
            Require(!cursor.TryPeek(out _), "confirmed boundary must not play twice");
            cursor.Seek(.5);
            cursor.Switch(axe);
            Require(cursor.Progress == .5 && cursor.ElapsedUs == 800000 && cursor.TryPeek(out var midpoint) &&
                midpoint.SourceUs == 500000, "seek and switch use one source position including the target");
            cursor.Confirm();
            cursor.Switch(null);
            cursor.Switch(song.Find(4673));
            Require(cursor.ElapsedUs == 800000 && cursor.DurationUs == 1600000, "unavailable hand preserves last version");
            for (int i = 0; i < 23; i++) cursor.Step();
            Require(!cursor.TryPeek(out _), "do not schedule the next swing early");
            cursor.Step();
            Require(cursor.TryPeek(out var final) && final.SourceUs == 750000, "next legal swing");
            cursor.Confirm();
            for (int i = 0; i < 24; i++) cursor.Step();
            Require(cursor.Finished && !cursor.TryPeek(out _), "end at the original tail");
            cursor.Seek(0);
            Require(!cursor.Finished && cursor.ElapsedUs == 0 && !cursor.TryPeek(out _), "rewind restores initial rest");
            cursor.Seek(1);
            Require(cursor.Finished && !cursor.TryPeek(out _), "seeking to the end skips the backlog");

            var offGrid = InstrumentSong.Parse(File(
                new byte[] { 1,144,60,90, 100,255,47,0 },
                new byte[] { 50,153,36,90, 51,255,47,0 }));
            cursor = new InstrumentTimeline(offGrid);
            cursor.Switch(offGrid.Find(508));
            cursor.Step();
            cursor.Switch(offGrid.Find(4673));
            Require(!cursor.TryPeek(out _), "drum part still rests");
            cursor.Switch(offGrid.Find(508));
            Require(cursor.TryPeek(out var held) && held.SourceUs == 5000, "a silent handoff cannot erase a pending attack");
        }

        private static void Voices()
        {
            byte[] chord = { 0,144,60,100, 0,64,80, 0,67,75, 100,255,47,0 };
            byte[] drums = { 0,153,42,90, 0,36,90, 100,255,47,0 };
            var song = InstrumentSong.Parse(File(chord, drums));
            Require(song.Versions.Count == 8 && song.Versions.All(v => v.Playable && v.Reason.Length > 0) &&
                song.Versions.Select(v => v.ItemType).Distinct().Count() == 8, "eight independently usable versions");
            foreach (int type in new[] { 4057, 4372, 4715 })
                Require(song.Find(type).Events.Single().Index == 3, "native C region");
            Require(song.Find(4673).Events.Single().Index == 0 && song.Find(4673).Adapted,
                "simultaneous percussion retains the principal attack only");
            Require(song.Find(494).Events.Single().Pitch == -1f && song.Find(508).Adapted,
                "the sustained higher-velocity voice wins over a higher note; reduce polyphony explicitly");
            var percussion = InstrumentSong.Parse(File(drums));
            Require(percussion.Versions.Count(v => v.Playable) == 1 && percussion.Find(4673).Playable,
                "no invented pitched part in drum-only material");
            byte[] separate = { 0,144,60,90, 1,60,0, 0,64,90, 1,64,0, 0,67,90, 1,67,0, 60,255,47,0 };
            Require(!InstrumentSong.Parse(File(separate)).Find(4057).Playable, "nearby non-overlapping notes are not a chord");
        }

        // Identical non-overlapping pulses only. A score's activity can be
        // moved between channel 10 and a pitched track without adding music.
        private static byte[] Pulses(bool drum, int count, int spacing)
        {
            var track = new List<byte>();
            byte status = (byte)(drum ? 153 : 144), key = (byte)(drum ? 36 : 60);
            for (int i = 0; i < count; i++)
            {
                int delta = i == 0 ? 0 : spacing - 10;
                if (delta >= 128) track.Add((byte)(128 | (delta >> 7)));
                track.AddRange(new byte[] { (byte)(delta & 127),status,key,90, 10,status,key,0 });
            }
            track.AddRange(new byte[] { 90,255,47,0 });
            return track.ToArray();
        }

        private static void IsolatedParts()
        {
            byte[] chord = { 0,145,60,100, 0,64,80, 0,67,75, 10,60,0, 0,64,0, 0,67,0, 90,255,47,0 };
            byte[] hit = Pulses(true, 1, 100);
            var shortSample = InstrumentSong.Parse(File(chord, hit));
            Require(shortSample.Versions.All(v => v.Playable && v.Events.Count == 1),
                "one coherent short test event remains usable for every instrument");

            byte[] line = Pulses(false, 360, 100);
            var song = InstrumentSong.Parse(File(line, chord, hit));
            Require(song.DurationUs == 180000000 && song.Find(508).Events.Count == 360,
                "the continuous source line survives the isolated auxiliary parts");
            foreach (int type in new[] { 4057, 4372, 4715, 4673 })
            {
                var version = song.Find(type);
                Require(!version.Playable && version.Events.Count == 0 && version.DurationUs == 0 &&
                    !String.IsNullOrEmpty(version.Reason), "a lone chord or drum cannot stand for a long active score");
            }
            var percussion = InstrumentSong.Parse(File(Pulses(true, 360, 100), chord));
            Require(percussion.Versions.Single(v => v.Playable).ItemType == 4673,
                "a sustained drum part does not turn an isolated chord into a melody");
            Require(!InstrumentSong.Parse(File(line, Pulses(true, 12, 20))).Find(4673).Playable,
                "many taps in one brief cluster do not establish an ongoing part");
            Require(!InstrumentSong.Parse(File(line, Pulses(true, 3, 16000))).Find(4673).Playable,
                "a few distant attacks cannot count the long rests as activity");
            var sparse = InstrumentSong.Parse(File(line, Pulses(true, 18, 2000))).Find(4673);
            Require(sparse.Playable && sparse.Events.Count == 18 && sparse.DurationUs == song.DurationUs,
                "an independently recurring sparse part is usable despite a low attack ratio");
        }

        private static void DenseInput()
        {
            var dense = new List<byte> { 0,144,60,90 };
            for (int i = 0; i < 4096; i++) dense.AddRange(new byte[] { 0,60,70 });
            dense.AddRange(new byte[] { 100,255,47,0 });
            var song = InstrumentSong.Parse(File(dense.ToArray()));
            Require(song.Find(508).Events.Count == 1 && song.Find(508).DurationUs == 500000,
                "same-tick density cannot multiply uses or extend the source");
            var run = new List<byte> { 0,144,60,90 };
            for (int i = 1; i < 2048; i++) run.AddRange(new byte[] { 100,60,90 });
            run.AddRange(new byte[] { 100,255,47,0 });
            var longSong = InstrumentSong.Parse(File(run.ToArray()));
            var cursor = new InstrumentTimeline(longSong);
            cursor.Switch(longSong.Find(508));
            for (int i = 1023; i >= 0; i--)
            {
#if DEBUG
                long reads = cursor.EventReads;
#endif
                cursor.Seek(i / 1024d);
#if DEBUG
                Require(cursor.EventReads - reads <= 12, "binary search bound for 2048 attacks");
                reads = cursor.EventReads;
                cursor.Step();
                Require(cursor.EventReads - reads == 1, "waiting checks only the next event");
#endif
                Require(cursor.TryPeek(out var next) && next.SourceUs == i * 1000000L, "random access after large seeks");
            }
        }

        private static void RejectInvalid()
        {
            byte[] one = File(new byte[] { 0,144,60,90, 100,255,47,0 });
            for (int i = 0; i < one.Length; i++) Reject(one.Take(i).ToArray());
            byte[] bad = (byte[])one.Clone();
            bad[9] = 2; Reject(bad);
            bad[9] = 0; bad[12] = 128; Reject(bad);
            Reject(File(new byte[] { 0,60,100, 10,255,47,0 }));
            Reject(File(new byte[] { 0,144,60,90, 0,255,1,0, 10,60,0, 10,255,47,0 }));
            Reject(File(new byte[] { 0,144,60,90, 0,255,81,3,0,0,0, 100,255,47,0 }));
            Reject(File(new byte[] { 0,144,60,90, 255,255,255,255,0,255,47,0 }));
            Reject(File(new byte[] { 0,144,60,90, 255,255,255,127,255,47,0 }));
            Reject(File(new byte[] { 0,144,60,90, 100,255,47,0, 0,0 }));
            Reject(File(new byte[] { 0,144,60,90, 100,255,47,0 }, new byte[] { 0,60,0, 100,255,47,0 }));
            Reject(new byte[InstrumentSong.MaximumBytes + 1]);
            try { InstrumentSong.Parse(one, new CancellationToken(true)); }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("cancelled import returned a result");
        }

        private static void Reject(byte[] bytes)
        {
            try { InstrumentSong.Parse(bytes); }
            catch (FormatException) { return; }
            throw new InvalidOperationException("invalid or unsupported MIDI was accepted");
        }
    }
}
