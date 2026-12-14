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
        => TryReadDependencies(vmtText, vmtLogicalPath, out var references, origin) ? references : [];

    /// <summary>
    /// Читает зависимости материала и сообщает, разобрался ли файл.
    /// </summary>
    /// <remarks>
    /// Повреждённый <c>.vmt</c> движок не читает и пишет в консоль
    /// <c>KeyValues Error: RecursiveLoadFromBuffer</c>. Такие файлы нужно показывать
    /// пользователю: снаружи они выглядят нормально, но материал в игре не работает.
    /// </remarks>
    /// <param name="vmtText">Содержимое <c>.vmt</c>.</param>
    /// <param name="vmtLogicalPath">Путь материала внутри игры.</param>
    /// <param name="references">Найденные зависимости.</param>
    /// <param name="origin">Источник для записи в отчёт.</param>
    /// <returns><see langword="false"/>, если файл повреждён.</returns>
    public static bool TryReadDependencies(
        string vmtText,
        string vmtLogicalPath,
        out IReadOnlyList<AssetReference> references,
        AssetOrigin origin = AssetOrigin.Vmf)
        => TryReadDependencies(vmtText, vmtLogicalPath, out references, out _, origin);

    /// <summary>
    /// Читает зависимости материала и объясняет, что с файлом не так.
    /// </summary>
    /// <param name="vmtText">Содержимое <c>.vmt</c>.</param>
    /// <param name="vmtLogicalPath">Путь материала внутри игры.</param>
    /// <param name="references">Найденные зависимости.</param>
    /// <param name="problem">Описание проблемы или <see langword="null"/>, если файл целый.</param>
    /// <param name="origin">Источник для записи в отчёт.</param>
    /// <returns><see langword="false"/>, если файл повреждён.</returns>
    public static bool TryReadDependencies(
        string vmtText,
        string vmtLogicalPath,
        out IReadOnlyList<AssetReference> references,
        out string? problem,
        AssetOrigin origin = AssetOrigin.Vmf)
    {
        references = [];
        problem = CheckIntegrity(vmtText);

        if (problem is not null)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(vmtText))
        {
            return true;
        }

        var relativeDirectory = GetRelativeMaterialDirectory(vmtLogicalPath);
        var parentDirectory = GetParentDirectory(relativeDirectory);
        var found = new List<AssetReference>();

        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(vmtText.TrimStart('\uFEFF')), writable: false);
            var serializer = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);
            KVDocument document = serializer.Deserialize(stream, KVSerializerOptions.DefaultOptions);

            Collect(document.Root, blockName: document.Name, relativeDirectory, parentDirectory, vmtLogicalPath, origin, found, depth: 0);
        }
        catch (KeyValueException ex)
        {
            // Разборщик строже структурной проверки: раз он не смог, движок тоже не сможет.
            problem = $"файл не разбирается ({ex.Message})";
            return false;
        }

        // Один и тот же файл часто указан несколько раз ($basetexture в Patch и в шейдере);
        // в списке зависимостей он нужен один раз.
        references = found
            .GroupBy(static r => r.LogicalPath, StringComparer.Ordinal)
            .Select(static group => group.First())
            .ToList();

        return true;
    }

    /// <summary>
    /// Проверяет структуру материала независимо от разборщика.
    /// </summary>
    /// <remarks>
    /// <para>
    /// В консоли Garry's Mod повреждённые материалы выглядят так:
    /// <c>KeyValues Error: RecursiveLoadFromBuffer: got EOF instead of keyname</c> или
    /// <c>got NULL key</c>. Снаружи файл при этом выглядит нормально, поэтому проверка
    /// идёт по самому содержимому.
    /// </para>
    /// <para>
    /// Нулевой байт означает испорченный файл, а несбалансированные скобки — обрезанный:
    /// именно так выглядят файлы, записанные не до конца.
    /// </para>
    /// </remarks>
    /// <returns>Описание проблемы или <see langword="null"/>, если структура в порядке.</returns>
    public static string? CheckIntegrity(string? vmtText)
    {
        if (vmtText is null)
        {
            return "содержимое не прочитано";
        }

        if (vmtText.Length == 0)
        {
            return "файл пустой";
        }

        if (vmtText.Contains('\0'))
        {
            return "файл содержит нулевые байты, движок не сможет его прочитать";
        }

        var depth = 0;
        var inString = false;
        var inBlockComment = false;
        var inLineComment = false;

        for (var i = 0; i < vmtText.Length; i++)
        {
            var current = vmtText[i];

            if (inLineComment)
            {
                if (current == '\n')
                {
                    inLineComment = false;
                }

                continue;
            }

            if (inBlockComment)
            {
                if (current == '*' && i + 1 < vmtText.Length && vmtText[i + 1] == '/')
                {
                    inBlockComment = false;
                    i++;
                }

                continue;
            }

            if (inString)
            {
                if (current == '\\')
                {
                    i++;
                }
                else if (current == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (current == '/' && i + 1 < vmtText.Length)
            {
                if (vmtText[i + 1] == '/')
                {
                    inLineComment = true;
                    i++;
                    continue;
                }

                if (vmtText[i + 1] == '*')
                {
                    inBlockComment = true;
                    i++;
                    continue;
                }
            }

            switch (current)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;

                    if (depth < 0)
                    {
                        return "лишняя закрывающая скобка";
                    }

                    break;
            }
        }

        if (inString)
        {
            return "незакрытая кавычка";
        }

        if (depth > 0)
        {
            return $"файл обрезан: не хватает закрывающих скобок ({depth})";
        }

        return null;
    }

    private static void Collect(
        KVObject node,
        string? blockName,
        string relativeDirectory,
        string parentDirectory,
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
                Collect(child, key, relativeDirectory, parentDirectory, vmtLogicalPath, origin, references, depth + 1);
                continue;
            }

            // В блоке Patch ключ include указывает на базовый материал.
            // Имя блока приходит извне: у файла-«патча» Patch — это имя корня, а не ключ.
            if (blockName is not null
                && blockName.Equals("Patch", StringComparison.OrdinalIgnoreCase)
                && key.Equals("include", StringComparison.OrdinalIgnoreCase))
            {
                var value = child.ToString(System.Globalization.CultureInfo.InvariantCulture);

                AddCandidates(
                    value, AssetType.Material, origin, $"{vmtLogicalPath}:Patch.include",
                    relativeDirectory, parentDirectory, references);

                continue;
            }

            if (!TextureKeys.Contains(key))
            {
                continue;
            }

            var textureValue = child.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(textureValue) || IgnoredValues.Contains(textureValue) || textureValue.StartsWith('$'))
            {
                continue;
            }

            AddCandidates(
                textureValue, AssetType.Texture, origin, $"{vmtLogicalPath}:{key}",
                relativeDirectory, parentDirectory, references);
        }
    }

    /// <summary>
    /// Добавляет возможные пути к файлу.
    /// </summary>
    /// <remarks>
    /// Движок ищет текстуру материала в нескольких местах: сначала относительно <c>materials/</c>,
    /// затем относительно папки самого материала, а для вложенных папок — относительно родительской.
    /// Поэтому кандидатов несколько, и только первый считается обязательным: остальные это
    /// запасные варианты, и их отсутствие не является потерей.
    /// </remarks>
    private static void AddCandidates(
        string value,
        AssetType type,
        AssetOrigin origin,
        string referencedBy,
        string relativeDirectory,
        string parentDirectory,
        List<AssetReference> references)
    {
        Add(value, type, origin, referencedBy, expandRelativeTo: null, isOptional: false);
        Add(value, type, origin, referencedBy, expandRelativeTo: relativeDirectory, isOptional: true);

        if (parentDirectory.Length > 0 && !parentDirectory.Equals(relativeDirectory, StringComparison.Ordinal))
        {
            Add(value, type, origin, referencedBy, expandRelativeTo: parentDirectory, isOptional: true);
        }

        void Add(string raw, AssetType assetType, AssetOrigin assetOrigin, string referrer, string? expandRelativeTo, bool isOptional)
        {
            var reference = AssetReference.Create(raw, assetType, assetOrigin, referrer, expandRelativeTo, isOptional);

            if (reference is not null)
            {
                references.Add(reference.Value);
            }
        }
    }

    /// <summary>Родительский каталог относительно <c>materials/</c>.</summary>
    private static string GetParentDirectory(string relativeDirectory)
    {
        var lastSlash = relativeDirectory.LastIndexOf('/');

        return lastSlash <= 0 ? string.Empty : relativeDirectory[..lastSlash];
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