using System.IO;
using System.Text;

namespace GModAssetPacker.UI.Services;

/// <summary>
/// Подробный журнал работы приложения в текстовый файл рядом с программой.
/// </summary>
/// <remarks>
/// <para>
/// Файл пишется построчно и сразу сбрасывается на диск: если программа упадёт, последние
/// строки всё равно останутся и покажут, на чём всё оборвалось.
/// </para>
/// <para>
/// Если папка программы защищена от записи, журнал уходит в <c>%LOCALAPPDATA%</c>.
/// Итоговый путь всегда можно узнать через <see cref="FilePath"/>.
/// </para>
/// </remarks>
public static class AppLog
{
    private static readonly Lock Gate = new();
    private static readonly StringBuilder Pending = new();

    private static StreamWriter? _writer;
    private static string? _path;

    /// <summary>Путь к текущему файлу журнала. <see langword="null"/>, если журнал ещё не открыт.</summary>
    public static string? FilePath
    {
        get
        {
            lock (Gate)
            {
                return _path;
            }
        }
    }

    /// <summary>Папка, в которую пишутся журналы.</summary>
    public static string LogDirectory { get; private set; } = string.Empty;

    /// <summary>Открывает новый файл журнала.</summary>
    /// <param name="directory">Папка для журналов; по умолчанию рядом с программой.</param>
    public static void Initialize(string? directory = null)
    {
        lock (Gate)
        {
            if (_writer is not null)
            {
                return;
            }

            LogDirectory = ResolveDirectory(directory);

            try
            {
                Directory.CreateDirectory(LogDirectory);

                _path = Path.Combine(
                    LogDirectory,
                    $"GModAssetPacker-{DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture)}.txt");

                _writer = new StreamWriter(
                    new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true))
                {
                    AutoFlush = true,
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Журнал не должен мешать работе: если писать некуда, просто молчим.
                _writer = null;
                _path = null;
            }
        }
    }

    /// <summary>Записывает заголовок раздела, чтобы файл было легко читать глазами.</summary>
    public static void Section(string title)
    {
        Write(string.Empty);
        Write($"=== {title} ===");
    }

    /// <summary>Обычное событие.</summary>
    public static void Info(string message) => Write($"[{Stamp()}] ИНФО  {message}");

    /// <summary>Подробность: пошаговые данные, которые нужны при разборе проблем.</summary>
    public static void Detail(string message) => Write($"[{Stamp()}] ШАГ  {message}");

    /// <summary>Предупреждение: работа продолжается, но на что-то стоит посмотреть.</summary>
    public static void Warn(string message) => Write($"[{Stamp()}] ВНИМ  {message}");

    /// <summary>Ошибка.</summary>
    public static void Error(string message) => Write($"[{Stamp()}] ОШИБ  {message}");

    /// <summary>Ошибка с подробностями исключения.</summary>
    public static void Error(string message, Exception exception)
    {
        Write($"[{Stamp()}] ОШИБ  {message}: {exception.GetType().Name}: {exception.Message}");
        Write($"[{Stamp()}]       {exception.StackTrace}");
    }

    /// <summary>Сбрасывает накопленное и закрывает файл.</summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            try
            {
                Write($"[{Stamp()}] ИНФО  Работа приложения завершена.");
                _writer?.Flush();
                _writer?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Закрытие журнала не должно мешать выходу.
            }
            finally
            {
                _writer = null;
            }
        }
    }

    private static void Write(string line)
    {
        lock (Gate)
        {
            if (_writer is null)
            {
                // Журнал ещё не открыт: строки не теряем, они уйдут при инициализации.
                if (Pending.Length < 64 * 1024)
                {
                    Pending.AppendLine(line);
                }

                return;
            }

            if (Pending.Length > 0)
            {
                _writer.Write(Pending.ToString());
                Pending.Clear();
            }

            try
            {
                _writer.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Диск может закончиться или файл закрыться — журнал не повод падать.
            }
        }
    }

    private static string Stamp()
        => DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Выбирает папку для журнала: сначала рядом с программой, затем в профиле пользователя.</summary>
    private static string ResolveDirectory(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested;
        }

        var appDirectory = Path.GetDirectoryName(Environment.ProcessPath);

        if (string.IsNullOrEmpty(appDirectory))
        {
            appDirectory = AppContext.BaseDirectory;
        }

        if (IsWritable(appDirectory))
        {
            return Path.Combine(appDirectory, "logs");
        }

        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GModAssetPacker",
            "logs");

        return fallback;
    }

    private static bool IsWritable(string directory)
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
