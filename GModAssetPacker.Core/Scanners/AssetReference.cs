using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Scanners;

/// <summary>
/// Одна ссылка на ассет, найденная в карте. В отличие от <see cref="AssetItem"/> это неизменяемый
/// «сырой» факт: одна и та же текстура встретится в карте десятки раз, и склеиванием занимается
/// <see cref="AssetCollector"/>.
/// </summary>
/// <param name="LogicalPath">Путь внутри игры в каноническом виде (прямые слэши, нижний регистр).</param>
/// <param name="Type">Тип ассета.</param>
/// <param name="Origin">Из чего извлечена ссылка: VMF или BSP.</param>
/// <param name="ReferencedBy">Кто ссылается: имя класса сущности, имя лампа или описание узла.</param>
/// <param name="IsOptional">
/// Путь проверяется как запасной вариант. Движок ищет текстуру материала сначала относительно
/// <c>materials/</c>, затем относительно папки самого материала. Здесь помечен второй вариант:
/// если файла по нему нет, это не потеря, а обычное поведение.
/// </param>
public readonly record struct AssetReference(
    string LogicalPath,
    AssetType Type,
    AssetOrigin Origin,
    string ReferencedBy,
    bool IsOptional = false)
{
    /// <summary>
    /// Создаёт ссылку, приводя путь к каноническому виду и отбрасывая пустые значения.
    /// </summary>
    /// <param name="rawPath">Путь как он записан в карте.</param>
    /// <param name="type">Тип ассета.</param>
    /// <param name="origin">Источник ссылки.</param>
    /// <param name="referencedBy">Кто ссылается.</param>
    /// <param name="expandRelativeTo">Каталог, относительно которого раскрывать относительный путь (для VMT).</param>
    /// <param name="isOptional">Путь является запасным вариантом.</param>
    public static AssetReference? Create(
        string? rawPath,
        AssetType type,
        AssetOrigin origin,
        string referencedBy,
        string? expandRelativeTo = null,
        bool isOptional = false)
    {
        var normalized = NormalizePath(rawPath, type, expandRelativeTo);

        return string.IsNullOrEmpty(normalized)
            ? null
            : new AssetReference(normalized, type, origin, referencedBy, isOptional);
    }

    /// <summary>
    /// Приводит путь к виду, в котором он лежит в игре: нижний регистр, прямые слэши,
    /// обязательный префикс каталога (<c>materials/</c>, <c>models/</c>, …) и расширение.
    /// </summary>
    /// <remarks>
    /// Source хранит ссылки по-разному: в VMF материал пишется как <c>BRICK/BRICKWALL003A</c>
    /// (без каталога и расширения), в TEXDATA .bsp — так же, а модель — уже готовым путём
    /// <c>models/props_c17/canister01a.mdl</c>. Здесь всё сводится к одному виду.
    /// </remarks>
    public static string NormalizePath(string? rawPath, AssetType type, string? expandRelativeTo = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var path = rawPath.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();

        // «materials/../models/x.mdl» и подобный мусор из карт.
        var segments = new List<string>();
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (segment)
            {
                case ".":
                    continue;
                case "..":
                    if (segments.Count > 0)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }

                    continue;
                default:
                    segments.Add(segment);
                    break;
            }
        }

        path = string.Join('/', segments);

        if (path.Length == 0)
        {
            return string.Empty;
        }

        var (directory, extension) = type switch
        {
            AssetType.Material => ("materials", ".vmt"),
            AssetType.Texture => ("materials", ".vtf"),
            AssetType.Model => ("models", ".mdl"),
            AssetType.Sound => ("sound", string.Empty),
            AssetType.Particle => ("particles", ".pcf"),
            AssetType.Sprite => ("sprites", ".spr"),
            AssetType.Font => ("resource", string.Empty),
            _ => (string.Empty, string.Empty),
        };

        // Расширение: если его нет — дописываем ожидаемое для этого типа.
        if (extension.Length > 0 && !path.EndsWith(extension, StringComparison.Ordinal))
        {
            // У материалов и моделей встречается чужое расширение (например .vtf вместо .vmt) — заменяем.
            var currentExtension = Path.GetExtension(path);
            path = currentExtension.Length > 0 && LooksLikeKnownAssetExtension(currentExtension)
                ? string.Concat(path.AsSpan(0, path.Length - currentExtension.Length), extension)
                : path + extension;
        }

        if (directory.Length > 0 && !path.StartsWith(directory + "/", StringComparison.Ordinal) && path != directory)
        {
            // Материалы внутри VMT ссылаются друг на друга относительно своего каталога.
            var prefix = expandRelativeTo is { Length: > 0 }
                ? string.Concat(expandRelativeTo.TrimEnd('/'), "/")
                : string.Empty;

            path = string.Concat(directory, "/", prefix, path);
        }

        return path;
    }

    /// <summary>Разбирает список материалов неба (<c>skyname</c>) в шесть граней + <c>skybox</c>-материалы.</summary>
    public static IEnumerable<AssetReference> FromSkyName(string? skyName, AssetOrigin origin, string referencedBy)
    {
        if (string.IsNullOrWhiteSpace(skyName))
        {
            yield break;
        }

        var name = skyName.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (name.StartsWith("materials/", StringComparison.Ordinal))
        {
            name = name["materials/".Length..];
        }

        if (name.Length == 0)
        {
            yield break;
        }

        // Скайбокс — это шесть граней rt/bk/lf/ft/up/dn плюс сам материал для 2D-неба.
        foreach (var face in SkyFaces)
        {
            var reference = Create($"skybox/{name}{face}", AssetType.Material, origin, referencedBy);
            if (reference is not null)
            {
                yield return reference.Value;
            }
        }

        var sky = Create($"skybox/{name}", AssetType.Material, origin, referencedBy);
        if (sky is not null)
        {
            yield return sky.Value;
        }
    }

    private static readonly string[] SkyFaces = ["rt", "bk", "lf", "ft", "up", "dn"];

    private static bool LooksLikeKnownAssetExtension(string extension)
        => extension.ToLowerInvariant() is ".vmt" or ".vtf" or ".mdl" or ".vvd" or ".vtx" or ".phy" or ".ani"
            or ".wav" or ".mp3" or ".ogg" or ".pcf" or ".spr" or ".ttf" or ".otf" or ".txt" or ".raw";
}
