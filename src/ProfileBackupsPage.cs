using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Controls;

namespace QuperDesk {
    internal sealed partial class MainWindow {
        private sealed class BackupChoice {
            internal string Path;
            public override string ToString() { return System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path)); }
        }

        private void ProfileBackupsPage(Panel content, IList<Profile> profiles) {
            Add(content, Text(L.T("Резервные копии"), 32, Ink, true), 0, 12);
            if (NoProfiles(content, profiles)) return;
            var panel = Stack();
            var profile = ProfileDrop(profiles);
            var copies = MakeDropdown();
            Pair(panel, Field(L.T("Профиль"), profile), Field(L.T("Копия по дате"), copies));
            var info = Text("", 13, Muted);
            Add(panel, info, 8);
            var open = Button(L.T("Открыть папку копии"), () => {
                var choice = copies.SelectedItem as BackupChoice;
                if (choice != null) Open(choice.Path);
            });
            var restore = Button(L.T("Восстановить профиль"), () => { }, "Primary");
            Pair(panel, open, restore, 10);
            Action update = () => {
                var choice = copies.SelectedItem as BackupChoice;
                open.IsEnabled = restore.IsEnabled = choice != null;
                info.Text = choice == null ? L.T("Полных копий этого профиля пока нет.") : choice.Path;
            };
            Action reload = () => {
                Bind(copies, new List<BackupChoice>());
                try {
                    var selected = profile.SelectedItem as Profile;
                    if (selected != null) Bind(copies, FileTransaction.ProfileBackups(selected).ConvertAll(path => new BackupChoice { Path = path }));
                    update();
                } catch (Exception error) { update(); info.Text = error.Message; }
            };
            copies.SelectionChanged += (s, e) => update();
            profile.SelectionChanged += (s, e) => reload();
            Add(panel, Button(L.T("Обновить список копий"), reload), 8);
            restore.Click += async (s, e) => {
                var choice = copies.SelectedItem as BackupChoice;
                var selected = profile.SelectedItem as Profile;
                if (choice == null || selected == null) return;
                if (!Confirm(L.T("Восстановить профиль"), selected.Name + "\n" + choice + "\n\n" +
                    L.T("Профиль целиком заменится выбранной копией. Текущая версия появится в истории бекапов."), L.T("Восстановить профиль"))) return;
                await Work(L.T("Восстанавливаю профиль…"), () => FileTransaction.RestoreProfile(selected, choice.Path), path => {
                    reload();
                    SetStatus(L.T("Профиль восстановлен. Предыдущая версия сохранена."), Accent, path);
                });
            };
            Add(content, Box(panel, 16));
            reload();
        }
    }
}
