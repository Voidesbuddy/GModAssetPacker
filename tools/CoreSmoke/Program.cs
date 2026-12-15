// Проверки ядра на настоящих файлах: VMF пишется как текст, BSP собирается побайтно по формату Source.
// Фикстуры создаются в .tmp рядом с решением и удаляются после прогона.
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using GModAssetPacker.Core.Filters;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Packers;
using GModAssetPacker.Core.Resolvers;
using GModAssetPacker.Core.Scanners;
using GModAssetPacker.Core.Scanners.Bsp;
using GModAssetPacker.Core.Updates;

var failures = 0;
var root = Path.Combine(FindRepositoryRoot(), ".tmp", "core-smoke");

if (Directory.Exists(root))
{
    Directory.Delete(root, recursive: true);
}

Directory.CreateDirectory(root);

try
{
    Console.WriteLine("=== 1. Нормализация путей ===");
    Normalization();

    Console.WriteLine();
    Console.WriteLine("=== 2. Сканер VMF ===");
    await VmfAsync();

    Console.WriteLine();
    Console.WriteLine("=== 3. Номера lump'ов BSP ===");
    LumpIndices();

    Console.WriteLine();
    Console.WriteLine("=== 4. Сканер BSP ===");
    await BspAsync();

    Console.WriteLine();
    Console.WriteLine("=== 4. Чтение VPK ===");
    Vpk();

    Console.WriteLine();
    Console.WriteLine("=== 5. Резолвер игры и зависимости материалов ===");
    await ResolverAsync();

    Console.WriteLine();
    Console.WriteLine("=== 5b. Вложенные аддоны, mount.cfg, GMA ===");
    await AddonDiscoveryAsync();

    Console.WriteLine();
    Console.WriteLine("=== 5c. Поиск по имени файла ===");
    await NameSearchAsync();

    Console.WriteLine();
    Console.WriteLine("=== 5d. Несколько библиотек Steam ===");
    await MultiLibraryAsync();

    Console.WriteLine();
    Console.WriteLine("=== 5e. Части моделей и повреждённые материалы ===");
    await ModelPartsAsync();

    Console.WriteLine();
    Console.WriteLine("=== 6. Фильтры ===");
    Filters();

    Console.WriteLine();
    Console.WriteLine("=== 7. Упаковка ===");
    await PackingAsync();

    Console.WriteLine();
    Console.WriteLine("=== 8. Обновления ===");
    await UpdatesAsync();

    // Обращение к настоящему GitHub — только по явному запросу, чтобы обычный прогон не зависел от сети.
    if (args.Contains("--live-update-check"))
    {
        Console.WriteLine();
        Console.WriteLine("=== 9. Живая проверка обновлений (нужна сеть) ===");
        await LiveUpdateCheckAsync();
    }
}
catch (Exception ex)
{
    Console.WriteLine("ИСКЛЮЧЕНИЕ: " + ex);
    failures++;
}
finally
{
    try
    {
        Directory.Delete(root, recursive: true);
    }
    catch (IOException)
    {
        // Временный каталог останется — не повод падать.
    }
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : $"ПРОВАЛЕНО ПРОВЕРОК: {failures}");
return failures == 0 ? 0 : 1;

//  ============================  Проверки  ============================

void Normalization()
{
    Equal("materials/brick/wall.vmt", AssetReference.NormalizePath("BRICK/WALL", AssetType.Material), "материал без каталога и расширения");
    Equal("materials/brick/wall.vmt", AssetReference.NormalizePath(@"Materials\Brick\Wall.VMT", AssetType.Material), "обратные слэши и верхний регистр");
    Equal("materials/decals/blood.vmt", AssetReference.NormalizePath("decals/blood", AssetType.Material), "декаль получает .vmt");
    Equal("models/props_c17/canister01a.mdl", AssetReference.NormalizePath("models/props_c17/canister01a.mdl", AssetType.Model), "готовый путь модели не меняется");
    Equal("sound/mymap/loop.wav", AssetReference.NormalizePath("sound/mymap/loop.wav", AssetType.Sound), "звук с префиксом sound/");
    Equal("sound/mymap/loop.wav", AssetReference.NormalizePath("mymap/loop.wav", AssetType.Sound), "звук без префикса получает sound/");
    Equal("particles/fire.pcf", AssetReference.NormalizePath("fire.pcf", AssetType.Particle), "частицы получают каталог particles/");
    Equal("sprites/glow.spr", AssetReference.NormalizePath("glow.spr", AssetType.Sprite), "спрайт получает каталог sprites/");
    Equal("materials/a/b.vmt", AssetReference.NormalizePath("../materials/a/b", AssetType.Material, "x"), "../ внутри пути раскрывается");
    Equal(string.Empty, AssetReference.NormalizePath("   ", AssetType.Material), "пустая строка");

    var sky = AssetReference.FromSkyName("sky_custom", AssetOrigin.Vmf, "test").Select(r => r.LogicalPath).ToList();
    Equal(7, sky.Count, "skyname даёт 7 материалов");
    Check(sky.Contains("materials/skybox/sky_customrt.vmt"), "грань rt неба");
    Check(sky.Contains("materials/skybox/sky_custom.vmt"), "материал 2D-неба");
}

async Task VmfAsync()
{
    var path = Path.Combine(root, "gm_smoke.vmf");
    await File.WriteAllTextAsync(path, Fixtures.Vmf, Encoding.UTF8);

    var scanner = new VmfScanner();
    Check(scanner.CanScan(path), "VmfScanner принимает .vmf");

    var recording = new RecordingProgress();
    var result = await scanner.ScanAsync(path, recording);

    var paths = result.References.Select(r => r.LogicalPath).ToHashSet(StringComparer.Ordinal);

    Check(paths.Contains("materials/mymap/wall_brick.vmt"), "материал грани браша");
    Check(paths.Contains("materials/mymap/floor_tile.vmt"), "второй материал грани");
    Check(paths.Contains("models/mymap/custom_crate.mdl"), "модель из скрытой сущности (hidden)");
    Check(paths.Contains("models/props_c17/canister01a.mdl"), "модель prop_static");
    Check(paths.Contains("sound/mymap/loop_hum.wav"), "звук ambient_generic");
    Check(paths.Contains("particles/my_custom_fire.pcf"), "частицы info_particle_system");
    Check(paths.Contains("sprites/mymap/glow.spr"), "спрайт env_sprite");
    Check(paths.Contains("materials/decals/mymap/blood.vmt"), "материал info_overlay");
    Check(paths.Contains("materials/skybox/sky_customrt.vmt"), "небо из skyname");

    Equal(7, result.EntityCount, "сущностей разобрано");
    Equal(2, result.BrushFaceCount, "граней с материалом");

    var sprite = result.References.First(r => r.LogicalPath.EndsWith(".spr", StringComparison.Ordinal));
    Equal(AssetType.Sprite, sprite.Type, "спрайт распознан как Sprite");

    var particle = result.References.First(r => r.LogicalPath.EndsWith(".pcf", StringComparison.Ordinal));
    Equal(AssetType.Particle, particle.Type, "частицы распознаны как Particle");

    Check(result.Warnings.Count == 0, "разбор VMF без замечаний: " + string.Join(" | ", result.Warnings));

    var collected = AssetCollector.Collect(result);
    Equal(collected.Count, collected.Select(a => a.LogicalPath).Distinct(StringComparer.Ordinal).Count(), "AssetCollector без дубликатов");

    var wall = collected.Single(a => a.LogicalPath == "materials/mymap/wall_brick.vmt");
    Check(wall.Type == AssetType.Material && wall.Origin == AssetOrigin.Vmf, "тип и источник собранного ассета");
    Check(wall.ReferencedBy.Count > 0, "записано, кто ссылается на ассет");

    Check(recording.Reports.Count > 0, $"прогресс сообщался ({recording.Reports.Count} отчётов)");
    Check(recording.Reports.Any(r => r.Stage == "Готово"), "последний этап — «Готово»");
    Check(recording.Reports.Any(r => r.Detail == "prop_static"), "в прогрессе видны имена классов");
}

async Task BspAsync()
{
    var path = Path.Combine(root, "gm_smoke.bsp");
    Fixtures.BuildBsp(path);

    var scanner = new BspScanner();
    Check(scanner.CanScan(path), "BspScanner принимает .bsp");

    var result = await scanner.ScanAsync(path);
    var paths = result.References.Select(r => r.LogicalPath).ToHashSet(StringComparer.Ordinal);

    Check(paths.Contains("materials/mymap/wall_brick.vmt"), "материал из TEXDATA");
    Check(paths.Contains("materials/tools/toolsnodraw.vmt"), "второй материал из TEXDATA");
    Check(paths.Contains("models/mymap/statue.mdl"), "модель из ENTITIES");
    Check(paths.Contains("sound/mymap/ambience/rumble.wav"), "звук из ENTITIES без префикса sound/");
    Check(paths.Contains("materials/skybox/sky_testrt.vmt"), "небо из worldspawn");

    Equal(3, result.EntityCount, "сущностей в BSP (worldspawn + 2)");
    Equal(2, result.BrushFaceCount, "материалов граней");

    Check(result.EmbeddedFiles.Contains("materials/already/packed.vmt"),
        "файл из LUMP_PAKFILE найден: " + string.Join(", ", result.EmbeddedFiles));

    Check(result.Warnings.Count == 0, "разбор BSP без замечаний: " + string.Join(" | ", result.Warnings));

    // Повреждённый файл должен давать понятную ошибку, а не падение где-то в недрах парсера.
    var broken = Path.Combine(root, "broken.bsp");
    await File.WriteAllBytesAsync(broken, new byte[2048]);
    var thrown = false;
    try
    {
        await scanner.ScanAsync(broken);
    }
    catch (InvalidDataException)
    {
        thrown = true;
    }

    Check(thrown, "не-BSP файл отвергается с InvalidDataException");
}

