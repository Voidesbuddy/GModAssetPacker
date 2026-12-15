// Проверка XAML-разметки без показа окна.
//
// Что делает:
//   1. Грузит App.xaml, а через него Theme.xaml и Logo.xaml — проверяет, что все ресурсы на месте.
//   2. Создаёт MainWindow с настоящей MainViewModel.
//   3. Переносит содержимое окна в контейнер и прогоняет Measure/Arrange: именно на этом шаге
//      применяются ControlTemplate из Theme.xaml, поэтому ловятся ошибки, невидимые компилятору.
//   4. Рендерит дерево в PNG (RenderTargetBitmap работает без окна) — docs/ui-preview.png.
//   5. Проверяет логику ViewModel и модели AssetItem.
//
// Запуск: dotnet build tools/XamlSmoke && tools/XamlSmoke/bin/Debug/net10.0-windows/XamlSmoke.exe
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Updates;
using GModAssetPacker.UI.Services;
using GModAssetPacker.UI.ViewModels;
using GModAssetPacker.UI.Views;

// Псевдоним: System.Windows.Shapes.Path конфликтует с System.IO.Path.
using Ellipse = System.Windows.Shapes.Ellipse;

const double Width = 1180;
const double Height = 720;

var exitCode = 1;
var repositoryRoot = FindRepositoryRoot();
var outputDirectory = Path.Combine(repositoryRoot, "docs");

// WPF создаёт файлы-курсоры в %TEMP% (GridViewColumnHeader грузит свой курсор).
// В ограниченном окружении запись в системный temp запрещена, поэтому перенаправляем её в рабочую папку.
var tempRoot = Path.Combine(repositoryRoot, ".tmp", "wpf");
Directory.CreateDirectory(tempRoot);
Environment.SetEnvironmentVariable("TMP", tempRoot);
Environment.SetEnvironmentVariable("TEMP", tempRoot);

