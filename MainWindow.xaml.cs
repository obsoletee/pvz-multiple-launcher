using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;
using PvzMultipleLauncher.Models;
using PvzMultipleLauncher.Services;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Collections.Generic;
using System.Windows.Threading;

namespace PvzMultipleLauncher;

public partial class MainWindow : Window
{
    private const int CardTransitionDurationMs = 700;
    private readonly DispatcherTimer _cardTextShimmerTimer;
    private TextBlock? _activeCardTitle;
    private readonly ConfigService _configService = new();
    private readonly DispatcherTimer _toastTimer;
    private LauncherConfig _config = new();
    private bool _isLoadingSettings = true;
    private bool _isUiInitialized;
    private bool _isOperationRunning;
    private CancellationTokenSource? _operationCts;
    private bool _isChangingTabProgrammatically;
    private bool _isBypassingUnsavedCheck;
    private int _currentTabIndex;
    private int _pendingTabIndex = -1;
    private string _lastSavedSettingsSnapshot = string.Empty;
    private string _lastLogMessage = "Ожидание действий.";

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += MainWindow_StateChanged;
        Activated += MainWindow_Activated;
        _isUiInitialized = true;
        ConfigureProgressVisuals();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (_, _) => HideToast();

        _cardTextShimmerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _cardTextShimmerTimer.Tick += (_, _) => PlayCardTextShimmer();