void Vpk()
{
    // Вариант 1: данные в отдельном томе pak01_000.vpk — так упаковывает vpk.exe большие архивы.
    var split = Path.Combine(root, "vpk-split");
    Directory.CreateDirectory(split);
    Fixtures.BuildVpk(Path.Combine(split, "pak01_dir.vpk"), singleFile: false,
    [
        ("materials/mymap/alpha.vmt", Encoding.UTF8.GetBytes("VertexLitGeneric {}"), false),
        ("models/mymap/bravo.mdl", Encoding.UTF8.GetBytes("MDL-DATA"), false),
        ("sound/mymap/charlie.wav", Encoding.UTF8.GetBytes("RIFF"), true), // preload целиком
    ]);

    using (var archive = VpkArchive.Open(Path.Combine(split, "pak01_dir.vpk")))
    {
        Equal(3, archive.Entries.Count, "файлов в VPK");
        Equal(1, archive.Version, "версия VPK");

        Check(archive.Contains("materials/mymap/alpha.vmt"), "поиск без учёта регистра");
        Equal("VertexLitGeneric {}", Encoding.UTF8.GetString(archive.ReadAllBytes("materials/mymap/alpha.vmt")), "данные из тома");
        Equal("RIFF", Encoding.UTF8.GetString(archive.ReadAllBytes("sound/mymap/charlie.wav")), "данные из preload");
        Check(!archive.Contains("materials/nope.vmt"), "отсутствующий файл не находится");
    }

    // Вариант 2: всё в одном *_dir.vpk — так выглядят маленькие аддонские архивы.
    var single = Path.Combine(root, "vpk-single");
    Directory.CreateDirectory(single);
    Fixtures.BuildVpk(Path.Combine(single, "addon_dir.vpk"), singleFile: true,
    [
        ("materials/mymap/delta.vmt", Encoding.UTF8.GetBytes("UnlitGeneric {}"), false),
    ]);

    using (var archive = VpkArchive.Open(Path.Combine(single, "addon_dir.vpk")))
    {
        Equal("UnlitGeneric {}", Encoding.UTF8.GetString(archive.ReadAllBytes("materials/mymap/delta.vmt")),
            "данные из секции после дерева в одном файле");
    }

    // Тома не должно быть — сообщение должно быть понятным.
    var brokenDir = Path.Combine(root, "vpk-broken");
    Directory.CreateDirectory(brokenDir);
    Fixtures.BuildVpk(Path.Combine(brokenDir, "pak01_dir.vpk"), singleFile: false,
        [("materials/x/y.vmt", Encoding.UTF8.GetBytes("data"), false)]);
    File.Delete(Path.Combine(brokenDir, "pak01_000.vpk"));

    using (var archive = VpkArchive.Open(Path.Combine(brokenDir, "pak01_dir.vpk")))
    {
        var lost = false;
        try
        {
            archive.ReadAllBytes("materials/x/y.vmt");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            lost = true;
        }

        Check(lost, "отсутствующий том даёт понятную ошибку чтения");
    }
}

async Task ResolverAsync()
{
    var game = Path.Combine(root, "game");
    var garrysmod = Path.Combine(game, "garrysmod");
    var addon = Path.Combine(garrysmod, "addons", "my_map");

    Fixtures.BuildGameTree(garrysmod, addon);

    using var resolver = new GamePathResolver(
    [
        new GameSearchPath(addon, "addon: my_map", IsStock: false),
        new GameSearchPath(garrysmod, "garrysmod", IsStock: true),
    ]);

    // 1. Стандартный контент лежит в VPK базовой игры.
    var stock = resolver.Resolve("materials/tools/toolsnodraw.vmt");
    Check(stock is not null, "материал найден в VPK базовой игры");
    Check(stock!.IsStock, "контент из VPK стандартного корня помечен как стандартный");
    Check(stock.Container.Contains("pak01_dir.vpk"), $"контейнер: {stock.Container}");

    // 2. Пользовательский материал — россыпью в аддоне.
    var custom = resolver.Resolve("materials/mymap/wall.vmt");
    Check(custom is not null && !custom.IsStock, "материал аддона помечен как кастомный");
    Equal("materials/mymap/wall.vmt", custom!.LogicalPath, "путь найденного файла");

    // 3. Текстура, на которую ссылается материал, тоже находится.
    Check(resolver.Resolve("materials/mymap/wall_color.vtf") is not null, "текстура материала найдена");
    Check(resolver.Resolve("materials/mymap/absent.vmt") is null, "отсутствующий ассет не найден");

    // 4. Материал с Patch → include.
    var patched = resolver.Resolve("materials/mymap/patched.vmt");
    Check(patched is not null, "материал с Patch найден");

    // 5. Полный проход: статусы + автоматические зависимости.
    var assets = new List<AssetItem>
    {
        new() { LogicalPath = "materials/mymap/wall.vmt", Type = AssetType.Material },
        new() { LogicalPath = "materials/mymap/patched.vmt", Type = AssetType.Material },
        new() { LogicalPath = "materials/tools/toolsnodraw.vmt", Type = AssetType.Material },
        new() { LogicalPath = "materials/mymap/absent.vmt", Type = AssetType.Material },
        new() { LogicalPath = "models/mymap/statue.mdl", Type = AssetType.Model },
    };

    var service = new AssetResolutionService(resolver);
    var summary = await service.ResolveAsync(assets);

    Equal(AssetStatus.Resolved, assets[0].Status, "кастомный материал помечен «Найден»");
    Equal(AssetStatus.Stock, assets[2].Status, "стандартный материал помечен «Стандартный»");
    Equal(AssetStatus.Missing, assets[3].Status, "отсутствующий материал помечен «Не найден»");
    Equal(AssetStatus.Resolved, assets[4].Status, "модель найдена");

    // wall.vmt + wall_color.vtf + patched.vmt + base.vmt + base_color.vtf + statue.mdl
    Equal(6, summary.Resolved, "найдено кастомных (включая зависимости)");
    Equal(1, summary.Stock, "найдено стандартных");
    Equal(1, summary.Missing, "не найдено");

    var dependencies = summary.Dependencies.Select(d => d.LogicalPath).ToList();
    Check(dependencies.Contains("materials/mymap/wall_color.vtf"), "текстура $basetexture добавлена как зависимость");
    Check(dependencies.Contains("materials/mymap/base.vmt"), "материал из Patch.include добавлен как зависимость");

    // Зависимости тоже получили статус: текстура лежит рядом с материалом.
    var texture = summary.Dependencies.Single(d => d.LogicalPath == "materials/mymap/wall_color.vtf");
    Equal(AssetStatus.Resolved, texture.Status, "зависимость-текстура найдена");
    Equal(AssetType.Texture, texture.Type, "тип зависимости — текстура");

    Check(assets[0].SizeBytes > 0, $"размер файла заполнен: {assets[0].SizeBytes}");

    // 6. Разбор VMT напрямую.
    var shader = MaterialDependencyScanner.ReadDependencies(
        """
        VertexLitGeneric
        {
            "$basetexture" "wall_color"
            "$bumpmap" "materials/shared/normal"
            "$phong" "1"
            "$surfaceprop" "brick"
            "$envmapmask" "env_cubemap"
        }
        """,
        "materials/mymap/simple.vmt");

    var shaderPaths = shader.Select(r => r.LogicalPath).ToList();
    Check(shaderPaths.Contains("materials/mymap/wall_color.vtf"), "относительная ссылка раскрыта от каталога материала");
    Check(shaderPaths.Contains("materials/wall_color.vtf"), "та же ссылка проверяется и от materials/");
    Check(shaderPaths.Contains("materials/shared/normal.vtf"), "абсолютная ссылка сохранена");
    Check(!shaderPaths.Any(p => p.Contains("env_cubemap", StringComparison.Ordinal)), "env_cubemap не считается текстурой");
    Check(shader.Where(r => r.ReferencedBy.EndsWith("$basetexture", StringComparison.Ordinal)).All(r => r.ReferencedBy == shader[0].ReferencedBy),
        "варианты одной ссылки помечены одинаково — по этому признаку сервис выбирает существующий");

    // Патч: имя корневого блока — Patch, include лежит прямо в нём.
    var patch = MaterialDependencyScanner.ReadDependencies(
        """
        Patch
        {
            include "materials/mymap/base.vmt"
            replace
            {
                "$basetexture" "wall_color"
            }
        }
        """,
        "materials/mymap/patched.vmt");

    var patchPaths = patch.Select(r => r.LogicalPath).ToList();
    Check(patchPaths.Contains("materials/mymap/base.vmt"), "include из Patch");
    Check(patchPaths.Contains("materials/mymap/wall_color.vtf"), "текстура из replace внутри Patch");
    Check(patch.Count >= 3, $"у патча есть варианты путей: {patch.Count}");
}

void Filters()
{
    var stockFilter = new StockContentFilter(excludeStock: true);

    Check(!stockFilter.ShouldInclude(new AssetItem { LogicalPath = "materials/tools/toolsnodraw.vmt", Type = AssetType.Material }),
        "materials/tools отсеивается как стандартный");
    Check(!stockFilter.ShouldInclude(new AssetItem { LogicalPath = "materials/dev/dev_measuregeneric01.vmt", Type = AssetType.Material }),
        "materials/dev отсеивается как стандартный");
    Check(stockFilter.ShouldInclude(new AssetItem { LogicalPath = "materials/mymap/wall.vmt", Type = AssetType.Material }),
        "кастомный материал остаётся");

    var disabled = new StockContentFilter(excludeStock: false);
    Check(disabled.ShouldInclude(new AssetItem { LogicalPath = "materials/tools/toolsnodraw.vmt", Type = AssetType.Material }),
        "при выключенном фильтре стандартный контент остаётся");

    var alreadyStock = new AssetItem { LogicalPath = "materials/mymap/wall.vmt", Type = AssetType.Material, Status = AssetStatus.Stock };
    Check(!stockFilter.ShouldInclude(alreadyStock), "ассет со статусом «Стандартный» не попадает в набор");

    var types = AssetTypeFilter.FromFlags(includeMaterials: true, includeModels: false, includeSounds: false);
    Check(types.ShouldInclude(new AssetItem { LogicalPath = "materials/a.vmt", Type = AssetType.Material }), "материалы включены");
    Check(types.ShouldInclude(new AssetItem { LogicalPath = "materials/a.vtf", Type = AssetType.Texture }), "текстуры идут с материалами");
    Check(!types.ShouldInclude(new AssetItem { LogicalPath = "models/a.mdl", Type = AssetType.Model }), "модели выключены");
    Check(!types.ShouldInclude(new AssetItem { LogicalPath = "sound/a.wav", Type = AssetType.Sound }), "звуки выключены");

    var sounds = AssetTypeFilter.FromFlags(includeMaterials: false, includeModels: false, includeSounds: true);
    Check(sounds.ShouldInclude(new AssetItem { LogicalPath = "sound/a.wav", Type = AssetType.Sound }), "звуки включены отдельно");
    Check(!sounds.ShouldInclude(new AssetItem { LogicalPath = "materials/a.vmt", Type = AssetType.Material }), "материалы выключены отдельно");
}

