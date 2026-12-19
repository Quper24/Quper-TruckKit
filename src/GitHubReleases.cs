using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace QuperDesk {
    internal sealed class ReleaseAsset {
        public string name { get; set; }
        public string browser_download_url { get; set; }
        public long size { get; set; }
    }
    internal sealed class GitHubRelease {
        public string tag_name { get; set; }
        public string html_url { get; set; }
        public string body { get; set; }
        public bool draft { get; set; }
        public bool prerelease { get; set; }
        public ReleaseAsset[] assets { get; set; }
    }
    internal static class GitHubReleases {
        internal const string TruckKit = "Quper24/Quper-TruckKit";
        internal const string Cargo = "Quper24/cargo-fix-plugin-ets2";

        internal static byte[] Download(string url, int limit) {
            var uri = new Uri(url);
            if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(uri.Host == "api.github.com" || uri.Host == "github.com"))
                throw new IOException(L.T("Недопустимый адрес загрузки."));
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            for (int redirects = 0; redirects < 5; redirects++) {
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.AllowAutoRedirect = false;
                request.UserAgent = "Quper-TruckKit";
                request.Timeout = 20000; request.ReadWriteTimeout = 20000;
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                using (var response = (HttpWebResponse)request.GetResponse()) {
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400) {
                        Uri next;
                        if (!Uri.TryCreate(uri, response.Headers[HttpResponseHeader.Location], out next) ||
                            next.Scheme != "https" || !next.IsDefaultPort || next.UserInfo.Length != 0 ||
                            !(next.Host == "github.com" || next.Host == "api.github.com" ||
                              next.Host == "release-assets.githubusercontent.com" || next.Host == "objects.githubusercontent.com"))
                            throw new IOException(L.T("Недопустимый адрес загрузки."));
                        uri = next;
                        continue;
                    }
                    using (var stream = response.GetResponseStream())
                    using (var output = new MemoryStream()) {
                        var buffer = new byte[16384]; int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
                            if (output.Length + read > limit) throw new IOException(L.T("Файл слишком большой."));
                            output.Write(buffer, 0, read);
                        }
                        return output.ToArray();
                    }
                }
            }
            throw new IOException(L.T("Недопустимый адрес загрузки."));
        }
        internal static GitHubRelease Latest(string repository) {
            if (repository != TruckKit && repository != Cargo) throw new ArgumentException("repository");
            var json = Encoding.UTF8.GetString(Download("https://api.github.com/repos/" + repository + "/releases/latest", 2 * 1024 * 1024));
            var release = new JavaScriptSerializer().Deserialize<GitHubRelease>(json);
            if (release == null || release.draft || release.prerelease || string.IsNullOrEmpty(release.tag_name) ||
                release.html_url == null || !release.html_url.StartsWith("https://github.com/" + repository + "/releases/", StringComparison.Ordinal))
                throw new IOException(L.T("Не удалось прочитать стабильный релиз."));
            return release;
        }
        internal static Version VersionOf(string tag) {
            Version result;
            return Version.TryParse((tag ?? "").TrimStart('v', 'V'), out result) ? result : null;
        }
        internal static void VerifyHash(byte[] bytes, string sums, string filename) {
            var lines = sums.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var matches = lines.Select(line => Regex.Match(line, @"^([a-fA-F0-9]{64})\s+\*?(.+?)\s*$"))
                .Where(m => m.Success && m.Groups[2].Value == filename).ToArray();
            if (matches.Length != 1 || !string.Equals(matches[0].Groups[1].Value, Hash(bytes), StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Контрольная сумма файла не совпадает. Установка отменена."));
        }
        internal static string Hash(byte[] bytes) {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }
        internal static string InstallCargo(Game game, string executable, GitHubRelease release) {
            game.EnsureClosed();
            var bin = Path.GetDirectoryName(Path.GetFullPath(executable));
            if (!File.Exists(executable) || !string.Equals(Path.GetFileName(executable), game.ExecutableName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(bin), "win_x64", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(Path.GetDirectoryName(bin)), "bin", StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Выберите EXE выбранной игры в папке bin\\win_x64."));
            var assets = release.assets ?? new ReleaseAsset[0];
            var dll = assets.Single(a => a.name == "CargoControl.dll");
            var sums = assets.Single(a => Regex.IsMatch(a.name ?? "", @"^SHA256SUMS.*\.txt$"));
            var prefix = "https://github.com/" + Cargo + "/releases/download/" + release.tag_name + "/";
            if (!dll.browser_download_url.StartsWith(prefix, StringComparison.Ordinal) || !sums.browser_download_url.StartsWith(prefix, StringComparison.Ordinal))
                throw new IOException(L.T("Недопустимый адрес загрузки."));
            var bytes = Download(dll.browser_download_url, 64 * 1024 * 1024);
            if (bytes.LongLength != dll.size) throw new IOException(L.T("Размер загруженного файла не совпадает."));
            VerifyHash(bytes, Encoding.UTF8.GetString(Download(sums.browser_download_url, 128 * 1024)), dll.name);
            return GraphicsAddons.InstallFiles(game, executable, "cargo", new Dictionary<string, byte[]> { { "plugins/CargoControl.dll", bytes } }, release.tag_name);
        }
    }
}
