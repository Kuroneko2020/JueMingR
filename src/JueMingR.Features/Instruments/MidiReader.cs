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
            internal long Start, End;
            internal int Voice, Key, Velocity, Order;
            internal bool Drum => (Voice & 15) == 9;
        }

        private sealed class Tempo
        {
            internal long Tick, Numerator;
            internal int Rate, Order;
        }

        private const long MaximumUs = 3600L * 1000000;
        private readonly byte[] data;
        private readonly CancellationToken cancellation;
        private int cursor, limit, ppq, messages;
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
            for (int track = 0; track < tracks; track++)
            {
                cancellation.ThrowIfCancellationRequested();
                limit = data.Length;
                limit = Chunk("MTrk");
                Track(track);
            }
            if (cursor != data.Length) throw Invalid();
            if (Notes.Count == 0) throw new FormatException("MIDI 中没有音符。");
            ConvertTimes();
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

        private void Track(int track)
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
                        // End a sustained note at this track's end. The longest
                        // track still owns the shared duration, including rests.
                        foreach (var queue in active.Values)
                            foreach (var note in queue) note.End = tick;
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
                    else cursor += length;
                    continue;
                }

                running = status;
                int kind = status >> 4, key = Value();
                if (kind == 12 || kind == 13) continue;
                int velocity = Value();
                if (kind != 8 && kind != 9) continue;
                int pair = (status & 15) * 128 + key;
                Queue<Note> queueForKey;
                active.TryGetValue(pair, out queueForKey);
                if (kind == 9 && velocity > 0)
                {
                    if (Notes.Count >= 65536) throw new FormatException("MIDI 音符过多，请精简音轨。");
                    var note = new Note { Start = tick, Voice = track * 16 + (status & 15),
                        Key = key, Velocity = velocity, Order = messages };
                    Notes.Add(note);
                    if (queueForKey == null) active.Add(pair, queueForKey = new Queue<Note>());
                    queueForKey.Enqueue(note);
                }
                else if (queueForKey != null && queueForKey.Count != 0)
                {
                    // Overlapping attacks on one key pair with releases FIFO.
                    queueForKey.Dequeue().End = tick;
                }
            }
            throw Invalid(); // Missing End of Track.
        }

        private void ConvertTimes()
        {
            // Keep PPQ as the denominator through every tempo change. Multiplying
            // an untrusted, accumulated tick by a tempo before checking its range
            // could overflow even though each individual delta fits in 28 bits.
            tempos.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));
            for (int i = 1; i < tempos.Count; i++)
                tempos[i].Numerator = Numerator(tempos[i - 1], tempos[i].Tick);
            DurationUs = Time(endTick);
            if (DurationUs == 0) throw new FormatException("MIDI 没有可用的演奏时长。");
            foreach (Note note in Notes)
            {
                cancellation.ThrowIfCancellationRequested();
                note.Start = Time(note.Start);
                note.End = Time(note.End);
            }
            Notes.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Order.CompareTo(b.Order));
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
