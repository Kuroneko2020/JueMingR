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
            // The score library owns its own document, lease and recovery
            // files. Never open or rotate the retired library's generations.
            var path = Path.Combine(gameDirectory, "JueMingRData", "instruments", "scores.jmis");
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

    public sealed class WindowsInstrumentFile : IInstrumentFile
    {
        private readonly string path;
        public WindowsInstrumentFile(string path) { this.path = path; }

        public byte[] Read(int maximumBytes, out string name)
        {
            if (string.IsNullOrEmpty(path)) throw new IOException("score-missing");
            name = Path.GetFileNameWithoutExtension(path);
            if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("请选择 .txt 文件。");

            // A shell filter is not a local-file check. Reject UNC, device,
            // drive-relative and alternate stream paths before probing the disk.
            string root = Path.GetPathRoot(path);
            if (root?.Length != 3 || root[1] != ':' || path.IndexOf(':', 2) >= 0 ||
                new DriveInfo(root).DriveType == DriveType.Network)
                throw new FormatException("请选择本地 TXT 文件。");
            string fullPath = Path.GetFullPath(path);
            for (int i = root.Length; i <= fullPath.Length; i++)
            {
                if (i < fullPath.Length && fullPath[i] != Path.DirectorySeparatorChar) continue;
                var attributes = File.GetAttributes(fullPath.Substring(0, i));
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                    i == fullPath.Length && (attributes & FileAttributes.Directory) != 0)
                    throw new FormatException("请选择本地普通文件。");
            }

            using (var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan))
            {
                long length = input.Length;
                if (length > maximumBytes) throw new FormatException("每份乐谱不能超过 4 MiB。");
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