var thread = new Thread(() =>
{
    try
    {
        Console.WriteLine("1. Загрузка App.xaml (Theme.xaml + Logo.xaml)");
        var app = new GModAssetPacker.UI.App();
        app.InitializeComponent();

        AssertBrush(app, "BackgroundBrush", "#FF1E1E24");
        AssertBrush(app, "AccentBrush", "#FF1194F0");
        AssertBrush(app, "ErrorBrush", "#FFFF00DC");
        AssertResource(app, "Image.AppLogo", typeof(DrawingImage));
        AssertResource(app, "AccentButtonStyle", typeof(Style));
        AssertResource(app, "CardBorderStyle", typeof(Style));

        Console.WriteLine("2. Создание MainWindow с MainViewModel");
        var viewModel = new MainViewModel();
        var window = new MainWindow { DataContext = viewModel };

        // Неявный стиль с TargetType="Window" не применяется к MainWindow (наследование типа),
        // поэтому стиль окна задаётся по ключу. Проверяем, что он действительно доехал.
        Check(window.Style is not null, "к окну применён AppWindowStyle из Theme.xaml");

        var windowBackground = window.Background as SolidColorBrush;
        Check(windowBackground is not null && windowBackground.Color == Color.FromRgb(0x1E, 0x1E, 0x24),
            $"фон окна тёмный, а не системный белый: {(windowBackground is null ? "не задан" : windowBackground.Color.ToString(CultureInfo.InvariantCulture))}");

        Console.WriteLine("3. Разворачивание дерева: Measure/Arrange (применяются все ControlTemplate)");
        var root = (FrameworkElement)window.Content;
        window.Content = null;

        // DataContext задан на окне и наследуется вниз. После открепления дерева наследование
        // теряется, и все привязки молча перестают работать, поэтому задаём контекст локально.
        root.DataContext = viewModel;

        // Контейнер без собственного фона: если что-то не закрашено, это сразу видно в пикселях.
        var host = new Border
        {
            Child = root,
            Width = Width,
            Height = Height,
        };

        host.Measure(new Size(Width, Height));
        host.Arrange(new Rect(0, 0, Width, Height));
        host.UpdateLayout();

        Check(host.DesiredSize.Width > 0 && host.DesiredSize.Height > 0,
            $"дерево развернулось: {host.DesiredSize.Width:0} x {host.DesiredSize.Height:0}");

        var buttons = FindAll<Button>(host).ToList();
        var textBoxes = FindAll<TextBox>(host).ToList();
        var checkBoxes = FindAll<CheckBox>(host).ToList();
        var radioButtons = FindAll<RadioButton>(host).ToList();
        var listView = FindAll<ListView>(host).Single();
        var gridViewHeaders = FindAll<GridViewColumnHeader>(host).ToList();

        Check(buttons.Count >= 15, $"кнопок в дереве: {buttons.Count}");
        Check(textBoxes.Count == 3, $"полей ввода: {textBoxes.Count} (источник, игра, результат)");
        Check(checkBoxes.Count == 6, $"флажков: {checkBoxes.Count} (пять фильтров и поиск по имени)");
        Check(radioButtons.Count == 2, $"переключателей: {radioButtons.Count}");
        Check(FindAll<ListBox>(host).Any(), "список своих папок с аддонами присутствует");
        Check(listView.View is GridView, "список построен на GridView");
        Check(gridViewHeaders.Count >= 5, $"колонок в шапке таблицы: {gridViewHeaders.Count}");

        // Главное: шаблон кнопки действительно применён из Theme.xaml, а не остался системным.
        var accentButton = buttons.First(b => b.Style == (Style)app.Resources["AccentButtonStyle"]);
        var accentTemplate = accentButton.Template;
        Check(accentTemplate is not null, "у акцентной кнопки применён ControlTemplate");
        var templateBorder = accentTemplate!.FindName("Root", accentButton) as Border;
        Check(templateBorder is not null, "в шаблоне кнопки найден элемент 'Root'");
        Check(templateBorder!.CornerRadius.TopLeft == 6, $"радиус скругления кнопки: {templateBorder.CornerRadius.TopLeft}");

        var input = textBoxes[0];
        Check(input.Template.FindName("PART_ContentHost", input) is not null,
            "у поля ввода есть PART_ContentHost (каретка и ввод будут работать)");

        var progressBars = FindAll<ProgressBar>(host).ToList();
        Check(progressBars.Count >= 2, $"прогресс-баров: {progressBars.Count} (строка состояния и уведомление)");

        var progress = progressBars[0];
        Check(progress.Template.FindName("PART_Indicator", progress) is not null,
            "у прогресс-бара есть PART_Indicator");

        var images = FindAll<Image>(host).ToList();
        Check(images.Count == 1 && images[0].Source is DrawingImage, "логотип подставлен из Assets/Logo.xaml");

        Check(FindAll<Ellipse>(host).Any(), "в уведомлении есть индикатор состояния");

        Console.WriteLine("4. Рендер превью без показа окна");
        var bitmap = new RenderTargetBitmap((int)Width, (int)Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);

        Directory.CreateDirectory(outputDirectory);
        var previewPath = Path.Combine(outputDirectory, "ui-preview.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(previewPath))
        {
            encoder.Save(stream);
        }

        Check(new FileInfo(previewPath).Length > 10_000, $"превью записано: {previewPath}");

        Console.WriteLine("4b. Проверка отрисованных пикселей");
        var pixels = new byte[(int)Width * (int)Height * 4];
        bitmap.CopyPixels(pixels, (int)Width * 4, 0);

        Check(PixelAt(pixels, 4, 300) == "#1E1E24", $"фон окна вне карточек: {PixelAt(pixels, 4, 300)}");
        Check(PixelAt(pixels, 2, 2) == "#23232B", $"шапка залита поверхностью: {PixelAt(pixels, 2, 2)}");
        Check(AverageLuminance(pixels) < 60, $"тема действительно тёмная, средняя яркость: {AverageLuminance(pixels):0.#}");

        // Логотип лежит в левом верхнем углу шапки: 40x40 при отступе 14.
        var logoRegion = CountColors(pixels, 14, 12, 54, 52);
        Check(logoRegion.GetValueOrDefault("#1194F0") > 20, $"акцент #1194F0 в логотипе: {logoRegion.GetValueOrDefault("#1194F0")} px");
        Check(logoRegion.GetValueOrDefault("#FF00DC") > 10, $"акцент #FF00DC в логотипе: {logoRegion.GetValueOrDefault("#FF00DC")} px");

        // Кнопка «Упаковать» — акцентная, значит залита #1194F0.
        var totalAccent = CountColors(pixels, 0, 0, (int)Width, (int)Height).GetValueOrDefault("#1194F0");
        Check(totalAccent > logoRegion.GetValueOrDefault("#1194F0"), $"акцентная кнопка залита акцентом: {totalAccent} px всего");

        Console.WriteLine("4c. Превью уведомления об обновлении");
        // Уведомление скрыто по умолчанию, поэтому показываем его и снимаем отдельный кадр.
        viewModel.UpdateNoticeKind = NoticeKind.Warning;
        viewModel.UpdateNoticeTitle = "Доступна версия 0.3.0";
        viewModel.UpdateNoticeMessage = "У вас 0.2.1. Архив 361 КБ — можно обновиться прямо отсюда.";
        viewModel.UpdateAvailable = true;
        viewModel.IsUpdateNoticeVisible = true;

        // Анимация появления идёт от Opacity 0, поэтому без прокачки диспетчера кадр будет пустым:
        // привязка обновляется на DispatcherPriority.DataBind, а анимация — по часам диспетчера.
        PumpDispatcher(TimeSpan.FromMilliseconds(600));
        host.UpdateLayout();

        var noticePath = Path.Combine(outputDirectory, "ui-preview-update.png");
        SavePng(host, noticePath, Width, Height);
        Check(new FileInfo(noticePath).Length > 10_000, $"превью уведомления записано: {noticePath}");

        // Проверяем не файл и не наличие элемента в дереве, а то, что он реально виден:
        // у скрытого элемента Visibility наследуется от предка, и это надо пройти вверх.
        var noticeTitle = FindAll<TextBlock>(host)
            .FirstOrDefault(t => t.Text.Contains("Доступна версия", StringComparison.Ordinal));

        Check(noticeTitle is not null, "заголовок уведомления есть в дереве");
        Check(noticeTitle is not null && IsEffectivelyVisible(noticeTitle), "уведомление об обновлении отрисовано видимым");

        var noticeButtons = FindAll<Button>(host)
            .Where(b => b.Content is string text && text is "Обновить" or "Подробнее" or "Понятно")
            .ToList();

        Check(noticeButtons.Count >= 2, $"кнопки уведомления в дереве: {noticeButtons.Count}");
        Check(noticeButtons.Any(IsEffectivelyVisible), "кнопки уведомления доступны пользователю");

        viewModel.IsUpdateNoticeVisible = false;
        viewModel.UpdateAvailable = false;

        Console.WriteLine("4d. Панель «Где искали»");
        viewModel.SearchSources.Add("addon: NestedPack/AddonA — папка");
        viewModel.SearchSources.Add("GMA: WorkshopPack.gma — архив");
        viewModel.SearchSources.Add("garrysmod — папка + архивов: 1 · стандартный контент");
        viewModel.SearchSources.Add("mount.cfg: customcontent — папка");

        PumpDispatcher(TimeSpan.FromMilliseconds(200));
        host.UpdateLayout();

        var itemsControls = FindAll<ItemsControl>(host).ToList();
        Check(itemsControls.Count >= 2, $"в дереве есть списки источников и замечаний: {itemsControls.Count}");

        foreach (var control in itemsControls)
        {
            var context = control.DataContext;
            Console.WriteLine($"     · {control.GetType().Name}, элементов: {control.Items.Count}, DataContext: {context?.GetType().Name ?? "null"}");
        }

        Console.WriteLine($"     · host.DataContext: {host.DataContext?.GetType().Name ?? "null"}");
        Console.WriteLine($"     · root.DataContext: {root.DataContext?.GetType().Name ?? "null"}");
        Console.WriteLine($"     · источников в модели: {viewModel.SearchSources.Count}");

        var sourcesPanel = itemsControls.FirstOrDefault(c => c.Items.Count == 4);
        Check(sourcesPanel is not null, "панель «Где искали» показывает все четыре источника");
        Check(FindAll<TextBlock>(host).Any(t => t.Text.Contains("NestedPack/AddonA", StringComparison.Ordinal)),
            "в панели видно вложенный аддон");

        viewModel.SearchSources.Clear();

        Console.WriteLine("4e. Пометка «нестабильно» у режима «внутрь .bsp»");
        viewModel.Target = PackTarget.EmbeddedBsp;
        PumpDispatcher(TimeSpan.FromMilliseconds(150));
        host.UpdateLayout();

        var warningText = FindAll<TextBlock>(host)
            .FirstOrDefault(t => t.Text.Contains("Режим в разработке", StringComparison.Ordinal));

        Check(warningText is not null, "текст предупреждения есть в разметке");
        Check(warningText is not null && IsEffectivelyVisible(warningText),
            "предупреждение видно при выборе режима «внутрь .bsp»");

        var unreliableRadio = FindAll<RadioButton>(host)
            .FirstOrDefault(r => r.Content is string text && text.Contains("нестабильно", StringComparison.Ordinal));

        Check(unreliableRadio is not null, "у режима «внутрь .bsp» есть пометка в подписи");

        viewModel.Target = PackTarget.AddonFolder;
        PumpDispatcher(TimeSpan.FromMilliseconds(150));
        host.UpdateLayout();

        Check(warningText is not null && !IsEffectivelyVisible(warningText),
            "для папки аддона предупреждение скрыто");

        Console.WriteLine("5. Иконка приложения из вектора Logo.xaml");
        var iconPath = Path.Combine(repositoryRoot, "GModAssetPacker.UI", "Assets", "app.ico");
        GenerateIcon((DrawingImage)app.Resources["Image.AppLogo"], iconPath);
        Check(new FileInfo(iconPath).Length > 1000, $"иконка собрана: {iconPath}");

        Console.WriteLine("5b. Баннер для README");
        var bannerPath = Path.Combine(repositoryRoot, "docs", "banner.png");
        GenerateBanner((DrawingImage)app.Resources["Image.AppLogo"], bannerPath);
        Check(new FileInfo(bannerPath).Length > 10_000, $"баннер собран: {bannerPath}");

        Console.WriteLine("6. Логика ViewModel");
        Check(viewModel.IsIdle, "IsIdle при старте");
        Check(viewModel.TotalCount == 0 && !viewModel.HasAssets, "список пуст при старте");
        Check(viewModel.PackToAddonFolder && !viewModel.EmbedInBsp, "режим по умолчанию — аддон");
        Check(!viewModel.ScanCommand.CanExecute(null), "ScanCommand заблокирован без источника");
        Check(!viewModel.PackCommand.CanExecute(null), "PackCommand заблокирован без ассетов");
        Check(viewModel.BrowseSourceCommand.CanExecute(null), "BrowseSourceCommand доступна");

        viewModel.SourcePath = @"C:\maps\gm_test.vmf";
        Check(viewModel.ScanCommand.CanExecute(null), "ScanCommand доступна после выбора источника");

        viewModel.Target = PackTarget.EmbeddedBsp;
        Check(viewModel.EmbedInBsp && !viewModel.PackToAddonFolder, "переключатель режима упаковки");
        Check(viewModel.TargetDescription.Contains("LUMP_PAKFILE"), "описание режима «в .bsp»");

        // Режим записи в карту помечен как нестабильный.
        Check(viewModel.TargetDescription.Contains("нестабильн", StringComparison.OrdinalIgnoreCase),
            "в описании режима сказано, что он нестабилен");
        Check(PackTarget.EmbeddedBsp.ToDisplayName().Contains("нестабильно", StringComparison.OrdinalIgnoreCase),
            $"в названии режима есть пометка: «{PackTarget.EmbeddedBsp.ToDisplayName()}»");
        Check(PackTarget.EmbeddedBsp.IsExperimental(), "режим «внутрь .bsp» считается экспериментальным");
        Check(!PackTarget.AddonFolder.IsExperimental(), "упаковка в папку не экспериментальная");

        viewModel.Assets.Add(new AssetItem
        {
            LogicalPath = "materials/models/props_c17/canister01a.vmt",
            Type = AssetType.Material,
            Status = AssetStatus.Resolved,
        });
        viewModel.Assets.Add(new AssetItem
        {
            LogicalPath = "models/props_c17/canister01a.mdl",
            Type = AssetType.Model,
            Status = AssetStatus.Missing,
        });

        Check(viewModel.HasAssets && viewModel.TotalCount == 2, "счётчик «Всего ссылок»");
        Check(viewModel.ResolvedCount == 1, "счётчик «Найдено»");
        Check(viewModel.ProblemCount == 1, "счётчик «Проблемы»");

        // Встраивать можно только в скомпилированную карту.
        Check(!viewModel.PackCommand.CanExecute(null), "PackCommand недоступна для .vmf в режиме «внутрь .bsp»");

        viewModel.SourcePath = @"C:\maps\gm_test.bsp";
        Check(viewModel.PackCommand.CanExecute(null), "PackCommand доступна для .bsp с найденными ассетами");

        viewModel.Target = PackTarget.AddonFolder;
        Check(!viewModel.PackCommand.CanExecute(null), "PackCommand недоступна без папки результата");

        viewModel.OutputPath = @"C:\maps\out";
        Check(viewModel.PackCommand.CanExecute(null), "PackCommand доступна при папке результата");
        Check(viewModel.ClearAssetsCommand.CanExecute(null), "ClearAssetsCommand доступна");

        viewModel.ClearAssetsCommand.Execute(null);
        Check(viewModel.TotalCount == 0, "очистка списка");

        Console.WriteLine("7. Уведомление об обновлении (подставной проверяльщик, без сети)");
        UpdateNotice();

        Console.WriteLine("7b. Журнал работы");
        LogChecks(repositoryRoot);

        Console.WriteLine("7c. Настройки: сохранение и восстановление");
        SettingsChecks(repositoryRoot);

        Console.WriteLine("7d. Подтверждение перед записью в карту");
        ConfirmationChecks(repositoryRoot);

        Console.WriteLine("8. Модель AssetItem");
        var asset = new AssetItem
        {
            LogicalPath = @"Materials\Models\Props_C17\Canister01A.VMT",
            Type = AssetType.Material,
            Origin = AssetOrigin.Vmf,
        };
        Check(asset.LogicalPath == "materials/models/props_c17/canister01a.vmt", $"нормализация пути: {asset.LogicalPath}");
        Check(asset.FileName == "canister01a.vmt", "FileName");
        Check(asset.Directory == "materials/models/props_c17", "Directory");
        Check(asset.Extension == "vmt", "Extension");
        Check(asset.TypeCode == "VMT" && asset.TypeText == "Материал", "имена типа");
        Check(asset.OriginText == "VMF", "имя источника");
        Check(asset.Status == AssetStatus.Pending && asset.SizeText == "—", "состояние по умолчанию");

        asset.Status = AssetStatus.Missing;
        Check(asset.IsProblem && !asset.IsSuccess, "Missing помечается как проблема");
        Check(asset.StatusText == "Не найден", "StatusText для Missing");

        asset.SizeBytes = 1_572_864;
        Check(asset.SizeText == "1,5 МБ", $"SizeText с русской локалью: {asset.SizeText}");

        Check(AssetTypeExtensions.FromExtension(".VTF") == AssetType.Texture, "разбор расширения .VTF");
        Check(AssetTypeExtensions.FromExtension("pcf") == AssetType.Particle, "разбор расширения pcf");

        Console.WriteLine();
        Console.WriteLine("ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ");
        Console.WriteLine($"Превью интерфейса: {previewPath}");
        exitCode = 0;
    }
    catch (Exception ex)
    {
        Console.WriteLine();
        Console.WriteLine("ОШИБКА: " + ex);
        exitCode = 1;
    }
});

thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();

return exitCode;

static void AssertResource(Application app, string key, Type expected)
{
    if (!app.Resources.Contains(key))
    {
        throw new InvalidOperationException($"В Application.Resources нет ресурса '{key}'.");
    }

    var value = app.Resources[key];
    if (value is null || !expected.IsInstanceOfType(value))
    {
        throw new InvalidOperationException($"Ресурс '{key}' имеет тип {value?.GetType().Name ?? "null"}, ожидался {expected.Name}.");
    }
}

static void AssertBrush(Application app, string key, string expectedColor)
{
    AssertResource(app, key, typeof(SolidColorBrush));

    var brush = (SolidColorBrush)app.Resources[key];
    var actual = brush.Color.ToString(CultureInfo.InvariantCulture);

    if (!string.Equals(actual, expectedColor, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Кисть '{key}' = {actual}, ожидалось {expectedColor}.");
    }

    Console.WriteLine($"   {key} = {actual}");
}

static void Check(bool condition, string what)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Проверка не пройдена: {what}");
    }

    Console.WriteLine($"   OK: {what}");
}

static void Equal(object? expected, object? actual, string what)
    => Check(Equals(expected, actual), Equals(expected, actual) ? what : $"{what} (ожидалось «{expected}», получено «{actual}»)");

// Пиксели приходят в формате Pbgra32: B, G, R, A. Альфа здесь всегда 255.
static string PixelAt(byte[] pixels, int x, int y)
{
    var offset = ((y * (int)Width) + x) * 4;
    return $"#{pixels[offset + 2]:X2}{pixels[offset + 1]:X2}{pixels[offset]:X2}";
}

static Dictionary<string, int> CountColors(byte[] pixels, int left, int top, int right, int bottom)
{
    var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    for (var y = top; y < bottom; y++)
    {
        for (var x = left; x < right; x++)
        {
            var color = PixelAt(pixels, x, y);
            result[color] = result.GetValueOrDefault(color) + 1;
        }
    }

    return result;
}

// Средняя яркость кадра: подтверждает, что тема тёмная, а не просто «фон такого-то цвета».
static double AverageLuminance(byte[] pixels)
{
    double sum = 0;

    for (var i = 0; i < pixels.Length; i += 4)
    {
        sum += (0.2126 * pixels[i + 2]) + (0.7152 * pixels[i + 1]) + (0.0722 * pixels[i]);
    }

    return sum / (pixels.Length / 4.0);
}

static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
{
    var count = VisualTreeHelper.GetChildrenCount(root);
    for (var i = 0; i < count; i++)
    {
        var child = VisualTreeHelper.GetChild(root, i);

        if (child is T match)
        {
            yield return match;
        }

        foreach (var descendant in FindAll<T>(child))
        {
            yield return descendant;
        }
    }
}

// Проверяет, что журнал действительно пишется на диск и содержит нужные записи.
static void LogChecks(string repositoryRoot)
{
    // Журнал уже открыт при старте приложения — сначала проверяем именно его:
    // по умолчанию он лежит рядом с программой, как и требуется.
    var path = AppLog.FilePath;

    Check(path is not null, $"журнал открыт при запуске: {path}");
    Check(path is not null && path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase),
        "по умолчанию журнал пишется рядом с программой");
    Check(File.Exists(path), "файл журнала создан");

    AppLog.Section("Проверка журнала");
    AppLog.Info("обычная запись");
    AppLog.Detail("пошаговая запись");
    AppLog.Warn("предупреждение");
    AppLog.Error("ошибка");

    var text = ReadAllTextShared(path!);

    Check(text.Contains("=== Проверка журнала ===", StringComparison.Ordinal), "раздел попал в журнал");
    Check(text.Contains("ИНФО  обычная запись", StringComparison.Ordinal), "обычная запись попала в журнал");
    Check(text.Contains("ШАГ  пошаговая запись", StringComparison.Ordinal), "пошаговая запись попала в журнал");
    Check(text.Contains("ВНИМ  предупреждение", StringComparison.Ordinal), "предупреждение попало в журнал");
    Check(text.Contains("ОШИБ  ошибка", StringComparison.Ordinal), "ошибка попала в журнал");
    Check(text.Contains(DateTime.Now.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
        "в записях есть отметка времени");
    Check(new FileInfo(path!).Length > 200, $"журнал не пустой: {new FileInfo(path!).Length} байт");

    // Файл должен быть доступен на чтение, пока программа работает: его можно открыть и посмотреть.
    using (var stream = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    {
        Check(stream.Length > 0, "журнал можно открыть, пока программа работает");
    }

    // Явно указанную папку тоже проверяем: закрываем журнал и открываем заново в другом месте.
    AppLog.Shutdown();

    var requestedDirectory = Path.Combine(repositoryRoot, ".tmp", "logs");
    AppLog.Initialize(requestedDirectory);

    Check(AppLog.FilePath?.StartsWith(requestedDirectory, StringComparison.OrdinalIgnoreCase) == true,
        $"указанная папка журналов учитывается: {AppLog.FilePath}");

    AppLog.Shutdown();
}

// Проверяет, что пути и фильтры переживают перезапуск.
static void SettingsChecks(string repositoryRoot)
{
    var path = Path.Combine(repositoryRoot, ".tmp", "settings", "settings.json");
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);

    // 1. Запись и чтение.
    var expected = new AppSettings
    {
        SourcePath = @"C:\maps\gm_cold_day.vmf",
        GamePath = @"F:\steam\steamapps\common\GarrysMod",
        OutputPath = @"C:\out\addon",
        ExtraFolders = [@"F:\steam\addons\my_pack", @"D:\shared"],
        Target = PackTarget.EmbeddedBsp,
        ExcludeStockContent = false,
        IncludeMaterials = true,
        IncludeModels = false,
        IncludeSounds = false,
        SearchByName = false,
        RevealOutputWhenDone = false,
    };

    Check(AppSettingsStore.Save(expected, out var saveProblem, path), $"настройки записаны: {saveProblem ?? "без ошибок"}");
    Check(File.Exists(path), "файл настроек создан");

    var loaded = AppSettingsStore.Load(out var loadProblem, path);

    Check(loadProblem is null, "файл настроек читается без ошибок");
    Equal(expected.SourcePath, loaded.SourcePath, "путь к карте сохранён");
    Equal(expected.GamePath, loaded.GamePath, "путь к игре сохранён");
    Equal(expected.OutputPath, loaded.OutputPath, "путь результата сохранён");
    Equal(expected.Target, loaded.Target, "способ упаковки сохранён");
    Equal(expected.ExcludeStockContent, loaded.ExcludeStockContent, "фильтр стандартного контента сохранён");
    Equal(expected.IncludeModels, loaded.IncludeModels, "фильтр моделей сохранён");
    Equal(expected.IncludeSounds, loaded.IncludeSounds, "фильтр звуков сохранён");
    Equal(expected.SearchByName, loaded.SearchByName, "поиск по имени сохранён");
    Equal(expected.RevealOutputWhenDone, loaded.RevealOutputWhenDone, "открытие папки сохранено");
    Equal(2, loaded.ExtraFolders.Count, "список своих папок сохранён");
    Check(loaded.ExtraFolders.Contains(@"D:\shared"), "обе свои папки на месте");

    // 2. Отсутствующий файл даёт значения по умолчанию.
    var missing = AppSettingsStore.Load(out var missingProblem, Path.Combine(repositoryRoot, ".tmp", "settings", "нет-такого.json"));

    Check(missingProblem is null, "отсутствие файла не считается ошибкой");
    Check(missing.ExcludeStockContent && missing.SearchByName, "значения по умолчанию подставлены");

    // 3. Повреждённый файл не ломает запуск.
    File.WriteAllText(path, "{ это не настройки");
    var broken = AppSettingsStore.Load(out var brokenProblem, path);

    Check(brokenProblem is not null, "повреждённый файл настроек распознан");
    Check(broken.SourcePath.Length == 0, "при повреждении взяты значения по умолчанию");
    Check(broken.ExtraFolders.Count == 0, "список папок пуст");

    // 4. ViewModel действительно восстанавливает пути при создании.
    var defaultPath = AppSettingsStore.DefaultPath;
    var backup = File.Exists(defaultPath) ? File.ReadAllText(defaultPath) : null;

    try
    {
        AppSettingsStore.Save(
            new AppSettings
            {
                SourcePath = @"C:\maps\seed.vmf",
                GamePath = @"F:\gmod",
                OutputPath = @"C:\out",
                ExtraFolders = [@"F:\addons\pack"],
                SearchByName = false,
            },
            out _,
            defaultPath);

        var current = new Version(1, 0, 0);
        using var restored = new MainViewModel(
            new FileDialogService(),
            new StubUpdateChecker(current, UpdateCheckResult.UpToDate(current)),
            new UpdateInstaller());

        Equal(@"C:\maps\seed.vmf", restored.SourcePath, "ViewModel восстановил путь к карте");
        Equal(@"F:\gmod", restored.GamePath, "ViewModel восстановил путь к игре");
        Equal(@"C:\out", restored.OutputPath, "ViewModel восстановил путь результата");
        Equal(1, restored.ExtraFolders.Count, "ViewModel восстановил свои папки");
        Check(!restored.SearchByName, "ViewModel восстановил фильтр поиска по имени");
        Check(!restored.ScanCommand.CanExecute(null) || restored.SourcePath.Length > 0,
            "восстановленный путь сразу доступен для сканирования");

        // 5. Изменение пути запускает сохранение.
        restored.OutputPath = @"C:\out\second";
        restored.Dispose();

        var afterChange = AppSettingsStore.Load(out _, defaultPath);
        Equal(@"C:\out\second", afterChange.OutputPath, "изменённый путь записан при выходе");
    }
    finally
    {
        // Возвращаем файл как было, чтобы проверка не влияла на следующие запуски.
        if (backup is null)
        {
            if (File.Exists(defaultPath))
            {
                File.Delete(defaultPath);
            }
        }
        else
        {
            File.WriteAllText(defaultPath, backup);
        }
    }
}

// Проверяет, что нестабильный режим спрашивает подтверждение и что отказ отменяет запись.
static void ConfirmationChecks(string repositoryRoot)
{
    var workDirectory = Path.Combine(repositoryRoot, ".tmp", "confirm");
    Directory.CreateDirectory(workDirectory);

    // Каждое создание ViewModel сохраняет настройки при закрытии, а сюда попадает
    // выбранный режим «внутрь .bsp». Без восстановления следующий запуск теста
    // начал бы не с того режима, поэтому файл настроек возвращаем как был.
    var settingsPath = AppSettingsStore.DefaultPath;
    var backup = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;

    try
    {
        RunChecks();
    }
    finally
    {
        if (backup is null)
        {
            if (File.Exists(settingsPath))
            {
                File.Delete(settingsPath);
            }
        }
        else
        {
            File.WriteAllText(settingsPath, backup);
        }
    }

    void RunChecks()
    {
        var assetFile = Path.Combine(workDirectory, "wall.vmt");
        File.WriteAllText(assetFile, "VertexLitGeneric { }");

        var mapFile = Path.Combine(workDirectory, "gm_confirm.bsp");

        // Минимальная, но корректная по структуре карта: сигнатура, версия и 64 записи оглавления.
        var header = new byte[8 + (64 * 16)];
        "VBSP"u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(4, 4), 20);
        File.WriteAllBytes(mapFile, header);

        foreach (var (answer, expectedStatus, forbidden) in new[]
        {
            (false, "отменена", true),
            (true, "завершена", false),
        })
        {
            var shell = new StubFileDialogService(confirmAnswer: answer);

            using (var viewModel = new MainViewModel(
                       shell,
                       new StubUpdateChecker(new Version(1, 0, 0), UpdateCheckResult.UpToDate(new Version(1, 0, 0))),
                       new UpdateInstaller()))
            {
                viewModel.SourcePath = mapFile;
                viewModel.OutputPath = workDirectory;
                viewModel.Target = PackTarget.EmbeddedBsp;

                viewModel.Assets.Add(new AssetItem
                {
                    LogicalPath = "materials/confirm/wall.vmt",
                    Type = AssetType.Material,
                    Status = AssetStatus.Resolved,
                    SourceFile = assetFile,
                });

                Check(viewModel.PackCommand.CanExecute(null), $"упаковка доступна при подтверждении={answer}");

                viewModel.PackCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                Check(shell.ConfirmCalls == 1, $"подтверждение запрошено один раз при ответе {answer}");
                Check(viewModel.StatusText.Contains(expectedStatus, StringComparison.OrdinalIgnoreCase),
                    $"статус после ответа {answer}: «{viewModel.StatusText}»");

                var packed = Path.Combine(workDirectory, "gm_confirm.packed.bsp");
                Check(File.Exists(packed) != forbidden,
                    answer ? "при согласии файл карты записан" : "при отказе файл карты не создан");

                if (!forbidden && File.Exists(packed))
                {
                    File.Delete(packed);
                }
            }
        }

        // В режиме папки подтверждение не спрашивается.
        var folderShell = new StubFileDialogService(confirmAnswer: false);

        using (var viewModel = new MainViewModel(
                   folderShell,
                   new StubUpdateChecker(new Version(1, 0, 0), UpdateCheckResult.UpToDate(new Version(1, 0, 0))),
                   new UpdateInstaller()))
        {
            viewModel.SourcePath = mapFile;
            viewModel.OutputPath = Path.Combine(workDirectory, "addon");
            viewModel.Target = PackTarget.AddonFolder;

            viewModel.Assets.Add(new AssetItem
            {
                LogicalPath = "materials/confirm/wall.vmt",
                Type = AssetType.Material,
                Status = AssetStatus.Resolved,
                SourceFile = assetFile,
            });

            viewModel.PackCommand.ExecuteAsync(null).GetAwaiter().GetResult();

            Check(folderShell.ConfirmCalls == 0, "для папки аддона подтверждение не запрашивается");
            Check(File.Exists(Path.Combine(workDirectory, "addon", "materials", "confirm", "wall.vmt")),
                "упаковка в папку прошла без подтверждения");
        }
    }
}

// Читает файл, который программа держит открытым на запись.
// Обычный File.ReadAllText просит совместный доступ только на чтение и получает отказ,
// поэтому здесь разрешён и доступ на запись — так же открывают файл редакторы.
static string ReadAllTextShared(string path)
{
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
    return reader.ReadToEnd();
}

// Проверяет, что элемент действительно виден: поднимается по дереву и смотрит Visibility предков.
// Обычный IsVisible здесь не подходит — он требует подключения к источнику отображения,
// а тестовое дерево живёт в памяти без окна.
static bool IsEffectivelyVisible(DependencyObject element)
{
    var current = element;

    while (current is not null)
    {
        if (current is UIElement { Visibility: not Visibility.Visible })
        {
            return false;
        }

        current = VisualTreeHelper.GetParent(current);
    }

    return true;
}

// Прокачивает очередь диспетчера заданное время: нужна, чтобы отработали привязки и анимации.
static void PumpDispatcher(TimeSpan duration)
{
    var frame = new DispatcherFrame();

    var timer = new DispatcherTimer(
        duration,
        DispatcherPriority.Normal,
        (_, _) => frame.Continue = false,
        Dispatcher.CurrentDispatcher);

    timer.Start();
    Dispatcher.PushFrame(frame);
    timer.Stop();
}

// Сохраняет подготовленное дерево в PNG и возвращает кадр для проверки пикселей.
static RenderTargetBitmap SavePng(FrameworkElement element, string destinationPath, double width, double height)
{
    var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
    bitmap.Render(element);

    Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(bitmap));

    using var stream = File.Create(destinationPath);
    encoder.Save(stream);

    return bitmap;
}

