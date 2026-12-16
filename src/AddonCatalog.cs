using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace QuperDesk {
    internal sealed class AddonPackage {
        public string id { get; set; }
        public string version { get; set; }
        public string url { get; set; }
        public string sha256 { get; set; }
        public long size { get; set; }
        public string[] games { get; set; }
        public string[] gameVersions { get; set; }
        public Dictionary<string, string> files { get; set; }
    }
    internal sealed class AddonCatalog {
        internal const string Url = "https://qupersimulator.com/app/addons.json";
        private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quper TruckKit", "addons");
        public int schema { get; set; }
        public string updatedAt { get; set; }
        public List<AddonPackage> packages { get; set; }
        internal static bool AllowedUrl(string value) {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
                string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) &&
                (uri.Host == "qupersimulator.com" || uri.Host == "www.qupersimulator.com" || uri.Host == "qupersimulator.ru" || uri.Host == "www.qupersimulator.ru" || uri.Host == "cdn.snowymoondl.net");
        }
        internal static AddonCatalog Parse(string json) {
            if (json == null || json.Length > 512 * 1024) throw new IOException(L.T("Некорректный каталог дополнений."));
            AddonCatalog catalog;
            try { catalog = new JavaScriptSerializer().Deserialize<AddonCatalog>(json); }
            catch (Exception e) { throw new IOException(L.T("Сайт не отдал JSON-каталог дополнений."), e); }
            if (catalog == null || catalog.schema != 1 || catalog.packages == null || catalog.packages.Count == 0 || catalog.packages.Count > 3 ||
                catalog.packages.Any(p => p == null) || catalog.packages.Select(p => p.id).Distinct().Count() != catalog.packages.Count)
                throw new IOException(L.T("Некорректный каталог дополнений."));
            foreach (var p in catalog.packages) {
                var primary = p.id == "snowymoon" ? "dxgi.dll" : p.id == "reshade" ? "reshade/dxgi.dll" : p.id == "nvngx_dlss" ? "nvngx_dlss.dll" : null;
                if (primary == null || string.IsNullOrWhiteSpace(p.version) || p.version.Length > 80 || !AllowedUrl(p.url) ||
                    !Regex.IsMatch(p.sha256 ?? "", "^[a-fA-F0-9]{64}$") || p.size < 1 || p.size > 256L * 1024 * 1024 ||
                    p.games == null || p.games.Length == 0 || p.games.Any(g => g != "ets2" && g != "ats") || p.files == null ||
                    !p.files.ContainsKey(primary) || p.files.Count > 5000 || p.files.Any(f => !Regex.IsMatch(f.Value ?? "", "^[a-fA-F0-9]{64}$")))
                    throw new IOException(L.T("Некорректный каталог дополнений."));
                if (p.gameVersions != null && (p.gameVersions.Length > 20 || p.gameVersions.Any(v => !Regex.IsMatch(v ?? "", @"^\d+\.\d+$"))))
                    throw new IOException(L.T("Некорректный каталог дополнений."));
                foreach (var name in p.files.Keys) GraphicsAddons.SafePath(Path.GetTempPath().TrimEnd('\\'), name);
            }
            return catalog;
        }
        internal static AddonCatalog Cached(string cacheFolder = null) {
            try { return Parse(File.ReadAllText(Path.Combine(cacheFolder ?? Folder, "catalog.json"))); } catch { return null; }
        }
        private static void Fetch(string url, Stream target, long limit) {
            if (!AllowedUrl(url)) throw new IOException(L.T("Недопустимый адрес загрузки."));
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Quper-TruckKit/1.0"; request.Timeout = 20000; request.ReadWriteTimeout = 20000;
            request.AllowAutoRedirect = false;
            using (var response = (HttpWebResponse)request.GetResponse()) {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit) throw new IOException(L.T("Не удалось загрузить дополнение с сайта."));
                using (var input = response.GetResponseStream()) {
                    var buffer = new byte[65536]; long total = 0; int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0) {
                        total += count;
                        if (total > limit) throw new IOException(L.T("Файл слишком большой."));
                        target.Write(buffer, 0, count);
                    }
                }
            }
        }
        internal static AddonCatalog Refresh(string cacheFolder = null, Action<string, Stream, long> fetch = null) {
            cacheFolder = cacheFolder ?? Folder;
            string json;
            using (var data = new MemoryStream()) { (fetch ?? Fetch)(Url, data, 512 * 1024); json = Encoding.UTF8.GetString(data.ToArray()).TrimStart('\uFEFF'); }
            var catalog = Parse(json);
            Directory.CreateDirectory(cacheFolder);
            var temp = Path.Combine(cacheFolder, Guid.NewGuid().ToString("N") + ".tmp");
            try {
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                var cache = Path.Combine(cacheFolder, "catalog.json");
                if (File.Exists(cache)) File.Replace(temp, cache, null); else File.Move(temp, cache);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
            return catalog;
        }
        internal static void VerifyArchive(string path, AddonPackage package) {
            if (new FileInfo(path).Length != package.size) throw new IOException(L.T("Размер загруженного файла не совпадает."));
            string hash;
            using (var sha = System.Security.Cryptography.SHA256.Create()) using (var stream = File.OpenRead(path))
                hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            if (!string.Equals(hash, package.sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Контрольная сумма файла не совпадает. Установка отменена."));
        }
        internal static string Download(AddonPackage package, string cacheFolder = null, Action<string, Stream, long> fetch = null) {
            var downloads = Path.Combine(cacheFolder ?? Folder, "downloads"); Directory.CreateDirectory(downloads);
            if (!Regex.IsMatch(package.sha256 ?? "", "^[a-fA-F0-9]{64}$")) throw new IOException(L.T("Некорректный каталог дополнений."));
            var path = Path.Combine(downloads, package.sha256.ToLowerInvariant() + ".zip");
            if (File.Exists(path)) {
                try { VerifyArchive(path, package); return path; } catch (IOException) { File.Delete(path); }
            }
            var temp = Path.Combine(downloads, Guid.NewGuid().ToString("N") + ".partial");
            try {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { (fetch ?? Fetch)(package.url, output, package.size); output.Flush(true); }
                VerifyArchive(temp, package);
                if (File.Exists(path)) { VerifyArchive(path, package); return path; }
                File.Move(temp, path); return path;
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        internal static string Install(Game game, string executable, AddonPackage package, bool rtx) {
            if (!package.games.Contains(game.Code)) throw new IOException(L.T("Дополнение не предназначено для выбранной игры."));
            game.EnsureClosed();
            var archive = Download(package);
            return GraphicsAddons.Install(game, executable, package.id, archive, rtx, package.version, package.sha256);
        }
        internal static bool Matches(string root, AddonPackage package) {
            try {
                return package.files.All(pair => {
                    var bytes = new FileSnapshot(GraphicsAddons.SafePath(root, pair.Key)).Bytes;
                    return bytes != null && string.Equals(GraphicsAddons.Hash(bytes), pair.Value, StringComparison.OrdinalIgnoreCase);
                });
            } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
        }
    }
}