async Task PackingAsync()
{
    var sourceDirectory = Path.Combine(root, "pack-src");
    Directory.CreateDirectory(Path.Combine(sourceDirectory, "materials", "mymap"));
    Directory.CreateDirectory(Path.Combine(sourceDirectory, "models", "mymap"));

    var vmtPath = Path.Combine(sourceDirectory, "materials", "mymap", "wall.vmt");
    var vtfPath = Path.Combine(sourceDirectory, "materials", "mymap", "wall_color.vtf");
    var mdlPath = Path.Combine(sourceDirectory, "models", "mymap", "statue.mdl");

    await File.WriteAllTextAsync(vmtPath, "VertexLitGeneric { \"$basetexture\" \"wall_color\" }");
    await File.WriteAllTextAsync(vtfPath, "VTF-DATA-0123456789");
    await File.WriteAllTextAsync(mdlPath, "MDL-DATA");

    // 1. Папка аддона.
    var outputFolder = Path.Combine(root, "addon-out");
    var addonAssets = new List<AssetItem>
    {
        new() { LogicalPath = "materials/mymap/wall.vmt", Type = AssetType.Material },
        new() { LogicalPath = "materials/mymap/wall_color.vtf", Type = AssetType.Texture },
    };
    var addonSources = new List<PackSource>
    {
        new(addonAssets[0], () => File.OpenRead(vmtPath)),
        new(addonAssets[1], () => File.OpenRead(vtfPath)),
    };

    var addonResult = await new AddonFolderPacker().PackAsync(outputFolder, addonSources);

    Check(File.Exists(Path.Combine(outputFolder, "materials", "mymap", "wall.vmt")), "материал записан в папку аддона");
    Check(File.Exists(Path.Combine(outputFolder, "materials", "mymap", "wall_color.vtf")), "текстура записана рядом");
    Check(File.Exists(Path.Combine(outputFolder, "addon.json")), "addon.json создан");
    Equal(2, addonResult.WrittenCount, "записано файлов");
    Equal(AssetStatus.Packed, addonAssets[0].Status, "статус ассета после записи");

    var manifest = await File.ReadAllTextAsync(Path.Combine(outputFolder, "addon.json"));
    Check(manifest.Contains("\"title\"", StringComparison.Ordinal) && manifest.Contains("\"type\"", StringComparison.Ordinal),
        "addon.json содержит поля title и type");

    Equal("VTF-DATA-0123456789", await File.ReadAllTextAsync(Path.Combine(outputFolder, "materials", "mymap", "wall_color.vtf")),
        "содержимое файла не испорчено");

    // Повторная упаковка не перезаписывает без разрешения.
    addonAssets[0].Status = AssetStatus.Resolved;
    var againResult = await new AddonFolderPacker().PackAsync(outputFolder, addonSources);
    Equal(2, againResult.SkippedCount, "повторная упаковка пропускает уже записанные файлы");
    Equal(AssetStatus.AlreadyPacked, addonAssets[0].Status, "статус «Уже в сборке»");

    var overwriteResult = await new AddonFolderPacker(overwriteExisting: true).PackAsync(outputFolder, addonSources);
    Equal(2, overwriteResult.WrittenCount, "с overwriteExisting файлы перезаписываются");

    // 2. Встраивание в .bsp (в карте уже есть пакфайл).
    var bspIn = Path.Combine(root, "pack-in.bsp");
    Fixtures.BuildBsp(bspIn);
    var bspOut = Path.Combine(root, "pack-out.bsp");

    var modelAsset = new AssetItem { LogicalPath = "models/mymap/statue.mdl", Type = AssetType.Model };
    var modelSources = new List<PackSource> { new(modelAsset, () => File.OpenRead(mdlPath)) };

    var bspResult = await BspPakPacker.PackAsync(bspIn, bspOut, modelSources);
    Equal(1, bspResult.WrittenCount, "модель встроена в карту");
    Equal(AssetStatus.Packed, modelAsset.Status, "статус модели после встраивания");

    var packedScan = await new BspScanner().ScanAsync(bspOut);
    Check(packedScan.EmbeddedFiles.Contains("models/mymap/statue.mdl"), "новая модель видна в LUMP_PAKFILE");
    Check(packedScan.EmbeddedFiles.Contains("materials/already/packed.vmt"), "старый файл карты сохранён");
    Equal(3, packedScan.EntityCount, "ENTITIES читаются после сдвига lump'ов");
    Check(packedScan.References.Any(r => r.LogicalPath == "materials/mymap/wall_brick.vmt"),
        "TEXDATA читается после сдвига lump'ов");

    // Главная проверка: архив должен попасть в LUMP_PAKFILE, а остальные участки остаться целыми.
    // Раньше архив записывался в lump плоскостей, и движок падал с
    // «CollisionBSPData_LoadPlanes: funny lump size».
    var sourceLumps = ReadLumpTable(bspIn);
    var packedLumps = ReadLumpTable(bspOut);

    var planesIndex = (int)BspLumpType.Planes;
    var pakIndex = (int)BspLumpType.PakFile;

    Equal(sourceLumps[planesIndex].Length, packedLumps[planesIndex].Length,
        "lump плоскостей не изменился по длине");

    Check(packedLumps[planesIndex].Length > 0, $"плоскости в тестовой карте есть: {packedLumps[planesIndex].Length} байт");
    Check(packedLumps[planesIndex].Length % 20 == 0,
        $"размер плоскостей кратен 20 байтам: {packedLumps[planesIndex].Length}");

    // Содержимое плоскостей должно остаться прежним, а не просто совпасть по длине.
    var planesOffset = packedLumps[planesIndex].Offset;
    var sourceBytes = File.ReadAllBytes(bspIn);
    var packedBytes = File.ReadAllBytes(bspOut);

    var planesEqual = sourceBytes
        .AsSpan(sourceLumps[planesIndex].Offset, sourceLumps[planesIndex].Length)
        .SequenceEqual(packedBytes.AsSpan(planesOffset, packedLumps[planesIndex].Length));

    Check(planesEqual, "содержимое плоскостей не изменилось");

    Check(packedLumps[pakIndex].Length > 0, $"архив лежит в LUMP_PAKFILE ({pakIndex})");
    Check(sourceLumps[pakIndex].Length != packedLumps[pakIndex].Length || sourceLumps[pakIndex].Length == 0,
        "длина LUMP_PAKFILE пересчитана");

    using (var check = File.OpenRead(bspOut))
    {
        check.Position = packedLumps[pakIndex].Offset;
        var signature = new byte[4];
        check.ReadExactly(signature);

        var isZip = signature[0] == 'P' && signature[1] == 'K';
        Check(isZip, "в LUMP_PAKFILE действительно ZIP-архив");
    }

    // Записи должны быть без сжатия — иначе Source их не увидит.
    using (var packed = BspFile.Open(bspOut))
    using (var lump = packed.OpenLump(BspLumpType.PakFile))
    using (var zip = new ZipArchive(lump, ZipArchiveMode.Read))
    {
        Equal(2, zip.Entries.Count, "файлов в пакфайле");
        Check(zip.Entries.All(e => e.CompressedLength == e.Length), "все записи сохранены без сжатия");
    }

    // 3. Встраивание в карту без пакфайла (проверка ветки «пакфайла не было»).
    var bareIn = Path.Combine(root, "pack-bare.bsp");
    Fixtures.BuildBsp(bareIn, withPak: false);
    var bareOut = Path.Combine(root, "pack-bare-out.bsp");

    var bareResult = await BspPakPacker.PackAsync(bareIn, bareOut, modelSources);
    Equal(1, bareResult.WrittenCount, "модель встроена в карту без пакфайла");

    var bareScan = await new BspScanner().ScanAsync(bareOut);
    Check(bareScan.EmbeddedFiles.Contains("models/mymap/statue.mdl"), "файл появился в пакфайле");
    Equal(3, bareScan.EntityCount, "ENTITIES в карте без пакфайла не сдвинулись");
    Check(bareScan.References.Any(r => r.LogicalPath == "materials/tools/toolsnodraw.vmt"),
        "TEXDATA в карте без пакфайла читается");

    // Файл без пакфайла должен вырасти ровно на архив.
    var expectedGrowth = new FileInfo(bareOut).Length - new FileInfo(bareIn).Length;
    Check(expectedGrowth > 0 && expectedGrowth < 4096, $"карта выросла на {expectedGrowth} байт (ожидался небольшой архив)");

    // 4. Повторная упаковка того же ассета — без дубликата.
    modelAsset.Status = AssetStatus.Resolved;
    var secondPass = await BspPakPacker.PackAsync(bspOut, Path.Combine(root, "pack-out2.bsp"), modelSources);
    Equal(1, secondPass.SkippedCount, "повторное встраивание пропускает уже упакованный файл");
    Equal(AssetStatus.AlreadyPacked, modelAsset.Status, "статус «Уже в сборке» после повтора");

    // 5. Сквозная цепочка: ассет лежит в VPK → резолвер → архив внутри карты.
    var vpkDirectory = Path.Combine(root, "pack-vpk");
    Directory.CreateDirectory(vpkDirectory);
    var vpkMaterial = "VertexLitGeneric { \"$basetexture\" \"custom\" }"u8.ToArray();
    Fixtures.BuildVpk(Path.Combine(vpkDirectory, "addon_dir.vpk"), singleFile: true,
        [("materials/mymap/from_vpk.vmt", vpkMaterial, false)]);

    using (var resolver = new GamePathResolver([new GameSearchPath(vpkDirectory, "addon", IsStock: false)]))
    {
        var resolved = resolver.Resolve("materials/mymap/from_vpk.vmt");
        Check(resolved is not null && !resolved.IsStock, "материал найден в VPK аддона");

        var vpkAsset = new AssetItem { LogicalPath = "materials/mymap/from_vpk.vmt", Type = AssetType.Material };
        var bspFromVpk = Path.Combine(root, "pack-from-vpk.bsp");

        await BspPakPacker.PackAsync(
            bspIn,
            bspFromVpk,
            [new PackSource(vpkAsset, resolved!.OpenRead)]);

        using (var packed = BspFile.Open(bspFromVpk))
        using (var lump = packed.OpenLump(BspLumpType.PakFile))
        using (var zip = new ZipArchive(lump, ZipArchiveMode.Read))
        {
            var entry = zip.GetEntry("materials/mymap/from_vpk.vmt");
            Check(entry is not null, "файл из VPK попал в пакфайл карты");

            using var stream = entry!.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();

            Equal(Encoding.UTF8.GetString(vpkMaterial), text, "содержимое из VPK перенесено без искажений");
            Check(entry.CompressedLength == entry.Length, "файл из VPK записан без сжатия");
        }
    }
}

