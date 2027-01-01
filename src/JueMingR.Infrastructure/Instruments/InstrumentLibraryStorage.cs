using System;
using System.IO;
using JueMingR.Infrastructure.Storage;
using JueMingR.Platform.Instruments;
using JueMingR.Platform.Settings;

namespace JueMingR.Infrastructure.Instruments
{
    public sealed class InstrumentLibraryStorage : IInstrumentLibraryStorage
    {
        private readonly AtomicFileDocument document;
        private string backupIdentity;

        public InstrumentLibraryStorage(string gameDirectory, int maximumBytes)
        {
            var path = Path.Combine(gameDirectory, "JueMingRData", "instruments", "library.jmil");
            document = new AtomicFileDocument(path, maximumBytes, true, true, true);
        }

        public PreferenceReadResult Read() => document.Read();
        public PreferenceReadResult ReadBackup()
        {
            var result = document.ReadBackup();
            if (result.Status == PreferenceReadStatus.Loaded || result.Status == PreferenceReadStatus.Missing)
                backupIdentity = result.Identity;
            return result;
        }

        public PreferenceWriteResult Write(string expectedIdentity, byte[] contents)
        {
            if (backupIdentity == null) throw new InvalidOperationException("library-backup-not-read");
            var result = document.WriteWithVerifiedBackup(expectedIdentity, contents, backupIdentity);
            if (result.Status == PreferenceWriteStatus.Saved) backupIdentity = expectedIdentity;
            return result;
        }

        public void Dispose() => document.Dispose();
    }

    public sealed class WindowsMidiFile : IMidiFile
    {
        private readonly string path;
        public WindowsMidiFile(string path) { this.path = path; }

        public byte[] Read(int maximumBytes, out string name)
        {
            var extension = Path.GetExtension(path);
            if (!string.Equals(extension, ".mid", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".midi", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("请选择 .mid 或 .midi 文件。");
            name = Path.GetFileNameWithoutExtension(path);
            if (!Path.IsPathRooted(path) ||
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException("midi-source-kind");

            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan))
            {
                long length = input.Length;
                if (length > maximumBytes) throw new FormatException("每首 MIDI 文件不能超过 4 MiB。");
                var bytes = new byte[(int)length];
                for (int offset = 0; offset < bytes.Length;)
                {
                    int count = input.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException();
                    offset += count;
                }
                return bytes;
            }
        }
    }
}
