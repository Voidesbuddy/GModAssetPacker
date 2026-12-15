using System.Text;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Scanners;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>Итог поиска файлов: сколько нашлось, что уже есть в игре, что потеряно.</summary>
/// <param name="Resolved">Найдено в кастомном контенте — можно упаковывать.</param>
/// <param name="Stock">Найдено в стандартном контенте игры — упаковывать не нужно.</param>
/// <param name="Missing">Не найдено нигде.</param>
/// <param name="Dependencies">Ассеты, добавленные как зависимости материалов и части моделей.</param>
/// <param name="NameMatched">
/// Сколько файлов нашлось по имени, а не по точному пути из карты: раскладка папок отличалась.
/// </param>
/// <param name="Problems">
/// То, из-за чего контент будет работать не полностью: модель без данных вершин,
/// неразбираемый материал, часть модели из другой версии.
/// </param>
/// <param name="IncompleteModels">
/// Сколько моделей не загрузится в игре из-за отсутствующих частей. В консоли это
/// «MDLCache: Failed load of .VVD data» и «Can't create physics object».
/// </param>
public readonly record struct ResolutionSummary(
    int Resolved,
    int Stock,
    int Missing,
    IReadOnlyList<AssetItem> Dependencies,
    int NameMatched = 0,
    IReadOnlyList<string>? Problems = null,
    int IncompleteModels = 0)
{
    /// <summary>Всего обработано.</summary>
    public int Total => Resolved + Stock + Missing;

    /// <summary>Замечания о неполном контенте.</summary>
    public IReadOnlyList<string> ProblemList => Problems ?? [];
}

/// <summary>
/// Находит файлы для списка ассетов и попутно раскрывает зависимости.
/// </summary>
/// <remarks>
/// <para>
/// Материал без текстуры бесполезен, поэтому после поиска <c>.vmt</c> читается его содержимое
/// и в список добавляются <c>.vtf</c>.
/// </para>
/// <para>
/// Модель состоит из нескольких файлов: <c>.mdl</c> описывает её, <c>.vvd</c> хранит данные
/// вершин, <c>.vtx</c> — оптимизированные списки треугольников. Без них движок пишет
/// «Failed load of .VVD data» и не создаёт физический объект. Поэтому части модели
/// подтягиваются к найденному <c>.mdl</c> из того же контейнера, иначе версии разойдутся.
/// </para>
/// </remarks>
public sealed class AssetResolutionService(IGamePathResolver resolver, bool resolveMaterialDependencies = true)
{
    private const int ProgressInterval = 25;
    private const int MaxProblems = 40;

    private readonly List<string> _problems = [];
    private readonly HashSet<string> _incompleteModelPaths = new(StringComparer.Ordinal);

    /// <summary>Резолвер, которым пользуется сервис.</summary>
    public IGamePathResolver Resolver { get; } = resolver ?? throw new ArgumentNullException(nameof(resolver));

    /// <summary>Искать части моделей (<c>.vvd</c>, <c>.vtx</c>, <c>.phy</c>).</summary>
    public bool ResolveModelParts { get; init; } = true;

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

        _problems.Clear();
        _incompleteModelPaths.Clear();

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
                ApplyMatch(asset, match);

                // Пустой файл в игре не работает никогда: так выглядят недокачанные аддоны
                // и сломанные архивы. В консоли это «File too small» и «Can't create physics object».
                if (match.Size == 0)
                {
                    AddProblem($"{asset.LogicalPath}: файл пустой (0 байт)");
                }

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
                        var references = await ReadMaterialDependenciesAsync(asset, match, cancellationToken).ConfigureAwait(false);

