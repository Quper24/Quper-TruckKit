using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace QuperDesk {
    internal sealed class RealismPreset {
        private sealed class Rule {
            internal readonly string File, Key, Value;
            internal readonly int Direction;
            internal Rule(string file, string key, string value, int direction = 0) {
                File = file; Key = key; Value = value; Direction = direction;
            }
            internal bool Accepts(string current) {
                decimal actual;
                if (!decimal.TryParse(current, NumberStyles.Float, CultureInfo.InvariantCulture, out actual)) return false;
                var target = decimal.Parse(Value, CultureInfo.InvariantCulture);
                return Direction == 0 ? actual == target : Direction > 0 ? actual >= target : actual <= target;
            }
        }

        private const string ProfileConfig = "config.cfg", LocalConfig = "config_local.cfg", GlobalConfig = "global";
        private static readonly Rule[] Common = {
            new Rule(ProfileConfig, "g_fuel_simulation", "1"),
            new Rule(ProfileConfig, "g_hardcore_simulation", "1"),
            new Rule(ProfileConfig, "g_police", "1"),
            new Rule(ProfileConfig, "g_fatigue", "1"),
            new Rule(ProfileConfig, "g_parking_difficulty", "2"),
            new Rule(GlobalConfig, "g_traffic", "1", 1)
        };
        internal static readonly RealismPreset[] All = {
            new RealismPreset("VTCBase", new Rule(ProfileConfig, "g_use_speed_limiter", "1"),
                new Rule(ProfileConfig, "g_truck_stability", "0.25", -1), new Rule(ProfileConfig, "g_trailer_stability", "0.25", -1),
                new Rule(ProfileConfig, "g_bad_weather_factor", "0.12", 1), new Rule(ProfileConfig, "g_road_events", "0.9", 1),
                new Rule(LocalConfig, "g_brake_intensity", "0.517282", -1)),
            new RealismPreset("Trucky Hardcore", new Rule(ProfileConfig, "g_hud_speed_limit", "1"),
                new Rule(ProfileConfig, "g_trailer_advanced_coupling", "1"),
                new Rule(ProfileConfig, "g_bad_weather_factor", "0.11", 1), new Rule(ProfileConfig, "g_road_events", "0.33", 1))
        };

        private readonly string name;
        private readonly Rule[] rules;
        private RealismPreset(string name, params Rule[] rules) { this.name = name; this.rules = Common.Concat(rules).ToArray(); }
        public override string ToString() { return name; }

        internal PreparedPreset Prepare(Profile profile) {
            var result = new PreparedPreset(profile);
            foreach (var group in rules.GroupBy(rule => rule.File)) {
                var global = group.Key == GlobalConfig;
                var path = global ? Path.Combine(profile.Game.Root, "config.cfg") : Path.Combine(profile.DirectoryPath, group.Key);
                var file = new FileSnapshot(path);
                if (file.Bytes == null) throw new FileNotFoundException(L.T("Не найден файл настроек: ") + path);
                result.Observed.Add(file);
                var original = Sii.Utf8.GetString(file.Bytes);
                var current = GameConfig.Values(original);
                var changes = new Dictionary<string, string>();
                foreach (var rule in group) {
                    string value;
                    current.TryGetValue(rule.Key, out value);
                    if (rule.Accepts(value)) continue;
                    changes.Add(rule.Key, rule.Value);
                    result.Changes.Add((global ? L.T("Вся игра") : group.Key) + " · " + rule.Key + " · " + (value ?? L.T("Не задан")) + " → " + rule.Value);
                }
                if (changes.Count == 0) continue;
                var update = new FileUpdate(file, Sii.Utf8.GetBytes(GameConfig.SetValues(original, changes)));
                if (global) result.Global = update;
                else result.Updates.Add(update);
            }
            return result;
        }
    }

    internal sealed class PreparedPreset {
        private readonly Profile profile;
        internal readonly List<FileSnapshot> Observed = new List<FileSnapshot>();
        internal readonly List<FileUpdate> Updates = new List<FileUpdate>();
        internal readonly List<string> Changes = new List<string>();
        internal FileUpdate Global;
        internal PreparedPreset(Profile profile) { this.profile = profile; }
        internal string Apply() {
            return FileTransaction.CommitPreset(profile.Game.Root, profile.DirectoryPath, Updates, Global, () => {
                profile.Game.EnsureClosed();
                foreach (var file in Observed) file.Verify();
            });
        }
    }

    internal sealed partial class MainWindow {
        private void AddRealismPresets(Panel content, Game game) {
            var panel = Stack();
            Add(panel, Text(L.T("Пресеты реализма"), 18, Ink, true));
            var profiles = ProfileDrop(game.Profiles());
            Add(panel, Field(L.T("Профиль"), profiles), 8);
            var presets = MakeDropdown();
            Bind(presets, RealismPreset.All);
            var apply = Button(L.T("Применить"), () => { }, "Primary");
            apply.VerticalAlignment = VerticalAlignment.Bottom;
            Pair(panel, Field(L.T("Пресет реализма"), presets), apply, 8);
            Add(panel, Text(L.T("Трафик общий для всех профилей этой игры. Перед записью создаётся полный бекап профиля."), 13, Muted), 8);
            var preview = Text("", 13, Muted);
            Add(panel, preview, 8);
            PreparedPreset prepared = null;
            Action refresh = () => {
                prepared = null;
                apply.IsEnabled = false;
                var profile = profiles.SelectedItem as Profile;
                var preset = presets.SelectedItem as RealismPreset;
                if (profile == null || preset == null) { preview.Text = L.T("Выберите локальный профиль."); return; }
                try {
                    prepared = preset.Prepare(profile);
                    apply.IsEnabled = prepared.Changes.Count != 0;
                    preview.Text = apply.IsEnabled ? string.Join("\n", prepared.Changes) : L.T("Настройки уже совпадают.");
                } catch (Exception error) { preview.Text = error.Message; }
            };
            profiles.SelectionChanged += (s, e) => refresh();
            presets.SelectionChanged += (s, e) => refresh();
            apply.Click += async (s, e) => {
                var change = prepared;
                if (change == null || change.Changes.Count == 0) return;
                await Work(L.T("Применяю пресет реализма…"), change.Apply, path => SetStatus(L.T("Пресет реализма применён."), Accent, path));
                refresh();
            };
            Add(content, Box(panel, 16), 10);
            refresh();
        }
    }
}
