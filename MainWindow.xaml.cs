using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;
using PvzMultipleLauncher.Models;
using PvzMultipleLauncher.Services;
using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PvzMultipleLauncher;

public partial class MainWindow : Window
{
    private readonly ConfigService _configService = new();
    private readonly DispatcherTimer _saveTimer;
    private LauncherConfig _config = new();
    private bool _isLoadingSettings = true;
    private bool _isOperationRunning;
    private string _lastLogMessage = "Ожидание действий.";

    public MainWindow()
    {
        InitializeComponent();
        ConfigureProgressVisuals();

        _saveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _saveTimer.Tick += SaveTimer_Tick;

        LoadSettings();
        AddLog("Приложение запущено.");
    }

    private void LoadSettings()
    {
        _isLoadingSettings = true;

        try
        {
            _config = _configService.LoadOrCreate();

            SandboxiePathTextBox.Text = _config.Sandboxie.Path;
            SandboxRootTextBox.Text = _config.Sandboxie.Root;

            GamePathTextBox.Text = _config.Game.Executable;
            GameInstancesTextBox.Text = _config.Game.Instances.ToString(CultureInfo.InvariantCulture);
            LaunchDelayTextBox.Text = _config.LaunchDelay.ToString("0.###", CultureInfo.InvariantCulture);

            CheatsEnabledToggle.IsChecked = _config.Cheats.Enabled;
            SetSettingsPanelVisibility(CheatsSettingsPanel, _config.Cheats.Enabled, animate: false);
            CheatsPathTextBox.Text = _config.Cheats.Executable;

            ObsEnabledToggle.IsChecked = _config.Obs.Enabled;
            SetSettingsPanelVisibility(ObsSettingsPanel, _config.Obs.Enabled, animate: false);
            ObsPathTextBox.Text = _config.Obs.Executable;
            ObsPortTextBox.Text = _config.Obs.BasePort.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(_config.Obs.Password))
            {
                _config.Obs.Password = RandomNumberGenerator.GetInt32(0, 100_000_000)
                    .ToString("D8", CultureInfo.InvariantCulture);
                _configService.Save(_config);
                AddLog("Для OBS автоматически сгенерирован пароль WebSocket.");
            }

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
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void SettingsTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ScheduleSettingsSave();
    }

