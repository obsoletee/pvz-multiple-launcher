using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PvzMultipleLauncher;

public partial class App : Application
{
    internal static string ErrorLogPath { get; } = Path.Combine(
        AppContext.BaseDirectory,
        "Logs",
        "runtime-errors.log");

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteDiagnosticException("WPF dispatcher exception", e.Exception);
        if (Current?.MainWindow is MainWindow window)
            window.ReportRuntimeException("Необработанная ошибка интерфейса", e.Exception);
        else
            MessageBox.Show(
                $"Произошла ошибка. Подробности записаны в файл:\\n{ErrorLogPath}\\n\\n{e.Exception.Message}",
                "Ошибка приложения",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

        // Показываем ошибку пользователю и сохраняем приложение запущенным.
        e.Handled = true;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
            WriteDiagnosticException("Fatal AppDomain exception", exception);
        else
            WriteDiagnosticText($"[{DateTime.Now:O}] Fatal AppDomain exception: {e.ExceptionObject}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteDiagnosticException("Unobserved task exception", e.Exception);
        e.SetObserved();
        if (Current?.MainWindow is MainWindow window)
            Current.Dispatcher.BeginInvoke(new Action(() =>
                window.ReportRuntimeException("Ошибка фоновой задачи", e.Exception)));
    }

    internal static void WriteDiagnosticException(string title, Exception exception)
    {
        WriteDiagnosticText($"[{DateTime.Now:O}] {title}{Environment.NewLine}{exception}");
    }

    private static void WriteDiagnosticText(string message)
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
            // Logging must never cause another application failure.
        }
    }
}