async Task UpdatesAsync()
{
    // 1. Разбор версий из тегов.
    Check(ReleaseVersion.TryParse("v0.2.0", out var tag1) && tag1 == new Version(0, 2, 0, 0), "тег v0.2.0");
    Check(ReleaseVersion.TryParse("0.2", out var tag2) && tag2 == new Version(0, 2, 0, 0), "тег без «v» и без патча");
    Check(ReleaseVersion.TryParse("v1.0.0-beta.1", out var tag3) && tag3 == new Version(1, 0, 0, 0), "предрелизный хвост отброшен");
    Check(!ReleaseVersion.TryParse("nightly", out _), "нечисловой тег не разбирается");

    // 2. Разбор ответа GitHub.
    var json = Fixtures.GitHubReleaseJson("v0.2.0", "GModAssetPacker-0.2.0-win-x64.zip", 350_000);
    var release = GitHubUpdateChecker.ParseRelease(json);

    Check(release is not null, "ответ GitHub разобран");
    Equal(new Version(0, 2, 0, 0), release!.Version, "версия из тега");
    Equal("GModAssetPacker-0.2.0-win-x64.zip", release.AssetName, "имя архива");
    Check(release.DownloadUrl?.EndsWith(".zip", StringComparison.Ordinal) == true, "ссылка на архив найдена");
    Check(release.CanDownload && release.SizeText.Contains("КБ", StringComparison.Ordinal), $"размер архива: {release.SizeText}");

    // 3. Обновление есть.
    using var updatable = new GitHubUpdateChecker(new Version(0, 1, 0), "test/repo", new StubHandler(_ => Json(json)));
    var found = await updatable.CheckAsync();

    Check(found.Status == UpdateCheckStatus.UpdateAvailable && found.HasUpdate, "обновление найдено");
    Equal(new Version(0, 1, 0, 0), found.CurrentVersion, "текущая версия сохранена в отчёте");

    // 4. Версии совпали.
    using var current = new GitHubUpdateChecker(new Version(0, 2, 0), "test/repo", new StubHandler(_ => Json(json)));
    Check((await current.CheckAsync()).Status == UpdateCheckStatus.UpToDate, "та же версия — обновлений нет");

    // 5. Ошибка сети не превращается в исключение.
    using var broken = new GitHubUpdateChecker(new Version(0, 1, 0), "test/repo",
        new StubHandler(_ => throw new HttpRequestException("нет сети")));
    var brokenResult = await broken.CheckAsync();

    Check(brokenResult.Status == UpdateCheckStatus.Failed, "ошибка сети даёт статус Failed");
    Check(brokenResult.Message.Contains("нет сети", StringComparison.Ordinal), "текст ошибки сохранён");
    Check(!brokenResult.HasUpdate, "при ошибке обновление не предлагается");

    // 6. Релизов ещё нет.
    using var empty = new GitHubUpdateChecker(new Version(0, 1, 0), "test/repo",
        new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
    Check((await empty.CheckAsync()).Status == UpdateCheckStatus.UpToDate, "404 трактуется как «релизов нет»");

    // 7. Скачивание архива обновления.
    var zipBytes = Fixtures.BuildZip(("GModAssetPacker.exe", "NEW-EXE"u8.ToArray()));
    using var installer = new UpdateInstaller(new StubHandler(_ => Binary(zipBytes)));

    var downloadDirectory = Path.Combine(root, "update-download");
    var downloaded = await installer.DownloadAsync(release, downloadDirectory);

    Check(File.Exists(downloaded), "архив скачан");
    Equal(zipBytes.Length, (int)new FileInfo(downloaded).Length, "размер скачанного совпал");

    // 8. Распаковка.
    var extractDirectory = Path.Combine(root, "update-extract");
    var newExecutable = UpdateInstaller.Extract(downloaded, extractDirectory);

    Check(File.Exists(newExecutable), "исполняемый файл распакован");
    Equal("NEW-EXE", await File.ReadAllTextAsync(newExecutable), "содержимое распакованного файла");

    // 9. Скрипт замены: содержимое.
    var installedDirectory = Path.Combine(root, "update-installed");
    Directory.CreateDirectory(installedDirectory);

    var targetExecutable = Path.Combine(installedDirectory, "GModAssetPacker.exe");
    await File.WriteAllTextAsync(targetExecutable, "OLD-EXE");

    // Берём PID уже завершившегося процесса: скрипт не должен ждать впустую.
    var finished = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true })!;
    finished.WaitForExit();

    var script = UpdateInstaller.WriteScript(
        new UpdaterScript(targetExecutable, newExecutable, finished.Id, RestartApplication: false, FallbackDirectory: downloadDirectory),
        Path.Combine(root, "update-script"));

    var scriptText = await File.ReadAllTextAsync(script);

    Check(scriptText.Contains(targetExecutable, StringComparison.Ordinal), "в скрипте путь к заменяемому файлу");
    Check(scriptText.Contains("Copy-Item", StringComparison.Ordinal), "скрипт копирует новый файл");
    Check(scriptText.Contains("# перезапуск отключён", StringComparison.Ordinal), "перезапуск отключён в тестовом режиме");
    Check(scriptText.Contains("Get-Process -Id $targetPid", StringComparison.Ordinal), "скрипт ждёт завершения процесса");

    // 10. Скрипт действительно выполняется: ждёт процесс и подменяет файл.
    var run = Process.Start(new ProcessStartInfo("powershell.exe")
    {
        CreateNoWindow = true,
        UseShellExecute = false,
        ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script },
    })!;

    run.WaitForExit(30_000);

    Equal("NEW-EXE", await File.ReadAllTextAsync(targetExecutable), "скрипт заменил исполняемый файл");
    Check(!File.Exists(script), "скрипт удалил себя после работы");
}

/// <summary>Проверка против настоящего GitHub: по умолчанию не запускается, включается ключом.</summary>
async Task LiveUpdateCheckAsync()
{
    // Нарочно «старая» версия: так видно, что механизм находит реальный релиз.
    using var checker = new GitHubUpdateChecker(new Version(0, 1, 0));
    var result = await checker.CheckAsync();

    Console.WriteLine($"   статус: {result.Status}");
    Console.WriteLine($"   сообщение: {result.Message}");

    if (result.Release is { } release)
    {
        Console.WriteLine($"   релиз: {release.TagName}, архив: {release.AssetName} ({release.SizeText})");
        Console.WriteLine($"   ссылка: {release.DownloadUrl}");
    }

    Check(result.Status == UpdateCheckStatus.UpdateAvailable, "GitHub сообщил о новой версии");
    Check(result.Release?.CanDownload == true, "у релиза есть архив для скачивания");

    // Обратная проверка: клиент ровно той же версии не должен видеть обновление.
    if (result.Release is { } latest)
    {
        using var currentChecker = new GitHubUpdateChecker(latest.Version);
        var currentResult = await currentChecker.CheckAsync();

        Console.WriteLine($"   клиент {latest.VersionText}: {currentResult.Message}");
        Check(currentResult.Status == UpdateCheckStatus.UpToDate, "клиент последней версии обновлений не видит");
    }
}

/// <summary>Проверяет раскладки аддонов, которые раньше не находились: вложенные папки, mount.cfg, GMA.</summary>
async Task AddonDiscoveryAsync()
{
    var game = Path.Combine(root, "game2");
    var garrysmod = Path.Combine(game, "garrysmod");
    var addons = Path.Combine(garrysmod, "addons");
    var external = Path.Combine(root, "external-mount");

    Write(Path.Combine(addons, "SingleAddon", "materials", "single", "plain.vmt"), "VertexLitGeneric {}");
    Write(Path.Combine(addons, "NestedPack", "AddonA", "materials", "nested_a", "deep.vmt"), "VertexLitGeneric {}");
    Write(Path.Combine(addons, "NestedPack", "AddonB", "models", "nested_b", "thing.mdl"), "MDL");
    Write(Path.Combine(addons, "DeepPack", "level1", "level2", "sound", "deep", "noise.wav"), "RIFF");
    Write(Path.Combine(addons, "NestedPack", "AddonA", "materials", "nested_a", "extra.vmt"), "VertexLitGeneric {}");
    Write(Path.Combine(external, "materials", "mounted", "from_cfg.vmt"), "VertexLitGeneric {}");
    Write(Path.Combine(garrysmod, "materials", "loose", "in_mod.vmt"), "VertexLitGeneric {}");
    Write(Path.Combine(game, "hl2", "materials", "stock", "base.vmt"), "VertexLitGeneric {}");

    // mount.cfg указывает на папку вне установки игры — так подключают сторонний контент.
    Directory.CreateDirectory(Path.Combine(garrysmod, "cfg"));
    File.WriteAllText(
        Path.Combine(garrysmod, "cfg", "mount.cfg"),
        $"\"mountcfg\"\n{{\n\t\"customcontent\"\t\"{external.Replace("\\", "\\\\")}\"\n}}\n");

    // Аддон мастерской: и в корне addons, и в подпапке.
    Fixtures.BuildGma(
        Path.Combine(addons, "WorkshopPack.gma"),
        ("materials/gma/inside.vmt", "VertexLitGeneric {}"u8.ToArray()),
        ("models/gma/prop.mdl", "MDL"u8.ToArray()));

    Directory.CreateDirectory(Path.Combine(addons, "SubFolder"));
    Fixtures.BuildGma(
        Path.Combine(addons, "SubFolder", "Nested.gma"),
        ("materials/gma/nested.vmt", "VertexLitGeneric {}"u8.ToArray()));

    var paths = GameSearchPaths.FromInstallRoot(game);
    Console.WriteLine($"   найдено корней поиска: {paths.Count}");

    foreach (var path in paths)
    {
        Console.WriteLine($"     · {path.Label}");
    }

    Check(paths.Any(p => p.Label == "addon: NestedPack/AddonA"), "вложенный аддон AddonA найден как корень");
    Check(paths.Any(p => p.Label == "addon: NestedPack/AddonB"), "вложенный аддон AddonB найден как корень");
    Check(paths.Any(p => p.Label == "addon: DeepPack/level1/level2"), "аддон с двойной вложенностью найден");
    Check(paths.Any(p => p.Label == "GMA: WorkshopPack.gma"), "GMA в корне addons найден");
    Check(paths.Any(p => p.Label == "GMA: Nested.gma"), "GMA в подпапке addons найден");
    Check(paths.Any(p => p.Label.StartsWith("mount.cfg:", StringComparison.Ordinal)), "точка монтирования из mount.cfg найдена");
    Check(paths.Any(p => p.Label == "garrysmod" && p.IsStock), "папка мода помечена стандартной");

    using var resolver = new GamePathResolver(paths);

    // Главное: ассеты из вложенных папок теперь находятся.
    var deepMaterial = resolver.Resolve("materials/nested_a/deep.vmt");
    Check(deepMaterial is not null, "материал из вложенного аддона найден");
    Check(deepMaterial is { IsStock: false }, "материал из аддона не считается стандартным");

    var deepModel = resolver.Resolve("models/nested_b/thing.mdl");
    Check(deepModel is not null, "модель из соседнего вложенного аддона найдена");

    var deepSound = resolver.Resolve("sound/deep/noise.wav");
    Check(deepSound is not null, "звук из аддона с двойной вложенностью найден");

    var single = resolver.Resolve("materials/single/plain.vmt");
    Check(single is not null, "аддон без вложенности по-прежнему находится");

    var gma = resolver.Resolve("materials/gma/inside.vmt");
    Check(gma is not null, "материал внутри GMA найден");
    Check(gma is { IsStock: false }, "содержимое GMA не считается стандартным");

    var nestedGma = resolver.Resolve("materials/gma/nested.vmt");
    Check(nestedGma is not null, "материал из GMA в подпапке найден");

    var mounted = resolver.Resolve("materials/mounted/from_cfg.vmt");
    Check(mounted is not null, "материал из точки монтирования mount.cfg найден");

    var loose = resolver.Resolve("materials/loose/in_mod.vmt");
    Check(loose is not null, "россыпь прямо в garrysmod найдена");

    var stock = resolver.Resolve("materials/stock/base.vmt");
    Check(stock is not null, "файл из папки игры найден");

    // Чтение содержимого из GMA не должно захватывать соседнюю запись.
    using (var stream = gma!.OpenRead())
    using (var reader = new StreamReader(stream, Encoding.UTF8))
    {
        Equal("VertexLitGeneric {}", reader.ReadToEnd(), "содержимое из GMA прочитано точно");

        using var nestedStream = nestedGma!.OpenRead();
        using var nestedReader = new StreamReader(nestedStream, Encoding.UTF8);
        Equal("VertexLitGeneric {}", nestedReader.ReadToEnd(), "содержимое вложенного GMA прочитано точно");
    }

    var described = resolver.DescribeSources();
    Check(described.Count == paths.Count, $"описание источников совпадает с числом корней ({described.Count})");
    Check(described.Any(d => d.Contains("GMA", StringComparison.Ordinal)), "в описании источников видны GMA");

    // Полный проход: ассеты должны разрешиться, а не остаться «не найдены».
    var assets = new List<AssetItem>
    {
        new() { LogicalPath = "materials/nested_a/deep.vmt", Type = AssetType.Material },
        new() { LogicalPath = "models/nested_b/thing.mdl", Type = AssetType.Model },
        new() { LogicalPath = "sound/deep/noise.wav", Type = AssetType.Sound },
        new() { LogicalPath = "materials/gma/inside.vmt", Type = AssetType.Material },
        new() { LogicalPath = "materials/mounted/from_cfg.vmt", Type = AssetType.Material },
    };

    var summary = await new AssetResolutionService(resolver).ResolveAsync(assets);

    Console.WriteLine($"   найдено: {summary.Resolved}, стандартных: {summary.Stock}, отсутствуют: {summary.Missing}");

    Equal(0, summary.Missing, "ничего не потеряно при вложенных раскладках");
    Check(assets.All(a => a.Status == AssetStatus.Resolved), "все ассеты помечены найденными");

    // Уборка за собой, чтобы временный каталог не разрастался.
    void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}

