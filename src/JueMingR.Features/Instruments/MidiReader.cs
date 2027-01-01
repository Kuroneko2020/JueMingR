using System;
using System.Collections.Generic;
using System.Threading;

namespace JueMingR.Features.Instruments
{
    // Worker-local Standard MIDI File reader. Every read, including skipped
    // metadata and running-status data, is bounded by the current chunk.
    internal sealed class MidiReader
    {
        internal sealed class Note
        {
            // End limits playable key time (including explicit channel stops).
            // SoundEnd additionally estimates pedal resonance for analysis.
            // Both are microseconds, never permission to reattack after End.
            internal long Start, End, SoundEnd, StartTick;
            internal double Quarter;
            internal int Voice, Key, Velocity, Order, Accent;
            internal bool Drum => (Voice & 15) == 9;
        }

        private enum Kind { Attack, Release, PedalDown, PedalUp, NotesOff, SoundOff }

        // Keep the original message order even for note-offs. A pedal pressed
        // after a release at the same tick cannot bring that note back.
        private struct Change
        {
            internal long Tick;
            internal int Order, ChannelKey, AvailableReleases;
            internal Kind Kind;
            internal Note Note;
        }

        private struct Meter
        {
            internal long Tick;
            internal int Order, Beats;
            internal double BeatTicks;

            internal int Accent(long tick)
            {
                // A small tolerance in beats absorbs human timing and PPQ
                // rounding. Compare with the nearest grid line on either side.
                double beat = (tick - Tick) / BeatTicks;
                double nearest = Math.Round(beat);
                double offset = Math.Abs(beat - nearest);
                if (offset <= 1.0 / 16) return nearest % Beats == 0 ? 3 : 2;
                return offset >= 0.5 - 1.0 / 16 ? 1 : 0;
            }
        }

        private sealed class Tempo
        {
            internal long Tick, Numerator;
            internal int Rate, Order;
        }

        private const long MaximumUs = 3600L * 1000000;
        private readonly byte[] data;
        private readonly CancellationToken cancellation;
        private int cursor, limit, ppq, messages, attacks;
        private bool hasStops;
        private long endTick;
        private readonly List<Tempo> tempos = new List<Tempo> { new Tempo { Rate = 500000 } };
        internal readonly List<Note> Notes = new List<Note>();
        internal long DurationUs { get; private set; }

        private MidiReader(byte[] source, CancellationToken token)
        {
            data = source;
            limit = data.Length;
            cancellation = token;
        }

        internal static MidiReader Read(byte[] source, CancellationToken token)
        {
            var reader = new MidiReader(source, token);
            reader.Parse();
            return reader;
        }

