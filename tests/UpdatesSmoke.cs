using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace QuperDesk {
    internal static class UpdatesSmoke {
        private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        internal static void Run() {
            var bytes = Encoding.UTF8.GetBytes("verified fixture");
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            GitHubReleases.VerifyHash(bytes, hash + " *CargoControl.dll\r\n", "CargoControl.dll");
            bool rejected = false;
            try { GitHubReleases.VerifyHash(Encoding.UTF8.GetBytes("corrupted"), hash + "  CargoControl.dll", "CargoControl.dll"); }
            catch (IOException) { rejected = true; }
            Check(rejected, "Corrupted download accepted");
            rejected = false;
            try { GitHubReleases.VerifyHash(bytes, hash + "  Other.dll", "CargoControl.dll"); }
            catch (IOException) { rejected = true; }
            Check(rejected, "Wrong checksum filename accepted");
            Check(GitHubReleases.VersionOf("v0.4.0") > new Version(0, 3, 1), "Release comparison");
            Check(GitHubReleases.VersionOf("v0.4.0-beta") == null, "Invalid release version accepted");
            CheckTruckKitPackage();
            var root = Path.Combine(Path.GetTempPath(), "quper-config-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                CheckTruckKitSwap(root);
                var game = Game.Create(false, root);
                game.ProcessName = "quper-config-fixture";
                var file = Path.Combine(root, "config.cfg");
                var original = Sii.Utf8.GetBytes("\uFEFFuset r_buffer_page_size \"100\"\r\nuset g_max_convoy_size \"8\"\r\nuset g_convoy_allow_load \"1\"\r\nuset unrelated \"keep\"\r\n");
                File.WriteAllBytes(file, original);
                var backup = GameConfig.Apply(game, new Dictionary<string, string> { { "r_buffer_page_size", "80" } });
                Check(File.ReadAllBytes(Path.Combine(backup, "config.cfg")).SequenceEqual(original), "Config backup differs");
                var values = GameConfig.Values(GameConfig.Read(game));
                Check(values["r_buffer_page_size"] == "80" && values["unrelated"] == "keep", "Buffer or unrelated setting changed incorrectly");
                GameConfig.Apply(game, new Dictionary<string, string> { { "g_max_convoy_size", "128" } });
                values = GameConfig.Values(GameConfig.Read(game));
                Check(values["g_max_convoy_size"] == "128" && values["g_convoy_allow_load"] == "1", "Convoy buttons are not independent");
                Check(GameConfig.Apply(game, new Dictionary<string, string> { { "g_max_convoy_size", "128" } }) == null, "Unchanged config rewritten");
            } finally { Directory.Delete(root, true); }
            Console.WriteLine("Updates: release assets, checksum rejection, EXE swap and rollback, config backup and independent convoy settings verified");
        }

        private static void CheckTruckKitPackage() {
            const string prefix = "https://github.com/" + GitHubReleases.TruckKit + "/releases/download/v1.0.4/";
            var exe = new ReleaseAsset { name = "Quper.TruckKit.exe", size = 100, browser_download_url = prefix + "Quper.TruckKit.exe" };
            var sums = new ReleaseAsset { name = "SHA256SUMS-1.0.4.txt", size = 80, browser_download_url = prefix + "SHA256SUMS-1.0.4.txt" };
            var release = new GitHubRelease { tag_name = "v1.0.4", assets = new[] { exe, sums } };
            Check(TruckKitUpdater.HasPackage(release), "Valid TruckKit release not offered");
            release.assets = new[] { exe };
            Check(!TruckKitUpdater.HasPackage(release), "TruckKit update offered without a checksum");
            release.assets = new[] { exe, sums };
            sums.browser_download_url = "https://example.com/SHA256SUMS-1.0.4.txt";
            Check(!TruckKitUpdater.HasPackage(release), "Unofficial checksum URL accepted");
        }

        private static void CheckTruckKitSwap(string root) {
            var target = Path.Combine(root, "Quper TruckKit.exe");
            var stage = Path.Combine(root, "next.exe");
            var backup = Path.Combine(root, "previous.exe");
            var bytes = Encoding.UTF8.GetBytes("next version");
            var hash = GitHubReleases.Hash(bytes);
            File.WriteAllText(target, "previous version");
            File.WriteAllBytes(stage, bytes);
            bool launchCalled = false;
            bool rejected = false;
            try { TruckKitUpdater.ReplaceAndLaunch(target, stage, backup, new string('0', 64), () => launchCalled = true); }
            catch (IOException) { rejected = true; }
            Check(rejected && !launchCalled && !File.Exists(backup) && File.ReadAllText(target) == "previous version", "Invalid update modified the EXE");
            rejected = false;
            try { TruckKitUpdater.ReplaceAndLaunch(target, stage, backup, hash, () => { throw new IOException("Startup failure"); }); }
            catch (IOException) { rejected = true; }
            Check(rejected && File.ReadAllText(target) == "previous version" && !File.Exists(backup), "Startup failure did not restore old EXE");
            File.WriteAllBytes(stage, bytes);
            TruckKitUpdater.ReplaceAndLaunch(target, stage, backup, hash, () => launchCalled = true);
            Check(launchCalled && File.ReadAllBytes(target).SequenceEqual(bytes) && File.ReadAllText(backup) == "previous version", "Successful update did not install and back up EXE");
        }
    }
}
