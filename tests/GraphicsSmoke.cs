using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace QuperDesk {
    internal static class GraphicsSmoke {
        private static void Check(bool value, string label) { if (!value) throw new Exception(label); }
        private static string Zip(string folder, string name, IDictionary<string, string> files) {
            var path = Path.Combine(folder, name + ".zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (var pair in files) using (var writer = new StreamWriter(zip.CreateEntry(pair.Key).Open())) writer.Write(pair.Value);
            return path;
        }
        internal static void Run() {
            Check(GpuSupport.IsRtx("NVIDIA GeForce RTX 3060", "PCI\\VEN_10DE&DEV_2504"), "RTX not detected");
            Check(GpuSupport.IsRtx("NVIDIA RTX A4000", "PCI\\VEN_10DE&DEV_24B0"), "Professional RTX not detected");
            Check(!GpuSupport.IsRtx("NVIDIA GeForce GTX 1080", "PCI\\VEN_10DE"), "GTX accepted for DLSS");
            Check(!GpuSupport.IsRtx("AMD Radeon RX 7900", "PCI\\VEN_1002"), "AMD accepted for DLSS");
            var root = Path.Combine(Path.GetTempPath(), "quper-addons-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                var game = Game.Create(false, Path.Combine(root, "documents"));
                game.ProcessName = "quper-graphics-fixture";
                var bin = Path.Combine(root, "game", "bin", "win_x64"); Directory.CreateDirectory(bin);
                var exe = Path.Combine(bin, "eurotrucks2.exe"); File.WriteAllText(exe, "test fixture, never executed");
                File.WriteAllText(Path.Combine(bin, "dxgi.dll"), "original graphics plugin");
                var snow = Zip(root, "snow", new Dictionary<string, string> { { "dxgi.dll", "snow-v1" }, { "dinput8.dll", "loader" } });
                var reshade = Zip(root, "reshade", new Dictionary<string, string> { { "reshade/dxgi.dll", "reshade" }, { "reshade/ReShade.ini", "default" }, { "reshade/reshade-shaders/Shaders/test.fx", "shader" }, { "reshade/ReShade.log", "exclude" } });
                var dlss = Zip(root, "dlss", new Dictionary<string, string> { { "nvngx_dlss.dll", "dlss" } });
                bool rejected = false;
                try { GraphicsAddons.Install(game, exe, "nvngx_dlss", dlss, false); } catch (IOException) { rejected = true; }
                Check(rejected && !File.Exists(Path.Combine(bin, "nvngx_dlss.dll")), "DLSS hardware gate failed");
                rejected = false;
                try { GraphicsAddons.Install(game, exe, "reshade", reshade, false); } catch (IOException) { rejected = true; }
                Check(rejected, "ReShade installed without Snowymoon");
                var backup = GraphicsAddons.Install(game, exe, "snowymoon", snow, false);
                Check(File.ReadAllText(Path.Combine(backup, "dxgi.dll")) == "original graphics plugin", "Snowymoon backup wrong");
                Check(GraphicsAddons.HasSnowymoon(bin), "Installed Snowymoon not recognized");
                Check(GraphicsAddons.Install(game, exe, "snowymoon", snow, false) == null, "Identical package rewritten");
                Directory.CreateDirectory(Path.Combine(bin, "reshade"));
                File.WriteAllText(Path.Combine(bin, "reshade", "ReShade.ini"), "personal settings");
                GraphicsAddons.Install(game, exe, "reshade", reshade, false);
                Check(File.ReadAllText(Path.Combine(bin, "dxgi.dll")).Contains("snow-v1"), "ReShade overwrote Snowymoon");
                Check(File.ReadAllText(Path.Combine(bin, "reshade", "ReShade.ini")) == "personal settings", "Personal INI overwritten");
                Check(!File.Exists(Path.Combine(bin, "reshade", "ReShade.log")), "Log copied");
                var shader = Path.Combine(bin, "reshade", "reshade-shaders", "Shaders", "test.fx");
                var shaderBytes = File.ReadAllBytes(shader);
                File.WriteAllText(shader, "user-edited shader");
                rejected = false;
                try { GraphicsAddons.Remove(game, exe, "reshade"); } catch (IOException) { rejected = true; }
                Check(rejected && File.ReadAllText(shader) == "user-edited shader", "Modified add-on deleted");
                File.WriteAllBytes(shader, shaderBytes);
                GraphicsAddons.Install(game, exe, "nvngx_dlss", dlss, true);
                rejected = false;
                try { GraphicsAddons.Remove(game, exe, "snowymoon"); } catch (IOException) { rejected = true; }
                Check(rejected, "Snowymoon dependency removal accepted");
                GraphicsAddons.Remove(game, exe, "nvngx_dlss");
                GraphicsAddons.Remove(game, exe, "reshade");
                Check(!File.Exists(shader) && File.ReadAllText(Path.Combine(bin, "reshade", "ReShade.ini")) == "personal settings", "ReShade removal wrong");
                var snow2 = Zip(root, "snow2", new Dictionary<string, string> { { "dxgi.dll", "snow-v2" } });
                GraphicsAddons.Install(game, exe, "snowymoon", snow2, false, "test-2", "archive-id");
                Check(GraphicsAddons.State(bin, "snowymoon").Version == "test-2" && GraphicsAddons.State(bin, "snowymoon").ArchiveHash == "archive-id", "Installed version metadata lost");
                GraphicsAddons.Remove(game, exe, "snowymoon");
                Check(File.ReadAllText(Path.Combine(bin, "dxgi.dll")) == "original graphics plugin" && !File.Exists(Path.Combine(bin, "dinput8.dll")), "Original not restored after updating twice");
                var unsafeZip = Zip(root, "unsafe", new Dictionary<string, string> { { "../dxgi.dll", "bad" } });
                rejected = false;
                try { GraphicsAddons.ReadZip("snowymoon", unsafeZip); } catch (IOException) { rejected = true; }
                Check(rejected, "ZIP path traversal accepted");
                Directory.CreateDirectory(Path.Combine(bin, "plugins"));
                var cargo = Path.Combine(bin, "plugins", "CargoControl.dll");
                File.WriteAllText(cargo, "previous cargo");
                File.WriteAllText(Path.Combine(bin, "plugins", "CargoControl.ini"), "user config");
                GraphicsAddons.InstallFiles(game, exe, "cargo", new Dictionary<string, byte[]> { { "plugins/CargoControl.dll", Encoding.UTF8.GetBytes("new cargo") } });
                GraphicsAddons.Remove(game, exe, "cargo");
                Check(File.ReadAllText(cargo) == "previous cargo" && File.ReadAllText(Path.Combine(bin, "plugins", "CargoControl.ini")) == "user config", "Cargo restore or INI preservation failed");
                Rollback(root);
                var sources = Environment.GetEnvironmentVariable("QUPER_GRAPHICS_ARCHIVES");
                if (!string.IsNullOrEmpty(sources)) {
                    foreach (var id in new[] { "snowymoon", "reshade", "nvngx_dlss" }) {
                        GraphicsAddons.Install(game, exe, id, Path.Combine(sources, id + ".zip"), true);
                        Console.WriteLine("Real archive installed in sandbox: " + id);
                    }
                    Check(GraphicsAddons.HasSnowymoon(bin), "Real Snowymoon package not recognized");
                    foreach (var id in new[] { "nvngx_dlss", "reshade", "snowymoon" }) GraphicsAddons.Remove(game, exe, id);
                    Check(File.ReadAllText(Path.Combine(bin, "dxgi.dll")) == "original graphics plugin", "Real package restore wrong");
                }
            } finally { Directory.Delete(root, true); }
            Console.WriteLine("Graphics: RTX gate, nested paths, backups, update/remove, personal settings, dependencies, ZIP traversal and rollback verified");
        }
        private static void Rollback(string root) {
            var folder = Path.Combine(root, "rollback"); Directory.CreateDirectory(folder);
            var a = Path.Combine(folder, "a.txt"); var b = Path.Combine(folder, "b.txt");
            File.WriteAllText(a, "original a"); File.WriteAllText(b, "original b");
            var updates = new[] { new FileUpdate(new FileSnapshot(a), null), new FileUpdate(new FileSnapshot(b), Encoding.UTF8.GetBytes("replacement")) };
            bool failed = false;
            using (var locked = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                try { FileTransaction.CommitTree(folder, updates, () => { }); } catch (IOException) { failed = true; }
            }
            Check(failed && File.ReadAllText(a) == "original a" && File.ReadAllText(b) == "original b", "Failed removal was not rolled back");
        }
    }
}
