using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QuperDesk {
    internal static class ModsScanUiSmoke {
        private static IEnumerable<DependencyObject> Elements(DependencyObject root) {
            yield return root;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var item in Elements(child)) yield return item;
        }
        private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        internal static void Run(MainWindow window) {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var games = (Game[])typeof(MainWindow).GetField("games", flags).GetValue(window);
            var root = Path.Combine(Path.GetTempPath(), "quper-scan-ui-" + Guid.NewGuid().ToString("N"));
            var originalRoot = games[0].Root;
            var catalogField = typeof(MainWindow).GetField("catalog", flags); var originalCatalog = catalogField.GetValue(window);
            var cache = (ModHashCache)typeof(MainWindow).GetField("modHashCache", flags).GetValue(window);
            var originalReads = cache.FilesRead;
            Directory.CreateDirectory(Path.Combine(root, "mod"));
            Directory.CreateDirectory(Path.Combine(root, "profiles", "54657374"));
            File.WriteAllText(Path.Combine(root, "profiles", "54657374", "profile.sii"), "fixture, not modified");
            File.WriteAllText(Path.Combine(root, "mod", "good.scs"), "good mod");
            File.WriteAllText(Path.Combine(root, "mod", "wrong.scs"), "wrong mod");
            try {
                games[0].Root = root;
                var expected = GraphicsAddons.Hash(File.ReadAllBytes(Path.Combine(root, "mod", "good.scs")));
                var good = new Mod { key = "good", name = "Matching mod", filename = "good.scs", sha256 = expected };
                var wrong = new Mod { key = "wrong", name = "Different contents", filename = "wrong.scs", sha256 = expected, link = "https://example.com/mod?id=123" };
                var missing = new Mod { key = "missing", name = "Missing mod", filename = "missing.scs", sha256 = expected };
                var combo = new Combo { id = "scan-ui", game = "ets2", version = "1.62", title = "SHA-256 test build", page = "https://qupersimulator.ru/", mods = new[] { missing, wrong, good } };
                catalogField.SetValue(window, new Catalog { schema = 1, combos = new List<Combo> { combo } });
                var show = typeof(MainWindow).GetMethod("ShowPage", flags);
                show.Invoke(window, new object[] { 3 });
                Func<List<DependencyObject>> elements = () => Elements((DependencyObject)window.Content).ToList();
                var filter = elements().OfType<CheckBox>().Single(x => (x.Content as string) == "Только проблемные моды");
                var list = elements().OfType<ListBox>().Single();
                Check(list.Items.Count == 3 && cache.FilesRead == originalReads, "Opening mods page hashed files");
                filter.IsChecked = true;
                Check(list.Items.Count == 1 && cache.FilesRead == originalReads, "Filter scanned hashes or included unchecked hashes");
                filter.IsChecked = false;
                var scan = elements().OfType<Button>().Single(x => (x.Content as string) == "Сканировать");
                var oldContext = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
                try {
                    scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var end = DateTime.UtcNow.AddSeconds(15);
                    var field = typeof(MainWindow).GetField("modScanCancellation", flags);
                    while (field.GetValue(window) != null && DateTime.UtcNow < end) {
                        var frame = new DispatcherFrame();
                        window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                        Dispatcher.PushFrame(frame); Thread.Sleep(1);
                    }
                    Check(field.GetValue(window) == null, "UI scan timed out");
                } finally { SynchronizationContext.SetSynchronizationContext(oldContext); }
                Check(cache.FilesRead == originalReads + 2, "Scan button did not hash exactly the present referenced files");
                filter.IsChecked = true;
                Check(list.Items.Count == 2, "Problem filter failed after scan");
                Check(list.Items.Cast<DependencyObject>().SelectMany(Elements).OfType<Button>().Single(x => (x.Content as string) == "Скачать мод ↗").ToolTip as string == wrong.link, "Mod download link missing from filtered list");
                Check(!Mod.DownloadLink("javascript:alert(1)") && !Mod.DownloadLink("file:///C:/test") && Mod.DownloadLink(wrong.link), "Unsafe mod link accepted");
                var labels = list.Items.Cast<DependencyObject>().SelectMany(Elements).OfType<TextBlock>().Select(t => t.Text).ToArray();
                Check(labels.Any(s => s.StartsWith("02")) && labels.Any(s => s.StartsWith("03")) && !labels.Any(s => s.StartsWith("01")), "Filter changed original order numbering");
                Check(elements().OfType<Button>().Single(x => (x.Content as string ?? "").StartsWith("Применить порядок")).IsEnabled, "Problems blocked applying the full build");
                Check(combo.mods.Length == 3, "Filtering changed full build");
                Check(cache.FilesRead == originalReads + 2, "Filtering rehashed files");
                filter.IsChecked = false;
                Console.WriteLine("Mods UI: no automatic scan, Scan button, problems-only filtering, original positions and non-blocking apply verified");
            } finally { games[0].Root = originalRoot; catalogField.SetValue(window, originalCatalog); Directory.Delete(root, true); }
        }
    }
}