/// <summary>
/// Проверяет поиск по имени: файлы лежат с другой структурой каталогов, чем пути в карте,
/// и находятся так же, как нашёл бы их поиск в проводнике.
/// </summary>
async Task NameSearchAsync()
{
    var content = Path.Combine(root, "name-search");

    // Раскладка намеренно «неправильная»: без каталога materials, с лишним уровнем, с чужим префиксом.
    Write(Path.Combine(content, "weird", "wall_brick.vmt"), "VertexLitGeneric {}");
    Write(Path.Combine(content, "pack", "inner", "materials", "props_c17", "canister01a.mdl"), "MDL");
    Write(Path.Combine(content, "flat", "loop_hum.wav"), "RIFF");
    Write(Path.Combine(content, "another", "materials", "wall_brick.vmt"), "VertexLitGeneric { \"other\" }");

    var paths = GameSearchPaths.FromInstallRoot(content);
    Check(paths.Count > 0, $"корни поиска найдены: {paths.Count}");

    using var resolver = new GamePathResolver(paths, searchByName: true);

    // 1. Точный путь не совпадает, но имя файла уникально.
    var mdl = resolver.Resolve("models/props_c17/canister01a.mdl");
    Check(mdl is not null, "модель найдена по имени при другой раскладке");
    Check(mdl?.MatchNote is not null, $"модель помечена как найденная неточно: «{mdl?.MatchNote}»");
    Check(mdl?.ActualPath?.EndsWith("props_c17/canister01a.mdl", StringComparison.Ordinal) == true,
        $"указан настоящий путь: {mdl?.ActualPath}");

    // 2. Карта просит materials/..., файл вообще без этого каталога.
    var material = resolver.Resolve("materials/brick/wall_brick.vmt");
    Check(material is not null, "материал найден по имени");
    Check(material?.MatchNote is not null, $"пометка о неточном совпадении: «{material?.MatchNote}»");

    // 3. Звук без совпадающих каталогов.
    var sound = resolver.Resolve("sound/mymap/loop_hum.wav");
    Check(sound is not null, "звук найден по имени");
    Check(sound?.ActualPath?.EndsWith("loop_hum.wav", StringComparison.Ordinal) == true, "указан путь к звуку");

    // 4. Точный путь по-прежнему в приоритете: тот же файл лежит в двух местах.
    var exact = resolver.Resolve("another/materials/wall_brick.vmt");
    Check(exact is not null && exact.MatchNote is null, "точный путь не помечается как неточный");

    // 5. Индекс строится и содержит файлы.
    var index = resolver.IndexedFileCount;
    Check(index >= 4, $"в индексе файлов: {index}");

    // 6. Поиск можно отключить: тогда находится только точный путь.
    using var strict = new GamePathResolver(paths, searchByName: false);
    Check(strict.Resolve("another/materials/wall_brick.vmt") is not null, "без поиска по имени точный путь работает");
    Check(strict.Resolve("models/props_c17/canister01a.mdl") is null, "без поиска по имени неточный путь не находится");

    // 7. Полный проход: карта ссылается так, как ссылается настоящая, а файлы лежат иначе.
    var assets = new List<AssetItem>
    {
        new() { LogicalPath = "materials/brick/wall_brick.vmt", Type = AssetType.Material },
        new() { LogicalPath = "models/props_c17/canister01a.mdl", Type = AssetType.Model },
        new() { LogicalPath = "sound/mymap/loop_hum.wav", Type = AssetType.Sound },
        new() { LogicalPath = "materials/nothing/absent.vmt", Type = AssetType.Material },
    };

    var summary = await new AssetResolutionService(new GamePathResolver(paths, searchByName: true)).ResolveAsync(assets);

    Console.WriteLine($"   найдено: {summary.Resolved}, по имени: {summary.NameMatched}, отсутствуют: {summary.Missing}");

    Equal(3, summary.Resolved, "найдены все три существующих файла");
    Equal(3, summary.NameMatched, "все три найдены по имени");
    Equal(1, summary.Missing, "отсутствующий файл не выдуман");
    Check(assets[0].SourceText.Contains("найден", StringComparison.Ordinal),
        $"в колонке «Источник» видно, как найден файл: «{assets[0].SourceText}»");

    void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}

/// <summary>
/// Проверяет случай, когда Garry's Mod установлен в двух библиотеках Steam, а аддоны лежат
/// только во второй. Выбрана при этом может быть любая.
/// </summary>
async Task MultiLibraryAsync()
{
    var steamRoot = Path.Combine(root, "steam-root");
    var libraryA = Path.Combine(steamRoot, "steamLibrary");
    var libraryB = Path.Combine(steamRoot, "steam");

    // Библиотека A: игра есть, аддонов нет.
    var modA = Path.Combine(libraryA, "steamapps", "common", "GarrysMod", "garrysmod");
    Write(Path.Combine(modA, "materials", "base", "stock.vmt"), "VertexLitGeneric {}");

    // Библиотека B: здесь и аддоны, и mount.cfg с путями к ним.
    var modB = Path.Combine(libraryB, "steamapps", "common", "GarrysMod", "garrysmod");
    var addon = Path.Combine(modB, "addons", "trybochist_content_pack");
    Write(Path.Combine(addon, "materials", "custom", "pack.vmt"), "VertexLitGeneric {}");
    Write(Path.Combine(addon, "models", "custom", "prop.mdl"), "MDL");

    // Папка-контейнер внутри аддона: путь до контента глубже на уровень.
    var nested = Path.Combine(modB, "addons", "metroproppack_1", "metroproppack_12222");
    Write(Path.Combine(nested, "materials", "metro", "tunnel.vmt"), "VertexLitGeneric {}");

    Directory.CreateDirectory(Path.Combine(modA, "cfg"));
    File.WriteAllText(
        Path.Combine(modA, "cfg", "mount.cfg"),
        """
        "mountcfg"
        {
        //    "cstrike"    "C:\steamcmd\steamapps\common\Counter-Strike Source Dedicated Server\cstrike"
            "trybochist_content_pack"    "PLACEHOLDER_ADDON"
        }
        """.Replace("PLACEHOLDER_ADDON", addon.Replace("\\", "\\\\")));

    Directory.CreateDirectory(Path.Combine(modB, "cfg"));

    // Мастерская: подписки Steam лежат в своей библиотеке, и там же модели с частями.
    // Раньше мастерская искалась только в выбранной установке, поэтому при выборе
    // библиотеки A контент из B не находился.
    var workshopB = Path.Combine(libraryB, "steamapps", "workshop", "content", "4000");
    Fixtures.BuildGma(
        Path.Combine(workshopB, "1234567890", "props_se.gma"),
        ("models/props_se/propper/desk.mdl", "MDL"u8.ToArray()),
        ("models/props_se/propper/desk.vvd", "VVD"u8.ToArray()),
        ("models/props_se/propper/desk.dx90.vtx", "VTX"u8.ToArray()),
        ("materials/models/props_se/desk.vmt", "VertexLitGeneric { }"u8.ToArray()));

    Directory.CreateDirectory(workshopB);

    // libraryfolders.vdf: обе библиотеки зарегистрированы в Steam. Каждая библиотека хранит
    // свой список, и в нём перечислены все остальные.
    Directory.CreateDirectory(Path.Combine(libraryA, "steamapps"));
    Directory.CreateDirectory(Path.Combine(libraryB, "steamapps"));

    var libraryFolders = $$"""
        "libraryfolders"
        {
        	"0"
        	{
        		"path"		"{{libraryA.Replace("\\", "\\\\")}}"
        	}
        	"1"
        	{
        		"path"		"{{libraryB.Replace("\\", "\\\\")}}"
        	}
        }
        """;

    File.WriteAllText(Path.Combine(libraryA, "steamapps", "libraryfolders.vdf"), libraryFolders);
    File.WriteAllText(Path.Combine(libraryB, "steamapps", "libraryfolders.vdf"), libraryFolders);

    // 1. Чтение списка библиотек.
    var libraries = GameSearchPaths.ReadLibraryFolders(Path.Combine(libraryA, "steamapps", "libraryfolders.vdf"));

    Check(libraries.Count == 2, $"библиотек найдено: {libraries.Count}");
    Check(libraries.Any(l => l.Equals(libraryB, StringComparison.OrdinalIgnoreCase)), "вторая библиотека прочитана");
    Check(libraries.All(l => !l.Contains("\\\\", StringComparison.Ordinal)), "экранирование слэшей снято");

    // 2. Выбрана библиотека A, где аддонов нет: программа должна найти их в B.
    var installA = Path.Combine(libraryA, "steamapps", "common", "GarrysMod");
    var discovery = GameSearchPaths.Discover(installA);

    Console.WriteLine($"   корней поиска: {discovery.Paths.Count}");

    foreach (var note in discovery.Notes)
    {
        Console.WriteLine($"     · {note}");
    }

    Check(discovery.Paths.Any(p => p.Label == "addon: trybochist_content_pack"),
        "аддон найден в другой библиотеке Steam");
    Check(discovery.Paths.Any(p => p.Label.Contains("metroproppack_12222", StringComparison.Ordinal)),
        "вложенная папка аддона найдена в другой библиотеке");
    Check(discovery.Notes.Any(n => n.Contains("Другие установки Garry's Mod", StringComparison.Ordinal)),
        "в пояснениях перечислены другие установки");
    Check(discovery.Warnings.Any(w => w.Contains("другой установки", StringComparison.Ordinal)),
        "пользователь предупреждён, что аддоны взяты из другой установки");

    // Мастерская из второй библиотеки тоже должна попасть в поиск.
    Check(discovery.Paths.Any(p => p.Label.Contains("Workshop GMA", StringComparison.Ordinal)),
        "аддон мастерской найден в другой библиотеке Steam");

    var workshopNote = discovery.Notes.FirstOrDefault(n => n.Contains("Мастерская", StringComparison.Ordinal) && n.Contains("найдено", StringComparison.Ordinal));
    Check(workshopNote is not null, $"в пояснениях есть отчёт о мастерской: «{workshopNote}»");

    // 3. Ассеты из чужой библиотеки действительно находятся.
    using (var resolver = new GamePathResolver(discovery.Paths))
    {
        Check(resolver.Resolve("materials/custom/pack.vmt") is not null, "материал аддона найден");
        Check(resolver.Resolve("models/custom/prop.mdl") is not null, "модель аддона найдена");
        Check(resolver.Resolve("materials/metro/tunnel.vmt") is not null, "материал из вложенной папки найден");
        Check(resolver.Resolve("materials/base/stock.vmt") is not null, "контент своей установки тоже найден");

        // Модель из мастерской другой библиотеки: находятся и она, и её части.
        Check(resolver.Resolve("models/props_se/propper/desk.mdl") is not null, "модель из мастерской найдена");
        Check(resolver.Resolve("models/props_se/propper/desk.vvd") is not null, "часть модели из мастерской найдена");
    }

    // 4. Выбрана библиотека B: mount.cfg указывает на существующий аддон.
    var installB = Path.Combine(libraryB, "steamapps", "common", "GarrysMod");
    var discoveryB = GameSearchPaths.Discover(installB);

    Check(discoveryB.Paths.Any(p => p.Label == "addon: trybochist_content_pack"), "аддоны найдены и во второй установке");
    Check(discoveryB.Notes.Any(n => n.Contains("mount.cfg: читается", StringComparison.Ordinal)),
        "mount.cfg прочитан");

    var resolved = new List<AssetItem>
    {
        new() { LogicalPath = "materials/custom/pack.vmt", Type = AssetType.Material },
        new() { LogicalPath = "materials/metro/tunnel.vmt", Type = AssetType.Material },
    };

    using (var resolverB = new GamePathResolver(discoveryB.Paths))
    {
        var summary = await new AssetResolutionService(resolverB).ResolveAsync(resolved);
        Equal(0, summary.Missing, "ничего не потеряно при выборе любой из установок");
    }

    void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}

