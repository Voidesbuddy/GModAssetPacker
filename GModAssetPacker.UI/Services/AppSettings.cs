using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GModAssetPacker.Core.Models;

namespace GModAssetPacker.UI.Services;

/// <summary>
/// Что программа помнит между запусками.
/// </summary>
/// <remarks>
/// Хранятся пути и выбранные фильтры: при повторном открытии не нужно заново выбирать
/// папку игры и папку результата.
/// </remarks>
public sealed class AppSettings
{
    /// <summary>Последний исходник карты.</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>Папка Garry's Mod.</summary>
    public string GamePath { get; set; } = string.Empty;

    /// <summary>Папка результата.</summary>
    public string OutputPath { get; set; } = string.Empty;

    /// <summary>Папки, добавленные вручную.</summary>
    public List<string> ExtraFolders { get; set; } = [];

    /// <summary>Способ упаковки.</summary>
    public PackTarget Target { get; set; } = PackTarget.AddonFolder;

    /// <summary>Исключать стандартный контент игры.</summary>
    public bool ExcludeStockContent { get; set; } = true;

    /// <summary>Упаковывать материалы и текстуры.</summary>
    public bool IncludeMaterials { get; set; } = true;

    /// <summary>Упаковывать модели.</summary>
    public bool IncludeModels { get; set; } = true;

    /// <summary>Упаковывать звуки.</summary>
    public bool IncludeSounds { get; set; } = true;

    /// <summary>Искать файлы по имени, если точный путь не совпал.</summary>
    public bool SearchByName { get; set; } = true;

    /// <summary>Открывать папку результата после упаковки.</summary>
    public bool RevealOutputWhenDone { get; set; } = true;
}

/// <summary>
/// Чтение и запись настроек в файл <c>settings.json</c>.
/// </summary>
/// <remarks>
/// Файл лежит рядом с программой, а если папка защищена от записи — в
/// <c>%LOCALAPPDATA%\GModAssetPacker</c>. Ошибки чтения и записи не прерывают работу:
/// повреждённый файл настроек равносилен их отсутствию.
/// </remarks>
public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Путь к файлу настроек по умолчанию.</summary>
    public static string DefaultPath => Path.Combine(AppDataFolder.Resolve(string.Empty), "settings.json");

    /// <summary>Читает настройки. При любой ошибке возвращает значения по умолчанию.</summary>
    /// <param name="filePath">Путь к файлу; по умолчанию берётся <see cref="DefaultPath"/>.</param>
    /// <param name="problem">Описание проблемы, если файл не прочитан.</param>
    public static AppSettings Load(out string? problem, string? filePath = null)
    {
        problem = null;
        var path = filePath ?? DefaultPath;

        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var settings = JsonSerializer.Deserialize<AppSettings>(stream, Options);

            return settings ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = $"{path}: {ex.Message}";
            return new AppSettings();
        }
    }

    /// <summary>Записывает настройки.</summary>
    /// <param name="settings">Что сохранить.</param>
    /// <param name="filePath">Путь к файлу; по умолчанию берётся <see cref="DefaultPath"/>.</param>
    /// <param name="problem">Описание проблемы, если записать не удалось.</param>
    /// <returns>Настройки сохранены.</returns>
    public static bool Save(AppSettings settings, out string? problem, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        problem = null;
        var path = filePath ?? DefaultPath;

        try
        {
            var directory = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Пишем через временный файл: если запись прервётся, старые настройки останутся целыми.
            var temporary = path + ".tmp";

            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, Options);
            }

            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            problem = $"{path}: {ex.Message}";
            return false;
        }
    }
}
