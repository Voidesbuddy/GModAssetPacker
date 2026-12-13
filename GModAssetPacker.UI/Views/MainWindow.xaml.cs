using System.Windows;

namespace GModAssetPacker.UI.Views;

/// <summary>
/// Главное окно приложения. Логики здесь нет: DataContext (MainViewModel) задаётся в App.OnStartup,
/// чтобы окно открывалось в Blend без обращения к коду и без ошибок дизайнера.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();
}
