using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace GModAssetPacker.UI.Services;

/// <inheritdoc cref="IFileDialogService" />
public sealed class FileDialogService : IFileDialogService
{
    /// <inheritdoc />
    public string? PickFile(string title, string filter, string? initialPath = null)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false,
        };

        ApplyInitialLocation(dialog, initialPath);

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc />
    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false,
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    /// <inheritdoc />
    public void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        // Для папки просто открываем её; для файла — открываем с выделением.
        var target = Directory.Exists(path) || !File.Exists(path)
            ? $"\"{path}\""
            : $"/select,\"{path}\"";

        Process.Start(new ProcessStartInfo("explorer.exe", target)
        {
            UseShellExecute = true,
        });
    }

    /// <inheritdoc />
    public void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(url)
        {
            UseShellExecute = true,
        });
    }

    /// <inheritdoc />
    public bool Confirm(string title, string message)
        => MessageBox.Show(
            message,
            title,
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel) == MessageBoxResult.OK;

    /// <summary>Открывает диалог в папке ранее выбранного файла, если она ещё существует.</summary>
    private static void ApplyInitialLocation(FileDialog dialog, string? initialPath)
    {
        if (string.IsNullOrWhiteSpace(initialPath))
        {
            return;
        }

        var directory = Directory.Exists(initialPath)
            ? initialPath
            : Path.GetDirectoryName(initialPath);

        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
        {
            dialog.InitialDirectory = directory;
        }
    }
}