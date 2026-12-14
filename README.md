<p align="center">
  <img src="docs/banner.png" alt="GMod Asset Packer — находит кастомные ассеты карты и упаковывает их в аддон Garry's Mod или внутрь .bsp" width="100%">
</p>

# GMod Asset Packer

Десктопная утилита для мапперов Garry's Mod: сканирует исходники (`.vmf`) и скомпилированные карты (`.bsp`),
находит используемые кастомные ассеты (материалы, текстуры, модели, звуки), отсеивает стандартный контент
(HL2, CS:S, сам GMod) и упаковывает недостающие файлы в папку аддона или напрямую в `.bsp` (`LUMP_PAKFILE`).

Стек: .NET 10.0 (C# 14) + WPF, MVVM на `CommunityToolkit.Mvvm`, KeyValues на `ValveKeyValue`.

## Структура решения

```
GModAssetPacker.slnx
├── GModAssetPacker.Core/            net10.0, Class Library — бизнес-логика, без ссылок на WPF
│   ├── Models/                      AssetItem, AssetType, AssetStatus, AssetOrigin, PackTarget
│   ├── Scanners/
│   │   ├── VmfScanner.cs            разбор .vmf
│   │   ├── BspScanner.cs            разбор .bsp: ENTITIES, TEXDATA, OVERLAYS, PAKFILE
│   │   ├── Bsp/BspFile.cs           заголовок и оглавление lump'ов, SubStream поверх LUMP_PAKFILE
│   │   ├── KeyValuesAssetWalker.cs  общий обход KeyValues (один для VMF и BSP)
│   │   ├── AssetReferenceRules.cs   таблица «класс + ключ → тип ассета»
│   │   ├── AssetCollector.cs        склейка повторов в уникальные AssetItem
│   │   └── MapScanner.cs            фасад: выбирает сканер по расширению
│   ├── Resolvers/
│   │   ├── VpkArchive.cs            чтение VPK v1/v2 (тома + однoфайловые)
│   │   ├── GmaArchive.cs            чтение аддонов мастерской (.gma)
│   │   ├── IAssetArchive.cs         общий вид архива для VPK и GMA
│   │   ├── GamePathResolver.cs      поиск по папкам и архивам, признак стандартного контента
│   │   ├── GameSearchPaths.cs       обход аддонов, workshop, mount.cfg
│   │   ├── MaterialDependencyScanner.cs  .vmt → .vtf и Patch.include
│   │   └── AssetResolutionService.cs     простановка статусов + зависимости
│   ├── Filters/                     StockContentFilter, AssetTypeFilter
│   ├── Packers/
│   │   ├── PackContracts.cs         PackSource, PackProgress, PackResult
│   │   ├── AddonFolderPacker.cs     раскладка в папку аддона + addon.json
│   │   └── BspPakPacker.cs          встраивание в LUMP_PAKFILE без сжатия
│   └── Updates/
│       ├── UpdateModels.cs          версия из тега, результат проверки
│       ├── GitHubUpdateChecker.cs   запрос к /releases/latest
│       └── UpdateInstaller.cs       скачивание, распаковка, скрипт замены .exe
├── GModAssetPacker.UI/              net10.0-windows, WPF Application
│   ├── Views/                       MainWindow.xaml
│   ├── ViewModels/                  MainViewModel (source generators)
│   ├── Services/                    IFileDialogService — диалоги вне ViewModel
│   ├── Styles/Theme.xaml            палитра + шаблоны всех контролов
│   └── Assets/                      Logo.xaml (вектор), gmod_asset_packer_logo.svg (мастер), app.ico
└── tools/
    ├── CoreSmoke/                   проверки ядра на настоящих .vmf / .bsp / .vpk (вне решения)
    └── XamlSmoke/                   проверка XAML + рендер превью в docs/ui-preview.png
```

Общие свойства (`LangVersion`, `Nullable`, анализаторы) — в `Directory.Build.props`,
версии NuGet-пакетов — в `Directory.Packages.props` (Central Package Management).

## Палитра

| Роль | Цвет |
|---|---|
| Фон | `#1E1E24` |
| Поверхность / поверхность+ | `#23232B` / `#2A2A34` |
| Акцент | `#1194F0` |
| Ошибка | `#FF00DC` |
| Успех | `#4ADE80` |
| Текст основной / вторичный | `#F2F3F5` / `#9AA0AC` |

Кисти и шаблоны контролов — в `GModAssetPacker.UI/Styles/Theme.xaml`. Словарь не ссылается на типы проекта
и не использует свои конвертеры, поэтому окно открывается в Blend и в конструкторе VS без ошибок.
Стили `ComboBox`, `TabControl`, `DataGrid` и `TreeView` добавятся на этапе 4.

## Как это работает

1. **Разбор карты.** `MapScanner` выбирает `VmfScanner` или `BspScanner`.
   - VMF: обход дерева, материалы граней брашей, `prop_static`, `ambient_generic`, `info_particle_system`,
     `env_sprite`, `info_overlay`, `skyname`.
   - BSP: lump `ENTITIES`, материалы из `TEXDATA` (все грани, включая дисплейсменты), оверлеи, список
     уже упакованных файлов из `LUMP_PAKFILE`.
2. **Склейка.** `AssetCollector` сводит повторы к уникальным путям: одна текстура на сотнях граней — один ассет.
3. **Поиск файлов.** `GameSearchPaths` собирает места поиска в том порядке, в каком их видит движок:
   контент, поставленный игроком (распакованные аддоны, архивы GMA, подписки мастерской, точки
   монтирования из `cfg/mount.cfg`), затем `garrysmod` с его VPK и смонтированные игры вроде HL2 и CS:S.
   Внутри аддонов корни ищутся рекурсивно, поэтому находятся и вложенные раскладки вида
   `addons/Пачка/Аддон/materials/...`.
4. **Зависимости.** Для найденных кастомных `.vmt` читается содержимое: `$basetexture`, `$bumpmap` и прочие
   текстурные ключи плюс `Patch → include`. Найденные `.vtf` добавляются в список и тоже проверяются.
5. **Статусы.** `Найден` — есть в кастомном контенте, надо упаковывать; `Стандартный` — есть в базовой игре,
   упаковывать не нужно; `Не найден` — ссылка битая.

Панель «Где искали» в правой части окна показывает, какие места поиска программа нашла. Если ассеты
не находятся, по ней видно, попала ли в поиск нужная папка.

## Обновление

Через пять секунд после запуска программа спрашивает GitHub о последнем релизе
(`/releases/latest`, без авторизации) и показывает всплывающее уведомление внизу окна:

| Что нашлось | Уведомление |
|---|---|
| Версия новее | «Доступна версия 0.3.0» + кнопки «Обновить» и «Подробнее», висит до закрытия |
| Версия та же | «Обновлений нет», само скрывается через 7 секунд |
| Нет сети или GitHub недоступен | «Не удалось проверить обновления» с текстом ошибки |

Кнопка **«Обновить»** скачивает архив релиза, распаковывает его и запускает скрипт замены.
Сам себя работающий `.exe` перезаписать не может — Windows держит файл открытым, — поэтому программа
закрывается, а скрипт PowerShell ждёт завершения процесса, копирует новый файл поверх старого и запускает
программу заново. Если прав на запись нет, вместо перезапуска открывается папка со скачанным архивом.

Проверку можно запустить вручную кнопкой «Проверить обновления» в шапке окна.

### Решения, которые стоит знать

- **`ValveKeyValue` не принимает несколько корневых объектов**, а VMF — это последовательность блоков
  `versioninfo`, `visgroups`, `world`, `entity`… Поэтому файл оборачивается в синтетический корень `vmf { … }`;
  структура внутри не меняется. Lump `ENTITIES` устроен так же, но без имён у блоков — сущность опознаётся по ключу `classname`.
- **Стандартность определяется по VPK, а не по списку путей.** Valve поставляет базовый контент архивами,
  всё россыпью — это то, что положил пользователь. Плюс жёстко отсекаются `materials/tools/` и `materials/dev/`.
- **ZIP внутри `LUMP_PAKFILE` пишется без сжатия** (`CompressionLevel.NoCompression`): движок Source не читает
  сжатые пакфайлы внутри карты. Проверки ядра собирают такой архив и читают его обратно.
- **VPK:** поддерживаются версии 1 и 2, многотомные (`pak01_dir.vpk` + `pak01_000.vpk`) и однoфайловые
  аддонские архивы, где данные лежат сразу за деревом.
- **GMA:** аддоны мастерской читаются напрямую; таблица файлов разбирается один раз, содержимое
  подтягивается по смещению, поэтому аддон на гигабайт не копируется в память.
- **Вложенные аддоны.** Корнем поиска считается папка, внутри которой лежат каталоги ассетов.
  Такие папки ищутся рекурсивно до шести уровней, потому что аддоны часто распаковывают в
  папку-контейнер, а внутри неё ещё несколько аддонов.
- **mount.cfg.** Разбирается `cfg/mount.cfg`: дополнительные точки монтирования добавляются к поиску.
  Смонтированные игры считаются стандартным контентом, свои папки — нет.

## Сборка и проверки

```powershell
dotnet build GModAssetPacker.slnx

# 146 проверок ядра на настоящих файлах: VMF, синтетический BSP, VPK, резолвер, VMT, фильтры, упаковка, обновления
dotnet build tools/CoreSmoke/CoreSmoke.csproj
tools/CoreSmoke/bin/Debug/net10.0/CoreSmoke.exe

# Проверка обращения к настоящему GitHub (нужна сеть, по умолчанию не запускается)
tools/CoreSmoke/bin/Debug/net10.0/CoreSmoke.exe --live-update-check

# Проверка XAML, логики ViewModel + рендер превью в docs/ui-preview.png
dotnet build tools/XamlSmoke/XamlSmoke.csproj
tools/XamlSmoke/bin/Debug/net10.0-windows/XamlSmoke.exe```

`CoreSmoke` пишет фикстуры в `.tmp/` рядом с решением и удаляет их после прогона.
`XamlSmoke` разворачивает визуальное дерево `MainWindow` в памяти (без показа окна), поэтому ловит ошибки,
невидимые компилятору XAML: отсутствующие `StaticResource`, ошибки в `ControlTemplate`, несовпадение `TargetType`.

> Если сборка падает с `\\.\pipe\LOCAL\dotnet_... is denied` (MSBuild/Roslyn не могут открыть именованный
> канал) или `Access to the path '…\Temp\WPF\…' is denied` (WPF не может создать файл курсора), добавьте
> `-p:UseSharedCompilation=false -m:1` и задайте `TMP`/`TEMP` внутри рабочей папки.

## Текущий статус

- **Этап 1** — структура решения, модели, каркас ViewModel, тёмная тема, макет окна. ✔
- **Этап 2** — разбор VMF и BSP, поиск по папкам и VPK, зависимости материалов, фильтры, счётчики и отмена. ✔
- **Этап 3** — упаковка: папка аддона с `addon.json` и встраивание в `LUMP_PAKFILE` без сжатия. ✔
- **Этап 4** — иконка приложения из вектора, публикация готового `.exe`, автообновление через GitHub
  с проверкой при запуске и уведомлением внизу окна. ✔

Что осталось на будущее: `DataGrid` вместо `ListView`, разбор `scripts/game_sounds*.txt` для звуков-скриптов,
drag&drop карты в окно, CI на GitHub Actions.

### Публикация

```powershell
dotnet publish GModAssetPacker.UI -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:DebugType=none -o publish
```

Готовый `GModAssetPacker.exe` (~650 КБ) требует установленного .NET 10 Desktop Runtime.