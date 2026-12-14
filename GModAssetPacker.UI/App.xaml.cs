using System.Windows;
using System.Windows.Threading;
using GModAssetPacker.Core.Updates;
using GModAssetPacker.UI.Services;
using GModAssetPacker.UI.ViewModels;
using GModAssetPacker.UI.Views;

namespace GModAssetPacker.UI;

/// <summary>
/// Точка входа приложения. Здесь же — единственное место, где собирается граф зависимостей
/// (пока вручную; при росте проекта сюда встанет Microsoft.Extensions.DependencyInjection).
/// </summary>
public partial class App : Application
{
    /// <summary>Через сколько после запуска проверить обновления.</summary>
    private static readonly TimeSpan UpdateCheckDelay = TimeSpan.FromSeconds(5);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppLog.Initialize();
        LogStartup(e.Args);

        // Падение в обработчике события или в задаче иначе останется незамеченным,
        // а в журнале должно быть видно, что именно сломалось.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var viewModel = new MainViewModel(
            new FileDialogService(),
            new GitHubUpdateChecker(GetCurrentVersion()),
            new UpdateInstaller());

        var window = new MainWindow
        {
            DataContext = viewModel,
        };

        // Установщик обновления подменяет .exe, поэтому приложение должно закрыться и уступить ему файл.
        viewModel.RestartForUpdateRequested += (_, _) =>
        {
            AppLog.Info("Закрытие для установки обновления.");
            Shutdown();
        };

        // Ресурсы (HTTP-клиент, резолвер, отмена фоновых задач) освобождаем вместе с окном.
        window.Closed += (_, _) =>
        {
            viewModel.Dispose();
            AppLog.Shutdown();
        };

        MainWindow = window;
        window.Show();

        ScheduleUpdateCheck(viewModel);
    }

    /// <summary>Записывает в журнал сведения о запуске: версию, систему, папку программы.</summary>
    private static void LogStartup(string[] args)
    {
        AppLog.Section("Запуск");
        AppLog.Info($"Версия: {GetCurrentVersion()}");
        AppLog.Info($"Файл программы: {Environment.ProcessPath ?? "неизвестно"}");
        AppLog.Info($"Система: {Environment.OSVersion}, 64-бит: {Environment.Is64BitProcess}");
        AppLog.Info($"Версия .NET: {Environment.Version}");
        AppLog.Info($"Рабочая папка: {Environment.CurrentDirectory}");
        AppLog.Info($"Папка журналов: {AppLog.LogDirectory}");
        AppLog.Info($"Файл журнала: {AppLog.FilePath}");

        if (args.Length > 0)
        {
            AppLog.Info($"Аргументы запуска: {string.Join(' ', args)}");
        }
    }

    /// <summary>Версия приложения из метаданных сборки.</summary>
    private static Version GetCurrentVersion()
        => typeof(App).Assembly.GetName().Version ?? new Version(0, 1, 0);

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Необработанная ошибка в потоке интерфейса", e.Exception);

        MessageBox.Show(
            $"Произошла ошибка: {e.Exception.Message}\n\nПодробности записаны в журнал:\n{AppLog.FilePath}",
            "GMod Asset Packer",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        // Приложение продолжает работать: одна ошибка не повод закрывать окно.
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            AppLog.Error("Необработанная ошибка вне потока интерфейса", exception);
        }
        else
        {
            AppLog.Error($"Необработанная ошибка: {e.ExceptionObject}");
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.Error("Ошибка в фоновой задаче", e.Exception);
        e.SetObserved();
    }

    /// <summary>
    /// Проверяет обновления через <see cref="UpdateCheckDelay"/> после запуска.
    /// </summary>
    /// <remarks>
    /// Задержка нужна, чтобы проверка не конкурировала за сеть и диск с построением окна
    /// и первым обращением к ресурсам: запуск должен быть мгновенным, а сеть — потом.
    /// </remarks>
    private static void ScheduleUpdateCheck(MainViewModel viewModel)
    {
        _ = Task.Run(
            async () =>
            {
                AppLog.Info($"Проверка обновлений будет выполнена через {UpdateCheckDelay.TotalSeconds:0} с после запуска.");
                await Task.Delay(UpdateCheckDelay).ConfigureAwait(false);

                var dispatcher = Current?.Dispatcher;

                if (dispatcher is null)
                {
                    return;
                }

                await dispatcher.InvokeAsync(() => viewModel.CheckForUpdatesCommand.Execute(null));
            });
    }
}
