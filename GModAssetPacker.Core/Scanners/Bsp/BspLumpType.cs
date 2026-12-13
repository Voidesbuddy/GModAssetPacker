namespace GModAssetPacker.Core.Scanners.Bsp;

/// <summary>
/// Номера lump'ов Source BSP (версия 20). Перечислены только те, что реально нужны упаковщику;
/// остальное читается как сырые байты и не интерпретируется.
/// </summary>
public enum BspLumpType
{
    /// <summary>Список сущностей карты в текстовом виде (KeyValues без имени корня).</summary>
    Entities = 0,

    /// <summary>ZIP-архив с уже встроенными в карту файлами.</summary>
    PakFile = 1,

    /// <summary>Описания текстур: смещение имени в строковой таблице TEXDATA.</summary>
    TexData = 5,

    /// <summary>Игровые данные (в Source — статические пропы).</summary>
    GameLump = 15,

    /// <summary>Кубмапы — только для чтения имён, не ассеты.</summary>
    Cubemaps = 22,

    /// <summary>Строковая таблица имён текстур (смещения в <see cref="TexDataStringData"/>).</summary>
    TexDataStringTable = 44,

    /// <summary>Сами имена текстур, склеенные через <c>\0</c>.</summary>
    TexDataStringData = 43,

    /// <summary>Оверлеи: содержат имя материала в фиксированном поле.</summary>
    Overlays = 45,
}