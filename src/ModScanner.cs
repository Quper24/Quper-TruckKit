using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace QuperDesk {
    internal sealed class ModFileSignature {
        internal string Path;
        internal long Length, Written, Created;
        internal static ModFileSignature Read(string path) {
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException(L.T("Ожидался обычный файл мода."));
            return new ModFileSignature { Path = file.FullName, Length = file.Length, Written = file.LastWriteTimeUtc.Ticks, Created = file.CreationTimeUtc.Ticks };
        }
        internal bool Same(ModFileSignature other) {
            return other != null && string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) && Length == other.Length && Written == other.Written && Created == other.Created;
        }
    }
    internal sealed class ModScanProgress {
        internal int Completed, Total;
        internal string Filename;
        internal long ReadBytes, FileBytes;
    }
    internal sealed class ModHashCache {
        private sealed class Entry { internal ModFileSignature Signature; internal string Hash; }
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        internal int FilesRead { get; private set; }
        internal string HashFile(string path, bool force, CancellationToken token, Action<long, long> progress, out ModFileSignature signature) {
            token.ThrowIfCancellationRequested();
            signature = ModFileSignature.Read(path);
            Entry cached;
            if (!force && entries.TryGetValue(signature.Path, out cached) && signature.Same(cached.Signature)) return cached.Hash;
            string hash;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
            using (var sha = SHA256.Create()) {
                var buffer = new byte[1024 * 1024]; long readBytes = 0; int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0) {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, count, buffer, 0); readBytes += count;
                    if (progress != null) progress(readBytes, stream.Length);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
            token.ThrowIfCancellationRequested();
            if (!signature.Same(ModFileSignature.Read(path))) throw new IOException(L.T("Файл мода изменился во время сканирования. Повторите проверку."));
            entries[signature.Path] = new Entry { Signature = signature, Hash = hash }; FilesRead++;
            return hash;
        }
    }
    internal static class ModScanner {
        internal static List<ModCheck> Inspect(string folder, IEnumerable<Mod> mods) {
            var files = Directory.Exists(folder) ? Directory.EnumerateFileSystemEntries(folder)
                .Where(p => Directory.Exists(p) || p.EndsWith(".scs", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName).ToArray() : new string[0];
            var inventory = new ModInventory(files);
            return mods.Select(inventory.Inspect).ToList();
        }
        // This is the only method that reads mod contents. Call it only from the Scan button.
        internal static List<ModCheck> Scan(string folder, IEnumerable<Mod> mods, ModHashCache cache, bool force, CancellationToken token, IProgress<ModScanProgress> progress = null) {
            var checks = Inspect(folder, mods);
            for (var i = 0; i < checks.Count; i++) {
                token.ThrowIfCancellationRequested();
                var check = checks[i]; var index = i;
                var lastProgress = Environment.TickCount;
                if (check.Status != ModStatus.Missing && check.HashStatus != ModHashStatus.NoReference) {
                    var path = Path.Combine(folder, check.Installed);
                    if (Directory.Exists(path)) check.HashStatus = ModHashStatus.Unsupported;
                    else try {
                        check.ActualHash = cache.HashFile(path, force, token, (read, length) => {
                            if (progress != null && (read == length || unchecked(Environment.TickCount - lastProgress) >= 150)) {
                                lastProgress = Environment.TickCount;
                                progress.Report(new ModScanProgress { Completed = index, Total = checks.Count, Filename = check.Installed, ReadBytes = read, FileBytes = length });
                            }
                        }, out check.Signature);
                        check.HashStatus = string.Equals(check.ActualHash, check.Mod.sha256, StringComparison.OrdinalIgnoreCase) ? ModHashStatus.Match : ModHashStatus.Mismatch;
                    } catch (IOException error) { check.HashStatus = ModHashStatus.Error; check.HashError = error.Message; }
                    catch (UnauthorizedAccessException error) { check.HashStatus = ModHashStatus.Error; check.HashError = error.Message; }
                }
                if (progress != null) progress.Report(new ModScanProgress { Completed = i + 1, Total = checks.Count, Filename = check.Installed ?? check.Mod.key });
            }
            token.ThrowIfCancellationRequested();
            return checks;
        }
        // Metadata checks do not read contents and never trigger hashing or use the hash cache.
        internal static void ApplyResult(ModCheck current, ModCheck scanned, string folder) {
            if (scanned == null || !ReferenceEquals(current.Mod, scanned.Mod) || current.Installed != scanned.Installed) return;
            if (scanned.Signature == null) {
                if (scanned.HashStatus == ModHashStatus.Unsupported && Directory.Exists(Path.Combine(folder, current.Installed))) current.HashStatus = ModHashStatus.Unsupported;
                if (scanned.HashStatus == ModHashStatus.Error) { current.HashStatus = ModHashStatus.Error; current.HashError = scanned.HashError; }
                return;
            }
            try {
                if (scanned.Signature.Same(ModFileSignature.Read(Path.Combine(folder, current.Installed)))) {
                    current.HashStatus = scanned.HashStatus; current.ActualHash = scanned.ActualHash; current.HashError = scanned.HashError; current.Signature = scanned.Signature;
                } else current.HashStatus = ModHashStatus.Stale;
            } catch (IOException) { current.HashStatus = ModHashStatus.Stale; } catch (UnauthorizedAccessException) { current.HashStatus = ModHashStatus.Stale; }
        }
    }
}
