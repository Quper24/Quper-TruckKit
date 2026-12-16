using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace QuperDesk {
    internal static class DomainMigrationSmoke {
        private static void Check(bool value, string label) { if (!value) throw new Exception(label); }
        internal static void Run() {
            var root = Path.Combine(Path.GetTempPath(), "quper-domain-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try {
                var source = Environment.GetEnvironmentVariable("QUPER_DOMAIN_CATALOG");
                if (string.IsNullOrEmpty(source)) return;
                var json = File.ReadAllText(source);
                var cache = Path.Combine(root, "cache");
                var catalog = AddonCatalog.Refresh(cache, (url, stream, limit) => { var bytes = Encoding.UTF8.GetBytes(json); stream.Write(bytes, 0, bytes.Length); });
                foreach (var package in catalog.packages) {
                    Check(new Uri(package.url).Host == "qupersimulator.com", "Migration catalog contains old archive host");
                    AddonCatalog.VerifyArchive(AddonCatalog.Download(package, cache), package);
                }
                Action<string, Stream, long> offline = (url, stream, limit) => { throw new WebException("Offline test"); };
                bool failed = false;
                try { AddonCatalog.Refresh(cache, offline); } catch (WebException) { failed = true; }
                Check(failed && AddonCatalog.Cached(cache) != null, "Offline refresh destroyed saved catalog");
                var saved = AddonCatalog.Cached(cache);
                foreach (var ats in new[] { false, true }) {
                    var game = Game.Create(ats, Path.Combine(root, ats ? "ats-docs" : "ets-docs")); game.ProcessName = "quper-domain-fixture";
                    var bin = Path.Combine(root, game.Code, "bin", "win_x64"); Directory.CreateDirectory(bin);
                    var exe = Path.Combine(bin, game.ExecutableName); File.WriteAllText(exe, "test fixture, never executed");
                    File.WriteAllText(Path.Combine(bin, "dxgi.dll"), "previous plugin");
                    foreach (var package in saved.packages) {
                        var archive = AddonCatalog.Download(package, cache, offline);
                        var backup = GraphicsAddons.Install(game, exe, package.id, archive, true, package.version, package.sha256);
                        Check(backup != null && AddonCatalog.Matches(bin, package), "Offline install failed: " + package.id);
                        Check(GraphicsAddons.Install(game, exe, package.id, archive, true, package.version, package.sha256) == null, "Identical update rewrote files");
                        Check(GraphicsAddons.Install(game, exe, package.id, archive, true, package.version + "-metadata-update", package.sha256) != null, "Update failed");
                    }
                    foreach (var id in new[] { "nvngx_dlss", "reshade", "snowymoon" }) GraphicsAddons.Remove(game, exe, id);
                    Check(File.ReadAllText(Path.Combine(bin, "dxgi.dll")) == "previous plugin", "Restore failed after update");
                }
                var first = saved.packages.First(); var cached = AddonCatalog.Download(first, cache, offline);
                File.WriteAllText(cached, "corrupt cache");
                failed = false; try { AddonCatalog.Download(first, cache, offline); } catch (WebException) { failed = true; }
                Check(failed && !File.Exists(cached), "Corrupt offline cache accepted");
                Console.WriteLine("Domain migration: real .com ZIP hashes, ETS2/ATS install/update/restore, offline saved catalog and verified ZIP cache passed");
            } finally { Directory.Delete(root, true); }
        }
    }
}