/// <summary>
/// Проверяет, что к модели подтягиваются её части и что неполный контент попадает в замечания.
/// </summary>
/// <remarks>
/// В консоли Garry's Mod это выглядит как «MDLCache: Failed load of .VVD data» и
/// «Error Vertex File ... checksum», поэтому модель без частей в игре не работает.
/// </remarks>
async Task ModelPartsAsync()
{
    var content = Path.Combine(root, "model-parts");

    // Полная модель: mdl + vvd + dx90.vtx + phy.
    Write(Path.Combine(content, "models", "snow", "fence.mdl"), "MDL");
    Write(Path.Combine(content, "models", "snow", "fence.vvd"), "VVD");
    Write(Path.Combine(content, "models", "snow", "fence.dx90.vtx"), "VTX");
    Write(Path.Combine(content, "models", "snow", "fence.phy"), "PHY");

    // Модель со старым вариантом vtx: dx90 нет, есть обычный.
    Write(Path.Combine(content, "models", "snow", "toilet.mdl"), "MDL");
    Write(Path.Combine(content, "models", "snow", "toilet.vvd"), "VVD");
    Write(Path.Combine(content, "models", "snow", "toilet.vtx"), "VTX");

    // Модель без данных вершин — в игре не загрузится.
    Write(Path.Combine(content, "models", "snow", "chair.mdl"), "MDL");

    // Материал и повреждённый материал.
    Write(Path.Combine(content, "materials", "snow", "wall.vmt"),
        "VertexLitGeneric { \"$basetexture\" \"snow/wall_color\" }");
    Write(Path.Combine(content, "materials", "snow", "wall_color.vtf"), "VTF");
    Write(Path.Combine(content, "materials", "snow", "broken.vmt"),
        "UnLittwotexture, Proxies, (*TextureTransform*),");

    var paths = GameSearchPaths.FromInstallRoot(content);
    using var resolver = new GamePathResolver(paths);

    var assets = new List<AssetItem>
    {
        new() { LogicalPath = "models/snow/fence.mdl", Type = AssetType.Model },
        new() { LogicalPath = "models/snow/toilet.mdl", Type = AssetType.Model },
        new() { LogicalPath = "models/snow/chair.mdl", Type = AssetType.Model },
        new() { LogicalPath = "materials/snow/wall.vmt", Type = AssetType.Material },
        new() { LogicalPath = "materials/snow/broken.vmt", Type = AssetType.Material },
    };

    var summary = await new AssetResolutionService(resolver).ResolveAsync(assets);
    var all = assets.Concat(summary.Dependencies).Select(a => a.LogicalPath).ToHashSet(StringComparer.Ordinal);

    Console.WriteLine($"   проблем: {summary.ProblemList.Count}");

    foreach (var problem in summary.ProblemList)
    {
        Console.WriteLine($"     · {problem}");
    }

    // 1. Части полной модели подтянулись.
    Check(all.Contains("models/snow/fence.vvd"), "к модели добавлен .vvd");
    Check(all.Contains("models/snow/fence.dx90.vtx"), "к модели добавлен .dx90.vtx");
    Check(all.Contains("models/snow/fence.phy"), "к модели добавлен .phy");

    var vvd = summary.Dependencies.First(d => d.LogicalPath == "models/snow/fence.vvd");
    Check(vvd.Status == AssetStatus.Resolved, "часть модели попадает в упаковку");
    Check(vvd.SizeBytes == 3, $"размер части модели прочитан: {vvd.SizeBytes}");

    // 2. Старый вариант vtx найден, когда dx90 нет.
    Check(all.Contains("models/snow/toilet.vtx"), "найден обычный .vtx вместо dx90");
    Check(!all.Contains("models/snow/toilet.dx90.vtx"), "отсутствующий dx90 не выдуман");

    // 3. Модель без частей попала в замечания, а не прошла молча.
    Check(!all.Contains("models/snow/chair.vvd"), "отсутствующая часть не добавлена в список");
    Check(summary.ProblemList.Any(p => p.Contains("chair.mdl", StringComparison.Ordinal) && p.Contains(".vvd", StringComparison.Ordinal)),
        "модель без .vvd отмечена в замечаниях");
    Check(summary.ProblemList.Any(p => p.Contains("chair.mdl", StringComparison.Ordinal) && p.Contains(".vtx", StringComparison.Ordinal)),
        "модель без .vtx отмечена в замечаниях");

    // Счётчик неполных моделей нужен для сводки: в консоли это «Failed load of .VVD data».
    Equal(1, summary.IncompleteModels, "неполная модель посчитана (chair.mdl)");
    Check(summary.IncompleteModels == 1, "полные модели в счётчик не попали");

    // 4. У обычной модели без .phy замечаний нет.
    Check(!summary.ProblemList.Any(p => p.Contains("toilet.mdl", StringComparison.Ordinal)),
        "отсутствие .phy не считается ошибкой");

    // 5. Зависимости материалов по-прежнему работают.
    Check(all.Contains("materials/snow/wall_color.vtf"), "текстура материала подтянулась");

    // 5b. Из вариантов пути выбирается тот, который существует, а не придуманный.
    var wallTexture = summary.Dependencies.First(d => d.LogicalPath.EndsWith("wall_color.vtf", StringComparison.Ordinal));
    Equal("materials/snow/wall_color.vtf", wallTexture.LogicalPath, "выбран путь, который действительно есть");
    Check(wallTexture.MatchNote is null, "точное совпадение не помечается как найденное по имени");

    // 6. Повреждённый материал отмечен.
    Check(summary.ProblemList.Any(p => p.Contains("broken.vmt", StringComparison.Ordinal)),
        "повреждённый материал отмечен в замечаниях");
    Check(!summary.ProblemList.Any(p => p.Contains("wall.vmt", StringComparison.Ordinal)),
        "целый материал в замечания не попал");

    // 7. Разбор VMT напрямую.
    Check(MaterialDependencyScanner.TryReadDependencies(
            "VertexLitGeneric { \"$basetexture\" \"snow/wall_color\" }", "materials/snow/wall.vmt", out var ok),
        "целый материал разбирается");
    Check(ok.Any(r => r.LogicalPath == "materials/snow/wall_color.vtf"),
        "текстура ищется относительно materials/");
    Check(ok.Any(r => r.LogicalPath == "materials/snow/snow/wall_color.vtf" && r.IsOptional),
        "запасной путь относительно папки материала помечен как необязательный");

    Check(!MaterialDependencyScanner.TryReadDependencies(
            "UnLittwotexture, Proxies, (*TextureTransform*),", "materials/snow/broken.vmt", out _),
        "повреждённый материал не разбирается");

    // 7b. Причина повреждения определяется точно: в консоли Garry's Mod это
    // «got EOF instead of keyname» и «got NULL key».
    Check(MaterialDependencyScanner.CheckIntegrity("VertexLitGeneric { \"$basetexture\" \"x\" }") is null,
        "целый материал проходит проверку структуры");

    var truncated = MaterialDependencyScanner.CheckIntegrity(
        "UnlitGeneric { Proxies { TextureTransform { \"$basetexture\" \"x\" } }");

    Check(truncated is not null && truncated.Contains("обрезан", StringComparison.Ordinal),
        $"обрезанный материал распознан: «{truncated}»");

    var withNull = MaterialDependencyScanner.CheckIntegrity("VertexlitGeneric\0 { \"a\" \"b\" }");

    Check(withNull is not null && withNull.Contains("нулевые байты", StringComparison.Ordinal),
        $"нулевой байт в материале распознан: «{withNull}»");

    Check(MaterialDependencyScanner.CheckIntegrity(string.Empty)?.Contains("пустой", StringComparison.Ordinal) == true,
        "пустой материал распознан");

    Check(MaterialDependencyScanner.CheckIntegrity("VertexLitGeneric { \"a\" \"b\" }}")?.Contains("лишняя", StringComparison.Ordinal) == true,
        "лишняя закрывающая скобка распознана");

    Check(MaterialDependencyScanner.CheckIntegrity("VertexLitGeneric { \"a\" \"незакрытая }")?.Contains("кавычка", StringComparison.Ordinal) == true,
        "незакрытая кавычка распознана");

    // Комментарии не должны сбивать подсчёт скобок.
    Check(MaterialDependencyScanner.CheckIntegrity(
            "// комментарий с { скобкой\nVertexLitGeneric { \"a\" \"b\" } /* и тут } */") is null,
        "скобки в комментариях не считаются");

    Check(!MaterialDependencyScanner.TryReadDependencies(
            "VertexlitGeneric\0 { }", "materials/snow/nul.vmt", out _, out var nulProblem),
        "материал с нулевым байтом отвергается");
    Check(nulProblem is not null && nulProblem.Contains("нулевые", StringComparison.Ordinal),
        $"причина отказа передана наружу: «{nulProblem}»");

    // 7c. Пустой файл попадает в замечания.
    var emptyContent = Path.Combine(root, "empty-asset");
    Write(Path.Combine(emptyContent, "materials", "empty", "blank.vmt"), string.Empty);
    Write(Path.Combine(emptyContent, "materials", "empty", "ok.vmt"), "VertexLitGeneric { }");

    using (var emptyResolver = new GamePathResolver(GameSearchPaths.FromInstallRoot(emptyContent)))
    {
        var emptyAssets = new List<AssetItem>
        {
            new() { LogicalPath = "materials/empty/blank.vmt", Type = AssetType.Material },
            new() { LogicalPath = "materials/empty/ok.vmt", Type = AssetType.Material },
        };

        var emptySummary = await new AssetResolutionService(emptyResolver).ResolveAsync(emptyAssets);

        Check(emptySummary.ProblemList.Any(p => p.Contains("blank.vmt", StringComparison.Ordinal)),
            "пустой файл отмечен в замечаниях");
        Check(!emptySummary.ProblemList.Any(p => p.Contains("ok.vmt", StringComparison.Ordinal)),
            "целый материал в замечания не попал");
    }

    // 8. Часть модели берётся из того же контейнера, что и сама модель.
    //    В аддоне лежит новая версия, в общей папке — старая; должна выбраться новая.
    var shared = Path.Combine(root, "model-parts-shared");
    Write(Path.Combine(shared, "models", "dup", "thing.mdl"), "MDL-OLD");
    Write(Path.Combine(shared, "models", "dup", "thing.vvd"), "VVD-OLD");
    Write(Path.Combine(shared, "models", "dup", "thing.dx90.vtx"), "VTX-OLD");

    var addon = Path.Combine(root, "model-parts-addon");
    Write(Path.Combine(addon, "models", "dup", "thing.mdl"), "MDL-NEW");
    Write(Path.Combine(addon, "models", "dup", "thing.vvd"), "VVD-NEW");
    Write(Path.Combine(addon, "models", "dup", "thing.dx90.vtx"), "VTX-NEW");

    using var sharedFirst = new GamePathResolver(
    [
        new GameSearchPath(shared, "shared", IsStock: false),
        new GameSearchPath(addon, "addon", IsStock: false),
    ]);

    // Модель находится первой в общей папке, её части должны быть оттуда же.
    var dup = new List<AssetItem> { new() { LogicalPath = "models/dup/thing.mdl", Type = AssetType.Model } };
    var dupSummary = await new AssetResolutionService(sharedFirst).ResolveAsync(dup);

    var dupVvd = dupSummary.Dependencies.First(d => d.LogicalPath == "models/dup/thing.vvd");
    Equal("shared", dupVvd.Container, "часть модели взята из того же контейнера, что и модель");
    Check(!dupSummary.ProblemList.Any(p => p.Contains("dup/thing", StringComparison.Ordinal)),
        "совпадение контейнеров не вызывает замечаний");

    // Если части в контейнере модели нет, берём откуда есть — и предупреждаем.
    var partial = Path.Combine(root, "model-parts-partial");
    Write(Path.Combine(partial, "models", "dup2", "thing.mdl"), "MDL-PARTIAL");
    Write(Path.Combine(partial, "models", "dup2", "thing.dx90.vtx"), "VTX-PARTIAL");

    using var partialFirst = new GamePathResolver(
    [
        new GameSearchPath(partial, "partial", IsStock: false),
        new GameSearchPath(shared, "shared", IsStock: false),
    ]);

    var partialModel = new List<AssetItem> { new() { LogicalPath = "models/dup2/thing.mdl", Type = AssetType.Model } };
    var partialSummary = await new AssetResolutionService(partialFirst).ResolveAsync(partialModel);

    var partialVvd = partialSummary.Dependencies.First(d => d.LogicalPath == "models/dup2/thing.vvd");
    Equal("shared", partialVvd.Container, "недостающая часть взята из другого контейнера");
    Check(partialSummary.ProblemList.Any(p => p.Contains("dup2/thing.vvd", StringComparison.Ordinal)),
        "часть из другого контейнера отмечена в замечаниях");

    void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}