                        // У одной ссылки из VMT бывает несколько возможных путей: движок ищет
                        // текстуру и относительно materials/, и относительно папки материала.
                        // Выбираем тот вариант, который существует на самом деле.
                        foreach (var group in references.GroupBy(static r => r.ReferencedBy, StringComparer.Ordinal))
                        {
                            var chosen = PickBestMatch(group);

                            if (chosen is null || !known.Add(chosen.Value.LogicalPath))
                            {
                                continue;
                            }

                            var item = new AssetItem
                            {
                                LogicalPath = chosen.Value.LogicalPath,
                                Type = chosen.Value.Type,
                                Origin = asset.Origin,
                                ReferencedBy = [chosen.Value.ReferencedBy],
                            };

                            dependencies.Add(item);
                            queue.Enqueue(item);
                            total++;
                        }
                    }

                    if (ResolveModelParts && asset.Type == AssetType.Model)
                    {
                        foreach (var part in await ReadModelPartsAsync(asset, match, cancellationToken).ConfigureAwait(false))
                        {
                            if (!known.Add(part.LogicalPath))
                            {
                                continue;
                            }

                            if (part.Status == AssetStatus.Resolved)
                            {
                                resolved++;
                            }
                            else
                            {
                                stock++;
                            }

                            dependencies.Add(part);
                        }
                    }
                }
            }

            if (processed % ProgressInterval == 0 || queue.Count == 0)
            {
                progress?.Report(new ScanProgress("Поиск файлов", processed, total, asset.LogicalPath));
            }
        }

        return new ResolutionSummary(resolved, stock, missing, dependencies, nameMatched, _problems.ToArray(), _incompleteModelPaths.Count);
    }

    /// <summary>Переносит результат поиска в модель ассета.</summary>
    private static void ApplyMatch(AssetItem asset, ResolvedAsset match)
    {
        asset.SourceFile = match.PhysicalPath;
        asset.SizeBytes = match.Size;
        asset.Container = match.Container;
        asset.MatchNote = match.MatchNote;
        asset.ActualPath = match.ActualPath;
    }

    /// <summary>
    /// Выбирает из вариантов одной ссылки тот, что действительно существует.
    /// </summary>
    /// <remarks>
    /// Точное совпадение пути предпочтительнее найденного по имени: файл нужно упаковать там,
    /// где он лежит, а не там, где его предполагает карта. Если точного варианта нет,
    /// подойдёт и найденный по имени — тогда в колонке «Источник» будет пометка об этом.
    /// </remarks>
    private AssetReference? PickBestMatch(IEnumerable<AssetReference> candidates)
    {
        AssetReference? byName = null;

        foreach (var candidate in candidates)
        {
            var match = Resolver.Resolve(candidate.LogicalPath);

            if (match is null)
            {
                continue;
            }

            if (match.MatchNote is null)
            {
                return candidate;
            }

            byName ??= candidate;
        }

        return byName;
    }

    /// <summary>
    /// Добавляет части модели: <c>.vvd</c>, <c>.vtx</c> и, если есть, <c>.phy</c> и <c>.ani</c>.
    /// </summary>
    /// <remarks>
    /// <c>.vvd</c> и <c>.vtx</c> обязательны — без них модель не загрузится. <c>.phy</c> есть
    /// только у моделей с физикой, <c>.ani</c> — у моделей с внешней анимацией, поэтому их
    /// отсутствие не считается ошибкой.
    /// </remarks>
    private async Task<List<AssetItem>> ReadModelPartsAsync(
        AssetItem model,
        ResolvedAsset resolved,
        CancellationToken cancellationToken)
    {
        var parts = new List<AssetItem>();
        var basePath = model.LogicalPath[..^Path.GetExtension(model.LogicalPath).Length];

        // .vtx бывает двух видов: dx90 у современных компиляций, обычный у старых.
        var vertexVariant = await TryAddPartAsync(model, basePath + ".dx90.vtx", resolved, required: false, parts, cancellationToken)
            .ConfigureAwait(false);

        if (!vertexVariant)
        {
            await TryAddPartAsync(model, basePath + ".vtx", resolved, required: true, parts, cancellationToken)
                .ConfigureAwait(false);
        }

        await TryAddPartAsync(model, basePath + ".vvd", resolved, required: true, parts, cancellationToken)
            .ConfigureAwait(false);

        await TryAddPartAsync(model, basePath + ".phy", resolved, required: false, parts, cancellationToken)
            .ConfigureAwait(false);

        await TryAddPartAsync(model, basePath + ".ani", resolved, required: false, parts, cancellationToken)
            .ConfigureAwait(false);

        return parts;
    }

    /// <summary>Ищет одну часть модели и добавляет её в список.</summary>
    /// <returns>Часть найдена.</returns>
    private async Task<bool> TryAddPartAsync(
        AssetItem model,
        string partPath,
        ResolvedAsset modelResolved,
        bool required,
        List<AssetItem> parts,
        CancellationToken cancellationToken)
    {
        // Части ищем в том же контейнере, что и саму модель: иначе версии разойдутся
        // и движок отвергнет модель по контрольной сумме.
        var match = await Task
            .Run(() => Resolver.Resolve(partPath, modelResolved.Container), cancellationToken)
            .ConfigureAwait(false);

        if (match is null)
        {
            if (required)
            {
                // Считаем именно модели, а не файлы: у одной модели может не хватать
                // и .vvd, и .vtx, а в сводке она должна быть одной строкой.
                _incompleteModelPaths.Add(model.LogicalPath);
                AddProblem($"{model.LogicalPath}: нет файла {Path.GetFileName(partPath)} — модель не загрузится");
            }

            return false;
        }

        var part = new AssetItem
        {
            LogicalPath = partPath,
            Type = AssetType.Model,
            Origin = model.Origin,
            ReferencedBy = [model.LogicalPath],
        };

        ApplyMatch(part, match);
        part.Status = match.IsStock ? AssetStatus.Stock : AssetStatus.Resolved;

        if (!string.IsNullOrEmpty(match.Container)
            && !match.Container.Equals(modelResolved.Container, StringComparison.OrdinalIgnoreCase))
        {
            AddProblem($"{partPath}: взят из «{match.Container}», а модель из «{modelResolved.Container}» — "
                       + "версии могут не совпасть");
        }

        parts.Add(part);
        return true;
    }

    /// <summary>Читает зависимости материала. Отдельно сообщает о повреждённом файле.</summary>
    private async Task<IReadOnlyList<AssetReference>> ReadMaterialDependenciesAsync(
        AssetItem asset,
        ResolvedAsset material,
        CancellationToken cancellationToken)
    {
        var text = await Task.Run(
            () =>
            {
                try
                {
                    using var stream = material.OpenRead();
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    return reader.ReadToEnd();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    return null;
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (text is null)
        {
            AddProblem($"{asset.LogicalPath}: файл не читается");
            return [];
        }

        if (!MaterialDependencyScanner.TryReadDependencies(text, material.LogicalPath, out var references, out var problem))
        {
            // Такой материал движок не разберёт и напишет KeyValues Error в консоль.
            AddProblem($"{asset.LogicalPath}: {problem ?? "материал повреждён"}");
            return [];
        }

        _ = asset;
        return references;
    }

    private void AddProblem(string message)
    {
        if (_problems.Count < MaxProblems)
        {
            _problems.Add(message);
        }
    }
}
