using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GModAssetPacker.Core.Models;

/// <summary>
/// Минимальная реализация <see cref="INotifyPropertyChanged"/> для моделей ядра.
/// </summary>
/// <remarks>
/// Ядро намеренно не ссылается ни на WPF, ни на MVVM-библиотеки: интерфейс лежит в BCL
/// (<c>System.ObjectModel</c>), поэтому модель остаётся пригодной для юнит-тестов и для
/// консольного/CLI-хостинга, но при этом её можно биндить в UI напрямую.
/// </remarks>
public abstract class ObservableModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
        {
            return false;
        }

        storage = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
