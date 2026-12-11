using System;
using System.IO;
using System.Linq;

namespace QuperDesk {
    internal static class GameInstallFinderSmoke {
        private static void Check(bool value, string label) { if (!value) throw new Exception(label); }
        private static string Quote(string value) { return "\"" + value.Replace("\\", "\\\\") + "\""; }
        private static string Create(string library, string folder, string exe) {
            var bin = Path.Combine(library, "steamapps", "common", folder, "bin", "win_x64"); Directory.CreateDirectory(bin);
            var path = Path.Combine(bin, exe + ".exe"); File.WriteAllText(path, "fixture, not executed"); return path;
        }
        internal static void Run() {
            var root = Path.Combine(Path.GetTempPath(), "quper-steam-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try {
                var steam = Path.Combine(root, "Steam"); var library = Path.Combine(root, "Games on another drive");
                Directory.CreateDirectory(Path.Combine(steam, "steamapps")); Directory.CreateDirectory(Path.Combine(library, "steamapps"));
                File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" { \"0\" { \"path\" " + Quote(steam) + " } \"1\" { \"path\" " + Quote(library) + " \"apps\" { \"227300\" \"1234\" } } }");
                var expected = Create(library, "Custom ETS folder", "eurotrucks2");
                File.WriteAllText(Path.Combine(library, "steamapps", "appmanifest_227300.acf"), "\"AppState\" { \"appid\" \"227300\" \"installdir\" \"Custom ETS folder\" }");
                var ets = Game.Create(false); var ats = Game.Create(true);
                Check(GameInstallFinder.Find(ets, new[] { steam }).Single() == expected, "Modern Steam library or custom manifest folder not found");
                Check(GameInstallFinder.Find(ats, new[] { steam }).Count == 0, "ETS2 path returned for ATS");
                var atsExe = Create(library, "American Truck Simulator", "amtrucks");
                Check(GameInstallFinder.Find(ats, new[] { steam }).Single() == atsExe, "ATS standard folder not found");
                File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), "\"LibraryFolders\" { \"1\" " + Quote(library) + " }");
                Check(GameInstallFinder.Find(ets, new[] { steam, steam }).Single() == expected, "Legacy library or deduplication failed");
                var second = Create(steam, "Euro Truck Simulator 2", "eurotrucks2");
                Check(GameInstallFinder.Find(ets, new[] { steam }).Count == 2, "Multiple game copies collapsed");
                File.Delete(second); File.Delete(expected);
                Check(GameInstallFinder.Find(ets, new[] { steam }).Count == 0, "Stale Steam manifest treated as installed game");
            } finally { Directory.Delete(root, true); }
            Console.WriteLine("Game discovery: modern/legacy Steam libraries, custom paths, game identity, duplicate and missing installations verified");
        }
    }
}