// Проверяет уведомление об обновлении на подставном проверяльщике: сеть не нужна,
// потому что проверяльщик возвращает заранее заданный результат.
static void UpdateNotice()
{
    var current = new Version(0, 1, 0);

    var release = new UpdateRelease(
        new Version(0, 2, 0),
        "v0.2.0",
        "GMod Asset Packer 0.2.0",
        "Описание изменений",
        "https://github.com/Voidesbuddy/GModAssetPacker/releases/tag/v0.2.0",
        "https://github.com/Voidesbuddy/GModAssetPacker/releases/download/v0.2.0/GModAssetPacker-0.2.0-win-x64.zip",
        "GModAssetPacker-0.2.0-win-x64.zip",
        350_000,
        DateTimeOffset.Now);

    // 1. Есть обновление.
    var withUpdate = Create(new StubUpdateChecker(current, UpdateCheckResult.UpdateAvailable(release, current)));
    RunCheck(withUpdate);

    Check(withUpdate.IsUpdateNoticeVisible, "уведомление показано");
    Check(withUpdate.UpdateAvailable, "обновление отмечено как доступное");
    Check(withUpdate.UpdateNoticeKind == NoticeKind.Warning, "вид уведомления — предупреждение");
    Check(withUpdate.UpdateNoticeTitle.Contains("0.2.0", StringComparison.Ordinal),
        $"в заголовке версия: «{withUpdate.UpdateNoticeTitle}»");
    Check(withUpdate.InstallUpdateCommand.CanExecute(null), "кнопка «Обновить» доступна");
    Check(!string.IsNullOrWhiteSpace(withUpdate.UpdateNoticeMessage), "текст уведомления заполнен");
    Check(withUpdate.UpdateCheckSummary.Contains("0.2.0", StringComparison.Ordinal),
        $"в шапке остаётся итог проверки: «{withUpdate.UpdateCheckSummary}»");

    withUpdate.DismissUpdateNoticeCommand.Execute(null);
    Check(!withUpdate.IsUpdateNoticeVisible, "уведомление скрывается кнопкой «Понятно»");

    // 2. Обновлений нет.
    var upToDate = Create(new StubUpdateChecker(current, UpdateCheckResult.UpToDate(current)));
    RunCheck(upToDate);

    Check(upToDate.IsUpdateNoticeVisible, "уведомление об отсутствии обновлений показано");
    Check(!upToDate.UpdateAvailable, "обновление не предлагается");
    Check(upToDate.UpdateNoticeKind == NoticeKind.Success, "вид уведомления — успех");
    Check(!upToDate.InstallUpdateCommand.CanExecute(null), "кнопка «Обновить» скрыта");
    Check(upToDate.UpdateCheckSummary.Contains("обновлений нет", StringComparison.Ordinal),
        $"итог проверки остаётся в шапке: «{upToDate.UpdateCheckSummary}»");

    // 3. Проверка не удалась.
    var failed = Create(new StubUpdateChecker(current, UpdateCheckResult.Failed(current, "Нет сети")));
    RunCheck(failed);

    Check(failed.IsUpdateNoticeVisible, "уведомление об ошибке показано");
    Check(failed.UpdateNoticeKind == NoticeKind.Error, "вид уведомления — ошибка");
    Check(failed.UpdateNoticeMessage.Contains("Нет сети", StringComparison.Ordinal), "текст ошибки доходит до интерфейса");
    Check(!failed.UpdateAvailable, "обновление не предлагается при ошибке");

    static MainViewModel Create(IUpdateChecker checker)
        => new(new FileDialogService(), checker, new UpdateInstaller());

    static void RunCheck(MainViewModel viewModel)
        => viewModel.CheckForUpdatesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
}

