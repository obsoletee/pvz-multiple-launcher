using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PvzMultipleLauncher;

public partial class App : Application
{
    private static readonly string ErrorLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PvzMultipleLauncher",
        "startup-error.log");

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteException("WPF dispatcher exception", e.Exception);

        MessageBox.Show(
            $"Приложение не смогло запуститься. Подробности записаны в файл:\n{ErrorLogPath}\n\n{e.Exception}",
            "Критическая ошибка запуска",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
        Shutdown(1);
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
            WriteException("AppDomain unhandled exception", exception);
        else
            WriteText($"[{DateTime.Now:O}] AppDomain unhandled exception: {e.ExceptionObject}");
    }

    internal static void WriteDiagnosticException(string title, Exception exception)
    {
        WriteText($"[{DateTime.Now:O}] {title}{Environment.NewLine}{exception}");
    }

    private static void WriteException(string title, Exception exception)
    {
        WriteDiagnosticException(title, exception);
    }

    private static void WriteText(string message)
    {
        try
        {
            string? directory = Path.GetDirectoryName(ErrorLogPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.AppendAllText(ErrorLogPath, message + Environment.NewLine + Environment.NewLine);
        }
        catch
        {
            // Diagnostics must not cause another startup failure.
        }
    }
}
