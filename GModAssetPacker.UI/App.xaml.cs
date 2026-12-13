using System.Windows;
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
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var shell = new FileDialogService();
        var window = new MainWindow
        {
            DataContext = new MainViewModel(shell),
        };

        this.MainWindow = window;
        window.Show();
    }
}
