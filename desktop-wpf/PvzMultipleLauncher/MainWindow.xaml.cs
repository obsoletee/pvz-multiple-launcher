using Microsoft.Win32;
using PvzMultipleLauncher.Models;
using PvzMultipleLauncher.Services;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PvzMultipleLauncher;

public partial class MainWindow : Window
{
    private readonly ConfigService _configService = new();
    private LauncherConfig _config = new();

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        AddLog("Приложение запущено.");
    }

    private void LoadSettings()
    {
        try
        {
            _config = _configService.LoadOrCreate();

            SandboxiePathTextBox.Text = _config.Sandboxie.Path;\n            SandboxRootTextBox.Text = _config.Sandboxie.Root;\n\n            GamePathTextBox.Text = _config.Game.Executable;
            GameInstancesTextBox.Text = _config.Game.Instances.ToString(CultureInfo.InvariantCulture);
            GameDelayTextBox.Text = _config.Game.LaunchDelay.ToString(CultureInfo.InvariantCulture);

            CheatsEnabledCheckBox.IsChecked = _config.Cheats.Enabled;
            CheatsPathTextBox.Text = _config.Cheats.Executable;
            CheatsDelayTextBox.Text = _config.Cheats.LaunchDelay.ToString(CultureInfo.InvariantCulture);

            ObsEnabledCheckBox.IsChecked = _config.Obs.Enabled;
            ObsPathTextBox.Text = _config.Obs.Executable;
            ObsPortTextBox.Text = _config.Obs.BasePort.ToString(CultureInfo.InvariantCulture);\n            ObsDelayTextBox.Text = _config.Obs.LaunchDelay.ToString(CultureInfo.InvariantCulture);
            ObsPasswordTextBox.Text = _config.Obs.Password;
            ObsBatchSizeTextBox.Text = _config.Obs.BatchSize.ToString(CultureInfo.InvariantCulture);
            RecordingPathTextBox.Text = _config.Obs.RecordingPath;

            AddLog($"Настройки загружены: {_configService.ConfigPath}");
            SetStatus("Готово", "Настройки загружены");
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка загрузки настроек: {exception.Message}");
            SetStatus("Ошибка настроек", "Проверьте config.json");
            MessageBox.Show(
                $"Не удалось загрузить настройки. Проверьте файл config.json.\n\n{exception.Message}",
                "Ошибка конфигурации",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadInteger(GameInstancesTextBox, "Количество экземпляров", out int gameInstances) ||
            !TryReadInteger(GameDelayTextBox, "Задержка запуска игры", out int gameDelay) ||
            !TryReadInteger(CheatsDelayTextBox, "Задержка запуска читов", out int cheatsDelay) ||
            !TryReadInteger(ObsPortTextBox, "Базовый порт OBS", out int obsPort) ||\n            !TryReadInteger(ObsDelayTextBox, "Задержка запуска OBS", out int obsDelay) ||
            !TryReadInteger(ObsBatchSizeTextBox, "Размер пакета OBS", out int obsBatchSize))
        {
            return;
        }

        var updatedConfig = new LauncherConfig
        {
            Sandboxie = new SandboxieSettings\n            {\n                Path = SandboxiePathTextBox.Text.Trim(),\n                Root = SandboxRootTextBox.Text.Trim()\n            },
            Game = new GameSettings
            {
                Executable = GamePathTextBox.Text.Trim(),
                Instances = gameInstances,
                LaunchDelay = gameDelay
            },
            Cheats = new CheatsSettings
            {
                Enabled = CheatsEnabledCheckBox.IsChecked == true,
                Executable = CheatsPathTextBox.Text.Trim(),
                LaunchDelay = cheatsDelay
            },
            Obs = new ObsSettings
            {
                Enabled = ObsEnabledCheckBox.IsChecked == true,
                Executable = ObsPathTextBox.Text.Trim(),
                LaunchDelay = obsDelay,
                BatchSize = obsBatchSize,
                BasePort = obsPort,
                Password = ObsPasswordTextBox.Text,
                RecordingPath = RecordingPathTextBox.Text.Trim(),
                Format = _config.Obs.Format,
                Width = _config.Obs.Width,
                Height = _config.Obs.Height,
                Fps = _config.Obs.Fps
            }
        };

        try
        {
            ConfigService.Validate(updatedConfig);
            _configService.Save(updatedConfig);
            _config = updatedConfig;

            AddLog("Настройки успешно сохранены.");
            SetStatus("Готово", "Настройки сохранены");
            MessageBox.Show(
                "Настройки успешно сохранены.",
                "Сохранение настроек",
                MessageBoxButton.OK,
                MessageBoxImage.Information
            );
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка сохранения настроек: {exception.Message}");
            SetStatus("Ошибка", "Не удалось сохранить настройки");
            MessageBox.Show(
                exception.Message,
                "Ошибка сохранения",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
        }
    }

    private bool TryReadInteger(TextBox textBox, string fieldName, out int value)
    {
        if (int.TryParse(textBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;

        MessageBox.Show(
            $"Поле «{fieldName}» должно содержать целое число.",
            "Проверьте настройки",
            MessageBoxButton.OK,
            MessageBoxImage.Warning
        );

        textBox.Focus();
        textBox.SelectAll();
        return false;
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

    private void BrowseExecutable(TextBox target, string defaultFileName = "")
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

    private void BrowseSandboxie_Click(object sender, RoutedEventArgs e)\n    {\n        BrowseFolder(SandboxiePathTextBox, "Выберите папку установки Sandboxie Plus");\n    }\n\n    private void BrowseSandboxRoot_Click(object sender, RoutedEventArgs e)\n    {\n        BrowseFolder(SandboxRootTextBox, "Выберите корневую папку песочниц");\n    }\n\n    private void BrowseFolder(TextBox target, string title)\n    {\n        var dialog = new OpenFolderDialog { Title = title };\n\n        if (dialog.ShowDialog() == true)\n        {\n            target.Text = dialog.FolderName;\n            AddLog($"Выбрана папка: {dialog.FolderName}");\n        }\n    }\n\n    private void BrowseRecording_Click(object sender, RoutedEventArgs e)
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
