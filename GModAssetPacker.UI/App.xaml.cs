using System.Windows;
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

        var viewModel = new MainViewModel(
            new FileDialogService(),
            new GitHubUpdateChecker(GetCurrentVersion()),
            new UpdateInstaller());

        var window = new MainWindow
        {
            DataContext = viewModel,
        };

        // Установщик обновления подменяет .exe, поэтому приложение должно закрыться и уступить ему файл.
        viewModel.RestartForUpdateRequested += (_, _) => Shutdown();

        // Ресурсы (HTTP-клиент, резолвер, отмена фоновых задач) освобождаем вместе с окном.
        window.Closed += (_, _) => viewModel.Dispose();

        MainWindow = window;
        window.Show();

        ScheduleUpdateCheck(viewModel);
    }

    /// <summary>Версия приложения из метаданных сборки.</summary>
    private static Version GetCurrentVersion()
        => typeof(App).Assembly.GetName().Version ?? new Version(0, 1, 0);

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
