using System.Globalization;
using GModAssetPacker.Core.Models;
using ValveKeyValue;

namespace GModAssetPacker.Core.Scanners;

/// <summary>
/// Обходит дерево KeyValues и собирает ссылки на ассеты.
/// </summary>
/// <remarks>
/// Один и тот же обход нужен и для <c>.vmf</c> (файл целиком), и для <c>.bsp</c>
/// (lump ENTITIES — та же структура, но без имён у блоков). Поэтому логика живёт здесь,
/// а сканеры только готовят дерево.
/// </remarks>
public sealed class KeyValuesAssetWalker(
    AssetOrigin origin,
    IProgress<ScanProgress>? progress = null,
    CancellationToken cancellationToken = default)
{
    private const int MaxWarnings = 200;

    private readonly List<AssetReference> _references = [];
    private readonly List<string> _warnings = [];

    /// <summary>Найденные ссылки, включая повторы: склейкой занимается <see cref="AssetCollector"/>.</summary>
    public IReadOnlyList<AssetReference> References => _references;

    /// <summary>Некритичные замечания для отчёта.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Сколько сущностей разобрано.</summary>
    public int EntityCount { get; private set; }

    /// <summary>Сколько граней брашей обработано.</summary>
    public int BrushFaceCount { get; private set; }

    /// <summary>Встретился ли блок <c>world</c> — признак того, что это действительно карта.</summary>
    public bool WorldSeen { get; private set; }

    /// <summary>Запускает обход с корневого блока.</summary>
    public void Run(KVObject root) => Walk(root, className: null, context: "root");

    /// <summary>Добавляет замечание, если блока <c>world</c> не нашлось.</summary>
    public void EnsureWorldPresent(string fileName)
    {
        if (!WorldSeen)
        {
            Warn($"{fileName}: не найден блок world — файл может быть не картой или повреждён.");
        }
    }

    /// <summary>
    /// Рекурсивный обход. Узел с вложенными элементами — это блок (<c>world</c>, <c>entity</c>,
    /// <c>solid</c>, <c>side</c>, <c>hidden</c>, <c>dispinfo</c>…), узел без вложенных — пара «ключ — значение».
    /// </summary>
    private void Walk(KVObject parent, string? className, string context)
    {
        foreach (var (key, child) in parent.Children)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = key?.ToLowerInvariant() ?? string.Empty;

            if (child.Count == 0)
            {
                AddKey(className, name, ValueOf(child), context);
                continue;
            }

            switch (name)
            {
                case "entity":
                case "world":
                {
                    var isWorld = name == "world";
                    var entityClass = isWorld ? "worldspawn" : GetString(child, "classname") ?? "unknown";

                    WorldSeen |= isWorld;
                    EnterEntity(child, entityClass);
                    break;
                }

                default:
                {
                    // В lump ENTITIES у блоков нет имён, поэтому сущность опознаём по ключу classname.
                    if (name.Length == 0 && GetString(child, "classname") is { Length: > 0 } entityClass)
                    {
                        EnterEntity(child, entityClass);
                        break;
                    }

                    // solid, side, hidden, group, instance, dispinfo, editor, connections …
                    Walk(child, className, name);
                    break;
                }
            }
        }
    }

    /// <summary>Разбирает сущность: её собственные ключи и вложенные браши.</summary>
    private void EnterEntity(KVObject entity, string entityClass)
    {
        EntityCount++;

        // В BSP worldspawn — обычная сущность, без блока world, как в VMF.
        WorldSeen |= entityClass.Equals("worldspawn", StringComparison.OrdinalIgnoreCase);

        progress?.Report(new ScanProgress("Разбор сущностей", EntityCount, 0, entityClass));

        AddSkybox(entity, entityClass);
        Walk(entity, entityClass, $"entity:{entityClass}");
    }

    /// <summary>Проверяет один ключ по таблице правил и, если это путь к ассету, добавляет ссылку.</summary>
    private void AddKey(string? className, string key, string? value, string context)
    {
        if (key.Length == 0 || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var type = AssetReferenceRules.Resolve(className, key, value);
        if (type is null)
        {
            return;
        }

        var reference = AssetReference.Create(value, type.Value, origin, $"{context}:{key}");
        if (reference is null)
        {
            Warn($"Пустой путь к ассету в ключе {context}:{key}.");
            return;
        }

        _references.Add(reference.Value);

        if (context.Equals("side", StringComparison.OrdinalIgnoreCase))
        {
            BrushFaceCount++;
        }

        // ambient_generic умеет ссылаться не на файл, а на запись из scripts/game_sounds*.txt.
        if (type.Value == AssetType.Sound && Path.GetExtension(reference.Value.LogicalPath).Length == 0)
        {
            Warn($"Звук «{value}» задан именем soundscript, а не путём к файлу: нужен scripts/game_sounds*.txt.");
        }
    }

    /// <summary>Разворачивает <c>skyname</c> в шесть граней неба и сам материал неба.</summary>
    private void AddSkybox(KVObject entity, string className)
    {
        var sky = GetString(entity, "skyname");
        if (string.IsNullOrWhiteSpace(sky))
        {
            return;
        }

        foreach (var reference in AssetReference.FromSkyName(sky, origin, $"{className}:skyname"))
        {
            _references.Add(reference);
        }
    }

    private void Warn(string message)
    {
        if (_warnings.Count < MaxWarnings && !_warnings.Contains(message, StringComparer.Ordinal))
        {
            _warnings.Add(message);
        }
    }

    /// <summary>Значение узла как строка. <see langword="null"/> для null-значения.</summary>
    /// <remarks>
    /// Культура задаётся явно: без этого дробные значения вроде <c>0.5</c> превратились бы
    /// в «0,5» на русской локали и сломали бы разбор путей и параметров.
    /// </remarks>
    private static string? ValueOf(KVObject node)
    {
        if (node.IsNull)
        {
            return null;
        }

        var text = node.ToString(CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>Достаёт значение ключа внутри блока. Отсутствующий или пустой ключ даёт <see langword="null"/>.</summary>
    private static string? GetString(KVObject block, string key)
        => block.TryGetValue(key, out var value) && value is not null ? ValueOf(value) : null;
}
