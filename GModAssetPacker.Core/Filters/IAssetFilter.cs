using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Filters;

/// <summary>Правило отбора ассетов в набор для упаковки.</summary>
public interface IAssetFilter
{
    /// <summary>Почему фильтр отклонил ассет — для строки состояния и отчёта.</summary>
    string ExclusionReason { get; }

    /// <summary>Нужно ли включать ассет в набор.</summary>
    bool ShouldInclude(AssetItem asset);
}