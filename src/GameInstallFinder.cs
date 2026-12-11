using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace QuperDesk {
    internal static class GameInstallFinder {
        private static string ReadRegistry(RegistryHive hive, RegistryView view, string key, string value) {
            try { using (var root = RegistryKey.OpenBaseKey(hive, view)) using (var node = root.OpenSubKey(key)) return node == null ? null : node.GetValue(value) as string; }
            catch (SecurityException) { return null; } catch (UnauthorizedAccessException) { return null; } catch (IOException) { return null; }
        }
        private static string ReadText(string path) {
            try { return new FileInfo(path).Length <= 1024 * 1024 ? File.ReadAllText(path) : ""; }
            catch (IOException) { return ""; } catch (UnauthorizedAccessException) { return ""; }
        }
        internal static IEnumerable<KeyValuePair<string, string>> Pairs(string text) {
            foreach (Match m in Regex.Matches(text, "\"((?:\\\\.|[^\"\\\\])*)\"\\s*\"((?:\\\\.|[^\"\\\\])*)\""))
                yield return new KeyValuePair<string, string>(m.Groups[1].Value, m.Groups[2].Value.Replace("\\\\", "\\").Replace("\\\"", "\""));
        }
        internal static List<string> Find(Game game, IEnumerable<string> steamRoots, IEnumerable<string> directFolders = null) {
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in steamRoots.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase)) {
                libraries.Add(root);
                foreach (var pair in Pairs(ReadText(Path.Combine(root, "steamapps", "libraryfolders.vdf")))) {
                    int number;
                    if ((pair.Key == "path" || int.TryParse(pair.Key, out number)) && Path.IsPathRooted(pair.Value) && !pair.Value.StartsWith("\\\\")) libraries.Add(pair.Value);
                }
            }
            var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = folder => {
                if (string.IsNullOrEmpty(folder)) return;
                try {
                    var exe = Path.GetFullPath(Path.Combine(folder, "bin", "win_x64", game.ProcessName + ".exe"));
                    if (File.Exists(exe)) { GraphicsAddons.Bin(game, exe); results.Add(exe); }
                } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ArgumentException) { } catch (NotSupportedException) { }
            };
            foreach (var folder in directFolders ?? new string[0]) add(folder);
            var appId = game.Code == "ets2" ? "227300" : "270880";
            foreach (var library in libraries) {
                var name = Pairs(ReadText(Path.Combine(library, "steamapps", "appmanifest_" + appId + ".acf")))
                    .Where(p => p.Key == "installdir").Select(p => p.Value).FirstOrDefault();
                if (!string.IsNullOrEmpty(name) && !name.Contains("\\") && !name.Contains("/") && !name.Contains(":") && name != "." && name != "..")
                    add(Path.Combine(library, "steamapps", "common", name));
                add(Path.Combine(library, "steamapps", "common", game.Title));
            }
            return results.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        internal static List<string> Find(Game game) {
            var roots = new List<string>(); var direct = new List<string>();
            var id = game.Code == "ets2" ? "227300" : "270880";
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 }) {
                roots.Add(ReadRegistry(RegistryHive.CurrentUser, view, @"Software\Valve\Steam", "SteamPath"));
                roots.Add(ReadRegistry(RegistryHive.LocalMachine, view, @"Software\Valve\Steam", "InstallPath"));
                direct.Add(ReadRegistry(RegistryHive.LocalMachine, view, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Steam App " + id, "InstallLocation"));
            }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)) {
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "SteamLibrary"));
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "Steam"));
            }
            return Find(game, roots, direct);
        }
    }
}
