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
                CheckPresets(game, selected);
                var ats = Game.Create(true, Path.Combine(root, "ats"));
                ats.ProcessName = "quper-realism-ats-fixture";
                var atsProfile = Path.Combine(ats.Root, "profiles", "54657374");
                Directory.CreateDirectory(Path.Combine(atsProfile, "save", "2"));
                File.WriteAllText(Path.Combine(atsProfile, "profile.sii"), "ATS fixture");
                File.WriteAllText(Path.Combine(atsProfile, "save", "2", "game.sii"), "ATS save fixture");
                CheckPresets(ats, ats.Profiles()[0]);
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

        private static void CheckPresets(Game game, Profile profile) {
            var cfg = Path.Combine(profile.DirectoryPath, "config.cfg");
            var local = Path.Combine(profile.DirectoryPath, "config_local.cfg");
            var global = Path.Combine(game.Root, "config.cfg");
            const string before = "uset g_road_events \"0.1\"\r\nuset g_truck_stability \"0.1\"\r\n";
            File.WriteAllText(cfg, before);
            File.WriteAllText(local, "uset g_brake_intensity \"1\"\r\n");
            File.WriteAllText(global, "uset g_traffic \"0.5\"\r\nuset unrelated \"1\"\r\n");
            var globalBefore = File.ReadAllText(global);
            var vtc = RealismPreset.All[0];
            var trucky = RealismPreset.All[1];
            var blocked = vtc.Prepare(profile);
            using (var locked = new FileStream(global, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                bool rolledBack = false;
                try { blocked.Apply(); }
                catch (IOException error) { rolledBack = error.InnerException != null && error.Message.Contains("Исходные файлы восстановлены"); }
                Check(rolledBack, "Shared config failure did not trigger rollback");
            }
            Check(File.ReadAllText(cfg) == before && File.ReadAllText(local).Contains("\"1\"") &&
                File.ReadAllText(global) == globalBefore, "Combined rollback lost original settings");
            var first = vtc.Prepare(profile).Apply();
            var values = GameConfig.Values(File.ReadAllText(cfg));
            Check(values["g_road_events"] == "0.9" && values["g_truck_stability"] == "0.1" &&
                values["g_trailer_stability"] == "0.25" && values["g_parking_difficulty"] == "2" &&
                GameConfig.Values(File.ReadAllText(local))["g_brake_intensity"] == "0.517282", "VTCBase thresholds");
            Check(GameConfig.Values(File.ReadAllText(global))["g_traffic"] == "1" &&
                File.ReadAllText(global).Contains("unrelated") && !Directory.Exists(Path.Combine(game.Root, ".quper-backups")), "Global setting or backup scope");
            Check(vtc.Prepare(profile).Apply() == null, "Reapplying a preset wrote files");
            var extra = Path.Combine(profile.DirectoryPath, "new-file.txt");
            File.WriteAllText(extra, "retain in pre-restore backup");
            var rollback = FileTransaction.RestoreProfile(profile, first);
            Check(File.ReadAllText(cfg) == before && !File.Exists(extra) &&
                File.Exists(Path.Combine(rollback, "new-file.txt")) && File.Exists(Path.Combine(profile.DirectoryPath, "save", "2", "game.sii")),
                "Restore did not replace whole profile or keep previous state");
            var incomplete = Path.Combine(Path.GetDirectoryName(first), "INCOMPLETE.txt");
            File.WriteAllText(incomplete, "incomplete");
            var history = FileTransaction.ProfileBackups(profile);
            Check(!history.Contains(first) && history.Contains(rollback), "Backup history includes incomplete copy or loses previous state");
            bool rejected = false;
            try { FileTransaction.RestoreProfile(profile, first); }
            catch (IOException) { rejected = true; }
            Check(rejected && File.ReadAllText(cfg) == before, "Incomplete backup restored");
            trucky.Prepare(profile).Apply();
            values = GameConfig.Values(File.ReadAllText(cfg));
            Check(values["g_road_events"] == "0.33" && values["g_bad_weather_factor"] == "0.11" &&
                values["g_hud_speed_limit"] == "1" && values["g_trailer_advanced_coupling"] == "1" &&
                GameConfig.Values(File.ReadAllText(local))["g_brake_intensity"] == "1", "Trucky settings");
            Console.WriteLine(game.Code + ": shared-write rollback, both realism presets, full restore, undo copy and incomplete-backup rejection verified");
        }
    }
}
