using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QuperDesk {
    internal sealed partial class MainWindow {
        private GitHubRelease cargoRelease;
        private string cargoExecutable;
        private static string AddonGameLabel(Game game) { return game.Code.ToUpperInvariant() + " — " + game.Title; }
        private void AddonsPage(Panel content) {
            var game = Current;
            Add(content, Text(L.T("Дополнения и обновления"), 32, Ink, true));
            Add(content, Text(L.T("Закройте игру перед установкой. Заменяемые файлы сохраняются в резервной копии."), 14, Muted), 8);
            var target = Stack();
            Add(target, Text(L.T("Установка для: ") + AddonGameLabel(game), 20, Accent, true));
            Add(target, Text(L.T("Чтобы установить дополнение в другую игру, переключите ETS2 / ATS вверху окна. Выбирайте EXE именно указанной игры."), 13, Muted), 6);
            Add(content, Box(target, 16), 12);
            var pathListeners = new System.Collections.Generic.List<Action>();
            AddonPathSelector(content, game, () => { foreach (var listener in pathListeners) listener(); });
            var guide = Stack();
            Add(guide, Text(L.T("Меню в игре"), 17, Ink, true));
            Add(guide, Text(L.T("Snowymoon: End / Ctrl+P. ReShade: Home. Cargo Control: Ctrl+Alt+F9."), 13, Muted), 6);
            Add(guide, Text(L.T("Пресет ReShade в этом комплекте пустой. Существующие INI-файлы не заменяются."), 13, Muted), 6);
            Add(content, Box(guide, 16), 12);
            var app = Stack();
            Add(app, Text("Quper TruckKit", 20, Ink, true));
            Add(app, Text(L.T("Текущая версия: ") + TruckKitUpdater.InstalledVersion, 13, Muted), 5);
            Add(app, Button(L.T("Проверить обновления TruckKit"), async () => await CheckTruckKit(true)), 10);
            var truckKit = truckKitRelease;
            if (truckKit != null) {
                Add(app, Text(L.T("Доступная версия: ") + truckKit.tag_name, 13, Accent), 8);
                if (TruckKitUpdater.HasPackage(truckKit))
                    Add(app, Button(L.T("Установить и перезапустить"), async () => await InstallTruckKit(truckKit), "Primary"), 8);
                else Add(app, Text(L.T("Релиз не содержит подходящего обновления TruckKit."), 13, Warn), 8);
                Add(app, FooterLink(L.T("Открыть релиз на GitHub ↗"), truckKit.html_url), 6);
            }
            Add(content, Box(app), 14);
            var cargo = Stack();
            Add(cargo, Text("Cargo Control", 20, Ink, true));
            Add(cargo, Text(L.T("Плагин для ETS2 и ATS. Устанавливается CargoControl.dll; пользовательские INI-файлы сохраняются. Меню: Ctrl+Alt+F9."), 13, Muted), 7);
            var info = Text(cargoRelease == null ? L.T("Проверьте доступную версию на GitHub.") : L.T("Доступная версия: ") + cargoRelease.tag_name, 13, Muted);
            Add(cargo, info, 7);
            var cargoVersion = Text("", 13, Muted);
            Action showCargoVersion = () => {
                string executable;
                if (!addonExecutables.TryGetValue(game.Code, out executable)) { cargoVersion.Text = L.T("Для определения установленной версии выберите EXE игры."); return; }
                try {
                    var root = GraphicsAddons.Bin(game, executable);
                    var version = GraphicsAddons.State(root, "cargo").Version;
                    var dll = System.IO.Path.Combine(root, "plugins", "CargoControl.dll");
                    if (version == null && System.IO.File.Exists(dll)) version = System.Diagnostics.FileVersionInfo.GetVersionInfo(dll).FileVersion;
                    cargoVersion.Text = L.T("Установленная версия: ") + (string.IsNullOrEmpty(version) ? L.T("Не определена") : version);
                } catch (Exception error) { cargoVersion.Text = error.Message; }
            };
            Add(cargo, cargoVersion, 7); showCargoVersion();
            pathListeners.Add(showCargoVersion);
            var install = Button(L.T("Установить / обновить Cargo Control"), () => { }, "Primary");
            install.IsEnabled = cargoRelease != null;
            Add(cargo, Button(L.T("Проверить обновления Cargo Control"), async () => {
                await Work(L.T("Проверяю GitHub Releases…"), () => { cargoRelease = GitHubReleases.Latest(GitHubReleases.Cargo); return null; }, path => {
                    info.Text = L.T("Доступная версия: ") + cargoRelease.tag_name; install.IsEnabled = true;
                    showCargoVersion();
                    SetStatus(info.Text, Accent);
                });
            }), 10);
            install.Click += async (s, e) => {
                var release = cargoRelease;
                if (release == null) return;
                cargoExecutable = ChooseAddonExecutable(game);
                if (cargoExecutable == null) return;
                addonExecutables[game.Code] = cargoExecutable; showCargoVersion();
                if (MessageBox.Show(this, L.T("Установить Cargo Control в выбранную игру? Заменяемая DLL будет сохранена в резервной копии.") + "\n\n" + release.tag_name + "\n" + cargoExecutable,
                    "Cargo Control — " + AddonGameLabel(game), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                await Work(L.T("Устанавливаю Cargo Control…"), () => GitHubReleases.InstallCargo(game, cargoExecutable, release), path => {
                    showCargoVersion(); SetStatus(path == null ? L.T("Уже установлены те же файлы.") : L.T("Cargo Control установлен. Резервная копия доступна внизу окна."), Accent, path);
                });
            };
            Add(cargo, install, 10);
            Add(cargo, Button(L.T("Удалить / восстановить файлы"), async () => {
                var executable = ChooseAddonExecutable(game);
                if (executable == null) return;
                if (MessageBox.Show(this, L.T("Удалить файлы дополнения и восстановить файлы, существовавшие до установки? Изменённые вручную файлы автоматически не удаляются."), "Cargo Control",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                addonExecutables[game.Code] = executable;
                await Work(L.T("Восстанавливаю файлы…"), () => GraphicsAddons.Remove(game, executable, "cargo"), path => {
                    showCargoVersion(); SetStatus(L.T("Дополнение удалено, предыдущие файлы восстановлены."), Accent, path);
                });
            }), 7);
            Add(cargo, FooterLink(L.T("Открыть релиз на GitHub ↗"), "https://github.com/" + GitHubReleases.Cargo + "/releases"), 7);
            Add(content, Box(cargo), 14);
            GraphicsSection(content, game, pathListeners);
        }
        private readonly System.Collections.Generic.Dictionary<string, string> addonExecutables = new System.Collections.Generic.Dictionary<string, string>();
        private readonly System.Collections.Generic.Dictionary<string, string> addonArchives = new System.Collections.Generic.Dictionary<string, string>();
        private GpuSupport gpuSupport;
        private AddonCatalog graphicsCatalog = AddonCatalog.Cached();
        private bool refreshingGraphicsCatalog;
        private string ChooseAddonExecutable(Game game, bool force = false) {
            string executable;
            if (!force && addonExecutables.TryGetValue(game.Code, out executable)) {
                try { GraphicsAddons.Bin(game, executable); return executable; } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
            }
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = game.ProcessName + ".exe|" + game.ProcessName + ".exe", Title = L.T("Выберите EXE игры в bin\\win_x64"), CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return null;
            GraphicsAddons.Bin(game, dialog.FileName);
            addonExecutables[game.Code] = dialog.FileName; return dialog.FileName;
        }
        private void AddonPathSelector(Panel content, Game game, Action changed) {
            var panel = Stack();
            Add(panel, Text(L.T("Папка установленной игры"), 17, Ink, true));
            var info = Text(L.T("Ищу игру в библиотеках Steam…"), 13, Muted); Add(panel, info, 7);
            var choices = MakeDropdown(); choices.Visibility = Visibility.Collapsed;
            Add(panel, choices, 7);
            choices.SelectionChanged += (s, e) => {
                var selected = choices.SelectedItem as string;
                if (selected == null) return;
                GraphicsAddons.Bin(game, selected); addonExecutables[game.Code] = selected;
                info.Text = L.T("Выбранная игра: ") + AddonGameLabel(game) + "\n" + selected; changed();
            };
            var search = Button(L.T("Найти игру автоматически"), () => { });
            Func<Task> find = async () => {
                search.IsEnabled = false; info.Text = L.T("Ищу игру в библиотеках Steam…");
                try {
                    var found = await Task.Run(() => GameInstallFinder.Find(game));
                    string selected;
                    if (addonExecutables.TryGetValue(game.Code, out selected)) {
                        try { GraphicsAddons.Bin(game, selected); } catch { addonExecutables.Remove(game.Code); selected = null; }
                    }
                    if (selected == null && found.Count == 1) { selected = found[0]; addonExecutables[game.Code] = selected; }
                    choices.ItemsSource = found; choices.SelectedIndex = -1;
                    choices.Visibility = found.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                    info.Text = selected != null ? L.T("Выбранная игра: ") + AddonGameLabel(game) + "\n" + selected :
                        found.Count > 1 ? L.T("Найдено несколько копий игры. Выберите нужную из списка или укажите EXE вручную.") :
                        L.T("Игра не найдена автоматически. Нажмите «Выбрать EXE вручную».");
                    changed();
                } catch (Exception error) { info.Text = L.T("Игра не найдена автоматически. Нажмите «Выбрать EXE вручную».") + " " + error.Message; }
                finally { search.IsEnabled = true; }
            };
            search.Click += async (s, e) => await find(); Add(panel, search, 8);
            Add(panel, Button(L.T("Выбрать EXE вручную"), () => {
                var executable = ChooseAddonExecutable(game, true);
                if (executable == null) return;
                choices.SelectedIndex = -1; info.Text = L.T("Выбранная игра: ") + AddonGameLabel(game) + "\n" + executable; changed();
            }), 7);
            bool started = false;
            panel.Loaded += async (s, e) => { if (!started) { started = true; await find(); } };
            Add(content, Box(panel, 16), 12);
        }
        private void GraphicsSection(Panel content, Game game, System.Collections.Generic.List<Action> pathListeners) {
            var panel = Stack();
            Add(panel, Text(L.T("Графические дополнения"), 22, Ink, true));
            Add(panel, Text(L.T("1. Проверьте найденную игру и путь установки. 2. Установите Snowymoon, затем при необходимости DLSS и ReShade. 3. Запустите игру с DirectX 11."), 13, Muted), 7);
            var location = Text("", 13, Muted);
            var adapter = Text(L.T("Определяю видеокарты…"), 13, Muted);
            var refreshers = new System.Collections.Generic.List<Action>();
            var catalogInfo = Text(graphicsCatalog == null ? L.T("Каталог дополнений ещё не загружен.") : L.T("Используется сохранённый каталог дополнений."), 13, Muted);
            Action refresh = () => {
                string path;
                location.Text = addonExecutables.TryGetValue(game.Code, out path) ? path : L.T("Папка установленной игры не выбрана.");
                foreach (var action in refreshers) action();
            };
            pathListeners.Add(refresh);
            Func<Task> fetchCatalog = async () => {
                if (refreshingGraphicsCatalog) return;
                refreshingGraphicsCatalog = true;
                catalogInfo.Text = L.T("Получаю каталог дополнений с сайта…");
                try {
                    graphicsCatalog = await Task.Run(() => AddonCatalog.Refresh());
                    catalogInfo.Text = L.T("Каталог дополнений обновлён с сайта."); refresh();
                } catch (Exception error) {
                    catalogInfo.Text = (graphicsCatalog == null ? L.T("Каталог дополнений недоступен. Повторите обновление позже.") : L.T("Сайт недоступен. Используется сохранённый каталог дополнений.")) + " " + error.Message;
                } finally { refreshingGraphicsCatalog = false; }
            };
            Add(panel, catalogInfo, 8);
            Add(panel, Button(L.T("Обновить дополнения с сайта"), async () => await fetchCatalog()), 7);
            Add(panel, location, 7); Add(panel, adapter, 7);
            var checkGpu = Button(L.T("Повторить проверку видеокарт"), () => { });
            Func<Task> detect = async () => {
                checkGpu.IsEnabled = false;
                try {
                    gpuSupport = await Task.Run(() => GpuSupport.Detect());
                    adapter.Text = (gpuSupport.Names.Length == 0 ? L.T("Не удалось определить видеокарту.") : string.Join(" · ", gpuSupport.Names)) + "\n" +
                        (gpuSupport.Rtx ? L.T("NVIDIA RTX обнаружена. Для DLSS игра должна использовать именно эту видеокарту.") : L.T("DLSS недоступен: совместимая NVIDIA RTX не обнаружена."));
                    refresh();
                } catch (Exception error) { adapter.Text = L.T("Не удалось определить видеокарту.") + " " + error.Message; }
                finally { checkGpu.IsEnabled = true; }
            };
            checkGpu.Click += async (s, e) => await detect();
            Add(panel, checkGpu, 7);
            foreach (var idValue in new[] { "snowymoon", "nvngx_dlss", "reshade" }) {
                var id = idValue;
                var title = id == "snowymoon" ? "Snowymoon" : id == "reshade" ? "ReShade" : "NVIDIA DLSS / DLAA";
                var card = Stack(); Add(card, Text(title, 18, Ink, true));
                Add(card, Text(id == "snowymoon" ? L.T("После установки откройте меню в игре клавишей End или Ctrl+P. Активацией управляет Snowymoon.") :
                    id == "reshade" ? L.T("Комплект Quper для совместной работы со Snowymoon. Меню: Home. Архив содержит шейдеры, но готовый пресет в нём пустой. Существующие INI-файлы сохраняются.") :
                    L.T("Библиотека DLSS/DLAA для NVIDIA RTX. После установки выберите нужный режим в меню Snowymoon. Генерацию кадров эта кнопка не устанавливает."), 13, Muted), 7);
                var state = Text("", 13, Muted); Add(card, state, 7);
                string selectedArchive;
                var localOptions = Stack();
                if (!addonArchives.TryGetValue(id, out selectedArchive)) selectedArchive = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "packages", id + ".zip");
                var archiveInfo = Text(L.T("Архив: ") + System.IO.Path.GetFileName(selectedArchive), 12, Muted); Add(localOptions, archiveInfo, 6);
                Add(localOptions, Button(L.T("Выбрать другой ZIP"), () => {
                    var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "ZIP|*.zip", Title = L.T("Выберите архив дополнения"), CheckFileExists = true };
                    if (dialog.ShowDialog(this) != true) return;
                    addonArchives[id] = dialog.FileName;
                    archiveInfo.Text = L.T("Архив: ") + System.IO.Path.GetFileName(dialog.FileName);
                }), 7);
                var availableInfo = Text("", 13, Muted); Add(card, availableInfo, 7);
                var compatibilityInfo = Text("", 13, Accent); Add(card, compatibilityInfo, 6);
                var install = Button(L.T("Скачать и установить"), () => { }, "Primary");
                var localInstall = Button(L.T("Установить из ZIP вручную"), () => { });
                var remove = Button(L.T("Удалить / восстановить файлы"), () => { });
                refreshers.Add(() => {
                    string executable; var selected = addonExecutables.TryGetValue(game.Code, out executable);
                    bool managed = false;
                    try { if (selected) managed = GraphicsAddons.Installed(GraphicsAddons.Bin(game, executable), id); }
                    catch (Exception error) { state.Text = error.Message; install.IsEnabled = false; remove.IsEnabled = false; return; }
                    var package = graphicsCatalog == null ? null : graphicsCatalog.packages.Find(p => p.id == id && System.Array.IndexOf(p.games, game.Code) >= 0);
                    var installedVersion = managed ? GraphicsAddons.State(GraphicsAddons.Bin(game, executable), id).Version : null;
                    state.Text = managed ? (installedVersion == null ? L.T("Установлено через TruckKit.") : L.T("Установленная версия: ") + installedVersion) : L.T("Нет записи об установке через TruckKit. Уже существующие файлы будут сохранены перед заменой.");
                    availableInfo.Text = package == null ? L.T("Нет данных о версии на сайте.") : L.T("Доступная версия: ") + package.version;
                    var versions = package == null ? null : package.gameVersions;
                    compatibilityInfo.Text = L.T("Установка для: ") + AddonGameLabel(game) +
                        (versions != null && versions.Length > 0 ? " · " + L.T("Версии игры: ") + string.Join(", ", versions) : id == "snowymoon" ? " · " + L.T("Версии игры: ") + "1.62" : "");
                    var hasSnowymoon = selected && (id == "snowymoon" || GraphicsAddons.HasSnowymoon(GraphicsAddons.Bin(game, executable)));
                    localInstall.IsEnabled = selected && hasSnowymoon && (id != "nvngx_dlss" || gpuSupport != null && gpuSupport.Rtx);
                    var identical = managed && package != null && string.Equals(GraphicsAddons.State(GraphicsAddons.Bin(game, executable), id).ArchiveHash, package.sha256, StringComparison.OrdinalIgnoreCase) && AddonCatalog.Matches(GraphicsAddons.Bin(game, executable), package);
                    install.IsEnabled = localInstall.IsEnabled && package != null && !identical;
                    install.Content = identical ? L.T("Установлена версия с сайта") : managed ? L.T("Скачать и обновить") : L.T("Скачать и установить");
                    if (selected && !hasSnowymoon) state.Text = L.T("Сначала установите Snowymoon.");
                    remove.IsEnabled = selected && managed;
                });
                install.Click += async (s, e) => {
                    string executable; if (!addonExecutables.TryGetValue(game.Code, out executable) || graphicsCatalog == null) return;
                    var package = graphicsCatalog.packages.Find(p => p.id == id && System.Array.IndexOf(p.games, game.Code) >= 0);
                    if (package == null) return;
                    if (MessageBox.Show(this, L.T("Скачать и установить дополнение с сайта? Перед заменой файлов будет создан бекап.") + "\n\n" + title + " " + package.version + "\n" + executable,
                        "Quper TruckKit — " + AddonGameLabel(game), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                    await Work(L.T("Скачиваю и устанавливаю дополнение…"), () => AddonCatalog.Install(game, executable, package, gpuSupport != null && gpuSupport.Rtx), path => {
                        refresh(); SetStatus(path == null ? L.T("Уже установлены те же файлы.") : L.T("Дополнение установлено. Бекап доступен внизу окна."), Accent, path);
                    });
                };
                localInstall.Click += async (s, e) => {
                    string executable; if (!addonExecutables.TryGetValue(game.Code, out executable)) return;
                    string archive;
                    if (!addonArchives.TryGetValue(id, out archive)) archive = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "packages", id + ".zip");
                    if (!System.IO.File.Exists(archive)) {
                        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "ZIP|*.zip", Title = L.T("Выберите архив дополнения"), CheckFileExists = true };
                        if (dialog.ShowDialog(this) != true) return;
                        archive = dialog.FileName;
                    }
                    addonArchives[id] = archive;
                    archiveInfo.Text = L.T("Архив: ") + System.IO.Path.GetFileName(archive);
                    if (MessageBox.Show(this, L.T("Установить дополнение? Перед заменой файлов будет создан бекап.") + "\n\n" + title + "\n" + archive + "\n" + executable,
                        "Quper TruckKit — " + AddonGameLabel(game), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                    await Work(L.T("Устанавливаю дополнение…"), () => GraphicsAddons.Install(game, executable, id, archive, gpuSupport != null && gpuSupport.Rtx), path => {
                        refresh(); SetStatus(path == null ? L.T("Уже установлены те же файлы.") : L.T("Дополнение установлено. Бекап доступен внизу окна."), Accent, path);
                    });
                };
                remove.Click += async (s, e) => {
                    string executable; if (!addonExecutables.TryGetValue(game.Code, out executable)) return;
                    if (MessageBox.Show(this, L.T("Удалить файлы дополнения и восстановить файлы, существовавшие до установки? Изменённые вручную файлы автоматически не удаляются.") + "\n\n" + title,
                        "Quper TruckKit — " + AddonGameLabel(game), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                    await Work(L.T("Восстанавливаю файлы…"), () => GraphicsAddons.Remove(game, executable, id), path => {
                        refresh(); SetStatus(L.T("Дополнение удалено, предыдущие файлы восстановлены."), Accent, path);
                    });
                };
                Add(card, install, 10); Add(localOptions, localInstall, 7);
                Add(card, new Expander { Header = L.T("Дополнительно: свой ZIP"), Content = localOptions }, 7);
                Add(card, remove, 7); Add(panel, Box(card, 16), 12);
            }
            Add(panel, FooterLink(L.T("Инструкция Snowymoon ↗"), "https://snowymoon.io/"), 10);
            Add(content, Box(panel), 14);
            refresh();
            // WMI enumeration runs away from the UI thread, including systems with multiple adapters.
            panel.Loaded += async (s, e) => { if (gpuSupport == null) await detect(); else { adapter.Text = string.Join(" · ", gpuSupport.Names) + "\n" + (gpuSupport.Rtx ? L.T("NVIDIA RTX обнаружена. Для DLSS игра должна использовать именно эту видеокарту.") : L.T("DLSS недоступен: совместимая NVIDIA RTX не обнаружена.")); refresh(); } };
            panel.Loaded += async (s, e) => await fetchCatalog();
        }
        private GitHubRelease truckKitRelease;
        private bool checkingTruckKit;
        private async Task InstallTruckKit(GitHubRelease release) {
            var prepared = false;
            await Work(L.T("Скачиваю обновление TruckKit и проверяю SHA-256…"), () => {
                TruckKitUpdater.Prepare(release);
                return null;
            }, ignored => prepared = true);
            if (prepared) Application.Current.Shutdown();
        }
        private async Task CheckTruckKit(bool manual) {
            if (checkingTruckKit) return;
            checkingTruckKit = true;
            try {
                var release = await Task.Run(() => GitHubReleases.Latest(GitHubReleases.TruckKit));
                var available = GitHubReleases.VersionOf(release.tag_name);
                if (available == null) throw new InvalidOperationException(L.T("Не удалось прочитать стабильный релиз."));
                var previous = truckKitRelease;
                truckKitRelease = available > TruckKitUpdater.InstalledVersion ? release : null;
                if (page == 9 && (manual || previous != truckKitRelease)) ShowPage(page);
                if (truckKitRelease != null) {
                    SetStatus(L.T("Доступно обновление TruckKit: ") + release.tag_name + L.T(". Откройте раздел «Дополнения и обновления»."), Accent);
                } else if (manual) SetStatus(L.T("Установлена актуальная версия TruckKit."), Accent);
            } catch (Exception error) { if (manual) SetStatus(L.T("Не удалось проверить обновления: ") + error.Message, Warn); }
            finally { checkingTruckKit = false; }
        }
    }
}