        LoadSettings();
        AddLog("Приложение запущено.");
        AddLog($"Файл runtime-ошибок: {App.ErrorLogPath}");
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
                AddLog("Для OBS сгенерирован пароль WebSocket. Он будет сохранён после нажатия кнопки «Сохранить настройки».");
            }

            ObsPasswordTextBox.Text = _config.Obs.Password;
            ObsBatchSizeTextBox.Text = _config.Obs.BatchSize.ToString(CultureInfo.InvariantCulture);
            RecordingPathTextBox.Text = string.IsNullOrWhiteSpace(_config.Obs.RecordingPath) ? "./rec" : _config.Obs.RecordingPath;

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
            _lastSavedSettingsSnapshot = CaptureSettingsSnapshot();
            UpdateSaveButtonState();
        }
    }

    private string CaptureSettingsSnapshot()
    {
        return string.Join("\u001F", new[]
        {
            SandboxiePathTextBox.Text,
            SandboxRootTextBox.Text,
            GamePathTextBox.Text,
            GameInstancesTextBox.Text,
            LaunchDelayTextBox.Text,
            CheatsEnabledToggle.IsChecked?.ToString() ?? string.Empty,
            CheatsPathTextBox.Text,
            ObsEnabledToggle.IsChecked?.ToString() ?? string.Empty,
            ObsPathTextBox.Text,
            ObsPortTextBox.Text,
            ObsPasswordTextBox.Text,
            ObsBatchSizeTextBox.Text,
            RecordingPathTextBox.Text
        });
    }

    private bool HasUnsavedSettings()
    {
        return !string.Equals(CaptureSettingsSnapshot(), _lastSavedSettingsSnapshot, StringComparison.Ordinal);
    }

    private void UpdateSaveButtonState()
    {
        if (!_isUiInitialized || SaveSettingsButton is null)
            return;

        bool hasChanges = HasUnsavedSettings();
        SaveSettingsButton.IsEnabled = hasChanges;
        SaveSettingsButton.Cursor = hasChanges
            ? System.Windows.Input.Cursors.Hand
            : System.Windows.Input.Cursors.Arrow;
        SaveSettingsButton.Background = new System.Windows.Media.SolidColorBrush(
            hasChanges
                ? System.Windows.Media.Color.FromRgb(17, 17, 17)
                : System.Windows.Media.Color.FromRgb(220, 220, 220));
        SaveSettingsButton.BorderBrush = new System.Windows.Media.SolidColorBrush(
            hasChanges
                ? System.Windows.Media.Color.FromRgb(17, 17, 17)
                : System.Windows.Media.Color.FromRgb(220, 220, 220));
        SaveSettingsButton.Foreground = new System.Windows.Media.SolidColorBrush(
            hasChanges
                ? System.Windows.Media.Colors.White
                : System.Windows.Media.Color.FromRgb(120, 120, 120));
    }

    private void TextBox_GotKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox textBox || e.OldFocus == textBox)
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (textBox.IsKeyboardFocused)
                textBox.CaretIndex = textBox.Text.Length;
        }), DispatcherPriority.Input);
    }

    private void SettingsTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiInitialized || sender is not TextBox field)
            return;

        field.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(210, 207, 200));
        field.BorderThickness = new Thickness(1);
        field.ToolTip = null;

        switch (field.Name)
        {
            case nameof(SandboxiePathTextBox): SandboxiePathError.Text = string.Empty; SandboxiePathLabel.Foreground = NormalLabelBrush(); break;
            case nameof(SandboxRootTextBox): SandboxRootError.Text = string.Empty; SandboxRootLabel.Foreground = NormalLabelBrush(); break;
            case nameof(GamePathTextBox): GamePathError.Text = string.Empty; GamePathLabel.Foreground = NormalLabelBrush(); break;
            case nameof(CheatsPathTextBox): CheatsPathError.Text = string.Empty; CheatsPathLabel.Foreground = NormalLabelBrush(); break;
            case nameof(ObsPathTextBox): ObsPathError.Text = string.Empty; ObsPathLabel.Foreground = NormalLabelBrush(); break;
            case nameof(RecordingPathTextBox): RecordingPathError.Text = string.Empty; RecordingPathLabel.Foreground = NormalLabelBrush(); break;
            case nameof(GameInstancesTextBox): GameInstancesError.Text = string.Empty; GameInstancesLabel.Foreground = NormalLabelBrush(); break;
            case nameof(LaunchDelayTextBox): LaunchDelayError.Text = string.Empty; break;
            case nameof(ObsPortTextBox): ObsPortError.Text = string.Empty; break;
            case nameof(ObsBatchSizeTextBox): ObsBatchSizeError.Text = string.Empty; break;
        }

        UpdateSaveButtonState();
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
                ? (isOn ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black)
                : (isOn ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White));
        var thumbBrush = new System.Windows.Media.SolidColorBrush(
            animate
                ? (isOn ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White)
                : (isOn ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black));

        track.Background = trackBrush;
        track.BorderBrush = new System.Windows.Media.SolidColorBrush(isOn
            ? System.Windows.Media.Colors.Black
            : System.Windows.Media.Color.FromRgb(189, 189, 189));
        thumb.Fill = thumbBrush;

        var transform = new System.Windows.Media.TranslateTransform();
        thumb.RenderTransform = transform;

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

        trackBrush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty,
            new ColorAnimation(isOn ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White, TimeSpan.FromMilliseconds(220)));
        thumbBrush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty,
            new ColorAnimation(isOn ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black, TimeSpan.FromMilliseconds(220)));

        if (toggle.Template.FindName("SwitchGloss", toggle) is Border gloss)
        {
            var glossTransform = new System.Windows.Media.TranslateTransform(-46, 0);
            gloss.RenderTransform = glossTransform;
            gloss.BeginAnimation(UIElement.OpacityProperty, null);
            glossTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            gloss.Opacity = 0;
            glossTransform.X = -46;
            gloss.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 0.88, TimeSpan.FromMilliseconds(260))
                { AutoReverse = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            glossTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
                new DoubleAnimation(-46, 46, TimeSpan.FromMilliseconds(520))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        }
    }

    private void LogParticleCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Canvas)
            return;

        AnimateLogWireframe(WireframeMain, rotationSeconds: 300, driftPixels: 2.5);
    }

    private static void AnimateLogWireframe(Canvas shape, double rotationSeconds, double driftPixels)
    {
        shape.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        var rotation = new System.Windows.Media.RotateTransform();
        var perspective = new System.Windows.Media.ScaleTransform();
        var horizontalDrift = new System.Windows.Media.TranslateTransform();
        var verticalDrift = new System.Windows.Media.TranslateTransform();
        var transform = new System.Windows.Media.TransformGroup();
        transform.Children.Add(rotation);
        transform.Children.Add(perspective);
        transform.Children.Add(horizontalDrift);
        transform.Children.Add(verticalDrift);
        shape.RenderTransform = transform;

        rotation.BeginAnimation(
            System.Windows.Media.RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(rotationSeconds))
            {
                RepeatBehavior = RepeatBehavior.Forever
            });

        perspective.BeginAnimation(
            System.Windows.Media.ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.82, 1.0, TimeSpan.FromSeconds(rotationSeconds * 0.45))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });

        verticalDrift.BeginAnimation(
            System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(-driftPixels, driftPixels, TimeSpan.FromSeconds(88))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });

        horizontalDrift.BeginAnimation(
            System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(-driftPixels * 1.5, driftPixels * 1.5, TimeSpan.FromSeconds(116))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });

        shape.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0.25, 0.39, TimeSpan.FromSeconds(rotationSeconds * 0.18))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
    }

    private void CheatsEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (CheatsSettingsPanel is null || CheatsEnabledToggle is null)
            return;

        try
        {
            AnimateSettingsToggle(CheatsEnabledToggle, animate: !_isLoadingSettings);
            SetSettingsPanelVisibility(CheatsSettingsPanel, CheatsEnabledToggle.IsChecked == true, animate: !_isLoadingSettings);
            ClearValidationErrors();
            UpdateSaveButtonState();
        }
        catch (Exception exception)
        {
            ReportRuntimeException("Ошибка переключателя читов", exception);
        }
    }

    private void ObsEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (ObsSettingsPanel is null || ObsEnabledToggle is null)
            return;

        try
        {
            AnimateSettingsToggle(ObsEnabledToggle, animate: !_isLoadingSettings);
            SetSettingsPanelVisibility(ObsSettingsPanel, ObsEnabledToggle.IsChecked == true, animate: !_isLoadingSettings);
            ClearValidationErrors();
            UpdateSaveButtonState();
        }
        catch (Exception exception)
        {
            ReportRuntimeException("Ошибка переключателя OBS", exception);
        }
    }

    private static void SetSettingsPanelVisibility(Border panel, bool isVisible, bool animate)
    {
        panel.BeginAnimation(FrameworkElement.HeightProperty, null);
        panel.BeginAnimation(UIElement.OpacityProperty, null);

        if (!animate)
        {
            panel.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
            panel.ClearValue(FrameworkElement.HeightProperty);
            panel.Opacity = isVisible ? 1 : 0;
            return;
        }

        if (isVisible)
        {
            panel.Visibility = Visibility.Visible;
            double availableWidth = panel.Parent is FrameworkElement parent ? parent.ActualWidth : panel.ActualWidth;
            if (availableWidth < 100)
                availableWidth = 900;
            panel.Measure(new Size(availableWidth, double.PositiveInfinity));
            double targetHeight = panel.DesiredSize.Height;
            panel.Height = 0;
            panel.Opacity = 0;
            var expand = new DoubleAnimation(0, targetHeight, TimeSpan.FromMilliseconds(360))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
            expand.Completed += (_, _) => panel.ClearValue(FrameworkElement.HeightProperty);
            panel.BeginAnimation(FrameworkElement.HeightProperty, expand);
            panel.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        else
        {
            double currentHeight = panel.ActualHeight;
            panel.Height = currentHeight;
            var collapse = new DoubleAnimation(currentHeight, 0, TimeSpan.FromMilliseconds(320))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
            collapse.Completed += (_, _) =>
            {
                panel.Visibility = Visibility.Collapsed;
                panel.Height = double.NaN;
                panel.Opacity = 0;
            };
            panel.BeginAnimation(FrameworkElement.HeightProperty, collapse);
            panel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220)));
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
    }

    private bool SaveSettingsFromUi()
    {
        if (!ApplySettingsFromUi())
        {
            ShowToast("Не удалось сохранить настройки. Проверьте выделенные поля.", success: false);
            return false;
        }

        try
        {
            _configService.Save(_config);
            _lastSavedSettingsSnapshot = CaptureSettingsSnapshot();
            UpdateSaveButtonState();
            AddLog("Настройки сохранены вручную.");
            ShowToast("Настройки сохранены успешно.", success: true);
            return true;
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка сохранения настроек: {exception.Message}");
            ShowToast($"Не удалось сохранить настройки: {exception.Message}", success: false);
            return false;
        }
    }

    private bool ApplySettingsFromUi()
    {
        bool valid = true;
        string sandboxPath = SandboxiePathTextBox.Text.Trim();
        string sandboxRoot = SandboxRootTextBox.Text.Trim();
        string gamePath = GamePathTextBox.Text.Trim();
        string cheatsPath = CheatsPathTextBox.Text.Trim();
        string obsPath = ObsPathTextBox.Text.Trim();
        string recordingPath = string.IsNullOrWhiteSpace(RecordingPathTextBox.Text) ? "./rec" : RecordingPathTextBox.Text.Trim();

        valid &= SetFieldError(SandboxiePathTextBox, SandboxiePathLabel, SandboxiePathError, string.IsNullOrWhiteSpace(sandboxPath) ? "Укажите папку установки Sandboxie Plus." : null);
        valid &= SetFieldError(SandboxRootTextBox, SandboxRootLabel, SandboxRootError, string.IsNullOrWhiteSpace(sandboxRoot) ? "Укажите корневую папку песочниц." : null);
        valid &= SetFieldError(GamePathTextBox, GamePathLabel, GamePathError, string.IsNullOrWhiteSpace(gamePath) ? "Укажите путь к .exe файлу игры." : null);
        valid &= SetFieldError(CheatsPathTextBox, CheatsPathLabel, CheatsPathError, CheatsEnabledToggle.IsChecked == true && string.IsNullOrWhiteSpace(cheatsPath) ? "Укажите путь к .exe файлу читов или отключите читы." : null);
        valid &= SetFieldError(ObsPathTextBox, ObsPathLabel, ObsPathError, ObsEnabledToggle.IsChecked == true && string.IsNullOrWhiteSpace(obsPath) ? "Укажите путь к .exe файлу OBS или отключите OBS." : null);
        valid &= SetFieldError(RecordingPathTextBox, RecordingPathLabel, RecordingPathError, null);

        if (string.IsNullOrWhiteSpace(RecordingPathTextBox.Text))
            RecordingPathTextBox.Text = recordingPath;

        bool instancesValid = int.TryParse(GameInstancesTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int gameInstances) && gameInstances is >= 1 and <= 20;
        valid &= SetFieldError(GameInstancesTextBox, GameInstancesLabel, GameInstancesError, instancesValid ? null : "Укажите целое число от 1 до 20.");

        bool delayValid = double.TryParse(LaunchDelayTextBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double launchDelay) && double.IsFinite(launchDelay) && launchDelay is >= 0 and <= 60;
        valid &= SetFieldError(LaunchDelayTextBox, LaunchDelayLabel, LaunchDelayError, delayValid ? null : "Допускаются значения от 0 до 60 секунд.");

        bool portValid = int.TryParse(ObsPortTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int obsPort) && obsPort >= 1 && obsPort + gameInstances - 1 <= 65535;
        SetSimpleFieldError(ObsPortTextBox, ObsPortError, portValid ? null : "Порт должен быть от 1 до 65535 с учётом количества копий.");
        valid &= portValid;

        bool batchValid = int.TryParse(ObsBatchSizeTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int obsBatchSize) && obsBatchSize >= 1;
        SetSimpleFieldError(ObsBatchSizeTextBox, ObsBatchSizeError, batchValid ? null : "Размер пакета должен быть целым числом не меньше 1.");
        valid &= batchValid;

        string password = ObsPasswordTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(password))
        {
            password = RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", CultureInfo.InvariantCulture);
            ObsPasswordTextBox.Text = password;
        }

        if (!valid)
        {
            AddLog("Проверка настроек не пройдена: заполните обязательные поля и исправьте ошибки.");
            return false;
        }

        _config = new LauncherConfig
        {
            LaunchDelay = launchDelay,
            Sandboxie = new SandboxieSettings { Path = sandboxPath, Root = sandboxRoot },
            Game = new GameSettings { Executable = gamePath, Instances = gameInstances, LaunchDelay = launchDelay },
            Cheats = new CheatsSettings { Enabled = CheatsEnabledToggle.IsChecked == true, Executable = cheatsPath, LaunchDelay = launchDelay },
            Obs = new ObsSettings
            {
                Enabled = ObsEnabledToggle.IsChecked == true,
                Executable = obsPath,
                LaunchDelay = launchDelay,
                BatchSize = obsBatchSize,
                BasePort = obsPort,
                Password = password,
                RecordingPath = recordingPath,
                Format = _config.Obs.Format,
                Width = _config.Obs.Width,
                Height = _config.Obs.Height,
                Fps = _config.Obs.Fps
            }
        };

        try { ConfigService.Validate(_config); }
        catch (Exception exception)
        {
            AddLog($"Ошибка проверки настроек: {exception.Message}");
            ShowToast(exception.Message, success: false);
            return false;
        }
        return true;
    }

    private static System.Windows.Media.SolidColorBrush NormalLabelBrush() =>
        new(System.Windows.Media.Color.FromRgb(85, 85, 85));

    private static bool SetFieldError(TextBox field, TextBlock label, TextBlock errorText, string? message)
    {
        bool hasError = !string.IsNullOrWhiteSpace(message);
        field.BorderBrush = new System.Windows.Media.SolidColorBrush(hasError
            ? System.Windows.Media.Color.FromRgb(198, 40, 40)
            : System.Windows.Media.Color.FromRgb(210, 207, 200));
        field.BorderThickness = new Thickness(hasError ? 1.5 : 1);
        label.Foreground = new System.Windows.Media.SolidColorBrush(hasError
            ? System.Windows.Media.Color.FromRgb(198, 40, 40)
            : System.Windows.Media.Color.FromRgb(85, 85, 85));
        errorText.Text = message ?? string.Empty;
        return !hasError;
    }

    private static void SetSimpleFieldError(TextBox field, TextBlock errorText, string? message)
    {
        bool hasError = !string.IsNullOrWhiteSpace(message);
        field.BorderBrush = new System.Windows.Media.SolidColorBrush(hasError
            ? System.Windows.Media.Color.FromRgb(198, 40, 40)
            : System.Windows.Media.Color.FromRgb(210, 207, 200));
        field.BorderThickness = new Thickness(hasError ? 1.5 : 1);
        field.ToolTip = null;
        errorText.Text = message ?? string.Empty;
    }

    private void ClearValidationErrors()
    {
        foreach (var field in new[] { SandboxiePathTextBox, SandboxRootTextBox, GamePathTextBox, CheatsPathTextBox, ObsPathTextBox, RecordingPathTextBox, GameInstancesTextBox, LaunchDelayTextBox, ObsPortTextBox, ObsBatchSizeTextBox })
        {
            field.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(210, 207, 200));
            field.BorderThickness = new Thickness(1);
            field.ToolTip = null;
        }
        foreach (var label in new[] { SandboxiePathLabel, SandboxRootLabel, GamePathLabel, GameInstancesLabel, CheatsPathLabel, ObsPathLabel, RecordingPathLabel })
            label.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(85, 85, 85));
        SandboxiePathError.Text = SandboxRootError.Text = GamePathError.Text = CheatsPathError.Text = ObsPathError.Text = RecordingPathError.Text = GameInstancesError.Text = LaunchDelayError.Text = ObsPortError.Text = ObsBatchSizeError.Text = string.Empty;
    }

    internal void ReportRuntimeException(string title, Exception exception)
    {
        App.WriteDiagnosticException(title, exception);
        AddLog($"ОШИБКА: {title}{Environment.NewLine}{exception}");
        ShowToast($"{title}: {exception.Message}", success: false);
    }

    private void ShowToast(string message, bool success)
    {
        _toastTimer.Stop();
        ToastMessage.Text = message;
        ToastMessage.Foreground = new System.Windows.Media.SolidColorBrush(success
            ? System.Windows.Media.Color.FromRgb(35, 122, 67)
            : System.Windows.Media.Color.FromRgb(181, 35, 35));
        ToastBorder.BorderBrush = new System.Windows.Media.SolidColorBrush(success
            ? System.Windows.Media.Color.FromRgb(46, 155, 87)
            : System.Windows.Media.Color.FromRgb(198, 40, 40));
        ToastBorder.Visibility = Visibility.Visible;
        ToastBorder.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => ToastBorder.Visibility = Visibility.Collapsed;
        ToastBorder.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void NavigateStart_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 0;

    private void NavigateSettings_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 1;

    private void NavigateLogs_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 2;

    private void NavigateHelp_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 3;

    private void HelpLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string address } ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            ShowToast($"Не удалось открыть ссылку: {exception.Message}", success: false);
        }
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, MainTabs) || _isChangingTabProgrammatically)
            return;

        int selectedIndex = MainTabs.SelectedIndex;
        if (!_isBypassingUnsavedCheck && _currentTabIndex == 1 && selectedIndex != 1 && HasUnsavedSettings())
        {
            _pendingTabIndex = selectedIndex;
            _isChangingTabProgrammatically = true;
            MainTabs.SelectedIndex = 1;
            _isChangingTabProgrammatically = false;
            ShowUnsavedChangesDialog();
            return;
        }

        _currentTabIndex = selectedIndex;
        StartNavButton.Tag = selectedIndex == 0 ? "Active" : null;
        SettingsNavButton.Tag = selectedIndex == 1 ? "Active" : null;
        LogsNavButton.Tag = selectedIndex == 2 ? "Active" : null;
        HelpNavButton.Tag = selectedIndex == 3 ? "Active" : null;

        MainTabs.BeginAnimation(UIElement.OpacityProperty, null);
        MainTabs.Opacity = 0;
        var transform = new System.Windows.Media.TranslateTransform(0, 5);
        MainTabs.RenderTransform = transform;
        MainTabs.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        transform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(210))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void ShowUnsavedChangesDialog()
    {
        UnsavedChangesOverlay.Visibility = Visibility.Visible;
        UnsavedChangesOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        UnsavedChangesOverlay.Opacity = 0;
        UnsavedChangesOverlay.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        UnsavedDialogCard.RenderTransform = new System.Windows.Media.ScaleTransform(0.96, 0.96);
        if (UnsavedDialogCard.RenderTransform is System.Windows.Media.ScaleTransform scale)
        {
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(210))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(210))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private void HideUnsavedChangesDialog(Action? completed = null)
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) =>
        {
            UnsavedChangesOverlay.Visibility = Visibility.Collapsed;
            completed?.Invoke();
        };
        UnsavedChangesOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void UnsavedSave_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveSettingsFromUi())
        {
            _pendingTabIndex = -1;
            HideUnsavedChangesDialog();
            return;
        }

        int destination = _pendingTabIndex;
        _pendingTabIndex = -1;
        HideUnsavedChangesDialog(() => NavigateAfterSettingsDecision(destination));
    }

    private void UnsavedDiscard_Click(object sender, RoutedEventArgs e)
    {
        int destination = _pendingTabIndex;
        _pendingTabIndex = -1;
        LoadSettings();
        HideUnsavedChangesDialog(() => NavigateAfterSettingsDecision(destination));
    }

    private void NavigateAfterSettingsDecision(int destination)
    {
        if (destination < 0) return;
        _isBypassingUnsavedCheck = true;
        MainTabs.SelectedIndex = destination;
        _isBypassingUnsavedCheck = false;
    }

    private void DownloadLogs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить логи",
            Filter = "Текстовый файл (*.txt)|*.txt",
            FileName = $"PvZ-ML-logs-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            DefaultExt = ".txt",
            AddExtension = true
        };
        if (dialog.ShowDialog() == true)
        {
            try { File.WriteAllText(dialog.FileName, LogTextBlock.Text); ShowToast("Логи успешно сохранены в .txt.", true); }
            catch (Exception exception) { ShowToast($"Не удалось сохранить логи: {exception.Message}", false); }
        }
    }

    private void AddLog(string message)
    {
        _lastLogMessage = message;
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogTextBlock.Text += line + Environment.NewLine;
        LogTextBlock.ScrollToEnd();
        if (_isOperationRunning)
        {
            ProgressStageText.Text = message;
            LoadingStageText.Text = message;
        }
    }

    private void SetStatus(string status, string stage)
    {
        if (_isOperationRunning)
        {
            ProgressStageText.Text = _lastLogMessage;
            LoadingStageText.Text = _lastLogMessage;
        }
    }

    private void SetProgress(double value)
    {
        value = Math.Clamp(value, OperationProgress.Minimum, OperationProgress.Maximum);
        OperationProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
        OperationProgress.Value = value;
        OperationProgressFill.BeginAnimation(FrameworkElement.WidthProperty, null);
        OperationProgressFill.Width = OperationProgressTrack.ActualWidth * value / 100.0;
    }

    private void OperationProgress_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ProgressText is not null)
            ProgressText.Text = $"{e.NewValue:0}%";
        if (LoadingPercentText is not null)
        {
            LoadingPercentText.Text = $"{e.NewValue:0}%";
            UpdateLoadingRing(e.NewValue);
        }
        if (!_isOperationRunning && ProgressStageText is not null && e.NewValue >= 99.9)
            ProgressStageText.Text = "Процесс завершен";
    }

    private void UpdateLoadingRing(double value)
    {
        if (LoadingRingProgress is null)
            return;

        const double fallbackSize = 390;
        double width = LoadingRingProgress.ActualWidth > 0 ? LoadingRingProgress.ActualWidth : fallbackSize;
        double height = LoadingRingProgress.ActualHeight > 0 ? LoadingRingProgress.ActualHeight : fallbackSize;
        double centerX = width / 2;
        double centerY = height / 2;
        double radius = Math.Min(width, height) / 2 - 7;
        double angle = Math.Clamp(value, 0, 100) / 100.0 * 360.0;

        var geometry = new System.Windows.Media.StreamGeometry();
        if (angle > 0.01)
        {
            double radians = -Math.PI / 2;
            var start = new Point(centerX + radius * Math.Cos(radians), centerY + radius * Math.Sin(radians));
            double endRadians = radians + Math.Min(angle, 359.99) * Math.PI / 180.0;
            var end = new Point(centerX + radius * Math.Cos(endRadians), centerY + radius * Math.Sin(endRadians));

            using (var context = geometry.Open())
            {
                context.BeginFigure(start, isFilled: false, isClosed: false);
                context.ArcTo(end, new Size(radius, radius), 0, angle > 180,
                    System.Windows.Media.SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        LoadingRingProgress.Data = geometry;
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
                new(System.Windows.Media.Color.FromRgb(18, 18, 18), 0.0),
                new(System.Windows.Media.Color.FromRgb(18, 18, 18), 0.36),
                new(System.Windows.Media.Color.FromArgb(105, 255, 255, 255), 0.47),
                new(System.Windows.Media.Color.FromArgb(220, 255, 255, 255), 0.50),
                new(System.Windows.Media.Color.FromArgb(105, 255, 255, 255), 0.53),
                new(System.Windows.Media.Color.FromRgb(18, 18, 18), 0.64),
                new(System.Windows.Media.Color.FromRgb(18, 18, 18), 1.0)
            },
            RelativeTransform = new System.Windows.Media.TranslateTransform(-1, 0)
        };
        OperationProgressFill.Background = brush;
        UpdateProgressFillWidth();
    }

    private void OperationProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateProgressFillWidth();
    }

    private void UpdateProgressFillWidth()
    {
        if (OperationProgressTrack is null || OperationProgressFill is null || OperationProgress is null)
            return;

        OperationProgressFill.Width = OperationProgressTrack.ActualWidth *
            Math.Clamp(OperationProgress.Value / 100.0, 0, 1);
    }

    private void SetOperationRunning(bool running)
    {
        _isOperationRunning = running;
        if (running)
        {
            _operationCts?.Dispose();
            _operationCts = new CancellationTokenSource();
        }
        else
        {
            _operationCts?.Dispose();
            _operationCts = null;
        }

        CancelOperationButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        CancelOperationButton.IsEnabled = running;
        CancelOperationButton.Content = "Прервать процесс";
        ProgressStageText.Text = running
            ? _lastLogMessage
            : (OperationProgress.Value >= 99.9 ? "Процесс завершен" : string.Empty);
        LoadingStageText.Text = running
            ? _lastLogMessage
            : (OperationProgress.Value >= 99.9 ? "Процесс завершен" : string.Empty);

        if (running)
        {
            OperationProgress.BeginAnimation(RangeBase.ValueProperty, null);
            OperationProgress.Value = 0;
            UpdateLoadingRing(0);
        }

        if (OperationProgressFill.Background is System.Windows.Media.LinearGradientBrush brush &&
            brush.RelativeTransform is System.Windows.Media.TranslateTransform transform)
        {
            transform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            if (running)
            {
                transform.X = -1;
                transform.BeginAnimation(
                    System.Windows.Media.TranslateTransform.XProperty,
                    new DoubleAnimation(-1, 1, TimeSpan.FromSeconds(3.8))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever
                    });
            }
            else
            {
                transform.X = -1;
            }
        }

        StartProcessButton.IsEnabled = !running;
        StopRecordingButton.IsEnabled = !running;
        StartRecordingButton.IsEnabled = !running;
        ShutdownButton.IsEnabled = !running;
        CancelOperationButton.IsEnabled = running && !(_operationCts?.IsCancellationRequested ?? true);
        StartProcessButton.Opacity = running ? 0.52 : 1;
        StopRecordingButton.Opacity = running ? 0.52 : 1;
        StartRecordingButton.Opacity = running ? 0.52 : 1;
        ShutdownButton.Opacity = running ? 0.52 : 1;
        TransitionStartScreen(running);
    }

    private void TransitionStartScreen(bool showLoading)
    {
        StartNormalView.Visibility = showLoading ? Visibility.Collapsed : Visibility.Visible;
        StartLoadingView.Visibility = showLoading ? Visibility.Visible : Visibility.Collapsed;
        StartNormalView.Opacity = 1;
        StartLoadingView.Opacity = 1;
    }

    private void CancelOperation_Click(object sender, RoutedEventArgs e)
    {
        if (!_isOperationRunning || _operationCts is null || _operationCts.IsCancellationRequested)
            return;

        CancelOperationButton.IsEnabled = false;
        CancelOperationButton.Content = "Остановка...";
        AddLog("Получена команда пользователя на прерывание текущего процесса.");
        SetStatus("Прерывание", "Ожидание остановки текущего шага");
        _operationCts.Cancel();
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
        ClearValidationErrors();
    }

    private void DelayTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(LaunchDelayTextBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value))
            value = 0;
        LaunchDelayTextBox.Text = Math.Clamp(value, 0, 60).ToString("0.###", CultureInfo.InvariantCulture);
        ClearValidationErrors();
    }

    private async void StartProcess_Click(object sender, RoutedEventArgs e)
    {
        if (_isOperationRunning)
            return;

        if (!ApplySettingsFromUi())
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
        CancellationToken token = _operationCts!.Token;
        AddLog("Запрошена подготовка песочниц Sandboxie.");
        SetStatus("Подготовка", "Проверка установки Sandboxie Plus");
        SetProgress(2);
        AddLog("Инициализация конфигурации и проверка доступности Sandboxie.");
        SetProgress(5);

        try
        {
            var sandboxieService = new SandboxieService(_config.Sandboxie);
            AddLog("Проверка установки Sandboxie Plus...");
            await sandboxieService.CheckInstallationAsync(token);
            AddLog("Sandboxie отвечает. Проверяем службу и доступность API.");
            SetProgress(12);
            AddLog("Установка Sandboxie найдена. Получение списка песочниц...");
            SetProgress(16);

            AddLog("Отправлен запрос списка существующих песочниц.");
            SetProgress(20);
            var existingBoxes = await sandboxieService.QueryBoxesAsync(token);
            AddLog(existingBoxes.Count == 0
                ? "Существующие песочницы не обнаружены."
                : $"Найдено песочниц: {existingBoxes.Count}. " + string.Join(", ", existingBoxes));

            SetStatus("Подготовка", $"Создание/проверка {_config.Game.Instances} песочниц");
            AddLog($"Проверяем и при необходимости создаём {_config.Game.Instances} песочниц.");
            SetProgress(22);
            var sandboxes = await sandboxieService.EnsureSandboxesAsync(_config.Game.Instances, token);
            AddLog("Список песочниц сформирован. Проверяем пути запуска.");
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

                    SetProgress(30 + (30.0 * (result.Index - 0.35) / sandboxes.Count));
                },
                token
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

                        SetProgress(60 + (20.0 * (result.Index - 0.35) / sandboxes.Count));
                    },
                    token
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
                var obsResults = await obsService.PrepareAsync(sandboxes, AddLog, token);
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
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetStatus("Прервано", "Процесс остановлен по запросу пользователя");
            AddLog("Текущий процесс прерван пользователем.");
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

        if (!ApplySettingsFromUi())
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
        CancellationToken token = _operationCts!.Token;
        try
        {
            var names = Enumerable.Range(1, _config.Game.Instances)
                .Select(i => $"PvZ_{i}")
                .ToArray();
            var service = new ObsService(_config.Obs, _config.Sandboxie);
            SetStatus("Остановка записи", "Подключение к экземплярам OBS");
            AddLog("Подключаемся к OBS и останавливаем все активные записи...");
            SetProgress(0);
            var results = await service.StopAndCollectAsync(names, AddLog, token);
            SetProgress(100);
            int saved = results.Count(x => x.Success);
            int errors = results.Count - saved;
            AddLog($"Сохранение записей завершено. Успешно: {saved}; ошибок: {errors}.");
            SetStatus(errors == 0 ? "Готово" : "Завершено с ошибками",
                $"Видео сохранено: {saved}; ошибок: {errors}");
            MessageBox.Show($"Видео сохранено: {saved}\nОшибок: {errors}\nПапка: {System.IO.Path.GetFullPath(_config.Obs.RecordingPath)}",
                "Остановка записей OBS", MessageBoxButton.OK,
                errors == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetStatus("Прервано", "Процесс остановлен по запросу пользователя");
            AddLog("Текущий процесс прерван пользователем.");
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

        if (!ApplySettingsFromUi())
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
        CancellationToken token = _operationCts!.Token;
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
                }, token), token);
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
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetStatus("Прервано", "Процесс остановлен по запросу пользователя");
            AddLog("Текущий процесс прерван пользователем.");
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

        if (!ApplySettingsFromUi())
        {
            AddLog("Завершение отменено: сначала исправьте настройки.");
            return;
        }

        SetOperationRunning(true);
        CancellationToken token = _operationCts!.Token;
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
                var recordingResults = await obsService.StopActiveAndCollectAsync(names, AddLog, token);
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
            await sandboxieService.CheckInstallationAsync(token);
            await sandboxieService.StopProcessesAsync(names, AddLog, token);

            SetProgress(100);
            SetStatus("Завершено", "Программы в PvZ-песочницах остановлены");
            AddLog("Завершение работы выполнено. Песочницы PvZ сохранены; DefaultBox и остальные песочницы не затронуты.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetStatus("Прервано", "Процесс остановлен по запросу пользователя");
            AddLog("Текущий процесс прерван пользователем.");
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка завершения работы: {exception.Message}");
            SetStatus("Завершено с ошибкой", "Проверьте логи");
            SetProgress(0);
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
    private static MediaElement? GetCardVideo(object? sender)
    {
        if (sender is Button button && button.Content is Grid grid)
            return grid.Children.OfType<MediaElement>().FirstOrDefault();

        return null;
    }

    private void CardVideo_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is MediaElement video)
        {
            video.Opacity = 0;
            video.Pause();
        }
    }

    private void CardViewportHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid host || host.ActualWidth <= 0 || host.ActualHeight <= 0)
            return;

        // Keep the entire 3D card surface clipped to the same rounded shape as its frame.
        host.Clip = new RectangleGeometry(
            new Rect(0, 0, host.ActualWidth, host.ActualHeight),
            14,
            14);
    }

    private void CardContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid content || content.ActualWidth <= 0 || content.ActualHeight <= 0)
            return;

        // Clip video, dark overlay and text through the same rounded geometry.
        content.Clip = new RectangleGeometry(
            new Rect(0, 0, content.ActualWidth, content.ActualHeight),
            12,
            12);
    }

    private static void ResetCardFrame(Button button)
    {
        if (button.Template.FindName("TileFrame", button) is not Border frame)
            return;

        ResetCardTilt(button);
        frame.BeginAnimation(Border.BorderThicknessProperty, null);
        frame.BorderThickness = new Thickness(3);

        if (frame.BorderBrush is LinearGradientBrush sourceBrush)
        {
            var brush = sourceBrush.IsFrozen ? sourceBrush.CloneCurrentValue() : sourceBrush;
            if (!ReferenceEquals(frame.BorderBrush, brush))
                frame.BorderBrush = brush;

            var colors = new[]
            {
                Color.FromRgb(89, 99, 109),
                Color.FromRgb(247, 250, 252),
                Color.FromRgb(174, 184, 193),
                Color.FromRgb(255, 255, 255),
                Color.FromRgb(154, 165, 174),
                Color.FromRgb(232, 237, 241),
                Color.FromRgb(89, 99, 109)
            };

            foreach (var stop in brush.GradientStops)
            {
                stop.BeginAnimation(GradientStop.ColorProperty, null);
            }

            for (var i = 0; i < Math.Min(brush.GradientStops.Count, colors.Length); i++)
                brush.GradientStops[i].Color = colors[i];
        }

        if (frame.Effect is DropShadowEffect shadow)
        {
            shadow.BeginAnimation(DropShadowEffect.OpacityProperty, null);
            shadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, null);
            shadow.BeginAnimation(DropShadowEffect.ShadowDepthProperty, null);
            shadow.Opacity = 0.2;
            shadow.BlurRadius = 4;
            shadow.ShadowDepth = 1;
        }
    }

    private static void AnimateCardFrame(Button button, bool hovered, int durationMilliseconds)
    {
        if (button.Template.FindName("TileFrame", button) is not Border frame ||
            frame.BorderBrush is not LinearGradientBrush sourceBrush)
            return;

        // Template brushes can be frozen by WPF. Animate an independent mutable copy.
        var brush = sourceBrush.CloneCurrentValue();
        frame.BorderBrush = brush;

        var targetColors = hovered
            ? new[] { Color.FromRgb(8, 10, 12), Color.FromRgb(98, 106, 114), Color.FromRgb(32, 38, 44), Color.FromRgb(116, 124, 132), Color.FromRgb(37, 43, 49), Color.FromRgb(8, 10, 12), Color.FromRgb(8, 10, 12) }
            : new[] { Color.FromRgb(89, 99, 109), Color.FromRgb(247, 250, 252), Color.FromRgb(174, 184, 193), Color.FromRgb(255, 255, 255), Color.FromRgb(154, 165, 174), Color.FromRgb(232, 237, 241), Color.FromRgb(89, 99, 109) };

        if (brush.GradientStops.Count != targetColors.Length)
            return;

        for (var i = 0; i < targetColors.Length; i++)
        {
            var stopIndex = i;
            var animation = new ColorAnimation
            {
                To = targetColors[i],
                Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            brush.GradientStops[stopIndex].BeginAnimation(GradientStop.ColorProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }

        var thicknessAnimation = new ThicknessAnimation
        {
            To = hovered ? new Thickness(6) : new Thickness(3),
            Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        frame.BeginAnimation(Border.BorderThicknessProperty, thicknessAnimation, HandoffBehavior.SnapshotAndReplace);

        if (frame.Effect is not DropShadowEffect shadow)
        {
            shadow = new DropShadowEffect
            {
                Color = Color.FromRgb(0, 0, 0),
                Direction = 315,
                Opacity = 0.2,
                BlurRadius = 4,
                ShadowDepth = 1,
                RenderingBias = RenderingBias.Quality
            };
            frame.Effect = shadow;
        }

        AnimateShadowValue(shadow, DropShadowEffect.OpacityProperty, hovered ? 0.78 : 0.2, durationMilliseconds);
        AnimateShadowValue(shadow, DropShadowEffect.BlurRadiusProperty, hovered ? 12 : 4, durationMilliseconds);
        AnimateShadowValue(shadow, DropShadowEffect.ShadowDepthProperty, hovered ? 4 : 1, durationMilliseconds);
    }

    private static void AnimateShadowValue(
        DropShadowEffect shadow,
        DependencyProperty property,
        double target,
        int durationMilliseconds)
    {
        var animation = new DoubleAnimation
        {
            To = target,
            Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        shadow.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static Button? GetCardButton(object sender)
    {
        return sender is Grid hoverArea
            ? hoverArea.Children.OfType<Button>().FirstOrDefault()
            : null;
    }

    private static Grid? GetCardHoverArea(Button button)
    {
        return button.Name switch
        {
            nameof(StartProcessButton) => button.Parent as Grid,
            nameof(StopRecordingButton) => button.Parent as Grid,
            nameof(StartRecordingButton) => button.Parent as Grid,
            nameof(ShutdownButton) => button.Parent as Grid,
            _ => null
        };
    }

    private static TextBlock? GetCardTitle(Button button)
    {
        if (button.Content is not Grid content)
            return null;

        var stack = content.Children.OfType<StackPanel>().FirstOrDefault();
        return stack?.Children.OfType<TextBlock>().FirstOrDefault();
    }

    private void PlayCardTextShimmer()
    {
        if (_activeCardTitle is not TextBlock title)
            return;

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(-0.7, 0),
            EndPoint = new Point(-0.3, 0),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            SpreadMethod = GradientSpreadMethod.Pad
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(184, 194, 204), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(184, 194, 204), 0.40));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 255, 255), 0.485));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(255, 255, 255), 0.515));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(184, 194, 204), 0.62));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(184, 194, 204), 1.0));
        title.Foreground = brush;

        var duration = TimeSpan.FromMilliseconds(700);
        brush.BeginAnimation(LinearGradientBrush.StartPointProperty,
            new PointAnimation(new Point(-0.7, 0), new Point(1.3, 0), duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            }, HandoffBehavior.SnapshotAndReplace);
        brush.BeginAnimation(LinearGradientBrush.EndPointProperty,
            new PointAnimation(new Point(-0.3, 0), new Point(1.7, 0), duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            }, HandoffBehavior.SnapshotAndReplace);
    }

    private void StopCardTextShimmer()
    {
        _cardTextShimmerTimer.Stop();
        if (_activeCardTitle is TextBlock title)
        {
            title.Foreground = new SolidColorBrush(Color.FromRgb(184, 194, 204));
        }
        _activeCardTitle = null;
    }

    private void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        if (GetCardButton(sender) is not Button button ||
            WindowState == WindowState.Minimized ||
            !IsActive)
            return;

        AnimateCardFrame(button, true, CardTransitionDurationMs);
        UpdateCardTilt(button, e);

        StopCardTextShimmer();
        _activeCardTitle = GetCardTitle(button);
        _cardTextShimmerTimer.Start();

        var video = GetCardVideo(button);
        if (video is null)
            return;

        video.Play();
        AnimateCardVideoOpacity(video, 0.88, CardTransitionDurationMs);
    }

    private void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        if (GetCardButton(sender) is not Button button ||
            sender is not Grid hoverArea ||
            WindowState == WindowState.Minimized ||
            !IsActive)
            return;

        AnimateCardFrame(button, false, CardTransitionDurationMs);
        AnimateCardTiltToRest(button, CardTransitionDurationMs);
        StopCardTextShimmer();

        var video = GetCardVideo(button);
        if (video is null)
            return;

        AnimateCardVideoOpacity(video, 0, CardTransitionDurationMs, () =>
        {
            if (!hoverArea.IsMouseOver)
                video.Pause();
        });
    }

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (GetCardButton(sender) is Button button &&
            WindowState != WindowState.Minimized &&
            IsActive)
        {
            UpdateCardTilt(button, e);
        }
    }

    private static void UpdateCardTilt(Button button, MouseEventArgs e)
    {
        if (button.ActualWidth <= 0 || button.ActualHeight <= 0)
            return;

        var point = e.GetPosition(button);
        double x = Math.Clamp((point.X / button.ActualWidth) * 2 - 1, -1, 1);
        double y = Math.Clamp((point.Y / button.ActualHeight) * 2 - 1, -1, 1);

        if (button.Template.FindName("CardTiltXRotation", button) is not AxisAngleRotation3D tiltX ||
            button.Template.FindName("CardTiltYRotation", button) is not AxisAngleRotation3D tiltY)
            return;

        // Pointer tracking stays immediate; cancel any return animation before applying
        // the latest cursor position.
        tiltX.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
        tiltY.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
        tiltX.Angle = -y * 10;
        tiltY.Angle = -x * 10;
    }

    private static void AnimateCardTiltToRest(Button button, int durationMilliseconds)
    {
        if (button.Template.FindName("CardTiltXRotation", button) is AxisAngleRotation3D tiltX)
        {
            var animationX = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            tiltX.BeginAnimation(AxisAngleRotation3D.AngleProperty, animationX, HandoffBehavior.SnapshotAndReplace);
        }

        if (button.Template.FindName("CardTiltYRotation", button) is AxisAngleRotation3D tiltY)
        {
            var animationY = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            tiltY.BeginAnimation(AxisAngleRotation3D.AngleProperty, animationY, HandoffBehavior.SnapshotAndReplace);
        }
    }

    private static void ResetCardTilt(Button button)
    {
        if (button.Template.FindName("CardTiltXRotation", button) is AxisAngleRotation3D tiltX)
            tiltX.Angle = 0;

        if (button.Template.FindName("CardTiltYRotation", button) is AxisAngleRotation3D tiltY)
            tiltY.Angle = 0;
    }

    private static void AnimateCardVideoOpacity(
        MediaElement video,
        double targetOpacity,
        int durationMilliseconds,
        Action? completed = null)
    {
        var animation = new DoubleAnimation
        {
            To = targetOpacity,
            Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        if (completed is not null)
            animation.Completed += (_, _) => completed();

        video.BeginAnimation(UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            PauseAllCardVideos();
            foreach (var button in new[] { StartProcessButton, StopRecordingButton, StartRecordingButton, ShutdownButton })
            {
                ResetCardFrame(button);

                if (GetCardVideo(button) is { } video)
                {
                    video.BeginAnimation(UIElement.OpacityProperty, null);
                    video.Opacity = 0;
                    video.Pause();
                }
            }

            return;
        }

        ResumeHoveredCardVideo();
    }

    private void MainWindow_Activated(object? sender, EventArgs e)
    {
        ResumeHoveredCardVideo();
    }

    private void PauseAllCardVideos()
    {
        foreach (var button in new[] { StartProcessButton, StopRecordingButton, StartRecordingButton, ShutdownButton })
            GetCardVideo(button)?.Pause();
    }

    private void ResumeHoveredCardVideo()
    {
        if (WindowState == WindowState.Minimized || !IsActive)
            return;

        PauseAllCardVideos();

        foreach (var button in new[] { StartProcessButton, StopRecordingButton, StartRecordingButton, ShutdownButton })
        {
            if (GetCardHoverArea(button)?.IsMouseOver != true)
                continue;

            if (GetCardVideo(button) is { } video)
            {
                AnimateCardFrame(button, true, CardTransitionDurationMs);
                video.Play();
                AnimateCardVideoOpacity(video, 0.88, CardTransitionDurationMs);
            }

            break;
        }
    }

    private void CardVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (sender is not MediaElement video)
            return;

        video.Position = TimeSpan.Zero;

        var button = FindVisualParent<Button>(video);
        bool shouldContinue = button is not null && GetCardHoverArea(button)?.IsMouseOver == true;

        if (WindowState != WindowState.Minimized && IsActive && shouldContinue)
            video.Play();
    }

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        var parent = VisualTreeHelper.GetParent(child);

        while (parent is not null)
        {
            if (parent is T target)
                return target;

            parent = VisualTreeHelper.GetParent(parent);
        }

        return null;
    }

}