using System.Text;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Scanners;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>Итог поиска файлов: сколько нашлось, что уже есть в игре, что потеряно.</summary>
/// <param name="Resolved">Найдено в кастомном контенте — можно упаковывать.</param>
/// <param name="Stock">Найдено в стандартном контенте игры — упаковывать не нужно.</param>
/// <param name="Missing">Не найдено нигде.</param>
/// <param name="Dependencies">Ассеты, добавленные как зависимости материалов (текстуры, base-материалы).</param>
/// <param name="NameMatched">
/// Сколько файлов нашлось по имени, а не по точному пути из карты: раскладка папок отличалась.
/// </param>
public readonly record struct ResolutionSummary(
    int Resolved,
    int Stock,
    int Missing,
    IReadOnlyList<AssetItem> Dependencies,
    int NameMatched = 0)
{
    /// <summary>Всего обработано.</summary>
    public int Total => Resolved + Stock + Missing;
}

/// <summary>
/// Находит файлы для списка ассетов и попутно раскрывает зависимости материалов.
/// </summary>
/// <remarks>
/// Материал без текстуры бесполезен, поэтому после поиска <c>.vmt</c> читается его содержимое
/// и в список добавляются <c>.vtf</c>. Поиск идёт в ширину: найденная текстура тоже проверяется,
/// хотя собственных зависимостей у неё уже нет.
/// </remarks>
public sealed class AssetResolutionService(IGamePathResolver resolver, bool resolveMaterialDependencies = true)
{
    private const int ProgressInterval = 25;

    /// <summary>Резолвер, которым пользуется сервис.</summary>
    public IGamePathResolver Resolver { get; } = resolver ?? throw new ArgumentNullException(nameof(resolver));

    /// <summary>
    /// Проставляет статусы и пути всем ассетам списка и возвращает найденные зависимости.
    /// </summary>
    /// <param name="assets">Ассеты, которые нужно разрешить (изменяются на месте).</param>
    /// <param name="progress">Отчёты о ходе поиска.</param>
    /// <param name="cancellationToken">Отмена.</param>
    public async Task<ResolutionSummary> ResolveAsync(
        IList<AssetItem> assets,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assets);

        var queue = new Queue<AssetItem>(assets);
        var known = assets.Select(static a => a.LogicalPath).ToHashSet(StringComparer.Ordinal);
        var dependencies = new List<AssetItem>();

        var resolved = 0;
        var stock = 0;
        var missing = 0;
        var nameMatched = 0;
        var processed = 0;
        var total = queue.Count;

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var asset = queue.Dequeue();
            processed++;

            var match = await Task.Run(() => Resolver.Resolve(asset.LogicalPath), cancellationToken).ConfigureAwait(false);

            if (match is null)
            {
                asset.Status = AssetStatus.Missing;
                asset.SourceFile = null;
                asset.SizeBytes = 0;
                asset.Container = null;
                missing++;
            }
            else
            {
                asset.SourceFile = match.PhysicalPath;
                asset.SizeBytes = match.Size;
                asset.Container = match.Container;
                asset.MatchNote = match.MatchNote;
                asset.ActualPath = match.ActualPath;

                if (match.MatchNote is not null)
                {
                    nameMatched++;
                }

                if (match.IsStock)
                {
                    asset.Status = AssetStatus.Stock;
                    stock++;
                }
                else
                {
                    asset.Status = AssetStatus.Resolved;
                    resolved++;

                    if (resolveMaterialDependencies && asset.Type == AssetType.Material)
                    {
                        foreach (var dependency in await ReadMaterialDependenciesAsync(match, cancellationToken).ConfigureAwait(false))
                        {
                            if (!known.Add(dependency.LogicalPath))
                            {
                                continue;
                            }

                            var item = new AssetItem
                            {
                                LogicalPath = dependency.LogicalPath,
                                Type = dependency.Type,
                                Origin = asset.Origin,
                                ReferencedBy = [dependency.ReferencedBy],
                            };

                            dependencies.Add(item);
                            queue.Enqueue(item);
                            total++;
                        }
                    }
                }
            }

            if (processed % ProgressInterval == 0 || queue.Count == 0)
            {
                progress?.Report(new ScanProgress("Поиск файлов", processed, total, asset.LogicalPath));
            }
        }

        return new ResolutionSummary(resolved, stock, missing, dependencies, nameMatched);
    }

    /// <summary>Читает зависимости найденного материала.</summary>
    private static async Task<IReadOnlyList<AssetReference>> ReadMaterialDependenciesAsync(
        ResolvedAsset material,
        CancellationToken cancellationToken)
    {
        // Материалы маленькие (единицы килобайт), поэтому читаем их целиком и на пуле потоков.
        return await Task.Run(
            () =>
            {
                try
                {
                    using var stream = material.OpenRead();
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    var text = reader.ReadToEnd();
                    return MaterialDependencyScanner.ReadDependencies(text, material.LogicalPath, AssetOrigin.Vmf);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    return [];
                }
            },
            cancellationToken).ConfigureAwait(false);
    }
}