    private void SettingsToggle_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle)
            AnimateSettingsToggle(toggle, animate: false);
    }

    private static void AnimateSettingsToggle(ToggleButton toggle, bool animate)
    {
        toggle.ApplyTemplate();
        if (toggle.Template.FindName("SwitchTrack", toggle) is not Border track ||
            toggle.Template.FindName("SwitchThumb", toggle) is not System.Windows.Shapes.Ellipse thumb)
            return;

        bool isOn = toggle.IsChecked == true;
        var trackBrush = new System.Windows.Media.SolidColorBrush(
            animate
                ? (isOn ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White)
                : (isOn ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black));
        var thumbBrush = new System.Windows.Media.SolidColorBrush(
            animate
                ? (isOn ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black)
                : (isOn ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White));

        track.Background = trackBrush;
        track.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Black);
        thumb.Fill = thumbBrush;

        if (thumb.RenderTransform is not System.Windows.Media.TranslateTransform transform)
        {
            transform = new System.Windows.Media.TranslateTransform();
            thumb.RenderTransform = transform;
        }

        double targetX = isOn ? 20 : 0;
        if (!animate)
        {
            transform.X = targetX;
            return;
        }

        transform.BeginAnimation(
            System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

        trackBrush.BeginAnimation(
            System.Windows.Media.SolidColorBrush.ColorProperty,
            new ColorAnimation(isOn ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black,
                TimeSpan.FromMilliseconds(180)));
        thumbBrush.BeginAnimation(
            System.Windows.Media.SolidColorBrush.ColorProperty,
            new ColorAnimation(isOn ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White,
                TimeSpan.FromMilliseconds(180)));
    }

    private void LogParticleCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Canvas canvas)
            return;

        var durations = new[] { 18.0, 21.0, 24.0 };
        var distances = new[] { (x: 16.0, y: 9.0), (x: -12.0, y: -7.0), (x: 10.0, y: 12.0) };

        for (int i = 0; i < canvas.Children.Count; i++)
        {
            if (canvas.Children[i] is not System.Windows.Shapes.Ellipse particle)
                continue;

            var drift = new System.Windows.Media.TranslateTransform();
            particle.RenderTransform = drift;
            var distance = distances[i % distances.Length];
            var duration = durations[i % durations.Length];
            drift.BeginAnimation(
                System.Windows.Media.TranslateTransform.XProperty,
                new DoubleAnimation(-distance.x, distance.x, TimeSpan.FromSeconds(duration))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
            drift.BeginAnimation(
                System.Windows.Media.TranslateTransform.YProperty,
                new DoubleAnimation(-distance.y, distance.y, TimeSpan.FromSeconds(duration * 0.8))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
        }
    }

    private void CheatsEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        // Checked/Unchecked may fire before the following panel is created by InitializeComponent.
        if (CheatsSettingsPanel is null)
            return;

        AnimateSettingsToggle(CheatsEnabledToggle, animate: !_isLoadingSettings);
        SetSettingsPanelVisibility(CheatsSettingsPanel, CheatsEnabledToggle.IsChecked == true, animate: !_isLoadingSettings);
        ScheduleSettingsSave();
    }

    private void ObsEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        // Checked/Unchecked may fire before the following panel is created by InitializeComponent.
        if (ObsSettingsPanel is null)
            return;

        AnimateSettingsToggle(ObsEnabledToggle, animate: !_isLoadingSettings);
        SetSettingsPanelVisibility(ObsSettingsPanel, ObsEnabledToggle.IsChecked == true, animate: !_isLoadingSettings);
        ScheduleSettingsSave();
    }

    private static void SetSettingsPanelVisibility(Border panel, bool isVisible, bool animate)
    {
        panel.BeginAnimation(UIElement.OpacityProperty, null);

        if (!animate)
        {
            panel.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
            panel.Opacity = isVisible ? 1 : 0;
            return;
        }

        if (isVisible)
        {
            panel.Visibility = Visibility.Visible;
            panel.Opacity = 0;
            panel.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
        else
        {
            var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120))
            {
                FillBehavior = FillBehavior.Stop
            };
            fadeOut.Completed += (_, _) =>
            {
                panel.Visibility = Visibility.Collapsed;
                panel.Opacity = 0;
            };
            panel.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }
    }

    private void ScheduleSettingsSave()
    {
        if (_isLoadingSettings)
            return;

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveTimer_Tick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        SaveSettingsFromUi();
    }

    private bool SaveSettingsFromUi()
    {
        if (!int.TryParse(GameInstancesTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int gameInstances) ||
            !double.TryParse(LaunchDelayTextBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double launchDelay) ||
            !int.TryParse(ObsPortTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int obsPort) ||
            !int.TryParse(ObsBatchSizeTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int obsBatchSize))
        {
            AddLog("Проверьте числовые поля: экземпляры — целое число 1–20, задержка — 0–60 секунд.");
            SetStatus("Ожидание ввода", _lastLogMessage);
            return false;
        }

        if (gameInstances is < 1 or > 20)
        {
            AddLog("Количество экземпляров должно быть от 1 до 20.");
            SetStatus("Ошибка настроек", "Количество экземпляров должно быть от 1 до 20.");
            return false;
        }

        if (!double.IsFinite(launchDelay) || launchDelay is < 0 or > 60)
        {
            AddLog("Задержка между запусками должна быть от 0 до 60 секунд.");
            SetStatus("Ошибка настроек", "Задержка должна быть от 0 до 60 секунд.");
            return false;
        }

        var updatedConfig = new LauncherConfig
        {
            LaunchDelay = launchDelay,
            Sandboxie = new SandboxieSettings
            {
                Path = SandboxiePathTextBox.Text.Trim(),
                Root = SandboxRootTextBox.Text.Trim()
            },
            Game = new GameSettings
            {
                Executable = GamePathTextBox.Text.Trim(),
                Instances = gameInstances,
                LaunchDelay = launchDelay
            },
            Cheats = new CheatsSettings
            {
                Enabled = CheatsEnabledToggle.IsChecked == true,
                Executable = CheatsPathTextBox.Text.Trim(),
                LaunchDelay = launchDelay
            },
            Obs = new ObsSettings
            {
                Enabled = ObsEnabledToggle.IsChecked == true,
                Executable = ObsPathTextBox.Text.Trim(),
                LaunchDelay = launchDelay,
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
            SetStatus("Готово", "Настройки автоматически сохранены");
            return true;
        }
        catch (Exception exception)
        {
            AddLog($"Не удалось автоматически сохранить настройки: {exception.Message}");
            SetStatus("Ошибка сохранения", _lastLogMessage);
            return false;
        }
    }

    private void AddLog(string message)
    {
        _lastLogMessage = message;
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogTextBox.AppendText(line + Environment.NewLine);
        LogTextBox.CaretIndex = 0;
        LogTextBox.ScrollToHome();
        ProgressStageText.Text = message;
    }

    private void SetStatus(string status, string stage)
    {
        ProgressStageText.Text = string.IsNullOrWhiteSpace(_lastLogMessage) ? stage : _lastLogMessage;
    }

    private void SetProgress(double value)
    {
        value = Math.Clamp(value, OperationProgress.Minimum, OperationProgress.Maximum);
        double current = OperationProgress.Value;
        OperationProgress.BeginAnimation(
            System.Windows.Controls.Primitives.RangeBase.ValueProperty,
            new DoubleAnimation(current, value, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        OperationProgress.Value = value;
    }

    private void OperationProgress_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ProgressText is not null)
            ProgressText.Text = $"{e.NewValue:0}%";
    }

    private void ConfigureProgressVisuals()
    {
        var brush = new System.Windows.Media.LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            MappingMode = System.Windows.Media.BrushMappingMode.RelativeToBoundingBox,
            GradientStops = new System.Windows.Media.GradientStopCollection
            {
                new(System.Windows.Media.Colors.Black, 0.0),
                new(System.Windows.Media.Colors.White, 0.32),
                new(System.Windows.Media.Colors.Black, 0.68),
                new(System.Windows.Media.Colors.White, 1.0)
            },
            RelativeTransform = new System.Windows.Media.TranslateTransform(-1, 0)
        };
        OperationProgress.Foreground = brush;
        if (brush.RelativeTransform is System.Windows.Media.TranslateTransform transform)
        {
            transform.BeginAnimation(
                System.Windows.Media.TranslateTransform.XProperty,
                new DoubleAnimation(-1, 1, TimeSpan.FromSeconds(2.2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
        }
    }

    private void SetOperationRunning(bool running)
    {
        _isOperationRunning = running;
        StartProcessButton.IsEnabled = !running;
        StopRecordingButton.IsEnabled = !running;
        StartRecordingButton.IsEnabled = !running;
        ShutdownButton.IsEnabled = !running;
    }

    private static bool ContainsOnlyDigits(string value) =>
        value.All(char.IsDigit);

    private void IntegerTextBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        e.Handled = !ContainsOnlyDigits(e.Text);
    }

    private void IntegerTextBox_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(typeof(string)) ||
            !ContainsOnlyDigits(e.DataObject.GetData(typeof(string)) as string ?? ""))
            e.CancelCommand();
    }

    private void DelayTextBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(ch => !char.IsDigit(ch) && ch != '.' && ch != ',');
    }

    private void DelayTextBox_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        string value = e.DataObject.GetDataPresent(typeof(string))
            ? e.DataObject.GetData(typeof(string)) as string ?? ""
            : "";
        if (value.Any(ch => !char.IsDigit(ch) && ch != '.' && ch != ','))
            e.CancelCommand();
    }

    private void GameInstancesTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(GameInstancesTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            value = 1;
        GameInstancesTextBox.Text = Math.Clamp(value, 1, 20).ToString(CultureInfo.InvariantCulture);
        ScheduleSettingsSave();
    }

    private void DelayTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(LaunchDelayTextBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value))
            value = 0;
        LaunchDelayTextBox.Text = Math.Clamp(value, 0, 60).ToString("0.###", CultureInfo.InvariantCulture);
        ScheduleSettingsSave();
    }

    private async void StartProcess_Click(object sender, RoutedEventArgs e)
    {
        if (_isOperationRunning)
            return;

        if (_saveTimer.IsEnabled)
            _saveTimer.Stop();

        if (!SaveSettingsFromUi())
        {
            AddLog("Подготовка песочниц отменена: сначала исправьте настройки.");
            return;
        }

        if (_config.Obs.Enabled &&
            (string.IsNullOrWhiteSpace(_config.Obs.Executable) || !File.Exists(_config.Obs.Executable)))
        {
            const string message = "OBS включён, но путь к OBS Studio не указан или файл не найден. Проверьте путь в настройках.";
            AddLog(message);
            MessageBox.Show(message, "Не указан путь к OBS Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetOperationRunning(true);
        AddLog("Запрошена подготовка песочниц Sandboxie.");
        SetStatus("Подготовка", "Проверка установки Sandboxie Plus");
        SetProgress(0);

        try
        {
            var sandboxieService = new SandboxieService(_config.Sandboxie);
            AddLog("Проверка установки Sandboxie Plus...");
            await sandboxieService.CheckInstallationAsync();
            AddLog("Установка Sandboxie найдена. Получение списка песочниц...");
            SetProgress(25);

            var existingBoxes = await sandboxieService.QueryBoxesAsync();
            AddLog(existingBoxes.Count == 0
                ? "Существующие песочницы не обнаружены."
                : $"Найдено песочниц: {existingBoxes.Count}. " + string.Join(", ", existingBoxes));

            SetStatus("Подготовка", $"Создание/проверка {_config.Game.Instances} песочниц");
            var sandboxes = await sandboxieService.EnsureSandboxesAsync(_config.Game.Instances);

            SetProgress(30);
            AddLog($"Подготовка завершена. Готовы песочницы: {string.Join(", ", sandboxes)}");

            var gameService = new GameService(_config.Game, _config.Sandboxie);
            AddLog($"Проверка файла игры: {_config.Game.Executable}");
            await gameService.ValidateGameAsync();

            SetStatus("Запуск игры", $"Запуск экземпляров: {sandboxes.Count}");
            AddLog("Начинаем последовательный запуск Plants vs. Zombies...");

            var results = await gameService.LaunchAllInstancesAsync(
                sandboxes,
                result =>
                {
                    AddLog(result.Success
                        ? $"[{result.Index}/{sandboxes.Count}] {result.BoxName}: команда запуска отправлена."
                        : $"[{result.Index}/{sandboxes.Count}] {result.BoxName}: ошибка запуска — {result.Error}");

                    SetProgress(30 + (30.0 * result.Index / sandboxes.Count));
                }
            );

            int successful = results.Count(result => result.Success);
            int failed = results.Count - successful;

            AddLog($"Запуск игры завершён. Успешно: {successful}; с ошибками: {failed}.");

            if (_config.Cheats.Enabled)
            {
                var cheatService = new CheatService(_config.Cheats, _config.Sandboxie);

                AddLog($"Проверка файла чита: {_config.Cheats.Executable}");
                await cheatService.ValidateCheatAsync();

                SetProgress(60);
                SetStatus("Запуск читов", $"Запуск читов: {sandboxes.Count}");
                AddLog("Начинаем последовательный запуск читов...");

                var cheatResults = await cheatService.LaunchAllInstancesAsync(
                    sandboxes,
                    result =>
                    {
                        AddLog(result.Success
                            ? $"[Читы {result.Index}/{sandboxes.Count}] {result.BoxName}: команда запуска отправлена."
                            : $"[Читы {result.Index}/{sandboxes.Count}] {result.BoxName}: ошибка запуска — {result.Error}");

                        SetProgress(60 + (20.0 * result.Index / sandboxes.Count));
                    }
                );

                int cheatsSuccessful = cheatResults.Count(result => result.Success);
                int cheatsFailed = cheatResults.Count - cheatsSuccessful;

                AddLog($"Запуск читов завершён. Успешно: {cheatsSuccessful}; с ошибками: {cheatsFailed}.");
                successful += cheatsSuccessful;
                failed += cheatsFailed;
            }
            else
            {
                SetProgress(80);
                AddLog("Запуск читов отключён в настройках.");
            }

            if (_config.Obs.Enabled)
            {
                if (string.IsNullOrWhiteSpace(_config.Obs.Executable))
                    throw new InvalidOperationException("OBS включён, но путь к OBS Studio не указан. Укажите путь в настройках.");
                var obsService = new ObsService(_config.Obs, _config.Sandboxie);
                SetProgress(80);
                SetStatus("Подготовка OBS", $"Запуск и настройка {sandboxes.Count} экземпляров");
                AddLog("Запускаем OBS в песочницах и полностью настраиваем сцены. Запись пока не запускается.");
                var obsResults = await obsService.PrepareAsync(sandboxes, AddLog);
                int obsReady = obsResults.Count(x => x.Success);
                AddLog($"Подготовка OBS завершена: готово {obsReady} из {sandboxes.Count}.");
                if (obsReady != sandboxes.Count)
                    throw new InvalidOperationException($"Подготовлено OBS: {obsReady} из {sandboxes.Count}.");
            }
            else
            {
                AddLog("Подготовка OBS пропущена: OBS отключён в настройках.");
            }

            SetProgress(100);
            SetStatus(
                failed == 0 ? "Готово" : "Завершено с ошибками",
                $"Команды запуска успешно отправлены: {successful}; ошибок: {failed}"
            );
        }
        catch (Exception exception)
        {
            SetProgress(0);
            AddLog($"Ошибка запуска процесса: {exception.Message}");
            SetStatus("Ошибка", "Не удалось подготовить или запустить игру");
            MessageBox.Show(exception.Message, "Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetOperationRunning(false);
        }
    }

    private async void StopRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_isOperationRunning)
            return;

        if (_saveTimer.IsEnabled)
            _saveTimer.Stop();

        if (!SaveSettingsFromUi())
        {
            AddLog("Остановка записей отменена: проверьте настройки.");
            return;
        }

        if (!_config.Obs.Enabled)
        {
            AddLog("Остановка записей невозможна: OBS отключён в настройках.");
            return;
        }

        SetOperationRunning(true);
        try
        {
            var names = Enumerable.Range(1, _config.Game.Instances)
                .Select(i => $"PvZ_{i}")
                .ToArray();
            var service = new ObsService(_config.Obs, _config.Sandboxie);
            SetStatus("Остановка записи", "Подключение к экземплярам OBS");
            AddLog("Подключаемся к OBS и останавливаем все активные записи...");
            SetProgress(0);
            var results = await service.StopAndCollectAsync(names, AddLog);
            SetProgress(100);
            int saved = results.Count(x => x.Success);
            int errors = results.Count - saved;
            AddLog($"Сохранение записей завершено. Успешно: {saved}; ошибок: {errors}.");
            SetStatus(errors == 0 ? "Готово" : "Завершено с ошибками",
                $"Видео сохранено: {saved}; ошибок: {errors}");
            MessageBox.Show($"Видео сохранено: {saved}\nОшибок: {errors}\nПапка: {Path.GetFullPath(_config.Obs.RecordingPath)}",
                "Остановка записей OBS", MessageBoxButton.OK,
                errors == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка остановки OBS: {exception.Message}");
            SetStatus("Ошибка", "Не удалось остановить или сохранить записи");
            MessageBox.Show(exception.Message, "Ошибка OBS", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetOperationRunning(false);
        }
    }

    private async void StartRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_isOperationRunning)
            return;

        if (_saveTimer.IsEnabled)
            _saveTimer.Stop();

        if (!SaveSettingsFromUi())
        {
            AddLog("Запуск OBS отменён: проверьте настройки.");
            return;
        }

        if (!_config.Obs.Enabled)
        {
            AddLog("Запуск OBS отменён: OBS отключён в настройках.");
            return;
        }

        SetOperationRunning(true);
        try
        {
            var names = Enumerable.Range(1, _config.Game.Instances)
                .Select(i => $"PvZ_{i}")
                .ToArray();
            var service = new ObsService(_config.Obs, _config.Sandboxie);
            SetProgress(0);
            SetStatus("Запуск записи", $"Подключение к {names.Length} подготовленным экземплярам OBS");
            AddLog("Подключаемся к уже запущенным экземплярам OBS и отправляем только команду запуска записи...");
            var results = await Task.Run(async () =>
                await service.StartRecordingAsync(names, message =>
                {
                    Dispatcher.BeginInvoke(new Action(() => AddLog(message)));
                }));
            int started = results.Where(x => x.Success)
                .Select(x => x.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            int errors = names.Length - started;
            SetProgress(100);
            SetStatus(errors == 0 ? "Запись активна" : "Запись запущена с ошибками",
                $"Активных записей: {started}; ошибок: {errors}");
            AddLog($"Итог запуска OBS: активных записей {started} из {names.Length}; ошибок {errors}.");
            MessageBox.Show($"Запись запущена: {started} из {names.Length}\nОшибок: {errors}",
                "Запуск OBS", MessageBoxButton.OK,
                errors == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception exception)
        {
            SetProgress(0);
            AddLog($"Ошибка запуска OBS: {exception.Message}");
            SetStatus("Ошибка OBS", "Не удалось подключиться или запустить запись");
            MessageBox.Show(exception.Message, "Ошибка OBS", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetOperationRunning(false);
        }
    }

    private async void Shutdown_Click(object sender, RoutedEventArgs e)
    {
        if (_isOperationRunning)
            return;

        var result = MessageBox.Show(
            "Будут остановлены записи OBS, сохранены видео и завершены все процессы внутри песочниц PvZ_1, PvZ_2 и т. д. Сами песочницы и их файлы останутся на месте. Продолжить?",
            "Полное завершение работы",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning
        );

        if (result != MessageBoxResult.Yes)
            return;

        if (_saveTimer.IsEnabled)
            _saveTimer.Stop();

        if (!SaveSettingsFromUi())
        {
            AddLog("Завершение отменено: сначала исправьте настройки.");
            return;
        }

        SetOperationRunning(true);
        try
        {
            var names = Enumerable.Range(1, _config.Game.Instances)
                .Select(i => $"PvZ_{i}")
                .ToArray();

            SetProgress(0);
            AddLog("Запрошено полное завершение работы.");
            SetStatus("Завершение", "Остановка записей OBS");

            if (_config.Obs.Enabled)
            {
                var obsService = new ObsService(_config.Obs, _config.Sandboxie);
                AddLog("Проверяем записи OBS: активные записи будут остановлены, видео сохранены.");
                var recordingResults = await obsService.StopActiveAndCollectAsync(names, AddLog);
                var recordingErrors = recordingResults.Where(x => !x.Success).ToArray();

                if (recordingErrors.Length > 0)
                {
                    string details = string.Join(Environment.NewLine,
                        recordingErrors.Select(x => $"{x.Name}: {x.Error}"));
                    throw new InvalidOperationException(
                        "Не удалось гарантированно сохранить все записи. Песочницы оставлены без изменений, чтобы не потерять видео." +
                        Environment.NewLine + details);
                }

                AddLog("Все записи OBS остановлены или уже были остановлены ранее.");
            }
            else
            {
                AddLog("OBS отключён в настройках: этап остановки записи пропущен.");
            }

            SetStatus("Завершение", "Остановка игры, читов и OBS");
            var sandboxieService = new SandboxieService(_config.Sandboxie);
            await sandboxieService.CheckInstallationAsync();
            await sandboxieService.StopProcessesAsync(names, AddLog);

            SetProgress(100);
            SetStatus("Завершено", "Программы в PvZ-песочницах остановлены");
            AddLog("Завершение работы выполнено. Песочницы PvZ сохранены; DefaultBox и остальные песочницы не затронуты.");

            MessageBox.Show(
                "Все записи обработаны, процессы внутри PvZ-песочниц завершены. Сами песочницы и их файлы сохранены.",
                "Завершение работы",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка завершения работы: {exception.Message}");
            SetStatus("Завершено с ошибкой", "Проверьте журнал событий");
            MessageBox.Show(
                exception.Message,
                "Ошибка завершения работы",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            SetOperationRunning(false);
        }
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

    private void BrowseSandboxie_Click(object sender, RoutedEventArgs e)
    {
        BrowseFolder(SandboxiePathTextBox, "Выберите папку установки Sandboxie Plus");
    }

    private void BrowseSandboxRoot_Click(object sender, RoutedEventArgs e)
    {
        BrowseFolder(SandboxRootTextBox, "Выберите корневую папку песочниц");
    }

    private void BrowseFolder(TextBox target, string title)
    {
        var dialog = new OpenFolderDialog { Title = title };

        if (dialog.ShowDialog() == true)
        {
            target.Text = dialog.FolderName;
            AddLog($"Выбрана папка: {dialog.FolderName}");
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
