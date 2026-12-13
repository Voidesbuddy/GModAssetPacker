using System.Text;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Scanners;
using ValveKeyValue;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>
/// Достаёт из материала (<c>.vmt</c>) ссылки на текстуры и на другие материалы.
/// </summary>
/// <remarks>
/// Упаковать один <c>.vmt</c>, не упаковав его <c>.vtf</c>, — значит получить в игре
/// шахматную заглушку. Поэтому после поиска материалов обязателен второй проход по их зависимостям.
/// </remarks>
public static class MaterialDependencyScanner
{
    /// <summary>
    /// Ключи шейдеров, значение которых — путь к текстуре.
    /// Список намеренно явный: у шейдеров есть числовые и строковые параметры
    /// (<c>$phong</c>, <c>$surfaceprop</c>, <c>$model</c>), и «всё, что начинается с $» брать нельзя.
    /// </summary>
    private static readonly HashSet<string> TextureKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "$basetexture", "$basetexture2", "$bumpmap", "$bumpmap2", "$detail", "$detail2",
        "$envmapmask", "$phongexponenttexture", "$phongmask", "$selfillummask",
        "$emissiveblendtexture", "$blendmodulatetexture", "$normalmap", "$normalmap2",
        "$aotexture", "$lightwarptexture", "$dudvmap", "$flowmap", "$texture2",
        "$envmapmask2", "$rimmask", "$squashmask", "$wrinkletexture", "$translucencytexture",
    };

    /// <summary>Значения, которые не являются файлами.</summary>
    private static readonly HashSet<string> IgnoredValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "env_cubemap", "env_cubemap_box", "_rt_shadow", "shadertest/color", "white", "black",
    };

    /// <summary>Читает зависимости материала из его текста.</summary>
    /// <param name="vmtText">Содержимое <c>.vmt</c>.</param>
    /// <param name="vmtLogicalPath">Путь материала внутри игры — нужен, чтобы раскрыть относительные ссылки.</param>
    /// <param name="origin">Источник для записи в отчёт.</param>
    public static IReadOnlyList<AssetReference> ReadDependencies(
        string vmtText,
        string vmtLogicalPath,
        AssetOrigin origin = AssetOrigin.Vmf)
    {
        if (string.IsNullOrWhiteSpace(vmtText))
        {
            return [];
        }

        var relativeDirectory = GetRelativeMaterialDirectory(vmtLogicalPath);
        var references = new List<AssetReference>();

        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(vmtText.TrimStart('\uFEFF')), writable: false);
            var serializer = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);
            KVDocument document = serializer.Deserialize(stream, KVSerializerOptions.DefaultOptions);

            Collect(document.Root, blockName: document.Name, relativeDirectory, vmtLogicalPath, origin, references, depth: 0);
        }
        catch (KeyValueException)
        {
            // Битый VMT — не повод прерывать упаковку: материал просто останется без зависимостей.
        }

        // Один и тот же файл часто указан несколько раз ($basetexture в Patch и в шейдере);
        // в списке зависимостей он нужен один раз.
        return references
            .GroupBy(static r => r.LogicalPath, StringComparer.Ordinal)
            .Select(static group => group.First())
            .ToList();
    }

    private static void Collect(
        KVObject node,
        string? blockName,
        string relativeDirectory,
        string vmtLogicalPath,
        AssetOrigin origin,
        List<AssetReference> references,
        int depth)
    {
        // Защита от патологического вложения Patch → include → Patch → …
        if (depth > 4)
        {
            return;
        }

        foreach (var (key, child) in node.Children)
        {
            if (key is null)
            {
                continue;
            }

            if (child.Count > 0)
            {
                Collect(child, key, relativeDirectory, vmtLogicalPath, origin, references, depth + 1);
                continue;
            }

            // В блоке Patch ключ include указывает на базовый материал.
            // Имя блока приходит извне: у файла-«патча» Patch — это имя корня, а не ключ.
            if (blockName is not null
                && blockName.Equals("Patch", StringComparison.OrdinalIgnoreCase)
                && key.Equals("include", StringComparison.OrdinalIgnoreCase))
            {
                var baseMaterial = AssetReference.Create(
                    child.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    AssetType.Material,
                    origin,
                    $"{vmtLogicalPath}:Patch.include",
                    expandRelativeTo: relativeDirectory);

                if (baseMaterial is not null)
                {
                    references.Add(baseMaterial.Value);
                }

                continue;
            }

            if (!TextureKeys.Contains(key))
            {
                continue;
            }

            var value = child.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(value) || IgnoredValues.Contains(value) || value.StartsWith('$'))
            {
                continue;
            }

            var texture = AssetReference.Create(
                value,
                AssetType.Texture,
                origin,
                $"{vmtLogicalPath}:{key}",
                expandRelativeTo: relativeDirectory);

            if (texture is not null)
            {
                references.Add(texture.Value);
            }
        }
    }

    /// <summary>
    /// Каталог материала относительно <c>materials/</c>: для
    /// <c>materials/models/foo/bar.vmt</c> это <c>models/foo</c>.
    /// </summary>
    private static string GetRelativeMaterialDirectory(string vmtLogicalPath)
    {
        var path = vmtLogicalPath.Replace('\\', '/').TrimStart('/');

        if (path.StartsWith("materials/", StringComparison.OrdinalIgnoreCase))
        {
            path = path["materials/".Length..];
        }

        var lastSlash = path.LastIndexOf('/');
        return lastSlash <= 0 ? string.Empty : path[..lastSlash];
    }
}