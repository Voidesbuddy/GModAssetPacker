using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GModAssetPacker.Core.Filters;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Packers;
using GModAssetPacker.Core.Resolvers;
using GModAssetPacker.Core.Scanners;
using GModAssetPacker.Core.Updates;
using GModAssetPacker.UI.Services;

namespace GModAssetPacker.UI.ViewModels;

/// <summary>
/// Главная ViewModel приложения. Связывает интерфейс с конвейером ядра:
/// разбор карты → поиск файлов в игре → отбор того, что нужно упаковать,
/// плюс проверка обновлений через GitHub.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    /// <summary>Сколько держать на экране сообщение «обновлений нет».</summary>
    private static readonly TimeSpan NoticeAutoHideDelay = TimeSpan.FromSeconds(7);

    private readonly IFileDialogService _shell;
    private readonly MapScanner _mapScanner = new();
    private readonly IUpdateChecker _updateChecker;
    private readonly UpdateInstaller _updateInstaller;

    private GamePathResolver? _resolver;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _noticeCts;
    private CancellationTokenSource? _settingsCts;
    private UpdateRelease? _pendingRelease;
    private bool _restoringSettings;
    private bool _disposed;

    /// <summary>Свойства, изменение которых нужно запомнить между запусками.</summary>
    private static readonly HashSet<string> PersistedProperties = new(StringComparer.Ordinal)
    {
        nameof(SourcePath),
        nameof(GamePath),
        nameof(OutputPath),
        nameof(Target),
        nameof(ExcludeStockContent),
        nameof(IncludeMaterials),
        nameof(IncludeModels),
        nameof(IncludeSounds),
        nameof(SearchByName),
        nameof(RevealOutputWhenDone),
    };

    /// <summary>Программа готова закрыться, чтобы установщик подменил файл.</summary>
    public event EventHandler? RestartForUpdateRequested;

    /// <summary>Конструктор для дизайнера (Blend/VS) — без параметров, чтобы работал DesignInstance.</summary>
    public MainViewModel()
        : this(new FileDialogService(), CreateDefaultUpdateChecker(), new UpdateInstaller())
    {
    }

    /// <summary>Основной конструктор: зависимости приходят извне (позже — из DI-контейнера).</summary>
    public MainViewModel(IFileDialogService shell, IUpdateChecker updateChecker, UpdateInstaller updateInstaller)
    {
        _shell = shell;
        _updateChecker = updateChecker;
        _updateInstaller = updateInstaller;

        Assets.CollectionChanged += OnAssetsCollectionChanged;
        ExtraFolders.CollectionChanged += OnExtraFoldersChanged;

        RestoreSettings();
    }

    /// <summary>
    /// Возвращает пути и фильтры, выбранные в прошлый раз.
    /// </summary>
    /// <remarks>
    /// На время восстановления сохранение отключено: иначе каждое присвоение
    /// запускало бы запись файла настроек.
    /// </remarks>
    private void RestoreSettings()
    {
        var settings = AppSettingsStore.Load(out var problem);

        if (problem is not null)
        {
            AppLog.Warn($"Настройки не прочитаны: {problem}");
        }

        _restoringSettings = true;

        try
        {
            SourcePath = settings.SourcePath;
            GamePath = settings.GamePath;
            OutputPath = settings.OutputPath;
            Target = settings.Target;
            ExcludeStockContent = settings.ExcludeStockContent;
            IncludeMaterials = settings.IncludeMaterials;
            IncludeModels = settings.IncludeModels;
            IncludeSounds = settings.IncludeSounds;
            SearchByName = settings.SearchByName;
            RevealOutputWhenDone = settings.RevealOutputWhenDone;

            ExtraFolders.Clear();
            foreach (var folder in settings.ExtraFolders.Where(static f => !string.IsNullOrWhiteSpace(f)))
            {
                ExtraFolders.Add(folder);
            }
        }
        finally
        {
            _restoringSettings = false;
        }

        AppLog.Info($"Настройки прочитаны: {AppSettingsStore.DefaultPath}");
        AppLog.Info($"  исходник карты: {(SourcePath.Length == 0 ? "не задан" : SourcePath)}");
        AppLog.Info($"  папка игры: {(GamePath.Length == 0 ? "не задана" : GamePath)}");
        AppLog.Info($"  папка результата: {(OutputPath.Length == 0 ? "не задана" : OutputPath)}");
        AppLog.Info($"  своих папок: {ExtraFolders.Count}");
        AppLog.Info($"  способ упаковки: {Target.ToDisplayName()}");

        if (SourcePath.Length > 0 || GamePath.Length > 0 || OutputPath.Length > 0)
        {
            StatusText = "Пути восстановлены из прошлого запуска. Нажмите «Сканировать».";
        }
    }

    /// <summary>Собирает текущее состояние для сохранения.</summary>
    private AppSettings CaptureSettings() => new()
    {
        SourcePath = SourcePath,
        GamePath = GamePath,
        OutputPath = OutputPath,
        ExtraFolders = [.. ExtraFolders],
        Target = Target,
        ExcludeStockContent = ExcludeStockContent,
        IncludeMaterials = IncludeMaterials,
        IncludeModels = IncludeModels,
        IncludeSounds = IncludeSounds,
        SearchByName = SearchByName,
        RevealOutputWhenDone = RevealOutputWhenDone,
    };

    /// <summary>
    /// Сохраняет настройки с небольшой задержкой.
    /// </summary>
    /// <remarks>
    /// Путь в поле ввода набирается посимвольно, поэтому запись откладывается: иначе
    /// файл переписывался бы на каждое нажатие клавиши.
    /// </remarks>
    private void ScheduleSettingsSave()
    {
        if (_restoringSettings || _disposed)
        {
            return;
        }

        _settingsCts?.Cancel();
        _settingsCts?.Dispose();

        var cts = new CancellationTokenSource();
        _settingsCts = cts;
        var snapshot = CaptureSettings();

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (AppSettingsStore.Save(snapshot, out var problem))
                {
                    AppLog.Detail($"Настройки сохранены: {AppSettingsStore.DefaultPath}");
                }
                else
                {
                    AppLog.Warn($"Настройки не сохранены: {problem}");
                }
            },
            cts.Token);
    }

    /// <summary>Сохраняет настройки немедленно, не дожидаясь задержки.</summary>
    private void SaveSettingsNow()
    {
        _settingsCts?.Cancel();

        if (AppSettingsStore.Save(CaptureSettings(), out var problem))
        {
            AppLog.Info($"Настройки сохранены при выходе: {AppSettingsStore.DefaultPath}");
        }
        else
        {
            AppLog.Warn($"Настройки не сохранены: {problem}");
        }
    }

    private void OnExtraFoldersChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleSettingsSave();

    /// <summary>Проверяльщик обновлений, которым пользуется окно.</summary>
    private static GitHubUpdateChecker CreateDefaultUpdateChecker()
        => new(typeof(MainViewModel).Assembly.GetName().Version ?? new Version(0, 1, 0));

    /// <summary>Найденные ассеты — то, что видно в таблице.</summary>
    public ObservableCollection<AssetItem> Assets { get; } = [];

    /// <summary>Замечания разбора: битые ссылки, неизвестные значения, проблемы чтения.</summary>
    public ObservableCollection<string> Warnings { get; } = [];

    /// <summary>
    /// Где программа искала файлы: корни поиска с пометкой вида и признаком стандартного контента.
    /// Список нужен, когда ассеты не находятся: сразу видно, попала ли папка аддона в поиск.
    /// </summary>
    public ObservableCollection<string> SearchSources { get; } = [];

    //  ===========================  Пути  ===========================

    /// <summary>Исходник карты: файл <c>.vmf</c> или <c>.bsp</c>.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private string _sourcePath = string.Empty;

    /// <summary>Папка установленного Garry's Mod — по ней ищутся файлы ассетов.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private string _gamePath = string.Empty;

    /// <summary>Куда складывать результат (папка аддона; для режима «в .bsp» не обязательна).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PackCommand))]
    private string _outputPath = string.Empty;

    /// <summary>Режим упаковки: папка аддона или LUMP_PAKFILE внутри карты.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PackToAddonFolder))]
    [NotifyPropertyChangedFor(nameof(EmbedInBsp))]
    [NotifyPropertyChangedFor(nameof(TargetDescription))]
    [NotifyCanExecuteChangedFor(nameof(PackCommand))]
    private PackTarget _target = PackTarget.AddonFolder;

    //  ===========================  Состояние  ===========================

    /// <summary>Идёт длительная операция (сканирование, поиск, упаковка).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(PackCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAssetsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveAssetCommand))]
    private bool _isBusy;

    /// <summary>Строка состояния внизу окна.</summary>
    [ObservableProperty]
    private string _statusText = "Выберите исходник карты (.vmf или .bsp) и папку Garry's Mod.";

    /// <summary>Прогресс 0..100.</summary>
    [ObservableProperty]
    private double _progressValue;

    /// <summary>Неопределённый прогресс — для этапов без общего количества.</summary>
    [ObservableProperty]
    private bool _progressIsIndeterminate;

    /// <summary>Выделенный в таблице ассет.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveAssetCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevealAssetCommand))]
    private AssetItem? _selectedAsset;

    //  ===========================  Опции  ===========================

    /// <summary>Исключать стандартный контент (HL2, CS:S, сам Garry's Mod).</summary>
    [ObservableProperty]
    private bool _excludeStockContent = true;

    /// <summary>Включать материалы (VMT) и текстуры (VTF).</summary>
    [ObservableProperty]
    private bool _includeMaterials = true;

    /// <summary>Включать модели (MDL и компаньоны).</summary>
    [ObservableProperty]
    private bool _includeModels = true;

    /// <summary>Включать звуки.</summary>
    [ObservableProperty]
    private bool _includeSounds = true;

    /// <summary>
    /// Искать файлы по имени, когда точный путь из карты не совпал.
    /// </summary>
    /// <remarks>
    /// Работает как поиск в проводнике: если аддон распакован с другой структурой каталогов,
    /// файл всё равно найдётся по имени. Стоит это лишнего прохода по контенту при сканировании,
    /// поэтому переключатель вынесен в интерфейс.
    /// </remarks>
    [ObservableProperty]
    private bool _searchByName = true;

    /// <summary>Папки, указанные вручную: проверяются в первую очередь.</summary>
    public ObservableCollection<string> ExtraFolders { get; } = [];

    /// <summary>Выделенная дополнительная папка.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveExtraFolderCommand))]
    private string? _selectedExtraFolder;

    /// <summary>Открыть проводник после успешной упаковки.</summary>
    [ObservableProperty]
    private bool _revealOutputWhenDone = true;

    //  ===========================  Вычисляемые свойства  ===========================

    /// <summary>Обратная сторона <see cref="IsBusy"/>.</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>Есть ли что показывать в таблице.</summary>
    public bool HasAssets => Assets.Count > 0;

    /// <summary>Есть ли замечания.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Найдены ли места поиска (папки аддонов, архивы, mount.cfg).</summary>
    public bool HasSearchSources => SearchSources.Count > 0;

    /// <summary>Короткая сводка по источникам для интерфейса.</summary>
    public string SearchSourcesSummary => SearchSources.Count == 0
        ? "Ничего не найдено: укажите папку Garry's Mod с подпапкой garrysmod."
        : $"Мест поиска: {SearchSources.Count}";

    /// <summary>Всего ссылок на ассеты.</summary>
    public int TotalCount => Assets.Count;

    /// <summary>Найдено в кастомном контенте — можно упаковывать.</summary>
    public int ResolvedCount => Assets.Count(static a => a.Status == AssetStatus.Resolved);

    /// <summary>Уже есть в стандартном контенте игры.</summary>
    public int StockCount => Assets.Count(static a => a.Status == AssetStatus.Stock);

    /// <summary>Не найдено или не читается.</summary>
    public int ProblemCount => Assets.Count(static a => a.IsProblem);

    /// <summary>Уже записано в контейнер.</summary>
    public int PackedCount => Assets.Count(static a => a.Status == AssetStatus.Packed);

    /// <summary>Сколько файлов реально попадёт в сборку с учётом фильтров.</summary>
    public int PackableCount
    {
        get
        {
            var types = AssetTypeFilter.FromFlags(IncludeMaterials, IncludeModels, IncludeSounds);
            var stock = new StockContentFilter(ExcludeStockContent, _resolver);

            return Assets.Count(asset => asset.Status == AssetStatus.Resolved
                                         && types.ShouldInclude(asset)
                                         && stock.ShouldInclude(asset));
        }
    }

    /// <summary>Двусторонняя привязка для переключателя «Аддон (папка)».</summary>
    public bool PackToAddonFolder
    {
        get => Target == PackTarget.AddonFolder;
        set
        {
            if (value)
            {
                Target = PackTarget.AddonFolder;
            }
        }
    }

    /// <summary>Двусторонняя привязка для переключателя «Внутрь .bsp».</summary>
    public bool EmbedInBsp
    {
        get => Target == PackTarget.EmbeddedBsp;
        set
        {
            if (value)
            {
                Target = PackTarget.EmbeddedBsp;
            }
        }
    }

    /// <summary>Пояснение к выбранному режиму упаковки.</summary>
    public string TargetDescription => Target.ToDescription();

    /// <summary>Версия сборки для шапки окна.</summary>
    public static string VersionText
        => $"v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.1.0"}";

    //  ===========================  Команды: пути  ===========================

    /// <summary>Выбор исходника карты.</summary>
    [RelayCommand]
    private void BrowseSource()
    {
        const string filter =
            "Карты Source (*.vmf;*.bsp)|*.vmf;*.bsp|"
            + "Исходники VMF (*.vmf)|*.vmf|"
            + "Скомпилированные карты (*.bsp)|*.bsp|"
            + "Все файлы (*.*)|*.*";

        var picked = _shell.PickFile("Выберите исходник карты", filter, SourcePath);
        if (picked is not null)
        {
            SourcePath = picked;
            StatusText = $"Источник: {picked}";
            AppLog.Info($"Выбран исходник карты: {picked}");
        }
        else
        {
            AppLog.Info("Выбор исходника карты отменён.");
        }
    }

    /// <summary>Выбор папки Garry's Mod.</summary>
    [RelayCommand]
    private void BrowseGamePath()
    {
        var picked = _shell.PickFolder("Выберите папку Garry's Mod (где лежит garrysmod)", GamePath);
        if (picked is not null)
        {
            GamePath = picked;
            ResetResolver();
            StatusText = $"Игра: {picked}";
            AppLog.Info($"Выбрана папка игры: {picked}");
        }
        else
        {
            AppLog.Info("Выбор папки игры отменён.");
        }
    }

    /// <summary>Выбор папки для аддона.</summary>
    [RelayCommand]
    private void BrowseOutput()
    {
        var picked = _shell.PickFolder("Выберите папку результата", OutputPath);
        if (picked is not null)
        {
            OutputPath = picked;
            StatusText = $"Папка результата: {picked}";
            AppLog.Info($"Выбрана папка результата: {picked}");
        }
        else
        {
            AppLog.Info("Выбор папки результата отменён.");
        }
    }

    /// <summary>Показать папку результата в проводнике.</summary>
    [RelayCommand(CanExecute = nameof(HasOutputPath))]
    private void RevealOutput() => _shell.RevealInExplorer(OutputPath);

    /// <summary>Открывает папку с журналами в проводнике.</summary>
    [RelayCommand]
    private void OpenLogFolder()
    {
        var directory = AppLog.LogDirectory;

        if (string.IsNullOrWhiteSpace(directory))
        {
            StatusText = "Журнал ещё не создан.";
            return;
        }

        _shell.RevealInExplorer(directory);
        StatusText = $"Журналы: {directory}";
    }

    /// <summary>Добавить папку с контентом, если автоматический поиск её не находит.</summary>
    [RelayCommand]
    private void AddExtraFolder()
    {
        var picked = _shell.PickFolder("Выберите папку с аддонами или контентом", GamePath);

        if (picked is null)
        {
            return;
        }

        if (ExtraFolders.Contains(picked, StringComparer.OrdinalIgnoreCase))
        {
            StatusText = "Эта папка уже добавлена.";
            return;
        }

        ExtraFolders.Add(picked);
        StatusText = $"Добавлена папка: {picked}";
    }

    /// <summary>Убрать папку из списка дополнительных.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveExtraFolder))]
    private void RemoveExtraFolder()
    {
        if (SelectedExtraFolder is null)
        {
            return;
        }

        var removed = SelectedExtraFolder;
        ExtraFolders.Remove(removed);
        StatusText = $"Убрана папка: {removed}";
    }

    private bool CanRemoveExtraFolder() => SelectedExtraFolder is not null;

    //  ===========================  Команды: работа  ===========================

    /// <summary>Разбор карты и поиск файлов ассетов в игре.</summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _cts.Token;

        IsBusy = true;
        ProgressValue = 0;
        ProgressIsIndeterminate = true;
        Warnings.Clear();

        AppLog.Section("Сканирование");
        AppLog.Info($"Исходник карты: {SourcePath}");
        AppLog.Info($"Папка игры: {(string.IsNullOrWhiteSpace(GamePath) ? "не указана" : GamePath)}");
        AppLog.Info($"Способ упаковки: {Target.ToDisplayName()}");
        AppLog.Info($"Папки, указанные вручную: {(ExtraFolders.Count == 0 ? "нет" : string.Join(", ", ExtraFolders))}");

        try
        {
            var progress = new Progress<ScanProgress>(OnProgress);

            var outcome = await _mapScanner.ScanAsync(SourcePath, progress, token).ConfigureAwait(true);

            Assets.Clear();
            foreach (var asset in outcome.Assets)
            {
                Assets.Add(asset);
            }

            foreach (var warning in outcome.Result.Warnings)
            {
                Warnings.Add(warning);
            }

            OnPropertyChanged(nameof(HasWarnings));

            AppLog.Info($"Разобрано: сущностей {outcome.Result.EntityCount}, граней {outcome.Result.BrushFaceCount}, "
                        + $"уникальных ассетов {outcome.Assets.Count}.");

            AppLog.Section("Ссылки, найденные в карте");

            foreach (var asset in outcome.Assets)
            {
                AppLog.Detail($"{asset.TypeCode,-5} {asset.LogicalPath}  ← {string.Join(", ", asset.ReferencedBy)}");
            }

            foreach (var warning in outcome.Result.Warnings)
            {
                AppLog.Warn($"Разбор карты: {warning}");
            }

            StatusText = $"Разобрано: сущностей {outcome.Result.EntityCount}, граней {outcome.Result.BrushFaceCount}, "
                         + $"уникальных ассетов {outcome.Assets.Count}.";

            if (outcome.Result.EmbeddedFiles.Count > 0)
            {
                Warnings.Add($"В карте уже есть упакованные файлы: {outcome.Result.EmbeddedFiles.Count}.");
                AppLog.Info($"В карте уже упаковано файлов: {outcome.Result.EmbeddedFiles.Count}.");

                foreach (var embedded in outcome.Result.EmbeddedFiles)
                {
                    AppLog.Detail($"уже в карте: {embedded}");
                }
            }

            if (string.IsNullOrWhiteSpace(GamePath))
            {
                StatusText += " Укажите папку Garry's Mod, чтобы проверить наличие файлов.";
                AppLog.Warn("Папка игры не указана — поиск файлов пропущен.");
                return;
            }

            await ResolveAssetsAsync(progress, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Операция отменена.";
            AppLog.Warn("Сканирование отменено пользователем.");
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка: {ex.Message}";
            Warnings.Add(ex.Message);
            OnPropertyChanged(nameof(HasWarnings));
            AppLog.Error("Ошибка при сканировании", ex);
        }
        finally
        {
            IsBusy = false;
            ProgressIsIndeterminate = false;
            ProgressValue = 0;
            _cts?.Dispose();
            _cts = null;
            RefreshCounters();
            AppLog.Info("Сканирование завершено.");
        }
    }

    /// <summary>
    /// Упаковка найденных ассетов в папку аддона или внутрь <c>.bsp</c>.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPack))]
    private async Task PackAsync(CancellationToken cancellationToken)
    {
        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _cts.Token;

        IsBusy = true;
        ProgressValue = 0;
        ProgressIsIndeterminate = false;

        try
        {
            var sources = BuildPackSources();

            AppLog.Section("Упаковка");
            AppLog.Info($"Способ: {Target.ToDisplayName()}");
            AppLog.Info($"Файлов к записи: {sources.Count}");
            AppLog.Info(Target == PackTarget.AddonFolder
                ? $"Папка результата: {OutputPath}"
                : $"Карта: {SourcePath} → {ResolveBspOutputPath()}");

            if (sources.Count == 0)
            {
                StatusText = "Нечего упаковывать: нет найденных файлов, подходящих под фильтры.";
                AppLog.Warn("Нечего упаковывать: нет найденных файлов, подходящих под фильтры.");
                return;
            }

            // Режим записи в карту помечен как нестабильный: спрашиваем подтверждение,
            // чтобы случайное нажатие не испортило карту.
            if (Target.IsExperimental())
            {
                AppLog.Warn($"Выбран нестабильный режим: {Target.ToDisplayName()}.");

                if (!_shell.Confirm(
                        "Нестабильный режим",
                        $"Записать {sources.Count} файлов внутрь карты?\n\n"
                        + "Режим «Внутрь .bsp» помечен как нестабильный: программа перезаписывает "
                        + "оглавление карты. Если что-то пойдёт не так, движок откажется её загружать.\n\n"
                        + $"Результат будет сохранён отдельным файлом:\n{ResolveBspOutputPath()}\n\n"
                        + "Исходная карта не изменяется. Продолжить?"))
                {
                    StatusText = "Упаковка внутрь .bsp отменена пользователем.";
                    AppLog.Warn("Пользователь отменил запись в карту.");

                    // Отменяем до начала работы: выход через finally сбросит состояние.
                    return;
                }
            }

            foreach (var source in sources)
            {
                AppLog.Detail($"к записи: {source.Asset.LogicalPath}");
            }

            var progress = new Progress<PackProgress>(OnPackProgress);
            var result = Target == PackTarget.AddonFolder
                ? await new AddonFolderPacker().PackAsync(OutputPath, sources, progress, token).ConfigureAwait(true)
                : await BspPakPacker.PackAsync(SourcePath, ResolveBspOutputPath(), sources, progress, token).ConfigureAwait(true);

            foreach (var warning in result.Warnings)
            {
                Warnings.Add(warning);
                AppLog.Warn($"Упаковка: {warning}");
            }

            OnPropertyChanged(nameof(HasWarnings));

            AppLog.Section("Итог упаковки");
            AppLog.Info(result.Summary);
            AppLog.Info($"Результат: {result.OutputPath}");

            foreach (var file in result.WrittenFiles)
            {
                AppLog.Detail($"записан: {file}");
            }

            StatusText = $"Упаковка завершена. {result.Summary}";
            if (result.FailedCount > 0)
            {
                StatusText += $" Не удалось: {result.FailedCount}.";
            }

            if (RevealOutputWhenDone)
            {
                _shell.RevealInExplorer(result.OutputPath);
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Упаковка отменена.";
            AppLog.Warn("Упаковка отменена пользователем.");
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка упаковки: {ex.Message}";
            Warnings.Add(ex.Message);
            OnPropertyChanged(nameof(HasWarnings));
            AppLog.Error("Ошибка упаковки", ex);
        }
        finally
        {
            IsBusy = false;
            ProgressIsIndeterminate = false;
            ProgressValue = 0;
            _cts?.Dispose();
            _cts = null;
            RefreshCounters();
        }
    }

    /// <summary>Отмена текущей длительной операции.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Очистить список найденных ассетов.</summary>
    [RelayCommand(CanExecute = nameof(CanClearAssets))]
    private void ClearAssets()
    {
        Assets.Clear();
        Warnings.Clear();
        SearchSources.Clear();
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasSearchSources));
        OnPropertyChanged(nameof(SearchSourcesSummary));
        StatusText = "Список очищен.";
    }

    /// <summary>Убрать выделенный ассет из списка.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveAsset))]
    private void RemoveAsset()
    {
        if (SelectedAsset is null)
        {
            return;
        }

        var removed = SelectedAsset;
        Assets.Remove(removed);
        StatusText = $"Убран из списка: {removed.LogicalPath}";
    }

    /// <summary>Показать файл выделенного ассета в проводнике.</summary>
    [RelayCommand(CanExecute = nameof(CanRevealAsset))]
    private void RevealAsset()
    {
        if (SelectedAsset?.SourceFile is { Length: > 0 } file)
        {
            _shell.RevealInExplorer(file);
        }
    }

    //  ===========================  Внутреннее  ===========================

    /// <summary>Пишет в журнал, что нашлось, а что нет — построчно по каждому ассету.</summary>
    private void LogResolution(ResolutionSummary summary)
    {
        AppLog.Section("Результат поиска файлов");
        AppLog.Info($"Найдено: {summary.Resolved}, стандартных: {summary.Stock}, отсутствуют: {summary.Missing}, "
                    + $"из них по имени: {summary.NameMatched}.");
        AppLog.Info($"Ассетов в списке всего: {Assets.Count}, к упаковке: {PackableCount}.");

        if (summary.IncompleteModels > 0)
        {
            AppLog.Warn($"Моделей без обязательных частей: {summary.IncompleteModels}. "
                        + "В игре они не загрузятся: в консоли это «Failed load of .VVD data» "
                        + "и «Can't create physics object».");
        }

        foreach (var source in _resolver?.DescribeSources() ?? [])
        {
            AppLog.Detail($"источник: {source}");
        }

        AppLog.Section("Построчно по ассетам");

        foreach (var asset in Assets)
        {
            var where = asset.SourceFile is { Length: > 0 } file
                ? $" → {file}"
                : string.Empty;

            var note = asset.MatchNote is { Length: > 0 } ? $" ({asset.MatchNote})" : string.Empty;

            AppLog.Detail($"{asset.StatusText,-12} {asset.TypeCode,-5} {asset.LogicalPath}{note}{where}");
        }

        if (summary.ProblemList.Count > 0)
        {
            AppLog.Section("Из-за чего контент может не работать");

            foreach (var problem in summary.ProblemList)
            {
                AppLog.Warn(problem);
            }
        }
    }

    /// <summary>Второй проход: поиск файлов и раскрытие зависимостей материалов.</summary>
    private async Task ResolveAssetsAsync(IProgress<ScanProgress> progress, CancellationToken token)
    {
        var discovery = GameSearchPaths.Discover(GamePath, ExtraFolders);
        var searchPaths = discovery.Paths;

        AppLog.Section("Где искали");
        AppLog.Info($"Найдено мест поиска: {searchPaths.Count}");

        foreach (var note in discovery.Notes)
        {
            AppLog.Info($"пояснение: {note}");
        }

        foreach (var warning in discovery.Warnings)
        {
            AppLog.Warn(warning);
        }

        // Предупреждения видно сразу: чаще всего именно в них причина, почему ассеты не нашлись.
        foreach (var warning in discovery.Warnings)
        {
            Warnings.Add(warning);
        }

        OnPropertyChanged(nameof(HasWarnings));

        if (searchPaths.Count == 0)
        {
            Warnings.Add($"В «{GamePath}» не найдена папка garrysmod — поиск файлов пропущен.");
            OnPropertyChanged(nameof(HasWarnings));

            SearchSources.Clear();
            foreach (var note in discovery.Notes)
            {
                SearchSources.Add(note);
            }

            OnPropertyChanged(nameof(HasSearchSources));
            OnPropertyChanged(nameof(SearchSourcesSummary));
            return;
        }

        ResetResolver();

        // Открытие оглавлений архивов — дисковые операции, поэтому на пуле потоков.
        _resolver = await Task.Run(() => new GamePathResolver(searchPaths, SearchByName), token).ConfigureAwait(true);

        // Показываем, куда программа смотрела: без этого непонятно, почему ассеты «не найдены».
        SearchSources.Clear();

        foreach (var source in _resolver.DescribeSources())
        {
            SearchSources.Add(source);
        }

        foreach (var note in discovery.Notes)
        {
            SearchSources.Add(note);
        }

        OnPropertyChanged(nameof(HasSearchSources));
        OnPropertyChanged(nameof(SearchSourcesSummary));

        // Индекс по именам строится один раз и заметно ускоряет запасной поиск.
        if (SearchByName)
        {
            await Task.Run(() => _resolver.BuildIndex(progress, token), token).ConfigureAwait(true);

            AppLog.Info($"Индекс по именам файлов: {_resolver.IndexedFileCount} записей.");

            if (_resolver.IndexedFileCount > 0)
            {
                SearchSources.Add($"Индекс имён: {_resolver.IndexedFileCount} файлов.");
                OnPropertyChanged(nameof(SearchSourcesSummary));
            }
        }

        var service = new AssetResolutionService(_resolver);
        var summary = await service.ResolveAsync(Assets, progress, token).ConfigureAwait(true);

        foreach (var dependency in summary.Dependencies)
        {
            Assets.Add(dependency);
        }

        // То, из-за чего контент не заработает в игре, показываем сразу: модель без данных вершин
        // или повреждённый материал снаружи выглядят нормально.
        foreach (var problem in summary.ProblemList)
        {
            Warnings.Add(problem);
        }

        if (summary.ProblemList.Count > 0)
        {
            OnPropertyChanged(nameof(HasWarnings));
        }

        LogResolution(summary);

        await Task.Run(
            () => _resolver.PreloadArchives(),
            token).ConfigureAwait(true);

        StatusText = $"Найдено: {summary.Resolved}, стандартных: {summary.Stock}, отсутствуют: {summary.Missing}"
                     + $"; мест поиска: {_resolver.RootCount}, архивов: {_resolver.ArchiveCount}."
                     + $" К упаковке: {PackableCount}.";

        if (summary.NameMatched > 0)
        {
            StatusText += $" По имени найдено: {summary.NameMatched} — раскладка папок отличалась от путей в карте.";
        }

        if (summary.IncompleteModels > 0)
        {
            StatusText += $" Моделей без частей: {summary.IncompleteModels} — в игре они не загрузятся.";
        }

        OnPropertyChanged(nameof(PackableCount));
        PackCommand.NotifyCanExecuteChanged();
    }

    private void ResetResolver()
    {
        _resolver?.Dispose();
        _resolver = null;
    }

    /// <summary>
    /// Отбирает файлы для упаковки: найденные, проходящие фильтры, с доступным содержимым.
    /// </summary>
    private List<PackSource> BuildPackSources()
    {
        var types = AssetTypeFilter.FromFlags(IncludeMaterials, IncludeModels, IncludeSounds);
        var stock = new StockContentFilter(ExcludeStockContent, _resolver);
        var sources = new List<PackSource>();

        foreach (var asset in Assets)
        {
            if (asset.Status != AssetStatus.Resolved || !types.ShouldInclude(asset) || !stock.ShouldInclude(asset))
            {
                continue;
            }

            // Файл может лежать в VPK — тогда читаем через резолвер, иначе прямо с диска.
            var resolved = _resolver?.Resolve(asset.LogicalPath);

            if (resolved is not null)
            {
                sources.Add(new PackSource(asset, resolved.OpenRead));
                continue;
            }

            if (asset.SourceFile is { Length: > 0 } path && File.Exists(path))
            {
                sources.Add(new PackSource(asset, () => File.OpenRead(path)));
            }
        }

        return sources;
    }

    /// <summary>Куда писать карту: в папку результата или рядом с исходником, но не поверх него.</summary>
    private string ResolveBspOutputPath()
    {
        var fileName = Path.GetFileName(SourcePath);
        var sourceFull = Path.GetFullPath(SourcePath);

        if (!string.IsNullOrWhiteSpace(OutputPath))
        {
            var candidate = Path.GetFullPath(Path.Combine(OutputPath, fileName));

            return string.Equals(candidate, sourceFull, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(OutputPath, Path.GetFileNameWithoutExtension(fileName) + ".packed.bsp")
                : candidate;
        }

        var directory = Path.GetDirectoryName(sourceFull) ?? ".";
        return Path.Combine(directory, Path.GetFileNameWithoutExtension(fileName) + ".packed.bsp");
    }

    /// <summary>Обновляет строку состояния и прогресс при упаковке.</summary>
    private void OnPackProgress(PackProgress progress)
    {
        StatusText = progress.Detail is { Length: > 0 }
            ? $"{progress.Stage}: {progress.Detail}"
            : progress.Stage;

        ProgressIsIndeterminate = progress.Total == 0;
        ProgressValue = progress.Percent;
    }

    /// <summary>Обновляет строку состояния по мере разбора.</summary>
    private void OnProgress(ScanProgress progress)
    {
        StatusText = string.IsNullOrEmpty(progress.Detail)
            ? progress.Stage
            : $"{progress.Stage}: {progress.Detail}";

        if (progress.Percent is { } percent)
        {
            ProgressIsIndeterminate = false;
            ProgressValue = percent;
        }
        else
        {
            ProgressIsIndeterminate = true;
        }
    }

    private void RefreshCounters()
    {
        OnPropertyChanged(nameof(HasAssets));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ResolvedCount));
        OnPropertyChanged(nameof(StockCount));
        OnPropertyChanged(nameof(ProblemCount));
        OnPropertyChanged(nameof(PackedCount));
        OnPropertyChanged(nameof(PackableCount));

        ClearAssetsCommand.NotifyCanExecuteChanged();
        PackCommand.NotifyCanExecuteChanged();
    }

    private void OnAssetsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshCounters();

    /// <inheritdoc />
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // Фильтры меняют только счётчик «к упаковке» — статусы ассетов остаются как есть.
        if (e.PropertyName is nameof(ExcludeStockContent) or nameof(IncludeMaterials)
            or nameof(IncludeModels) or nameof(IncludeSounds))
        {
            OnPropertyChanged(nameof(PackableCount));
            PackCommand.NotifyCanExecuteChanged();
        }

        // Пути и фильтры запоминаем, чтобы не выбирать их заново при следующем запуске.
        if (e.PropertyName is not null && PersistedProperties.Contains(e.PropertyName))
        {
            ScheduleSettingsSave();
        }
    }

    //  ===========================  Обновления  ===========================

    /// <summary>Показано ли всплывающее уведомление внизу окна.</summary>
    [ObservableProperty]
    private bool _isUpdateNoticeVisible;

    /// <summary>Вид уведомления — задаёт его цвет.</summary>
    [ObservableProperty]
    private NoticeKind _updateNoticeKind = NoticeKind.Info;

    /// <summary>Заголовок уведомления.</summary>
    [ObservableProperty]
    private string _updateNoticeTitle = string.Empty;

    /// <summary>Текст уведомления.</summary>
    [ObservableProperty]
    private string _updateNoticeMessage = string.Empty;

    /// <summary>Найдено обновление: показываем кнопки «Обновить» и «Подробнее».</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _updateAvailable;

    /// <summary>Идёт проверка обновлений.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isCheckingForUpdates;

    /// <summary>Идёт скачивание и подготовка обновления.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _isUpdating;

    /// <summary>Прогресс скачивания обновления, 0..100.</summary>
    [ObservableProperty]
    private double _updateProgress;

    /// <summary>
    /// Итог последней проверки — висит в шапке окна, пока не будет новой проверки.
    /// </summary>
    /// <remarks>
    /// Нужен потому, что уведомление об отсутствии обновлений скрывается само: без этой строки
    /// легко не заметить, что проверка вообще была.
    /// </remarks>
    [ObservableProperty]
    private string _updateCheckSummary = string.Empty;

    //  ===========================  Команды: обновления  ===========================

    /// <summary>
    /// Спрашивает GitHub о последнем релизе и показывает уведомление внизу окна.
    /// </summary>
    /// <remarks>
    /// Вызывается автоматически через пять секунд после запуска и вручную кнопкой в шапке.
    /// Исключений не бросает: неудачная проверка — это тоже уведомление.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        IsCheckingForUpdates = true;

        try
        {
            AppLog.Info("Проверка обновлений на GitHub…");

            var result = await _updateChecker.CheckAsync(cancellationToken).ConfigureAwait(true);

            AppLog.Info($"Проверка обновлений: {result.Status}. {result.Message}");

            _pendingRelease = result.Release;
            UpdateAvailable = result.HasUpdate;

            if (result.Release is { } found)
            {
                AppLog.Info($"Релиз: {found.TagName}, архив: {found.AssetName} ({found.SizeText}), "
                            + $"ссылка: {found.DownloadUrl}");
            }

            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Release is { } release:
                    UpdateNoticeKind = NoticeKind.Warning;
                    UpdateNoticeTitle = $"Доступна версия {release.VersionText}";
                    UpdateNoticeMessage = release.CanDownload
                        ? $"У вас {result.CurrentVersion.ToString(3)}. Архив {release.SizeText} — можно обновиться прямо отсюда."
                        : $"У вас {result.CurrentVersion.ToString(3)}. Скачать можно на странице релиза.";
                    UpdateCheckSummary = $"доступна {release.VersionText}";
                    break;

                case UpdateCheckStatus.UpToDate:
                    UpdateNoticeKind = NoticeKind.Success;
                    UpdateNoticeTitle = "Обновлений нет";
                    UpdateNoticeMessage = result.Message;
                    UpdateCheckSummary = $"обновлений нет · проверено {DateTime.Now:HH:mm}";
                    break;

                default:
                    UpdateNoticeKind = NoticeKind.Error;
                    UpdateNoticeTitle = "Не удалось проверить обновления";
                    UpdateNoticeMessage = result.Message;
                    UpdateCheckSummary = "проверка не удалась";
                    break;
            }

            ShowNotice(autoHide: result.Status == UpdateCheckStatus.UpToDate);
        }
        catch (OperationCanceledException)
        {
            // Проверку отменили — уведомление не показываем.
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    /// <summary>
    /// Скачивает обновление, распаковывает его и передаёт эстафету скрипту замены.
    /// </summary>
    /// <remarks>
    /// Работающий <c>.exe</c> нельзя перезаписать на месте, поэтому после запуска скрипта
    /// приложение закрывается: скрипт дождётся выхода, подменит файл и запустит новую версию.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdateAsync(CancellationToken cancellationToken)
    {
        if (_pendingRelease is null)
        {
            return;
        }

        IsUpdating = true;
        UpdateNoticeKind = NoticeKind.Info;
        UpdateNoticeTitle = "Обновление";
        UpdateNoticeMessage = "Скачиваем архив…";
        UpdateProgress = 0;

        AppLog.Section("Установка обновления");
        AppLog.Info($"Новая версия: {_pendingRelease.TagName}, архив: {_pendingRelease.AssetName}");

        try
        {
            var progress = new Progress<double>(value =>
            {
                UpdateProgress = value * 100;
                UpdateNoticeMessage = $"Скачано {value:P0}";
            });

            var archive = await _updateInstaller
                .DownloadAsync(_pendingRelease, UpdateInstaller.DefaultDownloadDirectory, progress, cancellationToken)
                .ConfigureAwait(true);

            AppLog.Info($"Архив скачан: {archive}");

            UpdateNoticeTitle = "Установка";
            UpdateNoticeMessage = "Распаковываем…";

            var updateDirectory = GetUpdateDirectory();
            var newExecutable = await Task
                .Run(() => UpdateInstaller.Extract(archive, updateDirectory), cancellationToken)
                .ConfigureAwait(true);

            AppLog.Info($"Распаковано в: {updateDirectory}");
            AppLog.Info($"Новый файл программы: {newExecutable}");

            var currentExecutable = Environment.ProcessPath;

            if (string.IsNullOrEmpty(currentExecutable))
            {
                throw new InvalidOperationException("Не удалось определить путь к запущенному файлу программы.");
            }

            var script = UpdateInstaller.WriteScript(
                new UpdaterScript(
                    currentExecutable,
                    newExecutable,
                    Environment.ProcessId,
                    RestartApplication: true,
                    FallbackDirectory: UpdateInstaller.DefaultDownloadDirectory),
                updateDirectory);

            AppLog.Info($"Скрипт замены: {script}");
            AppLog.Info($"Заменяемый файл: {currentExecutable}, идентификатор процесса: {Environment.ProcessId}");

            UpdateNoticeTitle = "Почти готово";
            UpdateNoticeMessage = "Программа закроется, заменит файл и запустится заново.";
            UpdateNoticeKind = NoticeKind.Success;

            UpdateInstaller.Run(script);

            // Даём уведомлению мелькнуть и уступаем место установщику.
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(true);
            RestartForUpdateRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            UpdateNoticeKind = NoticeKind.Info;
            UpdateNoticeTitle = "Обновление отменено";
            UpdateNoticeMessage = "Можно повторить позже.";
        }
        catch (Exception ex)
        {
            UpdateNoticeKind = NoticeKind.Error;
            UpdateNoticeTitle = "Не удалось обновиться";
            UpdateNoticeMessage = ex.Message;
            AppLog.Error("Ошибка установки обновления", ex);
        }
        finally
        {
            IsUpdating = false;
        }
    }

    /// <summary>Открывает страницу релиза в браузере.</summary>
    [RelayCommand]
    private void OpenReleasePage()
    {
        var url = _pendingRelease?.ReleaseUrl;

        if (string.IsNullOrWhiteSpace(url))
        {
            url = $"https://github.com/{GitHubUpdateChecker.DefaultRepository}/releases";
        }

        _shell.OpenUrl(url);
    }

    /// <summary>Скрывает уведомление.</summary>
    [RelayCommand]
    private void DismissUpdateNotice()
    {
        _noticeCts?.Cancel();
        IsUpdateNoticeVisible = false;
    }

    /// <summary>Показывает уведомление; при <paramref name="autoHide"/> прячет его через несколько секунд.</summary>
    private void ShowNotice(bool autoHide)
    {
        IsUpdateNoticeVisible = true;

        _noticeCts?.Cancel();
        _noticeCts?.Dispose();
        _noticeCts = null;

        if (!autoHide)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _noticeCts = cts;

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Task.Delay(NoticeAutoHideDelay, cts.Token).ConfigureAwait(false);

                    var dispatcher = System.Windows.Application.Current?.Dispatcher;

                    if (dispatcher is not null)
                    {
                        await dispatcher.InvokeAsync(() => IsUpdateNoticeVisible = false);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Уведомление закрыли или заменили — ничего делать не нужно.
                }
            },
            cts.Token);
    }

    /// <summary>Папка для распакованного обновления и скрипта замены.</summary>
    private static string GetUpdateDirectory()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GModAssetPacker",
            "update");

    //  ===========================  Условия доступности команд  ===========================

    private bool CanCheckForUpdates() => !IsCheckingForUpdates && !IsUpdating;

    private bool CanInstallUpdate() => UpdateAvailable && !IsUpdating && _pendingRelease is { CanDownload: true };

    //  ===========================  Условия доступности команд  ===========================

    private bool CanScan() => !IsBusy && !string.IsNullOrWhiteSpace(SourcePath);

    private bool CanPack()
        => !IsBusy
           && PackableCount > 0
           && (Target == PackTarget.AddonFolder
               ? !string.IsNullOrWhiteSpace(OutputPath)
               : SourcePath.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase));

    private bool CanCancel() => IsBusy;

    private bool CanClearAssets() => !IsBusy && Assets.Count > 0;

    private bool HasOutputPath() => !string.IsNullOrWhiteSpace(OutputPath);

    private bool CanRemoveAsset() => !IsBusy && SelectedAsset is not null;

    private bool CanRevealAsset() => SelectedAsset?.SourceFile is { Length: > 0 };

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Assets.CollectionChanged -= OnAssetsCollectionChanged;
        ExtraFolders.CollectionChanged -= OnExtraFoldersChanged;
        _cts?.Dispose();

        // Настройки сохраняем на выходе: отложенная запись могла ещё не сработать.
        SaveSettingsNow();
        _settingsCts?.Dispose();
        _settingsCts = null;

        _noticeCts?.Cancel();
        _noticeCts?.Dispose();
        _noticeCts = null;

        _updateInstaller.Dispose();

        if (_updateChecker is IDisposable disposableChecker)
        {
            disposableChecker.Dispose();
        }

        ResetResolver();
    }
}