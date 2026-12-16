using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace QuperDesk {
    internal static class GameConfig {
        private static readonly Regex Setting = new Regex(@"(?m)^(\uFEFF?[ \t]*uset[ \t]+)([A-Za-z0-9_]+)([ \t]+)(""[^""\r\n]*""|[^ \t\r\n#]+)");

        internal static string Read(Game game) {
            return Read(new FileSnapshot(Path.Combine(game.Root, "config.cfg")));
        }

        private static string Read(FileSnapshot config) {
            if (config.Bytes == null) throw new FileNotFoundException(L.T("Файл config.cfg не найден. Запустите игру один раз или проверьте выбранную папку игры."));
            return Sii.Utf8.GetString(config.Bytes);
        }

        internal static Dictionary<string, string> Values(string config) {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in Setting.Matches(config)) {
                var value = match.Groups[4].Value;
                values[match.Groups[2].Value] = value.StartsWith("\"", StringComparison.Ordinal)
                    ? value.Substring(1, value.Length - 2) : value;
            }
            return values;
        }

        internal static string SetValues(string config, IDictionary<string, string> values) {
            var found = new HashSet<string>();
            var updated = Setting.Replace(config, match => {
                var key = match.Groups[2].Value;
                string value;
                if (!values.TryGetValue(key, out value)) return match.Value;
                found.Add(key);
                return match.Groups[1].Value + key + match.Groups[3].Value + "\"" + value + "\"";
            });
            var missing = values.Where(pair => !found.Contains(pair.Key)).ToList();
            if (missing.Count == 0) return updated;
            var newline = config.Contains("\r\n") || !config.Contains("\n") ? "\r\n" : "\n";
            if (updated.Length > 0 && updated != "\uFEFF" && !updated.EndsWith("\n", StringComparison.Ordinal)) updated += newline;
            return updated + string.Concat(missing.Select(pair => "uset " + pair.Key + " \"" + pair.Value + "\"" + newline));
        }

        internal static string Apply(Game game, IDictionary<string, string> values) {
            game.EnsureClosed();
            var config = new FileSnapshot(Path.Combine(game.Root, "config.cfg"));
            var updated = Sii.Utf8.GetBytes(SetValues(Read(config), values));
            if (FileSnapshot.Equal(config.Bytes, updated)) return null;
            return FileTransaction.Commit(new[] { new FileUpdate(config, updated) }, game.EnsureClosed);
        }
        internal static string ApplyWindowBlock(Profile profile, decimal threshold = 0.7m) {
            if (threshold < 0.3m || threshold > 1m) throw new ArgumentOutOfRangeException("threshold");
            profile.Game.EnsureClosed();
            var file = new FileSnapshot(Path.Combine(profile.DirectoryPath, "config_local.cfg"));
            if (file.Bytes == null) throw new FileNotFoundException(L.T("Файл config_local.cfg не найден. Загрузите профиль в игре, сохранитесь и закройте игру."));
            var values = new Dictionary<string, string> { { "g_cam_window_block", threshold.ToString("0.0#", CultureInfo.InvariantCulture) } };
            var updated = Sii.Utf8.GetBytes(SetValues(Sii.Utf8.GetString(file.Bytes), values));
            if (FileSnapshot.Equal(file.Bytes, updated)) return null;
            return FileTransaction.Commit(new[] { new FileUpdate(file, updated) }, profile.Game.EnsureClosed);
        }
    }

    internal sealed partial class MainWindow {
        private void ConfigPage(Panel content) {
            var game = Current;
            Add(content, Text(L.T("Настройки конфига"), 32, Ink, true));
            Add(content, Text(L.T("Настройки основного config.cfg действуют для всей игры. Порог окна настраивается отдельно для профиля. Закройте игру перед записью."), 14, Muted), 7, 14);
            Add(content, Text(Path.Combine(game.Root, "config.cfg"), 13, Muted), 0, 10);
            AddBufferSettings(content, game);
            AddConfigPreset(content, game, L.T("Размер конвоя 128"), L.T("g_max_convoy_size = 128 — задаёт максимальный размер конвоя. Фактическое число участников зависит от ограничений игры и сервера."),
                new Dictionary<string, string> { { "g_max_convoy_size", "128" } });
            AddConfigPreset(content, game, L.T("Отключить загрузку сохранений в конвое"), L.T("g_convoy_allow_load = 0 — запрещает загрузку сохранений во время сессии конвоя."),
                new Dictionary<string, string> { { "g_convoy_allow_load", "0" } });
            AddConfigPreset(content, game, L.T("Включить консоль"), L.T("g_console = 1 — включает консоль для ввода команд. g_developer = 1 — включает возможности разработчика, например свободную камеру."),
                new Dictionary<string, string> { { "g_console", "1" }, { "g_developer", "1" } });
            AddWindowBlockSettings(content, game);
            AddRealismPresets(content, game);
        }

        private void AddWindowBlockSettings(Panel content, Game game) {
            var row = Stack();
            Add(row, Text(L.T("Не высовываться через закрытое окно"), 18, Ink, true));
            Add(row, Text(L.T("Порог открытия окна: 0.3 — открыто минимум на 30%, 1.0 — полностью открыто. Выберите значение от 0.3 до 1.0. Настройка применяется к выбранному профилю в config_local.cfg."), 13, Muted), 7);
            var profiles = game.Profiles(); var profile = ProfileDrop(profiles);
            Add(row, Field(L.T("Профиль"), profile), 10);
            var status = Text("", 13, Muted);
            var input = new TextBox { Text = "0.7", Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
            Add(row, Field(L.T("Порог открытия окна (0.3–1.0)"), input), 8);
            var button = Button(L.T("Применить порог окна"), () => { }, "Primary");
            button.HorizontalAlignment = HorizontalAlignment.Left;
            Action refresh = () => {
                button.IsEnabled = false;
                var selected = profile.SelectedItem as Profile;
                if (selected == null) { status.Text = L.T("Выберите локальный профиль."); return; }
                decimal requested;
                if (!decimal.TryParse(input.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out requested) || requested < 0.3m || requested > 1m) {
                    status.Text = L.T("Введите значение от 0.3 до 1.0."); status.Foreground = Warn; return;
                }
                try {
                    var path = Path.Combine(selected.DirectoryPath, "config_local.cfg");
                    var bytes = new FileSnapshot(path).Bytes;
                    if (bytes == null) throw new FileNotFoundException(L.T("Файл config_local.cfg не найден. Загрузите профиль в игре, сохранитесь и закройте игру."));
                    string value; GameConfig.Values(Sii.Utf8.GetString(bytes)).TryGetValue("g_cam_window_block", out value);
                    decimal number;
                    var matches = decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && number == requested;
                    button.IsEnabled = !matches;
                    status.Text = path + "\n" + "g_cam_window_block = " + (value ?? L.T("Не задан")) + "\n" + (matches ? L.T("Настройки уже совпадают.") : L.T("Перед изменением будет создан полный бекап выбранного профиля."));
                    status.Foreground = matches ? Accent : Muted;
                } catch (Exception error) { status.Text = error.Message; status.Foreground = Warn; }
            };
            profile.SelectionChanged += (s, e) => refresh();
            input.TextChanged += (s, e) => refresh();
            button.Click += async (s, e) => {
                var selected = profile.SelectedItem as Profile; if (selected == null) return;
                decimal requested;
                if (!decimal.TryParse(input.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out requested) || requested < 0.3m || requested > 1m) return;
                await Work(L.T("Обновляю config.cfg…"), () => GameConfig.ApplyWindowBlock(selected, requested), backup => {
                    refresh(); SetStatus(backup == null ? L.T("Настройки уже совпадают.") : L.T("Порог открытия окна сохранён."), Accent, backup);
                });
            };
            Add(row, button, 10); Add(row, status, 7); Add(content, Box(row, 16), 10); refresh();
        }

        private void AddBufferSettings(Panel content, Game game) {
            var row = Stack();
            Add(row, Text(L.T("Буфер геометрии"), 18, Ink, true));
            Add(row, Text(L.T("Для сборок Quper рекомендуем начать с 30. Увеличивайте при необходимости или по рекомендации автора мода. Большее значение не гарантирует улучшения производительности."), 13, Muted), 7);
            var input = new TextBox { Text = "30", Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
            Add(row, input, 10);
            var presets = Stack(true);
            foreach (var size in new[] { 30, 50, 80 }) {
                var chosen = size.ToString(CultureInfo.InvariantCulture);
                presets.Children.Add(Button(chosen, () => input.Text = chosen));
            }
            Add(row, presets, 8);
            var status = Text("", 13, Muted);
            var button = Button(L.T("Применить буфер"), () => { }, "Primary");
            button.HorizontalAlignment = HorizontalAlignment.Left;
            Action refresh = () => {
                try {
                    var values = GameConfig.Values(GameConfig.Read(game));
                    string current;
                    values.TryGetValue("r_buffer_page_size", out current);
                    int requested;
                    var valid = int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out requested) && requested >= 30;
                    int existing;
                    var matches = valid && int.TryParse(current, NumberStyles.Integer, CultureInfo.InvariantCulture, out existing) && existing == requested;
                    status.Text = string.Format(L.Culture, L.T("Текущий буфер: {0}."), current ?? L.T("Не задан")) + " " +
                        (!valid ? L.T("Введите целое число не меньше 30.") : matches ? L.T("Настройки уже совпадают.") : L.T("Значение изменится только после нажатия кнопки."));
                    status.Foreground = !valid ? Warn : matches ? Accent : Muted;
                    button.IsEnabled = valid && !matches;
                } catch (Exception error) { button.IsEnabled = false; status.Text = error.Message; status.Foreground = Warn; }
            };
            input.TextChanged += (s, e) => refresh();
            button.Click += async (s, e) => {
                int requested;
                if (!int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out requested) || requested < 30) return;
                var values = new Dictionary<string, string> { { "r_buffer_page_size", requested.ToString(CultureInfo.InvariantCulture) } };
                await Work(L.T("Обновляю config.cfg…"), () => GameConfig.Apply(game, values), path => {
                    refresh();
                    SetStatus(path == null ? L.T("Настройки уже совпадают.") : L.T("Настройки сохранены в config.cfg."), Accent, path);
                });
            };
            Add(row, button, 10); Add(row, status, 7);
            Add(content, Box(row, 16), 10);
            refresh();
        }

        private void AddConfigPreset(Panel content, Game game, string label, string description, IDictionary<string, string> values) {
            var row = Stack();
            var button = Button(label, () => { }, "Primary");
            button.HorizontalAlignment = HorizontalAlignment.Left;
            var status = Text("", 13, Muted);
            Action refresh = () => {
                try {
                    var current = GameConfig.Values(GameConfig.Read(game));
                    var matches = values.All(pair => current.ContainsKey(pair.Key) && current[pair.Key] == pair.Value);
                    var message = matches ? L.T("Настройки уже совпадают.") : L.T("Можно применить настройки.");
                    button.IsEnabled = !matches;
                    status.Foreground = matches ? Accent : Muted;
                    status.Text = message;
                } catch (Exception error) {
                    button.IsEnabled = false;
                    status.Foreground = Warn;
                    status.Text = error.Message;
                }
            };
            button.Click += async (s, e) => await Work(L.T("Обновляю config.cfg…"), () => GameConfig.Apply(game, values), path => {
                refresh();
                SetStatus(path == null ? L.T("Настройки уже совпадают.") : L.T("Настройки сохранены в config.cfg."), Accent, path);
            });
            Add(row, button);
            Add(row, Text(description, 13, Muted), 8);
            Add(row, status, 5);
            Add(content, Box(row, 16), 10);
            refresh();
        }
    }
}
