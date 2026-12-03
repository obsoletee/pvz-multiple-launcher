
using Microsoft.Win32;
using System;
using System.Windows;

namespace PvzMultipleLauncher;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddLog("Приложение запущено.");
    }

    private void AddLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogTextBox.AppendText(line + Environment.NewLine);
        LogTextBox.ScrollToEnd();

        LastEventText.Text = message;
    }

    private void SetStatus(string status, string stage)
    {
        StatusText.Text = status;
        StageText.Text = stage;
        ProgressStageText.Text = stage;
    }

    private void StartProcess_Click(object sender, RoutedEventArgs e)
    {
        AddLog("Запрошен запуск основного процесса.");
        SetStatus("Запуск", "Подготовка к запуску");
    }

    private void StopRecording_Click(object sender, RoutedEventArgs e)
    {
        AddLog("Запрошена остановка записей OBS.");
        SetStatus("Остановка записей", "Ожидание выполнения");
    }

    private void StartRecording_Click(object sender, RoutedEventArgs e)
    {
        AddLog("Запрошен запуск записей OBS.");
        SetStatus("Запись", "Ожидание выполнения");
    }

    private void Shutdown_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Вы действительно хотите завершить работу и очистить содержимое песочниц?",
            "Подтверждение завершения",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning
        );

        if (result != MessageBoxResult.Yes)
            return;

        AddLog("Запрошено завершение работы.");
        SetStatus("Завершение", "Ожидание выполнения");
    }

    private void BrowseGame_Click(object sender, RoutedEventArgs e)
    {
        BrowseExecutable(GamePathTextBox, "PlantsVsZombies.exe");
    }

    private void BrowseCheats_Click(object sender, RoutedEventArgs e)
    {
        BrowseExecutable(CheatsPathTextBox);
    }

    private void BrowseObs_Click(object sender, RoutedEventArgs e)
    {
        BrowseExecutable(ObsPathTextBox, "obs64.exe");
    }

    private void BrowseExecutable(
        System.Windows.Controls.TextBox target,
        string defaultFileName = "")
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите исполняемый файл",
            Filter = "Исполняемые файлы (*.exe)|*.exe|Все файлы (*.*)|*.*",
            FileName = defaultFileName
        };

        if (dialog.ShowDialog() == true)
        {
            target.Text = dialog.FileName;
            AddLog($"Выбран файл: {dialog.FileName}");
        }
    }

    private void BrowseRecording_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для сохранения записей"
        };

        if (dialog.ShowDialog() == true)
        {
            RecordingPathTextBox.Text = dialog.FolderName;
            AddLog($"Выбрана папка записей: {dialog.FolderName}");
        }
    }
}
