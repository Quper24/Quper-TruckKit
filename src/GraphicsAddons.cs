using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace QuperDesk {
    internal sealed class GpuSupport {
        public string[] Names = new string[0];
        public bool Rtx;
        internal static bool IsRtx(string name, string device) {
            return (name ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 &&
                Regex.IsMatch(name, @"\bRTX\b", RegexOptions.IgnoreCase) &&
                (string.IsNullOrEmpty(device) || device.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0);
        }
        internal static GpuSupport Detect() {
            var result = new GpuSupport();
            try {
                var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(5), ReturnImmediately = false };
                using (var query = new ManagementObjectSearcher("root\\CIMV2", "SELECT Name, PNPDeviceID FROM Win32_VideoController", options))
                using (var cards = query.Get()) {
                    var names = new List<string>();
                    foreach (ManagementObject card in cards) using (card) {
                        var name = Convert.ToString(card["Name"]); names.Add(name);
                        result.Rtx |= IsRtx(name, Convert.ToString(card["PNPDeviceID"]));
                    }
                    result.Names = names.ToArray();
                }
            } catch (ManagementException) { } catch (UnauthorizedAccessException) { } catch (System.Runtime.InteropServices.COMException) { }
            return result;
        }
    }
    internal sealed class AddonFile {
        public string Path { get; set; }
        public string Hash { get; set; }
        public bool HadOriginal { get; set; }
    }
    internal sealed class AddonState {
        public string Id { get; set; }
        public string Version { get; set; }
        public string ArchiveHash { get; set; }
        public List<AddonFile> Files { get; set; }
    }
    internal static class GraphicsAddons {
        internal static string Hash(byte[] bytes) {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }
        internal static string Bin(Game game, string executable) {
            var full = System.IO.Path.GetFullPath(executable);
            var bin = System.IO.Path.GetDirectoryName(full);
            if (!File.Exists(full) || !string.Equals(System.IO.Path.GetFileName(full), game.ExecutableName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(System.IO.Path.GetFileName(bin), "win_x64", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(bin)), "bin", StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Выберите EXE выбранной игры в папке bin\\win_x64."));
            FileTransaction.EnsureDirectory(bin);
            return bin;
        }
        private static void Id(string id) {
            if (id != "snowymoon" && id != "reshade" && id != "nvngx_dlss" && id != "cargo") throw new ArgumentException("id");
        }
        internal static string SafePath(string root, string relative) {
            if (string.IsNullOrEmpty(relative) || relative.Contains(":") || relative.Contains("\\") || relative.StartsWith("/") ||
                relative.Split('/').Any(p => p == "." || p == ".." || p.Length == 0 || p.EndsWith(".") || p.EndsWith(" ") ||
                    p.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || Regex.IsMatch(p, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase)))
                throw new IOException(L.T("Недопустимый путь в архиве дополнения."));
            var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative.Replace('/', '\\')));
            if (!path.StartsWith(System.IO.Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Недопустимый путь в архиве дополнения."));
            for (var dir = System.IO.Path.GetDirectoryName(path); dir != null; dir = System.IO.Path.GetDirectoryName(dir)) {
                if (Directory.Exists(dir)) FileTransaction.EnsureDirectory(dir);
                if (string.Equals(dir, root, StringComparison.OrdinalIgnoreCase)) break;
            }
            return path;
        }
        internal static Dictionary<string, byte[]> ReadZip(string id, string archive) {
            Id(id);
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            using (var zip = ZipFile.OpenRead(archive)) {
                if (zip.Entries.Count > 5000) throw new IOException(L.T("Архив дополнения слишком большой."));
                foreach (var entry in zip.Entries) {
                    var name = entry.FullName;
                    SafePath(System.IO.Path.GetTempPath().TrimEnd('\\'), name.TrimEnd('/'));
                    if (name.EndsWith("/")) continue;
                    if (id == "reshade") {
                        if (!name.StartsWith("reshade/", StringComparison.OrdinalIgnoreCase)) throw new IOException(L.T("В архиве ReShade ожидается папка reshade."));
                        if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                        var ext = System.IO.Path.GetExtension(name);
                        if (new[] { ".exe", ".bat", ".cmd", ".ps1", ".msi", ".com", ".scr" }.Contains(ext, StringComparer.OrdinalIgnoreCase))
                            throw new IOException(L.T("Неожиданный файл в архиве дополнения."));
                        if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) && !name.Equals("reshade/dxgi.dll", StringComparison.OrdinalIgnoreCase))
                            throw new IOException(L.T("Неожиданный файл в архиве дополнения."));
                    } else if (!(id == "snowymoon" && (name == "dxgi.dll" || name == "dinput8.dll") || id == "nvngx_dlss" && name == "nvngx_dlss.dll"))
                        throw new IOException(L.T("Неожиданный файл в архиве дополнения."));
                    total += entry.Length;
                    if (entry.Length > 128 * 1024 * 1024 || total > 512L * 1024 * 1024 || files.ContainsKey(name))
                        throw new IOException(L.T("Архив дополнения слишком большой."));
                    using (var stream = entry.Open()) using (var output = new MemoryStream()) {
                        var buffer = new byte[16384]; int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
                            if (output.Length + read > entry.Length) throw new IOException(L.T("Архив дополнения повреждён."));
                            output.Write(buffer, 0, read);
                        }
                        if (output.Length != entry.Length) throw new IOException(L.T("Архив дополнения повреждён."));
                        files.Add(name, output.ToArray());
                    }
                }
            }
            var required = id == "reshade" ? "reshade/dxgi.dll" : id == "snowymoon" ? "dxgi.dll" : "nvngx_dlss.dll";
            if (!files.ContainsKey(required)) throw new IOException(L.T("В архиве нет основной DLL дополнения."));
            return files;
        }
        private static string StatePath(string root, string id) { Id(id); return SafePath(root, ".quper-addons/" + id + "/state.json"); }
        internal static bool Installed(string root, string id) { return File.Exists(StatePath(root, id)); }
        internal static bool HasSnowymoon(string root) {
            try {
                var dxgi = new FileSnapshot(SafePath(root, "dxgi.dll")).Bytes;
                if (dxgi == null) return false;
                var hash = Hash(dxgi);
                if (Installed(root, "snowymoon")) {
                    var tracked = State(root, "snowymoon").Files.FirstOrDefault(f => f.Path == "dxgi.dll");
                    if (tracked != null && string.Equals(hash, tracked.Hash, StringComparison.OrdinalIgnoreCase)) return true;
                }
                // Recognize the owner's verified package when it was installed manually.
                if (hash != "EACF5AF9C08D51281F3E0C5D86E6D2BBE021A066DC275D964E8C43C1A00A0372") return false;
                var loader = new FileSnapshot(SafePath(root, "dinput8.dll")).Bytes;
                return loader != null && Hash(loader) == "CF13E776228FB62930482C769138237B79E45C803936312C9172259D7DBED5BD";
            } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
        }
        internal static AddonState State(string root, string id) {
            var bytes = new FileSnapshot(StatePath(root, id)).Bytes;
            if (bytes == null) return new AddonState { Id = id, Files = new List<AddonFile>() };
            var state = new JavaScriptSerializer().Deserialize<AddonState>(Sii.Utf8.GetString(bytes));
            if (state == null || state.Id != id || state.Files == null || state.Files.Count > 5000 ||
                state.Files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Files.Count)
                throw new IOException(L.T("Повреждены данные установленного дополнения."));
            foreach (var f in state.Files) {
                SafePath(root, f.Path);
                if (!(id == "reshade" ? f.Path.StartsWith("reshade/", StringComparison.OrdinalIgnoreCase) :
                    id == "snowymoon" ? f.Path == "dxgi.dll" || f.Path == "dinput8.dll" : id == "cargo" ? f.Path == "plugins/CargoControl.dll" : f.Path == "nvngx_dlss.dll"))
                    throw new IOException(L.T("Повреждены данные установленного дополнения."));
            }
            return state;
        }
        internal static string Install(Game game, string executable, string id, string archive, bool allowDlss, string version = null, string archiveHash = null) {
            game.EnsureClosed();
            if (id == "nvngx_dlss" && !allowDlss) throw new IOException(L.T("Для DLSS требуется NVIDIA RTX."));
            var root = Bin(game, executable);
            if ((id == "reshade" || id == "nvngx_dlss") && !HasSnowymoon(root))
                throw new IOException(L.T("Этот комплект ReShade устанавливается в подпапку и требует предварительной установки Snowymoon."));
            var files = ReadZip(id, archive);
            return InstallFiles(game, executable, id, files, version, archiveHash);
        }
        internal static string InstallFiles(Game game, string executable, string id, Dictionary<string, byte[]> files, string version = null, string archiveHash = null) {
            Id(id); game.EnsureClosed();
            var root = Bin(game, executable);
            var stateFile = new FileSnapshot(StatePath(root, id));
            var state = State(root, id);
            state.Version = version;
            state.ArchiveHash = archiveHash;
            var changes = new List<FileUpdate>();
            foreach (var pair in files) {
                var original = new FileSnapshot(SafePath(root, pair.Key));
                var known = state.Files.SingleOrDefault(f => string.Equals(f.Path, pair.Key, StringComparison.OrdinalIgnoreCase));
                // Preserve personal presets and settings, including those created before TruckKit.
                if (pair.Key.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && original.Bytes != null) continue;
                if (known != null && (original.Bytes == null || !string.Equals(Hash(original.Bytes), known.Hash, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException(L.T("Файл дополнения изменён вручную. Сохраните изменения перед обновлением или восстановлением: ") + pair.Key);
                if (known == null) {
                    known = new AddonFile { Path = pair.Key, HadOriginal = original.Bytes != null };
                    state.Files.Add(known);
                    if (known.HadOriginal) changes.Add(new FileUpdate(new FileSnapshot(SafePath(root, ".quper-addons/" + id + "/original/" + pair.Key)), original.Bytes));
                }
                known.Hash = Hash(pair.Value);
                if (!FileSnapshot.Equal(original.Bytes, pair.Value)) changes.Add(new FileUpdate(original, pair.Value));
            }
            var metadata = Sii.Utf8.GetBytes(new JavaScriptSerializer().Serialize(state));
            if (!FileSnapshot.Equal(metadata, stateFile.Bytes)) changes.Add(new FileUpdate(stateFile, metadata));
            if (changes.Count == 0) return null;
            return FileTransaction.CommitTree(root, changes, game.EnsureClosed);
        }
        internal static string Remove(Game game, string executable, string id) {
            game.EnsureClosed(); var root = Bin(game, executable);
            var stateFile = new FileSnapshot(StatePath(root, id));
            if (stateFile.Bytes == null) throw new IOException(L.T("Дополнение не устанавливалось через TruckKit."));
            if (id == "snowymoon" && (Installed(root, "reshade") || Installed(root, "nvngx_dlss")))
                throw new IOException(L.T("Сначала удалите ReShade и DLSS через TruckKit, затем Snowymoon."));
            var state = State(root, id); var changes = new List<FileUpdate>();
            foreach (var file in state.Files) {
                var current = new FileSnapshot(SafePath(root, file.Path));
                if (current.Bytes == null || !string.Equals(Hash(current.Bytes), file.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(L.T("Файл дополнения изменён вручную. Сохраните изменения перед обновлением или восстановлением: ") + file.Path);
                byte[] original = null;
                if (file.HadOriginal) {
                    var baseline = new FileSnapshot(SafePath(root, ".quper-addons/" + id + "/original/" + file.Path));
                    if (baseline.Bytes == null) throw new IOException(L.T("Повреждены данные установленного дополнения."));
                    original = baseline.Bytes;
                    changes.Add(new FileUpdate(baseline, null));
                }
                changes.Add(new FileUpdate(current, original));
            }
            changes.Add(new FileUpdate(stateFile, null));
            return FileTransaction.CommitTree(root, changes, game.EnsureClosed);
        }
    }
}