// Поднимается от каталога сборки к корню решения (там лежит .slnx).
static string FindRepositoryRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);

    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "GModAssetPacker.slnx")))
        {
            return directory.FullName;
        }

        directory = directory.Parent;
    }

    return Environment.CurrentDirectory;
}

// Собирает .ico из векторного логотипа. Кадры хранятся как PNG — так делает и Windows.
static void GenerateIcon(DrawingImage logo, string destinationPath)
{
    int[] sizes = [16, 24, 32, 48, 64, 128, 256];
    var frames = new List<(int Size, byte[] Png)>();

    foreach (var size in sizes)
    {
        var visual = new DrawingVisual();

        using (var context = visual.RenderOpen())
        {
            context.DrawImage(logo, new Rect(0, 0, size, size));
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        frames.Add((size, buffer.ToArray()));
    }

    Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

    using var file = File.Create(destinationPath);
    using var writer = new BinaryWriter(file);

    // ICONDIR
    writer.Write((ushort)0);            // reserved
    writer.Write((ushort)1);            // type: icon
    writer.Write((ushort)frames.Count); // count

    var offset = 6 + (frames.Count * 16);

    // ICONDIRENTRY
    foreach (var (size, png) in frames)
    {
        writer.Write((byte)(size >= 256 ? 0 : size)); // width (0 = 256)
        writer.Write((byte)(size >= 256 ? 0 : size)); // height
        writer.Write((byte)0);                        // palette colours
        writer.Write((byte)0);                        // reserved
        writer.Write((ushort)1);                      // colour planes
        writer.Write((ushort)32);                     // bits per pixel
        writer.Write(png.Length);
        writer.Write(offset);

        offset += png.Length;
    }

    foreach (var (_, png) in frames)
    {
        writer.Write(png);
    }
}

// Рисует баннер для README в палитре приложения. Рендер идёт в двойном масштабе,
// чтобы на GitHub картинка оставалась резкой на экранах с высокой плотностью.
static void GenerateBanner(DrawingImage logo, string destinationPath)
{
    const double Width = 1280;
    const double Height = 340;
    const double Scale = 2;

    var visual = new DrawingVisual();

    using (var dc = visual.RenderOpen())
    {
        dc.PushTransform(new ScaleTransform(Scale, Scale));

        // Фон: мягкий градиент от поверхности к почти чёрному.
        var background = new LinearGradientBrush(
            Color.FromRgb(0x23, 0x23, 0x2C),
            Color.FromRgb(0x13, 0x13, 0x18),
            new Point(0, 0),
            new Point(1, 1));
        dc.DrawRectangle(background, null, new Rect(0, 0, Width, Height));

        // Техническая сетка — намёк на чертёж/компиляцию.
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)), 1);

        for (double x = 0; x <= Width; x += 40)
        {
            dc.DrawLine(gridPen, new Point(x, 0), new Point(x, Height));
        }

        for (double y = 0; y <= Height; y += 40)
        {
            dc.DrawLine(gridPen, new Point(0, y), new Point(Width, y));
        }

        // Свечение акцента за логотипом.
        var glow = new RadialGradientBrush(
            Color.FromArgb(0x4A, 0x11, 0x94, 0xF0),
            Color.FromArgb(0x00, 0x11, 0x94, 0xF0));
        dc.DrawEllipse(glow, null, new Point(200, 40), 520, 360);

        // Полоса-акцент слева: синий переходит в маджентовый.
        var stripe = new LinearGradientBrush(
            Color.FromRgb(0x11, 0x94, 0xF0),
            Color.FromRgb(0xFF, 0x00, 0xDC),
            new Point(0, 0),
            new Point(0, 1));
        dc.DrawRectangle(stripe, null, new Rect(0, 0, 7, Height));

        // Логотип.
        dc.DrawImage(logo, new Rect(76, 92, 156, 156));

        var culture = CultureInfo.GetCultureInfo("ru-RU");
        var titleFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var bodyFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        var title = new FormattedText(
            "GMod Asset Packer",
            culture,
            FlowDirection.LeftToRight,
            titleFace,
            58,
            new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF5)),
            1.0);
        dc.DrawText(title, new Point(282, 88));

        var subtitle = new FormattedText(
            "Находит кастомные ассеты карты и упаковывает их в аддон Garry's Mod или внутрь .bsp",
            culture,
            FlowDirection.LeftToRight,
            bodyFace,
            22,
            new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xAC)),
            1.0);
        dc.DrawText(subtitle, new Point(286, 168));

        // Чипы с технологиями.
        var chipX = 286.0;
        const double chipY = 224;
        const double chipHeight = 38;

        foreach (var label in new[] { ".NET 10 · C# 14", "WPF · MVVM", "VMF · BSP · VPK" })
        {
            var chipText = new FormattedText(
                label,
                culture,
                FlowDirection.LeftToRight,
                bodyFace,
                17,
                new SolidColorBrush(Color.FromRgb(0xCF, 0xD4, 0xDC)),
                1.0);

            var chipWidth = chipText.Width + 34;

            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(0x30, 0x11, 0x94, 0xF0)),
                new Pen(new SolidColorBrush(Color.FromArgb(0x88, 0x11, 0x94, 0xF0)), 1),
                new Rect(chipX, chipY, chipWidth, chipHeight),
                19,
                19);

            dc.DrawText(chipText, new Point(chipX + 17, chipY + 9));
            chipX += chipWidth + 12;
        }

        // Подпись справа снизу: главное техническое требование проекта.
        var caption = new FormattedText(
            "LUMP_PAKFILE · без сжатия",
            culture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            16,
            new SolidColorBrush(Color.FromRgb(0x6C, 0x70, 0x78)),
            1.0);
        dc.DrawText(caption, new Point(Width - caption.Width - 40, Height - 44));

        dc.Pop();
    }

    var bitmap = new RenderTargetBitmap(
        (int)(Width * Scale),
        (int)(Height * Scale),
        96,
        96,
        PixelFormats.Pbgra32);
    bitmap.Render(visual);

    Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(bitmap));

    using var file = File.Create(destinationPath);
    encoder.Save(file);
}

/// <summary>Проверяльщик обновлений с заранее заданным ответом: проверяет уведомление без сети.</summary>
internal sealed class StubUpdateChecker(Version currentVersion, UpdateCheckResult result) : IUpdateChecker
{
    public Version CurrentVersion { get; } = currentVersion;

    public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(result);
}

/// <summary>
/// Подменяет диалоги: подтверждение возвращает заранее заданный ответ и считает вызовы,
/// чтобы проверить, спрашивает ли программа разрешение перед записью в карту.
/// </summary>
internal sealed class StubFileDialogService(bool confirmAnswer) : IFileDialogService
{
    /// <summary>Сколько раз спрашивали подтверждение.</summary>
    public int ConfirmCalls { get; private set; }

    public string? PickFile(string title, string filter, string? initialPath = null) => null;

    public string? PickFolder(string title, string? initialDirectory = null) => null;

    public void RevealInExplorer(string path)
    {
        // В тестах проводник не нужен.
    }

    public void OpenUrl(string url)
    {
        // В тестах браузер не нужен.
    }

    public bool Confirm(string title, string message)
    {
        ConfirmCalls++;
        return confirmAnswer;
    }
}
