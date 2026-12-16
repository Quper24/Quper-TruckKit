using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace QuperDesk {
    internal static class AddonCatalogSmoke {
        private static void Check(bool value, string label) { if (!value) throw new Exception(label); }
        private static void Reject(Action action, string label) {
            try { action(); } catch (IOException) { return; }
            throw new Exception(label);
        }
        internal static void Run() {
            Check(AddonCatalog.Url == "https://qupersimulator.com/app/addons.json", "Primary domain not migrated");
            foreach (var host in new[] { "qupersimulator.com", "www.qupersimulator.com", "qupersimulator.ru", "www.qupersimulator.ru", "cdn.snowymoondl.net" })
                Check(AddonCatalog.AllowedUrl("https://" + host + "/test.zip"), "Allowed host lost: " + host);
            Check(!AddonCatalog.AllowedUrl("https://qupersimulator.com.evil.example/test.zip") && !AddonCatalog.AllowedUrl("https://qupersimulator.com:8443/test.zip") && !AddonCatalog.AllowedUrl("http://qupersimulator.com/test.zip"), "Unsafe new-domain URL accepted");
            var bytes = Encoding.UTF8.GetBytes("verified archive fixture");
            var hash = GraphicsAddons.Hash(bytes);
            var package = new AddonPackage { id = "snowymoon", version = "test-1", url = "https://qupersimulator.ru/downloads/truckkit/test.zip",
                sha256 = hash, size = bytes.Length, games = new[] { "ets2", "ats" }, gameVersions = new[] { "1.62" }, files = new Dictionary<string, string> { { "dxgi.dll", hash } } };
            var catalog = new AddonCatalog { schema = 1, updatedAt = "2026-12-07T00:00:00Z", packages = new List<AddonPackage> { package } };
            var serializer = new JavaScriptSerializer();
            Check(AddonCatalog.Parse(serializer.Serialize(catalog)).packages.Single().version == "test-1", "Valid catalog rejected");
            Check(AddonCatalog.Parse(serializer.Serialize(catalog)).packages.Single().gameVersions.Single() == "1.62", "Game compatibility lost");
            package.gameVersions = new[] { "bad-version" };
            Reject(() => AddonCatalog.Parse(serializer.Serialize(catalog)), "Invalid game compatibility accepted");
            package.gameVersions = new[] { "1.62" };
            Reject(() => AddonCatalog.Parse("<!doctype html><html>SPA fallback</html>"), "HTML catalog accepted");
            catalog.schema = 2;
            Reject(() => AddonCatalog.Parse(serializer.Serialize(catalog)), "Unsupported schema accepted"); catalog.schema = 1;
            catalog.packages.Add(package);
            Reject(() => AddonCatalog.Parse(serializer.Serialize(catalog)), "Duplicate package accepted"); catalog.packages.RemoveAt(1);
            package.url = "http://qupersimulator.ru/file.zip";
            Reject(() => AddonCatalog.Parse(serializer.Serialize(catalog)), "HTTP download accepted");
            package.url = "https://example.com/file.zip";
            Reject(() => AddonCatalog.Parse(serializer.Serialize(catalog)), "Untrusted host accepted");
            package.url = "https://qupersimulator.ru/downloads/truckkit/test.zip";
            package.sha256 = "bad";
            Reject(() => AddonCatalog.Parse(serializer.Serialize(catalog)), "Invalid hash accepted"); package.sha256 = hash;
            package.files["../outside.dll"] = hash;
            Reject(() => AddonCatalog.Parse(serializer.Serialize(catalog)), "Catalog path traversal accepted"); package.files.Remove("../outside.dll");
            var root = Path.Combine(Path.GetTempPath(), "quper-catalog-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try {
                var archive = Path.Combine(root, "archive.zip"); File.WriteAllBytes(archive, bytes);
                AddonCatalog.VerifyArchive(archive, package);
                File.WriteAllBytes(archive, bytes.Select(b => (byte)(b ^ 1)).ToArray());
                Reject(() => AddonCatalog.VerifyArchive(archive, package), "Corrupt archive accepted");
                File.WriteAllText(archive, "short");
                Reject(() => AddonCatalog.VerifyArchive(archive, package), "Truncated archive accepted");
                File.WriteAllBytes(Path.Combine(root, "dxgi.dll"), bytes);
                Check(AddonCatalog.Matches(root, package), "Installed version not matched");
                File.WriteAllText(Path.Combine(root, "dxgi.dll"), "changed DLL");
                Check(!AddonCatalog.Matches(root, package), "Changed DLL reported as up to date");
                var realCatalog = Environment.GetEnvironmentVariable("QUPER_ADDON_CATALOG");
                if (!string.IsNullOrEmpty(realCatalog)) {
                    var generated = AddonCatalog.Parse(File.ReadAllText(realCatalog));
                    var upload = Directory.GetParent(Path.GetDirectoryName(realCatalog)).FullName;
                    foreach (var item in generated.packages) {
                        var path = Path.Combine(upload, "downloads", "truckkit", Path.GetFileName(new Uri(item.url).AbsolutePath));
                        AddonCatalog.VerifyArchive(path, item);
                        var payload = GraphicsAddons.ReadZip(item.id, path);
                        Check(item.files.All(f => payload.ContainsKey(f.Key) && string.Equals(GraphicsAddons.Hash(payload[f.Key]), f.Value, StringComparison.OrdinalIgnoreCase)), "Generated DLL hash mismatch");
                    }
                    Console.WriteLine("Site upload: all archive sizes, SHA-256 values and DLL hashes verified");
                }
            } finally { Directory.Delete(root, true); }
            Console.WriteLine("Add-on catalog: HTML/schema/URL/hash rejection, downloaded archive integrity and installed file comparison verified");
        }
    }
}
