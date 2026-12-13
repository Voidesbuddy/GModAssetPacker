using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Scanners;

/// <summary>
/// Склеивает «сырые» ссылки из <see cref="AssetScanResult"/> в уникальные <see cref="AssetItem"/>.
/// </summary>
/// <remarks>
/// В карте одна и та же текстура упоминается сотни раз (каждая грань браша), поэтому дедупликация
/// по каноническому пути обязательна — иначе список в UI и счётчики потеряют смысл.
/// </remarks>
public static class AssetCollector
{
    private const int MaxReferencedBy = 5;

    /// <summary>Собирает уникальные ассеты из одного или нескольких результатов разбора.</summary>
    public static IReadOnlyList<AssetItem> Collect(params AssetScanResult[] results)
        => Collect((IEnumerable<AssetScanResult>)results);

    /// <summary>Собирает уникальные ассеты, сохраняя порядок первого появления.</summary>
    public static IReadOnlyList<AssetItem> Collect(IEnumerable<AssetScanResult> results)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

        foreach (var result in results)
        {
            foreach (var reference in result.References)
            {
                if (reference.LogicalPath.Length == 0)
                {
                    continue;
                }

                if (!entries.TryGetValue(reference.LogicalPath, out var entry))
                {
                    entry = new Entry(reference.LogicalPath, reference.Type, reference.Origin);
                    entries.Add(reference.LogicalPath, entry);
                }

                entry.AddReferencedBy(reference.ReferencedBy);
            }
        }

        var assets = new List<AssetItem>(entries.Count);
        foreach (var entry in entries.Values)
        {
            assets.Add(entry.ToAssetItem());
        }

        return assets;
    }

    /// <summary>Собирает уникальные ассеты в существующую коллекцию, не плодя дубликаты.</summary>
    public static void MergeInto(IList<AssetItem> target, IEnumerable<AssetItem> source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);

        var existing = target.Select(static a => a.LogicalPath).ToHashSet(StringComparer.Ordinal);

        foreach (var asset in source)
        {
            if (existing.Add(asset.LogicalPath))
            {
                target.Add(asset);
            }
        }
    }

    /// <summary>Накопитель по одному пути: тип, источник и «кто ссылается».</summary>
    private sealed class Entry(string logicalPath, AssetType type, AssetOrigin origin)
    {
        private readonly List<string> _referencedBy = [];

        public void AddReferencedBy(string referencedBy)
        {
            if (_referencedBy.Count >= MaxReferencedBy)
            {
                return;
            }

            if (!_referencedBy.Contains(referencedBy, StringComparer.Ordinal))
            {
                _referencedBy.Add(referencedBy);
            }
        }

        public AssetItem ToAssetItem() => new()
        {
            LogicalPath = logicalPath,
            Type = type,
            Origin = origin,
            ReferencedBy = _referencedBy.ToArray(),
        };
    }
}