/// <summary>
/// Проверяет номера lump'ов по значениям из формата Source.
/// </summary>
/// <remarks>
/// Ошибка в этих числах означает чтение или запись не в тот участок карты. Один раз так
/// и случилось: архив записывался в lump плоскостей, и движок падал с
/// <c>CollisionBSPData_LoadPlanes: funny lump size</c>. Проверки молчали, потому что
/// тестовая карта собиралась по тем же неверным номерам. Числа здесь продублированы
/// специально: если кто-то поменяет перечисление, тест это заметит.
/// </remarks>
void LumpIndices()
{
    Equal(0, (int)BspLumpType.Entities, "ENTITIES = 0");
    Equal(1, (int)BspLumpType.Planes, "PLANES = 1");
    Equal(2, (int)BspLumpType.TexData, "TEXDATA = 2");
    Equal(5, (int)BspLumpType.Nodes, "NODES = 5");
    Equal(14, (int)BspLumpType.Models, "MODELS = 14");
    Equal(26, (int)BspLumpType.DispInfo, "DISPINFO = 26");
    Equal(29, (int)BspLumpType.PhysCollide, "PHYSCOLLIDE = 29");
    Equal(35, (int)BspLumpType.GameLump, "GAME_LUMP = 35");
    Equal(40, (int)BspLumpType.PakFile, "PAKFILE = 40");
    Equal(42, (int)BspLumpType.Cubemaps, "CUBEMAPS = 42");
    Equal(43, (int)BspLumpType.TexDataStringData, "TEXDATA_STRING_DATA = 43");
    Equal(44, (int)BspLumpType.TexDataStringTable, "TEXDATA_STRING_TABLE = 44");
    Equal(45, (int)BspLumpType.Overlays, "OVERLAYS = 45");

    Check((int)BspLumpType.PakFile != (int)BspLumpType.Planes, "архив не пишется в плоскости");

    // Карта содержит ровно 64 записи оглавления — это тоже часть формата.
    Equal(64, (int)BspLumpType.LumpCount, "всего lump'ов в оглавлении");
}

/// <summary>Читает оглавление BSP: смещение и длину каждого lump'а.</summary>
static (int Offset, int Length)[] ReadLumpTable(string path)
{
    var bytes = File.ReadAllBytes(path);
    var entries = new (int, int)[64];

    for (var i = 0; i < 64; i++)
    {
        var at = 8 + (i * 16);
        entries[i] = (BitConverter.ToInt32(bytes, at), BitConverter.ToInt32(bytes, at + 4));
    }

    return entries;
}

//  ============================  Утилиты  ============================

void Check(bool condition, string what)
{
    if (condition)
    {
        Console.WriteLine($"   OK: {what}");
    }
    else
    {
        Console.WriteLine($"   ПРОВАЛ: {what}");
        failures++;
    }
}

void Equal(object? expected, object? actual, string what)
    => Check(Equals(expected, actual), Equals(expected, actual) ? what : $"{what} (ожидалось «{expected}», получено «{actual}»)");

/// <summary>Ответ GitHub с телом JSON.</summary>
static HttpResponseMessage Json(string body)
    => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

/// <summary>Ответ с бинарным телом — так отдаётся архив обновления.</summary>
static HttpResponseMessage Binary(byte[] data)
    => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

/// <summary>Поднимается от каталога сборки к корню решения (там лежит .slnx).</summary>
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

/// <summary>Записывает отчёты прогресса синхронно, чтобы их можно было проверить сразу.</summary>
internal sealed class RecordingProgress : IProgress<ScanProgress>
{
    public List<ScanProgress> Reports { get; } = [];

    public void Report(ScanProgress value)
    {
        lock (Reports)
        {
            Reports.Add(value);
        }
    }
}

/// <summary>Фикстуры: VMF как текст и BSP, собранный по формату Source.</summary>
internal static class Fixtures
{
    public const string Vmf = """
        versioninfo
        {
        	"editorversion" "400"
        	"editorbuild" "8111"
        	"mapversion" "1"
        	"formatversion" "100"
        	"prefab" "0"
        }
        visgroups
        {
        }
        world
        {
        	"id" "1"
        	"mapversion" "1"
        	"classname" "worldspawn"
        	"skyname" "sky_custom"
        	solid
        	{
        		"id" "2"
        		side
        		{
        			"id" "3"
        			"plane" "(0 0 0) (0 0 1) (0 1 0)"
        			"material" "MYMAP/WALL_BRICK"
        			"uaxis" "[1 0 0 0] 0.25"
        			"vaxis" "[0 -1 0 0] 0.25"
        			"rotation" "0"
        			"lightmapscale" "16"
        			"smoothing_groups" "0"
        		}
        		side
        		{
        			"id" "4"
        			"material" "MYMAP/FLOOR_TILE"
        		}
        	}
        	hidden
        	{
        		entity
        		{
        			"id" "5"
        			"classname" "prop_static"
        			"model" "models/mymap/custom_crate.mdl"
        			"origin" "0 0 0"
        		}
        	}
        }
        entity
        {
        	"id" "6"
        	"classname" "prop_static"
        	"model" "models/props_c17/canister01a.mdl"
        	"origin" "64 0 0"
        	"editor"
        	{
        		"color" "220 30 220"
        		"visgroupid" "1"
        	}
        }
        entity
        {
        	"id" "7"
        	"classname" "ambient_generic"
        	"message" "sound/mymap/loop_hum.wav"
        	"origin" "10 10 10"
        }
        entity
        {
        	"id" "8"
        	"classname" "info_particle_system"
        	"effect_name" "my_custom_fire.pcf"
        	"origin" "1 2 3"
        }
        entity
        {
        	"id" "9"
        	"classname" "env_sprite"
        	"model" "sprites/mymap/glow.spr"
        	"origin" "0 0 0"
        }
        entity
        {
        	"id" "10"
        	"classname" "info_overlay"
        	"material" "decals/mymap/blood"
        	"origin" "0 0 0"
        }
        """;

