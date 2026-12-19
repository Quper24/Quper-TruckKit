using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QuperDesk {
    internal static class TruckKitUpdater {
        private const string AssetName = "Quper.TruckKit.exe";
        private const string WorkerName = "updater.exe";
        private const int MaxSize = 32 * 1024 * 1024;
        private const uint FailCriticalErrors = 1, NoCrashDialog = 2, NoOpenFileErrorBox = 0x8000;
        [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
        private static string Executable { get { return Assembly.GetExecutingAssembly().Location; } }
        private static string Job(string root, Guid id) { return Path.Combine(root, ".truckkit-update-" + id.ToString("N")); }
        private static string Signal(Guid id, string name) { return @"Local\QuperTruckKit-" + id.ToString("N") + "-" + name; }
        private static EventWaitHandle CreateSignal(Guid id, string name) {
            return new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id, name));
        }

        internal static Version InstalledVersion {
            get { return new Version(Assembly.GetExecutingAssembly().GetName().Version.ToString(3)); }
        }

        internal static bool HasPackage(GitHubRelease release) {
            return Asset(release, AssetName, MaxSize) != null &&
                Asset(release, "SHA256SUMS-" + GitHubReleases.VersionOf(release.tag_name) + ".txt", 128 * 1024) != null;
        }

        private static ReleaseAsset Asset(GitHubRelease release, string name, int limit) {
            Version version = release == null ? null : GitHubReleases.VersionOf(release.tag_name);
            if (version == null || version.Build < 0 || version.Revision >= 0 || release.draft || release.prerelease ||
                !(release.tag_name == "v" + version || release.tag_name == version.ToString()) || release.assets == null) return null;
            var matches = release.assets.Where(a => a != null && a.name == name).ToArray();
            var url = "https://github.com/" + GitHubReleases.TruckKit + "/releases/download/" + release.tag_name + "/" + name;
            return matches.Length == 1 && matches[0].browser_download_url == url && matches[0].size > 0 && matches[0].size <= limit
                ? matches[0] : null;
        }

        private static byte[] DownloadAsset(ReleaseAsset asset, int limit) {
            var bytes = GitHubReleases.Download(asset.browser_download_url, limit);
            if (bytes.LongLength != asset.size) throw new IOException(L.T("Размер загруженного файла не совпадает."));
            return bytes;
        }

        internal static void Prepare(GitHubRelease release) {
            if (!HasPackage(release) || GitHubReleases.VersionOf(release.tag_name) <= InstalledVersion)
                throw new IOException(L.T("Релиз не содержит подходящего обновления TruckKit."));
            var version = GitHubReleases.VersionOf(release.tag_name);
            var sums = DownloadAsset(Asset(release, "SHA256SUMS-" + version + ".txt", 128 * 1024), 128 * 1024);
            var bytes = DownloadAsset(Asset(release, AssetName, MaxSize), MaxSize);
            GitHubReleases.VerifyHash(bytes, Encoding.UTF8.GetString(sums).TrimStart('\uFEFF'), AssetName);

            var root = Path.GetDirectoryName(Executable);
            var id = Guid.NewGuid();
            var job = Job(root, id);
            var stage = Path.Combine(job, "next.exe");
            var worker = Path.Combine(job, WorkerName);
            Directory.CreateDirectory(job);
            try {
                File.WriteAllBytes(stage, bytes);
                var info = FileVersionInfo.GetVersionInfo(stage);
                if (info.ProductName != "Quper TruckKit" ||
                    AssemblyName.GetAssemblyName(stage).Version != new Version(version + ".0"))
                    throw new IOException(L.T("Релиз не содержит подходящего обновления TruckKit."));
                File.Copy(Executable, worker);
                using (var ready = CreateSignal(id, "worker"))
                using (var go = CreateSignal(id, "commit"))
                using (var current = Process.GetCurrentProcess())
                using (var helper = Start(worker, "--apply-update " + id.ToString("N") + " " + current.Id + " " + GitHubReleases.Hash(bytes), root)) {
                    if (!WaitForSignal(helper, ready, TimeSpan.FromSeconds(15)))
                        throw new IOException(L.T("Не удалось запустить установщик обновления."));
                    go.Set();
                }
            } catch {
                Cleanup(job);
                throw;
            }
        }

        private static Process Start(string path, string arguments, string root) {
            return Process.Start(new ProcessStartInfo(path, arguments) { WorkingDirectory = root, UseShellExecute = false });
        }

        private static bool WaitForSignal(Process process, EventWaitHandle signal, TimeSpan timeout) {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < timeout && !process.HasExited)
                if (signal.WaitOne(100)) return !process.HasExited;
            return false;
        }

        internal static bool RunWorker(string[] args) {
            if (args.Length == 0 || args[0] != "--apply-update") return false;
            Guid id;
            int parentId;
            if (args.Length != 4 || !Guid.TryParseExact(args[1], "N", out id) ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out parentId)) return true;

            var job = Path.GetDirectoryName(Executable);
            var root = Path.GetDirectoryName(job);
            if (root == null || !string.Equals(Executable, Path.Combine(Job(root, id), WorkerName), StringComparison.OrdinalIgnoreCase)) return true;
            // Let the worker handle launch failures even when Windows would normally open a modal error dialog.
            SetErrorMode(FailCriticalErrors | NoCrashDialog | NoOpenFileErrorBox);
            var stage = Path.Combine(job, "next.exe");
            var backup = Path.Combine(job, "previous.exe");
            string target = null;
            var parentClosed = false;
            try {
                using (var ready = EventWaitHandle.OpenExisting(Signal(id, "worker")))
                using (var go = EventWaitHandle.OpenExisting(Signal(id, "commit")))
                using (var parent = Process.GetProcessById(parentId))
                using (var updateLock = new FileStream(Path.Combine(root, ".truckkit-update.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose)) {
                    target = parent.MainModule.FileName;
                    if (!string.Equals(Path.GetDirectoryName(target), root, StringComparison.OrdinalIgnoreCase) ||
                        GitHubReleases.Hash(File.ReadAllBytes(target)) != GitHubReleases.Hash(File.ReadAllBytes(Executable))) return true;
                    ready.Set();
                    if (!go.WaitOne(20000) || !parent.WaitForExit(30000)) return true;
                    parentClosed = true;
                    using (var boot = CreateSignal(id, "boot"))
                    using (var worker = Process.GetCurrentProcess()) {
                        ReplaceAndLaunch(target, stage, backup, args[3], () => {
                            using (var next = Start(target, "--finish-update " + id.ToString("N") + " " + worker.Id, root)) {
                                if (WaitForSignal(next, boot, TimeSpan.FromSeconds(45)) && !next.WaitForExit(1000)) return;
                                if (!next.HasExited) { next.Kill(); next.WaitForExit(); }
                                throw new IOException(L.T("Новая версия TruckKit не запустилась."));
                            }
                        });
                    }
                    Delete(backup);
                }
            } catch (Exception error) {
                var message = L.T("Не удалось установить обновление TruckKit.") + "\n" + error.Message;
                if (parentClosed && !File.Exists(backup)) {
                    message += "\n" + L.T("Предыдущий EXE сохранён.");
                    try {
                        using (var worker = Process.GetCurrentProcess())
                        using (Start(target, "--finish-update " + id.ToString("N") + " " + worker.Id, root)) { }
                    } catch (Exception restart) { message += "\n" + restart.Message; }
                } else if (File.Exists(backup)) message += "\n" + L.T("Предыдущий EXE: ") + backup;
                if (parentClosed) System.Windows.MessageBox.Show(message, "Quper TruckKit");
            } finally { Delete(stage); }
            return true;
        }

        internal static void ReplaceAndLaunch(string target, string stage, string backup, string expectedHash, Action launch) {
            if (!string.Equals(GitHubReleases.Hash(File.ReadAllBytes(stage)), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Контрольная сумма файла не совпадает. Установка отменена."));
            try {
                File.Replace(stage, target, backup, false);
                launch();
            } catch {
                if (File.Exists(backup)) {
                    if (File.Exists(target)) File.Replace(backup, target, null, false);
                    else File.Move(backup, target);
                }
                throw;
            }
        }

        internal static void SignalStarted(string[] args) {
            Guid id;
            int workerId;
            if (args.Length != 3 || args[0] != "--finish-update" || !Guid.TryParseExact(args[1], "N", out id) ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out workerId)) return;
            try { using (var boot = EventWaitHandle.OpenExisting(Signal(id, "boot"))) boot.Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
            var job = Job(Path.GetDirectoryName(Executable), id);
            Task.Run(() => {
                try { using (var worker = Process.GetProcessById(workerId)) if (!worker.WaitForExit(120000)) return; }
                catch (ArgumentException) { }
                Cleanup(job);
            });
        }

        private static void Cleanup(string job) {
            Delete(Path.Combine(job, "next.exe"));
            Delete(Path.Combine(job, WorkerName));
            try { Directory.Delete(job); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static void Delete(string path) {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
