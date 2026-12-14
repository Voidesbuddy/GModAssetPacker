using System.IO;

namespace GModAssetPacker.UI.Services;

/// <summary>
/// Выбирает папку для файлов программы: рядом с приложением, если туда можно писать,
/// иначе в профиле пользователя.
/// </summary>
/// <remarks>
/// Программа может лежать в защищённой папке вроде <c>Program Files</c>, где запись запрещена.
/// Тогда журнал и настройки уходят в <c>%LOCALAPPDATA%</c>, а работа продолжается как обычно.
/// </remarks>
internal static class AppDataFolder
{
    /// <summary>
    /// Возвращает путь к подпапке. Пустая строка означает саму папку программы.
    /// </summary>
    public static string Resolve(string subfolder)
    {
        var appDirectory = Path.GetDirectoryName(Environment.ProcessPath);

        if (string.IsNullOrEmpty(appDirectory))
        {
            appDirectory = AppContext.BaseDirectory;
        }

        if (IsWritable(appDirectory))
        {
            return string.IsNullOrEmpty(subfolder)
                ? appDirectory
                : Path.Combine(appDirectory, subfolder);
        }

        return string.IsNullOrEmpty(subfolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GModAssetPacker")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GModAssetPacker",
                subfolder);
    }

    /// <summary>Проверяет запись не делом: создаёт и удаляет пробный файл.</summary>
    public static bool IsWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);

            var probe = Path.Combine(directory, $".write-{Guid.NewGuid():N}");

            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
            }

            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