    /// <summary>
    /// Собирает минимальный, но настоящий по структуре .bsp: заголовок с 64 записями оглавления,
    /// ENTITIES, TEXDATA со строковой таблицей и LUMP_PAKFILE с одним файлом без сжатия.
    /// </summary>
    public static void BuildBsp(string path, bool withPak = true)
    {
        const int headerSize = 8 + (64 * 16);

        var entities = new StringBuilder()
            .Append("{\n\"classname\" \"worldspawn\"\n\"skyname\" \"sky_test\"\n}\n")
            .Append("{\n\"classname\" \"prop_static\"\n\"model\" \"models/mymap/statue.mdl\"\n}\n")
            .Append("{\n\"classname\" \"ambient_generic\"\n\"message\" \"mymap/ambience/rumble.wav\"\n}\n")
            .Append('\0')
            .ToString();

        var texNames = new[] { "MYMAP/WALL_BRICK", "TOOLS/TOOLSNODRAW" };
        var stringData = new MemoryStream();
        var stringTable = new MemoryStream();

        foreach (var name in texNames)
        {
            stringTable.Write(BitConverter.GetBytes((int)stringData.Length));
            stringData.Write(Encoding.UTF8.GetBytes(name));
            stringData.WriteByte(0);
        }

        // texdata_t: 32 байта, индекс имени лежит по смещению 12.
        var texData = new MemoryStream();
        for (var i = 0; i < texNames.Length; i++)
        {
            texData.Write(new byte[12]);                 // reflectivity (3 float)
            texData.Write(BitConverter.GetBytes(i));     // nameStringTableID
            texData.Write(new byte[16]);                 // width, height, view_width, view_height
        }

        var pakBytes = BuildPakFile(("materials/already/packed.vmt", "// already inside the bsp"u8.ToArray()));

        // Плоскости: 20 байт на запись. Именно этот участок пострадал, когда архив
        // записывался не в тот lump, поэтому в тестовой карте он должен быть непустым.
        var planes = new byte[20 * 3];
        for (var i = 0; i < 3; i++)
        {
            BitConverter.TryWriteBytes(planes.AsSpan((i * 20) + 8, 4), (float)(i + 1));
        }

        // Номера lump'ов берутся из перечисления, а не пишутся числами: однажды запись
        // архива не в тот участок уже сломала карту, и тест этого не заметил.
        var lumps = new List<(int Index, byte[] Data)>
        {
            ((int)BspLumpType.Entities, Encoding.UTF8.GetBytes(entities)),
            ((int)BspLumpType.Planes, planes),
            ((int)BspLumpType.TexData, texData.ToArray()),
            ((int)BspLumpType.TexDataStringData, stringData.ToArray()),
            ((int)BspLumpType.TexDataStringTable, stringTable.ToArray()),
        };

        if (withPak)
        {
            lumps.Add(((int)BspLumpType.PakFile, pakBytes));
        }

        using var file = File.Create(path);
        using var writer = new BinaryWriter(file);

        writer.Write(Encoding.ASCII.GetBytes("VBSP"));
        writer.Write(20);

        var offset = headerSize;
        var entries = new (int Offset, int Length)[64];

        foreach (var (index, data) in lumps)
        {
            entries[index] = (offset, data.Length);
            offset += data.Length;
        }

        foreach (var (lumpOffset, length) in entries)
        {
            writer.Write(lumpOffset);
            writer.Write(length);
            writer.Write(0); // версия lump'а
            writer.Write(0); // FourCC
        }

        foreach (var (_, data) in lumps)
        {
            writer.Write(data);
        }

        writer.Flush();
    }

    private static byte[] BuildPakFile(params (string Name, byte[] Data)[] entries)
    {
        using var memory = new MemoryStream();

        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                // ВАЖНО: без сжатия — Source не читает сжатые паки внутри .bsp.
                var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
                using var stream = entry.Open();
                stream.Write(data);
            }
        }

        return memory.ToArray();
    }

    /// <summary>
    /// Собирает VPK по формату Source: заголовок, дерево, данные.
    /// <paramref name="singleFile"/> = <see langword="true"/> кладёт данные сразу за деревом
    /// (маленькие аддонские архивы), иначе — в отдельный том <c>pak01_000.vpk</c>.
    /// </summary>
    public static void BuildVpk(string dirPath, bool singleFile, params (string Path, byte[] Data, bool Preload)[] files)
    {
        var tree = new MemoryStream();
        var data = new MemoryStream();

        foreach (var (path, bytes, preload) in files)
        {
            var slash = path.LastIndexOf('/');
            var directory = slash < 0 ? " " : path[..slash];
            var fileName = slash < 0 ? path : path[(slash + 1)..];
            var extension = System.IO.Path.GetExtension(fileName).TrimStart('.');
            var baseName = System.IO.Path.GetFileNameWithoutExtension(fileName);

            var preloadBytes = preload ? bytes : [];
            var archiveIndex = preload ? 0x7FFF : 0;
            var offset = preload ? 0u : (uint)data.Length;
            var length = preload ? 0u : (uint)bytes.Length;

            WriteUInt32(tree, 0);                              // crc
            WriteUInt16(tree, (ushort)preloadBytes.Length);
            WriteUInt16(tree, (ushort)archiveIndex);
            WriteUInt32(tree, offset);
            WriteUInt32(tree, length);
            WriteUInt16(tree, (ushort)extension.Length);       // terminator = длина расширения
            WriteString(tree, extension);
            WriteString(tree, directory);
            WriteString(tree, baseName);

            if (preloadBytes.Length > 0)
            {
                tree.Write(preloadBytes);
            }
            else
            {
                data.Write(bytes);
            }
        }

        // Конец дерева: запись с терминатором 0x7FFF.
        WriteUInt32(tree, 0);
        WriteUInt16(tree, 0);
        WriteUInt16(tree, 0xFFFF);
        WriteUInt32(tree, 0);
        WriteUInt32(tree, 0);
        WriteUInt16(tree, 0x7FFF);

        using var file = File.Create(dirPath);
        using var writer = new BinaryWriter(file);

        writer.Write(0x55AA1234u);          // сигнатура
        writer.Write(1u);                   // версия
        writer.Write((uint)tree.Length);    // размер дерева
        writer.Write(tree.ToArray());

        if (singleFile)
        {
            writer.Write(data.ToArray());
        }
        else
        {
            File.WriteAllBytes(GetVpkPartPath(dirPath), data.ToArray());
        }
    }

    /// <summary>Создаёт дерево игры: базовый контент в VPK, кастомный — россыпью в аддоне.</summary>
    public static void BuildGameTree(string garrysmod, string addon)
    {
        Directory.CreateDirectory(garrysmod);
        Directory.CreateDirectory(addon);

        // Стандартный контент Garry's Mod — в VPK.
        BuildVpk(
            Path.Combine(garrysmod, "pak01_dir.vpk"),
            singleFile: false,
            ("materials/tools/toolsnodraw.vmt", "LightmappedGeneric { \"$basetexture\" \"tools/toolsnodraw\" }"u8.ToArray(), false));

        Write("materials/mymap/wall.vmt", "VertexLitGeneric { \"$basetexture\" \"wall_color\" }");
        Write("materials/mymap/wall_color.vtf", "VTF-DATA");
        Write("materials/mymap/patched.vmt", "Patch { include \"materials/mymap/base.vmt\" }");
        Write("materials/mymap/base.vmt", "VertexLitGeneric { \"$basetexture\" \"base_color\" }");
        Write("materials/mymap/base_color.vtf", "VTF-BASE");
        Write("models/mymap/statue.mdl", "MDL");

        void Write(string relativePath, string content)
        {
            var full = Path.Combine(addon, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
    }

    private static void WriteUInt32(Stream stream, uint value) => stream.Write(BitConverter.GetBytes(value));

    /// <summary>
    /// Собирает аддон в формате GMA: заголовок, таблица файлов, затем содержимое подряд.
    /// Раскладка повторяет то, что пишет <c>gmad.exe</c>, чтобы проверять настоящий формат, а не мок.
    /// </summary>
    public static void BuildGma(string path, params (string Name, byte[] Data)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.UTF8);

        writer.Write(Encoding.ASCII.GetBytes("GMAD"));
        writer.Write((byte)3);   // версия
        writer.Write(0UL);       // steamid автора
        writer.Write(0L);        // метка времени
        WriteGmaString(writer, string.Empty);   // требуемый контент
        WriteGmaString(writer, "Test Addon");   // название
        WriteGmaString(writer, "Описание");     // описание
        WriteGmaString(writer, "Автор");        // автор
        writer.Write(1);                        // версия аддона

        writer.Write(files.Length);

        foreach (var (name, data) in files)
        {
            WriteGmaString(writer, name);
            writer.Write((long)data.Length);
            writer.Write(0u);   // контрольная сумма записи
        }

        foreach (var (_, data) in files)
        {
            writer.Write(data);
        }

        writer.Write(0u);   // контрольная сумма всего аддона
        writer.Flush();
    }

    private static void WriteGmaString(BinaryWriter writer, string value)
    {
        writer.Write(Encoding.UTF8.GetBytes(value));
        writer.Write((byte)0);
    }

    private static void WriteUInt16(Stream stream, ushort value) => stream.Write(BitConverter.GetBytes(value));

    private static void WriteString(Stream stream, string value)
    {
        stream.Write(Encoding.UTF8.GetBytes(value));
        stream.WriteByte(0);
    }

    /// <summary>Ответ GitHub о релизе в том виде, в каком его отдаёт API.</summary>
    public static string GitHubReleaseJson(string tag, string assetName, long assetSize)
        => $$"""
        {
          "tag_name": "{{tag}}",
          "name": "GMod Asset Packer {{tag.TrimStart('v')}}",
          "body": "Заметки о выпуске",
          "html_url": "https://github.com/Voidesbuddy/GModAssetPacker/releases/tag/{{tag}}",
          "published_at": "2026-12-13T18:00:00Z",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "{{assetName}}",
              "browser_download_url": "https://github.com/Voidesbuddy/GModAssetPacker/releases/download/{{tag}}/{{assetName}}",
              "size": {{assetSize}}
            }
          ]
        }
        """;

    /// <summary>Собирает ZIP с одним файлом — используется как «архив обновления».</summary></summary>
    public static byte[] BuildZip(params (string Name, byte[] Data)[] entries)
    {
        using var memory = new MemoryStream();

        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(data);
            }
        }

        return memory.ToArray();
    }

    private static string GetVpkPartPath(string dirPath)
    {
        var name = Path.GetFileName(dirPath);
        var prefix = name.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase)
            ? name[..^"_dir.vpk".Length]
            : Path.GetFileNameWithoutExtension(name);

        return Path.Combine(Path.GetDirectoryName(dirPath)!, $"{prefix}_000.vpk");
    }
}

/// <summary>Подменяет транспорт HttpClient: позволяет проверить сетевую логику без сети.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    /// <summary>Адреса, к которым обращались. Нужны, чтобы убедиться в правильном URL.</summary>
    public List<string> RequestedUris { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestedUris.Add(request.RequestUri?.ToString() ?? string.Empty);
        return Task.FromResult(responder(request));
    }
}