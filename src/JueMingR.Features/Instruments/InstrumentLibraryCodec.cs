using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace JueMingR.Features.Instruments
{
    // All lengths precede their values and are bounded before allocation.
    // The checksum covers ids, user names and MIDI copies together. Adaptations
    // are process-local and cannot go stale across algorithm updates.
    internal static class InstrumentLibraryCodec
    {
        internal const int MaximumEntries = 64;
        internal const int MaximumSources = 8 * 1024 * 1024;
        internal const int MaximumDocument = MaximumSources + 16384;
        private const int Magic = 0x4C494D4A; // JMIL
        private const int Version = 1;
        private const int MaximumName = 40;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static bool ValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaximumName || name.Trim() != name) return false;
            for (int i = 0; i < name.Length; i++)
            {
                if (char.IsControl(name[i]) || name[i] == '\u2028' || name[i] == '\u2029') return false;
                if (!char.IsSurrogate(name[i])) continue;
                if (!char.IsSurrogatePair(name, i)) return false;
                i++;
            }
            return true;
        }

        internal static string InitialName(string name)
        {
            name = name?.Trim() ?? "";
            if (name.Length > MaximumName)
                name = name.Substring(0, char.IsHighSurrogate(name[MaximumName - 1]) ? MaximumName - 1 : MaximumName).TrimEnd();
            return ValidName(name) ? name : "未命名曲目";
        }

        internal static bool MidiHeader(byte[] bytes) =>
            bytes != null && bytes.Length >= 14 && bytes.Length <= InstrumentSong.MaximumBytes &&
            bytes[0] == 'M' && bytes[1] == 'T' && bytes[2] == 'h' && bytes[3] == 'd';

        internal static byte[] Encode(List<InstrumentEntry> entries)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8, true))
            using (var sha = SHA256.Create())
            {
                writer.Write(Magic); writer.Write(Version); writer.Write(entries.Count);
                foreach (var entry in entries)
                {
                    writer.Write(Guid.ParseExact(entry.Id, "N").ToByteArray());
                    var name = Utf8.GetBytes(entry.Name);
                    writer.Write(name.Length); writer.Write(name);
                    writer.Write(entry.Source.Length); writer.Write(entry.Source);
                }
                writer.Flush();
                writer.Write(sha.ComputeHash(stream.GetBuffer(), 0, (int)stream.Length));
                return stream.ToArray();
            }
        }

        internal static List<InstrumentEntry> Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 44 || bytes.Length > MaximumDocument) throw new InvalidDataException();
            int end = bytes.Length - 32;
            using (var sha = SHA256.Create())
            {
                var digest = sha.ComputeHash(bytes, 0, end);
                for (int i = 0; i < digest.Length; i++)
                    if (digest[i] != bytes[end + i]) throw new InvalidDataException();
            }

            using (var reader = new BinaryReader(new MemoryStream(bytes, 0, end, false)))
            {
                if (reader.ReadInt32() != Magic) throw new InvalidDataException();
                if (reader.ReadInt32() != Version) throw new FormatException("请使用支持此曲库版本的程序，已保留原文件。");
                int count = reader.ReadInt32(), remaining = MaximumSources;
                if (count < 0 || count > MaximumEntries) throw new InvalidDataException();
                var ids = new HashSet<Guid>();
                var entries = new List<InstrumentEntry>(count);
                for (int i = 0; i < count; i++)
                {
                    var id = new Guid(reader.ReadBytes(16));
                    if (id == Guid.Empty || !ids.Add(id)) throw new InvalidDataException();
                    int size = reader.ReadInt32();
                    if (size <= 0 || size > MaximumName * 3) throw new InvalidDataException();
                    string name = Utf8.GetString(reader.ReadBytes(size));
                    if (!ValidName(name)) throw new InvalidDataException();
                    size = reader.ReadInt32();
                    if (size < 14 || size > remaining || size > InstrumentSong.MaximumBytes) throw new InvalidDataException();
                    var source = reader.ReadBytes(size);
                    if (source.Length != size || !MidiHeader(source)) throw new InvalidDataException();
                    remaining -= size;
                    entries.Add(new InstrumentEntry(id.ToString("N"), name, source));
                }
                if (reader.BaseStream.Position != end) throw new InvalidDataException();
                return entries;
            }
        }
    }
}
