using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace QuperDesk {
    internal static class ModScannerSmoke {
        private static void Check(bool value, string label) { if (!value) throw new Exception(label); }
        internal static void Run() {
            var root = Path.Combine(Path.GetTempPath(), "quper-hash-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try {
                var matchFile = Path.Combine(root, "map.scs"); File.WriteAllText(matchFile, "matching mod");
                var original = File.ReadAllBytes(matchFile);
                var expected = GraphicsAddons.Hash(original).ToLowerInvariant();
                File.WriteAllText(Path.Combine(root, "wrong.scs"), "wrong content");
                File.WriteAllText(Path.Combine(root, "alias.scs"), "matching mod");
                File.WriteAllText(Path.Combine(root, "nohash.scs"), "unverified");
                Directory.CreateDirectory(Path.Combine(root, "unpacked"));
                var mods = new[] {
                    new Mod { key = "map", filename = "map.scs", sha256 = expected },
                    new Mod { key = "wrong", filename = "wrong.scs", sha256 = expected },
                    new Mod { key = "missing", sha256 = expected },
                    new Mod { key = "alias", filename = "expected-name.scs", sha256 = expected },
                    new Mod { key = "nohash" },
                    new Mod { key = "unpacked", sha256 = expected }
                };
                var cache = new ModHashCache();
                var before = ModScanner.Inspect(root, mods);
                Check(cache.FilesRead == 0 && before[0].HashStatus == ModHashStatus.NotScanned, "Inspect triggered hashing");
                Check(before[4].HashStatus == ModHashStatus.NoReference && !before[4].IsProblem, "No reference reported as mismatch");
                Check(before[3].Status == ModStatus.FilenameMismatch, "Filename mismatch missed");
                var scan = ModScanner.Scan(root, mods, cache, false, CancellationToken.None);
                Check(scan[0].HashStatus == ModHashStatus.Match, "Matching bytes not recognized");
                Check(scan[1].Status == ModStatus.Found && scan[1].HashStatus == ModHashStatus.Mismatch, "Same-name wrong contents missed");
                Check(scan[2].Status == ModStatus.Missing, "Missing file missed");
                Check(scan[3].HashStatus == ModHashStatus.Match && scan[3].IsProblem, "Matching hash hid wrong filename");
                Check(scan[5].HashStatus == ModHashStatus.Unsupported, "Unpacked folder treated as file hash");
                Check(scan.Where(c => c.IsProblem).Select(c => c.Mod.key).SequenceEqual(new[] { "wrong", "missing", "alias" }), "Problem filter wrong");
                var readCount = cache.FilesRead;
                var view = ModScanner.Inspect(root, mods);
                for (var i = 0; i < view.Count; i++) ModScanner.ApplyResult(view[i], scan[i], root);
                Check(view[0].HashStatus == ModHashStatus.Match && cache.FilesRead == readCount, "Preview/filter triggered hashing");
                ModScanner.Scan(root, mods, cache, false, CancellationToken.None);
                Check(cache.FilesRead == readCount, "Unchanged files were not cached");
                ModScanner.Scan(root, mods, cache, true, CancellationToken.None);
                Check(cache.FilesRead == readCount + 3, "Force scan did not bypass cache");
                File.WriteAllText(matchFile, "changed mod with different length");
                view = ModScanner.Inspect(root, mods);
                ModScanner.ApplyResult(view[0], scan[0], root);
                Check(view[0].HashStatus == ModHashStatus.Stale, "Changed file retained old match");
                Check(ModScanner.Scan(root, mods.Take(1), cache, false, CancellationToken.None)[0].HashStatus == ModHashStatus.Mismatch, "File change did not invalidate cache");
                using (var locked = new FileStream(matchFile, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    var error = ModScanner.Scan(root, mods.Take(1), cache, true, CancellationToken.None).Single();
                    Check(error.HashStatus == ModHashStatus.Error, "Locked file was not reported");
                    var current = ModScanner.Inspect(root, mods.Take(1)).Single(); ModScanner.ApplyResult(current, error, root);
                    Check(current.HashStatus == ModHashStatus.Error, "Read error lost in view");
                }
                using (var cancellation = new CancellationTokenSource()) {
                    cancellation.Cancel(); bool cancelled = false;
                    try { ModScanner.Scan(root, mods, cache, true, cancellation.Token); } catch (OperationCanceledException) { cancelled = true; }
                    Check(cancelled, "Cancelled scan continued");
                }
                Check(File.ReadAllText(Path.Combine(root, "wrong.scs")) == "wrong content", "Scanner changed mod files");
            } finally { Directory.Delete(root, true); }
            Console.WriteLine("Mod SHA-256: explicit scan only, hash/name mismatch, filter, cache/force, stale results, locked files and cancellation verified");
        }
    }
}
