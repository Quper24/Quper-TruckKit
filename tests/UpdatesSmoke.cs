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
            var root = Path.Combine(Path.GetTempPath(), "quper-config-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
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
            Console.WriteLine("Updates: versions, checksum rejection, config backup and independent convoy settings verified");
        }
    }
}