        private void Parse()
        {
            int headerEnd = Chunk("MThd");
            if (headerEnd - cursor < 6) throw Invalid();
            int format = Word(), tracks = Word();
            ppq = Word();
            if (format > 1) throw new FormatException("只支持格式 0 或 1 的 MIDI。");
            if ((ppq & 32768) != 0) throw new FormatException("暂不支持按 SMPTE 时间码计时的 MIDI。");
            if (tracks > 128) throw new FormatException("MIDI 音轨不能超过 128 条。");
            if (tracks == 0 || format == 0 && tracks != 1 || ppq == 0) throw Invalid();
            cursor = headerEnd;
            var changes = new List<Change>();
            var meters = new List<Meter> { new Meter { Beats = 4, BeatTicks = ppq } };
            for (int track = 0; track < tracks; track++)
            {
                cancellation.ThrowIfCancellationRequested();
                limit = data.Length;
                limit = Chunk("MTrk");
                Track(track, changes, meters);
            }
            if (cursor != data.Length) throw Invalid();
            if (attacks == 0) throw new FormatException("MIDI 中没有音符。");
            // One-track files are already chronological, even at the event
            // limit. Only format 1 with multiple tracks needs sorting.
            if (tracks > 1)
            {
                cancellation.ThrowIfCancellationRequested();
                tempos.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));
                cancellation.ThrowIfCancellationRequested();
                meters.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));
                cancellation.ThrowIfCancellationRequested();
                changes.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));
            }
            ConvertTimes(changes, meters);
        }

        private int Chunk(string name)
        {
            foreach (char c in name) if (Byte() != c) throw Invalid();
            long length = (long)Word() * 65536 + Word();
            if (length > limit - cursor) throw Invalid();
            return cursor + (int)length;
        }

        private int Byte()
        {
            if (cursor >= limit) throw Invalid();
            return data[cursor++];
        }

        private int Word() => Byte() * 256 + Byte();

        private int Variable()
        {
            int result = 0;
            for (int i = 0; i < 4; i++)
            {
                int b = Byte();
                result = (result << 7) | (b & 127);
                if (b < 128) return result;
            }
            throw Invalid();
        }

        private int Value()
        {
            int b = Byte();
            if (b >= 128) throw Invalid();
            return b;
        }

        private void Track(int track, List<Change> changes, List<Meter> meters)
        {
            var active = new Dictionary<int, Queue<Note>>();
            long tick = 0;
            int running = 0;
            while (cursor < limit)
            {
                if (++messages > 262144) throw new FormatException("MIDI 事件过多，请精简音轨。");
                if ((messages & 255) == 0) cancellation.ThrowIfCancellationRequested();
                tick += Variable();
                int status = Byte();
                if (status < 128)
                {
                    if (running == 0) throw Invalid();
                    cursor--;
                    status = running;
                }
                if (status >= 240)
                {
                    running = 0;
                    if (status != 255 && status != 240 && status != 247) throw Invalid();
                    int meta = status == 255 ? Value() : -1;
                    int length = Variable();
                    if (length > limit - cursor) throw Invalid();
                    if (meta == 47)
                    {
                        if (length != 0 || cursor != limit) throw Invalid();
                        // Fallback for an unmatched attack. An explicit release
                        // on another track can still complete the pair later.
                        foreach (var queue in active.Values)
                            foreach (var note in queue) note.SoundEnd = note.End = tick;
                        endTick = Math.Max(endTick, tick);
                        return;
                    }
                    if (meta == 81)
                    {
                        if (length != 3) throw Invalid();
                        int rate = Byte() * 65536 + Word();
                        if (rate == 0) throw Invalid();
                        if (tempos.Count > 32768) throw new FormatException("MIDI 变速次数过多。");
                        tempos.Add(new Tempo { Tick = tick, Rate = rate, Order = messages });
                    }
                    else if (meta == 88)
                    {
                        if (length != 4) throw Invalid();
                        int count = Byte(), power = Byte();
                        Byte(); // Metronome clicks do not change the notated bar.
                        int thirtySeconds = Byte();
                        if (count == 0 || thirtySeconds == 0) throw Invalid();
                        // FF 58 encodes the denominator as a power of two and
                        // the number of notated 32nds per MIDI quarter. Group
                        // common compound meters (6/8, 9/8, 12/8) by threes.
                        int group = power >= 3 && count >= 6 && count % 3 == 0 ? 3 : 1;
                        double beat = ppq * 32.0 * group / (Math.Pow(2, power) * thirtySeconds);
                        if (beat >= 1)
                            meters.Add(new Meter { Tick = tick, Order = messages,
                                Beats = count / group, BeatTicks = beat });
                    }
                    else cursor += length;
                    continue;
                }

                running = status;
                int kind = status >> 4, key = Value();
                if (kind == 12 || kind == 13) continue;
                int velocity = Value();
                int pair = (status & 15) * 128 + key;
                if (kind == 11)
                {
                    Kind control;
                    if (key == 64) control = velocity >= 64 ? Kind.PedalDown : Kind.PedalUp;
                    else if (key == 121) control = Kind.PedalUp; // Reset All Controllers
                    else if (key == 120 && velocity == 0) control = Kind.SoundOff;
                    // Omni/Mono/Poly mode changes also release all keys.
                    // Only Mono Mode On takes a channel count instead of zero.
                    else if (key >= 123 && (key == 126 ? velocity <= 16 : velocity == 0))
                        control = Kind.NotesOff;
                    else continue;
                    if (control == Kind.SoundOff || control == Kind.NotesOff) hasStops = true;
                    changes.Add(new Change { Tick = tick, Order = messages, ChannelKey = pair, Kind = control });
                    continue;
                }
                if (kind != 8 && kind != 9) continue;
                Queue<Note> queueForKey;
                active.TryGetValue(pair, out queueForKey);
                if (kind == 9 && velocity > 0)
                {
                    if (++attacks > 65536) throw new FormatException("MIDI 音符过多，请精简音轨。");
                    var note = new Note { StartTick = tick, End = -1, SoundEnd = -1, Voice = track * 16 + (status & 15),
                        Key = key, Velocity = velocity, Order = messages };
                    changes.Add(new Change { Tick = tick, Order = messages, ChannelKey = pair,
                        Kind = Kind.Attack, Note = note });
                    if (queueForKey == null) active.Add(pair, queueForKey = new Queue<Note>());
                    queueForKey.Enqueue(note);
                }
                else
                {
                    // Prefer FIFO within a track. Only unmatched events may
                    // pair across tracks sharing this channel and key.
                    changes.Add(new Change { Tick = tick, Order = messages, ChannelKey = pair,
                        Kind = Kind.Release, Note = queueForKey != null && queueForKey.Count != 0
                            ? queueForKey.Dequeue() : null });
                }
            }
            throw Invalid(); // Missing End of Track.
        }

        private void CountReleases(List<Change> changes)
        {
            // A stopped key may still send its explicit release, or omit it.
            // Reserve one release per future attack back to the preceding
            // channel stop. The remainder is available to keys already down.
            var available = new int[16 * 128];
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                cancellation.ThrowIfCancellationRequested();
                Change change = changes[i];
                int pair = change.ChannelKey;
                if (change.Kind == Kind.Release)
                {
                    change.AvailableReleases = ++available[pair];
                    changes[i] = change;
                }
                else if (change.Kind == Kind.Attack && available[pair] > 0) available[pair]--;
                else if (change.Kind == Kind.SoundOff || change.Kind == Kind.NotesOff)
                    Array.Clear(available, pair / 128 * 128, 128);
            }
        }

        private void MergeChannels(List<Change> changes)
        {
            // Merge by MIDI channel, not arrangement voice. File order breaks
            // cross-track ties. Each attack is visited by at most one stop.
            if (hasStops) CountReleases(changes);
            var unmatched = new Queue<Note>[16 * 128];
            var sinceStop = new List<Note>[16];
            var pressed = new Queue<Note>[16 * 128];
            var count = new int[16 * 128];
            var latest = new Note[16 * 128];
            var held = new Dictionary<int, Note>[16];
            var down = new bool[16];
            Notes.Capacity = attacks;
            foreach (Change change in changes)
            {
                cancellation.ThrowIfCancellationRequested();
                int pair = change.ChannelKey, channel = pair / 128;
                Note note = change.Note;
                switch (change.Kind)
                {
                    case Kind.Attack:
                        Notes.Add(note);
                        if (hasStops)
                        {
                            if (sinceStop[channel] == null) sinceStop[channel] = new List<Note>();
                            sinceStop[channel].Add(note);
                            if (pressed[pair] == null) pressed[pair] = new Queue<Note>();
                            pressed[pair].Enqueue(note);
                            count[pair]++;
                        }
                        Note tail;
                        if (held[channel] != null && held[channel].TryGetValue(pair, out tail))
                        {
                            tail.SoundEnd = change.Tick;
                            held[channel].Remove(pair);
                        }
                        latest[pair] = note;
                        // End == -1 means still pressed. For an unpaired key
                        // SoundEnd retains its track-end fallback until release.
                        if (note.End >= 0)
                        {
                            if (unmatched[pair] == null) unmatched[pair] = new Queue<Note>();
                            unmatched[pair].Enqueue(note);
                            note.End = -1;
                        }
                        break;
                    case Kind.Release:
                        if (note == null)
                        {
                            if (unmatched[pair] == null || unmatched[pair].Count == 0) break;
                            note = unmatched[pair].Dequeue();
                        }
                        if (note.End >= 0)
                        {
                            // A surplus release belongs to the interrupted
                            // attack. Otherwise keep FIFO for subsequent keys.
                            if (change.AvailableReleases > count[pair]) break;
                            var queue = pressed[pair];
                            while (queue.Peek().End >= 0) queue.Dequeue();
                            note = queue.Dequeue();
                        }
                        if (hasStops) count[pair]--;
                        Release(note, change.Tick, down[channel], latest, held);
                        break;
                    case Kind.SoundOff:
                    case Kind.NotesOff:
                        var affected = sinceStop[channel];
                        if (affected != null)
                        {
                            foreach (Note prior in affected)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                if (prior.End >= 0) continue;
                                count[channel * 128 + prior.Key]--;
                                if (prior.SoundEnd >= 0 && prior.SoundEnd < change.Tick)
                                    prior.End = prior.SoundEnd;
                                else Release(prior, change.Tick, change.Kind == Kind.NotesOff && down[channel], latest, held);
                            }
                            affected.Clear();
                        }
                        if (change.Kind == Kind.NotesOff) break;
                        // All Sound Off silences pedal tails, but leaves the
                        // physical pedal setting in force for future keys.
                        goto case Kind.PedalUp;
                    case Kind.PedalDown:
                        down[channel] = true;
                        break;
                    case Kind.PedalUp:
                        if (change.Kind == Kind.PedalUp) down[channel] = false;
                        if (held[channel] == null || held[channel].Count == 0) break;
                        foreach (Note sustained in held[channel].Values) sustained.SoundEnd = change.Tick;
                        held[channel].Clear();
                        break;
                }
            }
        }

        private void Release(Note note, long tick, bool sustain, Note[] latest, Dictionary<int, Note>[] held)
        {
            note.SoundEnd = note.End = tick;
            int channel = note.Voice & 15, pair = channel * 128 + note.Key;
            if (!sustain || note.Drum || latest[pair] != note) return;
            if (held[channel] == null) held[channel] = new Dictionary<int, Note>();
            held[channel][pair] = note;
            note.SoundEnd = endTick;
        }

        private void ConvertTimes(List<Change> changes, List<Meter> meters)
        {
            // Keep PPQ as the denominator through every tempo change. Multiplying
            // an untrusted, accumulated tick by a tempo before checking its range
            // could overflow even though each individual delta fits in 28 bits.
            for (int i = 1; i < tempos.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                tempos[i].Numerator = Numerator(tempos[i - 1], tempos[i].Tick);
            }
            DurationUs = Time(endTick);
            if (DurationUs == 0) throw new FormatException("MIDI 没有可用的演奏时长。");
            MergeChannels(changes);
            int meter = 0;
            foreach (Note note in Notes)
            {
                cancellation.ThrowIfCancellationRequested();
                while (meter + 1 < meters.Count && meters[meter + 1].Tick <= note.StartTick) meter++;
                note.Accent = meters[meter].Accent(note.StartTick);
                note.Quarter = (double)note.StartTick / ppq;
                note.Start = Time(note.StartTick);
                if (note.End < 0) note.End = note.SoundEnd;
                note.SoundEnd = Time(note.SoundEnd);
                note.End = Time(note.End);
            }
        }

        private long Numerator(Tempo tempo, long tick)
        {
            long delta = tick - tempo.Tick;
            if (delta > (MaximumUs * ppq - tempo.Numerator) / tempo.Rate)
                throw new FormatException("MIDI 原曲时长不能超过一小时。");
            return tempo.Numerator + delta * tempo.Rate;
        }

        private long Time(long tick)
        {
            int lo = 0, hi = tempos.Count;
            while (lo + 1 < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (tempos[mid].Tick <= tick) lo = mid;
                else hi = mid;
            }
            return Numerator(tempos[lo], tick) / ppq;
        }

        private static FormatException Invalid() => new FormatException("MIDI 格式有误或文件不完整。");
    }
}
