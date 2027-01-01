using System;
using System.Collections.Generic;

namespace JueMingR.Features.Instruments
{
    // Only changes to the source would require another id. Renaming keeps
    // both the immutable source copy and its computed versions intact.
    public sealed class InstrumentEntry
    {
        internal readonly byte[] Source;
        public bool Pending { get; }
        public string Id { get; }
        public string Name { get; }
        public string Status { get; }
        public InstrumentSong Song { get; }
        public bool CanPlay { get; }

        internal InstrumentEntry(string id, string name, byte[] source, string status = "等待生成",
            InstrumentSong song = null, bool pending = true)
        {
            Id = id; Name = name; Source = source; Status = status; Song = song; Pending = pending;
            if (song != null)
                foreach (var version in song.Versions)
                    if (version.Playable) { CanPlay = true; break; }
        }

        internal InstrumentEntry Rename(string name) => new InstrumentEntry(Id, name, Source, Status, Song, Pending);
        internal InstrumentEntry Complete(InstrumentSong song, string reason) =>
            new InstrumentEntry(Id, Name, Source, reason, song, false);
    }

    public sealed class InstrumentLibrarySnapshot
    {
        public static readonly InstrumentLibrarySnapshot Empty =
            new InstrumentLibrarySnapshot(Array.Empty<InstrumentEntry>(), false, "正在读取曲库。", 0);
        public IReadOnlyList<InstrumentEntry> Entries { get; }
        public bool Writable { get; }
        public string Message { get; }
        public long Completed { get; }

        internal InstrumentLibrarySnapshot(InstrumentEntry[] entries, bool writable, string message, long completed)
        {
            Entries = Array.AsReadOnly(entries); Writable = writable; Message = message; Completed = completed;
        }

        public InstrumentEntry Find(string id)
        {
            for (int i = 0; i < Entries.Count; i++)
                if (Entries[i].Id == id) return Entries[i];
            return null;
        }
    }
}
