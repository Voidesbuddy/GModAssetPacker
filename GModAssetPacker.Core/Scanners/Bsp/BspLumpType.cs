namespace GModAssetPacker.Core.Scanners.Bsp;

/// <summary>
/// Номера lump'ов Source BSP (версия 20).
/// </summary>
/// <remarks>
/// <para>
/// Значения взяты из <c>bspfile.h</c> движка Source и менять их нельзя: это часть формата файла.
/// Ошибка в номере приводит к тому, что данные читаются или записываются не в тот участок карты.
/// </para>
/// <para>
/// Один раз такая ошибка уже случилась: <c>PakFile</c> был объявлен как 1, то есть архив
/// записывался в lump плоскостей, и движок падал с
/// <c>CollisionBSPData_LoadPlanes: funny lump size</c>. Проверки этого не замечали, потому что
/// тестовая карта собиралась по тем же неверным номерам. Теперь соответствие номеров
/// проверяется отдельно, по значениям из этого файла.
/// </para>
/// </remarks>
public enum BspLumpType
{
    /// <summary>Список сущностей карты в текстовом виде (KeyValues без имени корня).</summary>
    Entities = 0,

    /// <summary>Плоскости: геометрия столкновений. Трогать нельзя.</summary>
    Planes = 1,

    /// <summary>Описания текстур: смещение имени в строковой таблице TEXDATA.</summary>
    TexData = 2,

    /// <summary>Вершины.</summary>
    Vertexes = 3,

    /// <summary>Видимость (PVS).</summary>
    Visibility = 4,

    /// <summary>Узлы BSP-дерева.</summary>
    Nodes = 5,

    /// <summary>Данные текстурных координат и освещения.</summary>
    TexInfo = 6,

    /// <summary>Грани.</summary>
    Faces = 7,

    /// <summary>Освещение.</summary>
    Lighting = 8,

    /// <summary>Данные окклюзии.</summary>
    Occlusion = 9,

    /// <summary>Листья BSP-дерева.</summary>
    Leafs = 10,

    /// <summary>Идентификаторы граней для листьев.</summary>
    FaceIds = 11,

    /// <summary>Рёбра.</summary>
    Edges = 12,

    /// <summary>Ссылки на рёбра граней.</summary>
    SurfEdges = 13,

    /// <summary>Модели (браши-функции).</summary>
    Models = 14,

    /// <summary>Источники света.</summary>
    WorldLights = 15,

    /// <summary>Грани листьев.</summary>
    LeafFaces = 16,

    /// <summary>Браши листьев.</summary>
    LeafBrushes = 17,

    /// <summary>Браши.</summary>
    Brushes = 18,

    /// <summary>Стороны брашей.</summary>
    BrushSides = 19,

    /// <summary>Области.</summary>
    Areas = 20,

    /// <summary>Порталы областей.</summary>
    AreaPortals = 21,

    /// <summary>Дисплейсменты: их геометрия и альфа-карты.</summary>
    DispInfo = 26,

    /// <summary>Исходные грани до разделения.</summary>
    OriginalFaces = 27,

    /// <summary>Данные столкновений дисплейсментов.</summary>
    PhysDisp = 28,

    /// <summary>Модели столкновений.</summary>
    PhysCollide = 29,

    /// <summary>Нормали вершин.</summary>
    VertNormals = 30,

    /// <summary>Индексы нормалей вершин.</summary>
    VertNormalIndices = 31,

    /// <summary>Альфа-карты освещения дисплейсментов.</summary>
    DispLightmapAlphas = 32,

    /// <summary>Вершины дисплейсментов.</summary>
    DispVerts = 33,

    /// <summary>Позиции выборки освещения дисплейсментов.</summary>
    DispLightmapSamplePositions = 34,

    /// <summary>Игровые данные (в Source — статические пропы).</summary>
    GameLump = 35,

    /// <summary>Данные о воде в листьях.</summary>
    LeafWaterData = 36,

    /// <summary>Примитивы.</summary>
    Primitives = 37,

    /// <summary>Вершины примитивов.</summary>
    PrimVerts = 38,

    /// <summary>Индексы примитивов.</summary>
    PrimIndices = 39,

    /// <summary>ZIP-архив с уже встроенными в карту файлами.</summary>
    PakFile = 40,

    /// <summary>Вершины порталов отсечения.</summary>
    ClipPortalVerts = 41,

    /// <summary>Кубмапы: позиции и размеры, сами изображения лежат в HDR-лumpe.</summary>
    Cubemaps = 42,

    /// <summary>Сами имена текстур, склеенные через <c>\0</c>.</summary>
    TexDataStringData = 43,

    /// <summary>Строковая таблица имён текстур (смещения в <see cref="TexDataStringData"/>).</summary>
    TexDataStringTable = 44,

    /// <summary>Оверлеи: содержат имя материала в фиксированном поле.</summary>
    Overlays = 45,

    /// <summary>Области для добычи ресурсов (используется редко).</summary>
    LeafMiningSurfaceArea = 46,

    /// <summary>Нормали поверхностей.</summary>
    SurfaceNormals = 47,

    /// <summary>Индексы нормалей поверхностей.</summary>
    SurfaceNormalIndices = 48,

    /// <summary>Расстояния для подмены дисплейсментов.</summary>
    DispSwapDistances = 49,

    /// <summary>Освещение для HDR.</summary>
    LightingHdr = 53,

    /// <summary>Источники света для HDR.</summary>
    WorldLightsHdr = 54,

    /// <summary>Общее число lump'ов в оглавлении BSP.</summary>
    LumpCount = 64,
}
