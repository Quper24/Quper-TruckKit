using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace QuperDesk {
    internal sealed class FileSnapshot {
        public readonly string Path;
        public readonly byte[] Bytes;

        public FileSnapshot(string path) {
            Path = System.IO.Path.GetFullPath(path);
            Bytes = Read(Path);
        }

        public void Verify() {
            if (!Equal(Bytes, Read(Path)))
                throw new IOException(L.T("Файл изменился после чтения. Обновите данные и повторите действие: ") + System.IO.Path.GetFileName(Path));
        }

        public static byte[] Read(string path) {
            path = FileTransaction.NativePath(path);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException(L.T("Ожидался обычный файл: ") + System.IO.Path.GetFileName(path));
            using (var stream = File.OpenRead(path)) {
                if (stream.Length > Sii.MaxBytes) throw new IOException(L.T("Файл слишком большой: ") + System.IO.Path.GetFileName(path));
                var bytes = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < bytes.Length) {
                    var count = stream.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException(L.T("Файл изменился во время чтения."));
                    offset += count;
                }
                return bytes;
            }
        }

        public static bool Equal(byte[] left, byte[] right) {
            return left == right || left != null && right != null && left.SequenceEqual(right);
        }
    }

    internal sealed class FileUpdate {
        public readonly FileSnapshot Original;
        public readonly byte[] Contents;

        public FileUpdate(FileSnapshot original, byte[] contents) {
            Original = original;
            Contents = contents;
        }
    }

    internal static class FileTransaction {
        private sealed class Pending {
            public FileUpdate Update;
            public string Stage, Backup;
        }

        public static string Commit(IList<FileUpdate> updates, Action verify) {
            if (updates.Count == 0) throw new InvalidOperationException(L.T("Настройки уже совпадают."));
            var folder = Path.GetDirectoryName(updates[0].Original.Path);
            if (updates.Any(u => !string.Equals(Path.GetDirectoryName(u.Original.Path), folder, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(L.T("Все файлы назначения должны быть в одной папке."));
            if (updates.Select(u => u.Original.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != updates.Count)
                throw new InvalidOperationException(L.T("Один файл указан дважды."));

            return CommitTree(folder, updates, verify);
        }

        internal static string CommitTree(string folder, IList<FileUpdate> updates, Action verify) {
            folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            if (updates.Count == 0) throw new InvalidOperationException(L.T("Настройки уже совпадают."));
            if (updates.Select(u => u.Original.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != updates.Count)
                throw new IOException(L.T("Один файл указан дважды."));
            foreach (var update in updates) {
                if (!update.Original.Path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(L.T("Файл назначения находится вне папки установки."));
                CheckParents(folder, Path.GetDirectoryName(update.Original.Path));
            }

            string unusedRelative, profileRoot;
            BackupRoot(folder, out unusedRelative, out profileRoot);
            return WithLock(profileRoot ?? folder, () => CommitLocked(folder, updates, verify));
        }

        internal static string CommitPreset(string gameRoot, string profile, IList<FileUpdate> updates, FileUpdate global, Action verify) {
            gameRoot = Path.GetFullPath(gameRoot);
            profile = Path.GetFullPath(profile);
            ValidateLocalProfile(gameRoot, profile);
            if (updates.Any(update => !string.Equals(Path.GetDirectoryName(update.Original.Path), profile, StringComparison.OrdinalIgnoreCase)) ||
                (global != null && !string.Equals(global.Original.Path, Path.Combine(gameRoot, "config.cfg"), StringComparison.OrdinalIgnoreCase)))
                throw new IOException(L.T("Неверный путь к настройкам профиля."));
            if (updates.Count == 0 && global == null) return null;
            Action check = () => { verify(); ValidateLocalProfile(gameRoot, profile); };
            Func<string> commit = () => WithLock(profile, () => CommitLocked(profile, updates, check, global));
            return global == null ? commit() : WithLock(gameRoot, commit);
        }

        private static string WithLock(string folder, Func<string> action) {
            string lockName;
            using (var sha = SHA256.Create())
                lockName = "Local\\QuperSimulator-" + BitConverter.ToString(sha.ComputeHash(Sii.Utf8.GetBytes(folder.ToUpperInvariant())));
            using (var mutex = new Mutex(false, lockName)) {
                try {
                    if (!mutex.WaitOne(0)) throw new IOException(L.T("В другом окне уже идёт запись в эту папку."));
                } catch (AbandonedMutexException) { }
                try { return action(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private static void CheckParents(string root, string folder) {
            for (var dir = folder; dir != null; dir = Path.GetDirectoryName(dir)) {
                if (Directory.Exists(NativePath(dir))) EnsureDirectory(dir);
                if (string.Equals(dir, root, StringComparison.OrdinalIgnoreCase)) return;
            }
            throw new IOException(L.T("Файл назначения находится вне папки установки."));
        }

        private static string CommitLocked(string folder, IList<FileUpdate> updates, Action verify, FileUpdate global = null) {
            EnsureDirectory(folder);
            verify();
            foreach (var update in updates) update.Original.Verify();
            if (global != null) global.Original.Verify();
            string relativeBackup, profileRoot;
            var backupRoot = BackupRoot(folder, out relativeBackup, out profileRoot);
            Directory.CreateDirectory(NativePath(backupRoot));
            EnsureDirectory(backupRoot);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var stampRoot = Path.Combine(backupRoot, stamp);
            var backup = Path.Combine(stampRoot, relativeBackup);
            var profileCopy = profileRoot == null ? null : Path.Combine(stampRoot, Path.GetFileName(profileRoot));
            Directory.CreateDirectory(NativePath(backup));
            var pending = new List<Pending>();
            var applied = new List<Pending>();
            try {
                List<ProfileEntry> profileEntries = null;
                string incomplete = null;
                if (profileRoot != null) {
                    incomplete = Path.Combine(stampRoot, "INCOMPLETE.txt");
                    WriteNew(incomplete, Sii.Utf8.GetBytes(L.T("Резервная копия профиля не завершена. Не используйте её для восстановления.")));
                    profileEntries = CaptureProfile(profileRoot);
                    CopyProfile(profileRoot, profileCopy, profileEntries);
                    VerifyProfile(profileRoot, profileEntries);
                }
                var created = new List<string>();
                foreach (var update in updates) {
                    var name = update.Original.Path.Substring(folder.Length + 1);
                    var targetFolder = Path.GetDirectoryName(update.Original.Path);
                    CheckParents(folder, targetFolder);
                    Directory.CreateDirectory(NativePath(targetFolder));
                    var item = new Pending { Update = update, Stage = Path.Combine(targetFolder, ".quper-temp-" + Guid.NewGuid().ToString("N")), Backup = Path.Combine(backup, name) };
                    pending.Add(item);
                    if (update.Original.Bytes == null) created.Add(profileRoot == null ? name : update.Original.Path.Substring(profileRoot.Length + 1));
                    else if (profileRoot != null) {
                        if (!FileSnapshot.Equal(update.Original.Bytes, FileSnapshot.Read(item.Backup))) throw new IOException(L.T("Профиль изменился во время создания бекапа. Повторите действие."));
                    } else { Directory.CreateDirectory(NativePath(Path.GetDirectoryName(item.Backup))); WriteNew(item.Backup, update.Original.Bytes); }
                    if (update.Contents != null) WriteNew(item.Stage, update.Contents);
                }
                if (global != null) {
                    var item = new Pending { Update = global, Stage = Path.Combine(Path.GetDirectoryName(global.Original.Path), ".quper-temp-" + Guid.NewGuid().ToString("N")) };
                    pending.Add(item);
                    WriteNew(item.Stage, global.Contents);
                }
                if (created.Count > 0) WriteNew(Path.Combine(profileRoot == null ? backup : stampRoot, "created-files.txt"), Sii.Utf8.GetBytes(string.Join(Environment.NewLine, created) + Environment.NewLine));
                verify();
                if (profileEntries != null) { VerifyProfile(profileRoot, profileEntries); File.Delete(NativePath(incomplete)); }
                foreach (var item in pending) item.Update.Original.Verify();
                foreach (var item in pending) {
                    var original = item.Update.Original;
                    CheckParents(item.Update == global ? Path.GetDirectoryName(original.Path) : folder, Path.GetDirectoryName(original.Path));
                    original.Verify();
                    if (item.Update.Contents == null) File.Delete(NativePath(original.Path));
                    else if (original.Bytes == null) File.Move(NativePath(item.Stage), NativePath(original.Path));
                    else File.Replace(NativePath(item.Stage), NativePath(original.Path), null);
                    applied.Add(item);
                }
                return profileCopy ?? backup;
            } catch (Exception failure) {
                bool restoreFailed = false;
                for (var i = applied.Count - 1; i >= 0; i--) {
                    try { Restore(applied[i]); }
                    catch (IOException) { restoreFailed = true; }
                    catch (UnauthorizedAccessException) { restoreFailed = true; }
                }
                if (restoreFailed) throw new IOException(L.T("Не удалось полностью восстановить файлы. Резервная копия: ") + backup, failure);
                if (applied.Count > 0) throw new IOException(L.T("Запись прервалась. Исходные файлы восстановлены. ") + failure.Message, failure);
                throw;
            } finally {
                foreach (var item in pending) {
                    try { File.Delete(NativePath(item.Stage)); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        // All changes to one profile, including nested saves, use a sibling backup folder.
        private static string BackupRoot(string folder, out string relative, out string profileRoot) {
            for (var candidate = folder; candidate != null; candidate = Path.GetDirectoryName(candidate)) {
                var parent = Path.GetDirectoryName(candidate);
                if (parent == null) break;
                var name = Path.GetFileName(parent);
                if (string.Equals(name, "profiles", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "steam_profiles", StringComparison.OrdinalIgnoreCase)) {
                    EnsureDirectory(parent);
                    profileRoot = candidate;
                    relative = Path.Combine(Path.GetFileName(candidate), folder.Substring(candidate.Length).TrimStart(Path.DirectorySeparatorChar));
                    return candidate + ".backup";
                }
            }
            relative = "";
            profileRoot = null;
            return Path.Combine(folder, ".quper-backups");
        }

        private static void ValidateLocalProfile(string gameRoot, string profile) {
            if (!string.Equals(Path.GetDirectoryName(profile), Path.Combine(gameRoot, "profiles"), StringComparison.OrdinalIgnoreCase) ||
                !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(profile), @"\A(?:[a-fA-F0-9]{2})+\z"))
                throw new IOException(L.T("Неверный путь к настройкам профиля."));
            CheckParents(gameRoot, profile);
            EnsureDirectory(profile);
            if (!File.Exists(NativePath(Path.Combine(profile, "profile.sii"))))
                throw new IOException(L.T("Профиль больше не найден."));
        }

        internal static List<string> ProfileBackups(Profile profile) {
            var path = Path.GetFullPath(profile.DirectoryPath);
            ValidateLocalProfile(Path.GetFullPath(profile.Game.Root), path);
            var root = path + ".backup";
            if (!Directory.Exists(NativePath(root))) return new List<string>();
            EnsureDirectory(root);
            return Directory.EnumerateDirectories(root)
                .Where(stamp => (File.GetAttributes(NativePath(stamp)) & FileAttributes.ReparsePoint) == 0 &&
                    !File.Exists(NativePath(Path.Combine(stamp, "INCOMPLETE.txt"))))
                .Select(stamp => Path.Combine(stamp, Path.GetFileName(path)))
                .Where(copy => Directory.Exists(NativePath(copy)) &&
                    (File.GetAttributes(NativePath(copy)) & FileAttributes.ReparsePoint) == 0 &&
                    File.Exists(NativePath(Path.Combine(copy, "profile.sii"))))
                .OrderByDescending(copy => Path.GetDirectoryName(copy), StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static string RestoreProfile(Profile profile, string copy) {
            var path = Path.GetFullPath(profile.DirectoryPath);
            return WithLock(path, () => {
                profile.Game.EnsureClosed();
                if (!ProfileBackups(profile).Contains(copy, StringComparer.OrdinalIgnoreCase))
                    throw new IOException(L.T("Полная резервная копия не найдена."));
                var stamp = Path.Combine(path + ".backup", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(NativePath(stamp));
                var previous = Path.Combine(stamp, Path.GetFileName(path));
                var stage = Path.Combine(Path.GetDirectoryName(path), ".quper-copy-" + Guid.NewGuid().ToString("N"));
                try {
                    var entries = CaptureProfile(copy);
                    CopyProfile(copy, stage, entries);
                    VerifyProfile(copy, entries);
                    if (FileSnapshot.Read(Path.Combine(stage, "profile.sii")) == null)
                        throw new IOException(L.T("Полная резервная копия не найдена."));
                    profile.Game.EnsureClosed();
                    ValidateLocalProfile(Path.GetFullPath(profile.Game.Root), path);
                    Directory.Move(NativePath(path), NativePath(previous));
                    try { Directory.Move(NativePath(stage), NativePath(path)); }
                    catch {
                        try { Directory.Move(NativePath(previous), NativePath(path)); }
                        catch (Exception error) { throw new IOException(L.T("Текущая версия профиля сохранена здесь: ") + previous, error); }
                        throw;
                    }
                    return previous;
                } finally {
                    if (Directory.Exists(NativePath(stage))) {
                        try { Directory.Delete(NativePath(stage), true); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            });
        }

        private sealed class ProfileEntry {
            internal string Relative;
            internal bool Directory;
            internal long Length, Written;
        }
        private static List<ProfileEntry> CaptureProfile(string root) {
            var entries = new List<ProfileEntry>();
            Action<string> walk = null;
            walk = folder => {
                EnsureDirectory(folder);
                foreach (var path in System.IO.Directory.EnumerateFileSystemEntries(NativePath(folder))) {
                    var name = Path.GetFileName(path);
                    if (name == ".quper-backups" || name.StartsWith(".quper-temp-", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".quper-copy-", StringComparison.OrdinalIgnoreCase)) continue;
                    var full = path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path.Substring(8) : path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) ? path.Substring(4) : path;
                    var attributes = File.GetAttributes(NativePath(full));
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(L.T("Нельзя создать полный бекап профиля с символической ссылкой: ") + name);
                    var entry = new ProfileEntry { Relative = full.Substring(root.Length + 1), Directory = (attributes & FileAttributes.Directory) != 0 };
                    if (!entry.Directory) { var info = new FileInfo(NativePath(full)); entry.Length = info.Length; entry.Written = info.LastWriteTimeUtc.Ticks; }
                    entries.Add(entry); if (entry.Directory) walk(full);
                }
            };
            walk(root);
            return entries.OrderBy(e => e.Relative, StringComparer.OrdinalIgnoreCase).ToList();
        }
        private static void CopyProfile(string root, string destination, List<ProfileEntry> entries) {
            Directory.CreateDirectory(NativePath(destination));
            foreach (var entry in entries) {
                var target = Path.Combine(destination, entry.Relative);
                if (entry.Directory) { Directory.CreateDirectory(NativePath(target)); continue; }
                Directory.CreateDirectory(NativePath(Path.GetDirectoryName(target)));
                using (var input = new FileStream(NativePath(Path.Combine(root, entry.Relative)), FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(NativePath(target), FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    input.CopyTo(output); output.Flush(true);
                }
                File.SetLastWriteTimeUtc(NativePath(target), new DateTime(entry.Written, DateTimeKind.Utc));
            }
        }
        private static void VerifyProfile(string root, List<ProfileEntry> before) {
            var after = CaptureProfile(root);
            if (before.Count != after.Count || before.Where((item, index) => !string.Equals(item.Relative, after[index].Relative, StringComparison.OrdinalIgnoreCase) || item.Directory != after[index].Directory || item.Length != after[index].Length || item.Written != after[index].Written).Any())
                throw new IOException(L.T("Профиль изменился во время создания бекапа. Повторите действие."));
        }

        private static void Restore(Pending item) {
            var path = item.Update.Original.Path;
            if (!FileSnapshot.Equal(item.Update.Contents, FileSnapshot.Read(path)))
                throw new IOException(L.T("Файл изменился после записи."));
            if (item.Update.Original.Bytes == null) File.Delete(NativePath(path));
            else {
                if (item.Backup == null) WriteNew(item.Stage, item.Update.Original.Bytes);
                else File.Copy(NativePath(item.Backup), NativePath(item.Stage));
                if (item.Update.Contents == null) File.Move(NativePath(item.Stage), NativePath(path));
                else File.Replace(NativePath(item.Stage), NativePath(path), null);
            }
        }

        public static void EnsureDirectory(string path) {
            var attributes = File.GetAttributes(NativePath(path));
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(L.T("Ожидалась обычная папка: ") + path);
        }

        public static string NativePath(string path) {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        private static void WriteNew(string path, byte[] contents) {
            using (var file = new FileStream(NativePath(path), FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                file.Write(contents, 0, contents.Length);
                file.Flush(true);
            }
        }
    }
}
