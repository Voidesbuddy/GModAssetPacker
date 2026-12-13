namespace GModAssetPacker.Core.Models;

/// <summary>Откуда приложение узнало про ассет.</summary>
public enum AssetOrigin
{
    /// <summary>Источник неизвестен.</summary>
    Unknown = 0,

    /// <summary>Найден при разборе исходника карты (<c>.vmf</c>).</summary>
    Vmf = 1,

    /// <summary>Найден при разборе скомпилированной карты (<c>.bsp</c>, в том числе LUMP_PAKFILE).</summary>
    Bsp = 2,

    /// <summary>Добавлен вручную (например, из списка «дозалить»).</summary>
    Manual = 3,
}

/// <summary>Отображаемые имена источника ссылки.</summary>
public static class AssetOriginExtensions
{
    /// <summary>Человекочитаемое имя источника.</summary>
    public static string ToDisplayName(this AssetOrigin origin) => origin switch
    {
        AssetOrigin.Vmf => "VMF",
        AssetOrigin.Bsp => "BSP",
        AssetOrigin.Manual => "Вручную",
        _ => "—",
    };
}
