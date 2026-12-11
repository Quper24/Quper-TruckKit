using System;
using System.IO;

namespace QuperDesk {
    internal static class ProfileBackupSmoke {
        private static void Check(bool value, string label) { if (!value) throw new Exception(label); }
        internal static void Run() {
            var root = Path.Combine(Path.GetTempPath(), "quper-profile-backup-" + Guid.NewGuid().ToString("N"));
            var profile = Path.Combine(root, "profiles", "54657374");
            var save = Path.Combine(profile, "save", "1"); Directory.CreateDirectory(save);
            try {
                var profileFile = Path.Combine(profile, "profile.sii"); File.WriteAllText(profileFile, "profile before");
                var saveFile = Path.Combine(save, "game.sii"); File.WriteAllText(saveFile, "save before");
                File.WriteAllText(Path.Combine(profile, "controls.sii"), "all controls");
                Directory.CreateDirectory(Path.Combine(profile, "save", "2"));
                File.WriteAllText(Path.Combine(profile, "save", "2", "game.sii"), "other save");
                Directory.CreateDirectory(Path.Combine(profile, ".quper-backups", "old"));
                File.WriteAllText(Path.Combine(profile, ".quper-backups", "old", "old.txt"), "old backup left alone");
                var first = FileTransaction.Commit(new[] { new FileUpdate(new FileSnapshot(profileFile), Sii.Utf8.GetBytes("profile after")) }, () => { });
                var external = profile + ".backup" + Path.DirectorySeparatorChar;
                Check(first.StartsWith(external, StringComparison.OrdinalIgnoreCase) && File.ReadAllText(Path.Combine(first, "profile.sii")) == "profile before", "Profile backup is not a sibling");
                Check(Path.GetFileName(first) == "54657374" && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(first))) == "54657374.backup", "Date/profile layout incorrect");
                Check(File.ReadAllText(Path.Combine(first, "controls.sii")) == "all controls" && File.ReadAllText(Path.Combine(first, "save", "1", "game.sii")) == "save before" && File.ReadAllText(Path.Combine(first, "save", "2", "game.sii")) == "other save", "Full profile not backed up");
                Check(!Directory.Exists(Path.Combine(first, ".quper-backups")), "Nested old backups copied into profile snapshot");
                var second = FileTransaction.Commit(new[] { new FileUpdate(new FileSnapshot(saveFile), Sii.Utf8.GetBytes("save after")) }, () => { });
                Check(second.StartsWith(external, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(second) == "54657374", "Full profile root not returned for a save operation");
                Check(File.ReadAllText(Path.Combine(second, "save", "1", "game.sii")) == "save before", "Save backup differs");
                Check(File.ReadAllText(Path.Combine(profile, ".quper-backups", "old", "old.txt")) == "old backup left alone" && !Directory.Exists(Path.Combine(save, ".quper-backups")), "Old backup changed or new backup created inside save");
                Check(!File.Exists(Path.Combine(second, "INCOMPLETE.txt")) && !File.Exists(Path.Combine(second, "created-files.txt")), "Service files pollute restorable profile");
                Check(first != second && File.Exists(Path.Combine(first, "profile.sii")), "New backup overwrote history");
                var blocker = Path.Combine(save, "info.sii"); File.WriteAllText(blocker, "info before");
                var failed = false;
                using (var locked = new FileStream(blocker, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    try {
                        FileTransaction.Commit(new[] { new FileUpdate(new FileSnapshot(saveFile), Sii.Utf8.GetBytes("must roll back")),
                            new FileUpdate(new FileSnapshot(blocker), Sii.Utf8.GetBytes("blocked")) }, () => { });
                    } catch (IOException) { failed = true; }
                }
                Check(failed && File.ReadAllText(saveFile) == "save after" && File.ReadAllText(blocker) == "info before", "External backup rollback failed");
                Check(Game.Create(false, root).Profiles().Count == 1, "Backup folder treated as a profile");
                var game = Game.Create(false, root); game.ProcessName = "quper-window-fixture";
                var selected = game.Profiles()[0];
                var local = Path.Combine(profile, "config_local.cfg");
                File.WriteAllText(local, "uset g_cam_window_block \"0.0\"\r\nuset unrelated \"keep\"\r\n");
                var windowBackup = GameConfig.ApplyWindowBlock(selected);
                Check(GameConfig.Values(File.ReadAllText(local))["g_cam_window_block"] == "0.7" && File.ReadAllText(local).Contains("unrelated \"keep\""), "Window threshold or unrelated config changed incorrectly");
                Check(File.ReadAllText(Path.Combine(windowBackup, "config_local.cfg")).Contains("\"0.0\"") && File.Exists(Path.Combine(windowBackup, "save", "2", "game.sii")), "Window setting lacks full profile backup");
                Check(GameConfig.ApplyWindowBlock(selected) == null, "Matching window setting rewritten");
                GameConfig.ApplyWindowBlock(selected, 1m);
                Check(GameConfig.Values(File.ReadAllText(local))["g_cam_window_block"] == "1.0", "Full-open threshold not saved");
                GameConfig.ApplyWindowBlock(selected, 0.75m);
                Check(GameConfig.Values(File.ReadAllText(local))["g_cam_window_block"] == "0.75", "Custom fractional threshold not saved");
                foreach (var invalid in new[] { 0.29m, 1.01m }) {
                    bool rejected = false; try { GameConfig.ApplyWindowBlock(selected, invalid); } catch (ArgumentOutOfRangeException) { rejected = true; }
                    Check(rejected && GameConfig.Values(File.ReadAllText(local))["g_cam_window_block"] == "0.75", "Invalid threshold changed configuration");
                }
                var blocked = Path.Combine(profile, "controls.sii");
                using (var locked = new FileStream(blocked, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    bool rejected = false;
                    try { FileTransaction.Commit(new[] { new FileUpdate(new FileSnapshot(saveFile), Sii.Utf8.GetBytes("must not change")) }, () => { }); } catch (IOException) { rejected = true; }
                    Check(rejected && File.ReadAllText(saveFile) == "save after", "Incomplete full backup did not prevent modification");
                }
            } finally { Directory.Delete(root, true); }
            Console.WriteLine("Profile backups: full date/profile snapshots, other saves/controls, external service files, history, rollback and incomplete-copy guard verified");
        }
    }
}
