using System.IO;
using System.Diagnostics;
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
using System.Windows.Media.Imaging;
using Imazen.WebP;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Collections.Generic;
using System.Windows.Threading;

namespace PvzMultipleLauncher;

public partial class MainWindow : Window
{
    private readonly ConfigService _configService = new();
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _loadingDotsTimer;
    private int _loadingDotCount;
    private int _progressTotalSteps;
    private int _progressCompletedSteps;
    private string _operationFinalStatus = string.Empty;
    private LauncherConfig _config = new();
    private bool _isLoadingSettings = true;
    private bool _isUiInitialized;
    private bool _isOperationRunning;
    private bool _isRecording;
    private CancellationTokenSource? _operationCts;
    private TaskCompletionSource<bool>? _shutdownRecordingDialogCompletion;
    private bool _isChangingTabProgrammatically;
    private bool _isBypassingUnsavedCheck;
    private int _currentTabIndex;
    private int _pendingTabIndex = -1;
    private string _lastSavedSettingsSnapshot = string.Empty;
    private string _lastLogMessage = "Ожидание действий.";
    private int _toastAnimationVersion;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadCreditsImage();
        _isUiInitialized = true;
        ConfigureProgressVisuals();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (_, _) => HideToast();

        _loadingDotsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _loadingDotsTimer.Tick += (_, _) =>
        {
            _loadingDotCount = (_loadingDotCount + 1) % 3;
            LoadingDotsText.Text = new string('.', _loadingDotCount);
        };

        LoadSettings();
        UpdateRecordingButtonAppearance();
        AddLog("Приложение запущено.");
        AddLog($"Файл runtime-ошибок: {App.ErrorLogPath}");
    }


    private void LoadCreditsImage()
    {
        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/Images/nb-launcher.webp", UriKind.Absolute));

            if (resource is null)
                throw new FileNotFoundException("Ресурс Assets/Images/nb-launcher.webp не найден.");

            using Stream stream = resource.Stream;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            byte[] imageData = memory.ToArray();

            // Проверяем сигнатуру WebP: RIFF....WEBP.
            bool isWebP = imageData.Length >= 12
                && imageData[0] == (byte)'R'
                && imageData[1] == (byte)'I'
                && imageData[2] == (byte)'F'
                && imageData[3] == (byte)'F'
                && imageData[8] == (byte)'W'
                && imageData[9] == (byte)'E'
                && imageData[10] == (byte)'B'
                && imageData[11] == (byte)'P';

            BitmapSource bitmap;

            if (isWebP)
            {
                byte[] rgbaPixels = WebPDecoder.Decode(
                    imageData, out int width, out int height, WebPPixelFormat.Rgba);
                byte[] bgraPixels = new byte[rgbaPixels.Length];

                for (int i = 0; i < rgbaPixels.Length; i += 4)
                {
                    bgraPixels[i] = rgbaPixels[i + 2];
                    bgraPixels[i + 1] = rgbaPixels[i + 1];
                    bgraPixels[i + 2] = rgbaPixels[i];
                    bgraPixels[i + 3] = rgbaPixels[i + 3];
                }

                bitmap = BitmapSource.Create(
                    width, height, 96, 96,
                    PixelFormats.Bgra32, null,
                    bgraPixels, width * 4);
            }
            else
            {
                // В текущем файле обнаружена JPEG-сигнатура, несмотря на расширение .webp.
                memory.Position = 0;
                var decoder = new JpegBitmapDecoder(
                    memory, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                bitmap = decoder.Frames[0];
                AddLog("Предупреждение: nb-launcher.webp содержит JPEG, а не WebP. Изображение загружено через JPEG-декодер.");
            }

            bitmap.Freeze();
            CreditsImageBorder.Background = new ImageBrush(bitmap)\n            {\n                Stretch = Stretch.UniformToFill\n            };
        }
        catch (Exception ex)
        {
            AddLog($"Не удалось загрузить изображение страницы титров: {ex}");
        }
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
            ObsAutoStartRecordingToggle.IsChecked = _config.Obs.AutoStartRecording;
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
            ObsAutoStartRecordingToggle.IsChecked?.ToString() ?? string.Empty,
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
                : System.Windows.Media.Color.FromRgb(112, 112, 112));
        SaveSettingsButton.BorderBrush = new System.Windows.Media.SolidColorBrush(
            hasChanges
                ? System.Windows.Media.Color.FromRgb(17, 17, 17)
                : System.Windows.Media.Color.FromRgb(220, 220, 220));
        SaveSettingsButton.Foreground = new System.Windows.Media.SolidColorBrush(
            hasChanges
                ? System.Windows.Media.Colors.White
                : System.Windows.Media.Colors.White);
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

    private void StartParticleCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Canvas)
            return;

        AnimateLogWireframe(StartWireframeMain, rotationSeconds: 260, driftPixels: 3.5, minOpacity: 0.08, maxOpacity: 0.14, rotationLimit: 10, rotationDurationSeconds: 60);
    }

    private void LogParticleCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Canvas)
            return;

        AnimateLogWireframe(LogWireframeMain, rotationSeconds: 260, driftPixels: 3.5, minOpacity: 0.08, maxOpacity: 0.14, rotationLimit: 10, rotationDurationSeconds: 60);
    }

    private static void AnimateLogWireframe(Canvas shape, double rotationSeconds, double driftPixels, double minOpacity = 0.25, double maxOpacity = 0.39, double rotationLimit = 180, double rotationDurationSeconds = 0)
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
            new DoubleAnimation(-rotationLimit, rotationLimit, TimeSpan.FromSeconds(
                rotationDurationSeconds > 0 ? rotationDurationSeconds : rotationSeconds))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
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
            new DoubleAnimation(minOpacity, maxOpacity, TimeSpan.FromSeconds(rotationSeconds * 0.18))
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

    private void ObsAutoStartRecording_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle)
            AnimateSettingsToggle(toggle, animate: !_isLoadingSettings);

        if (!_isUiInitialized || _isLoadingSettings)
            return;

        UpdateSaveButtonState();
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
                AutoStartRecording = ObsAutoStartRecordingToggle.IsChecked == true,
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
        ++_toastAnimationVersion;

        ToastMessage.Text = message;
        ToastAccent.Background = new System.Windows.Media.SolidColorBrush(success
            ? System.Windows.Media.Color.FromRgb(65, 177, 116)
            : System.Windows.Media.Color.FromRgb(210, 75, 75));

        var transform = (TranslateTransform)ToastBorder.RenderTransform;
        ToastBorder.BeginAnimation(UIElement.OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);

        ToastBorder.Visibility = Visibility.Visible;
        ToastBorder.Opacity = 0;
        transform.Y = -18;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(460))
        {
            EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut }
        };
        var slideDown = new DoubleAnimation(-18, 0, TimeSpan.FromMilliseconds(480))
        {
            EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut }
        };

        ToastBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        transform.BeginAnimation(TranslateTransform.YProperty, slideDown);
        _toastTimer.Start();
    }

    private void ToastBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HideToast();
        e.Handled = true;
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        if (ToastBorder.Visibility != Visibility.Visible)
            return;

        int animationVersion = ++_toastAnimationVersion;
        var transform = (TranslateTransform)ToastBorder.RenderTransform;

        // Считываем значения до удаления предыдущих animation clocks.
        double currentOpacity = ToastBorder.Opacity;
        double currentY = transform.Y;

        ToastBorder.BeginAnimation(UIElement.OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);

        // Фиксируем текущее визуальное состояние как базовое для fade-out.
        ToastBorder.Opacity = currentOpacity;
        transform.Y = currentY;

        var fadeOut = new DoubleAnimation(currentOpacity, 0, TimeSpan.FromMilliseconds(420))
        {
            EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseIn }
        };
        var slideUp = new DoubleAnimation(currentY, -18, TimeSpan.FromMilliseconds(440))
        {
            EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseIn }
        };

        fadeOut.Completed += (_, _) =>
        {
            if (animationVersion != _toastAnimationVersion)
                return;

            ToastBorder.Visibility = Visibility.Collapsed;
            transform.Y = -18;
            ToastBorder.Opacity = 0;
        };

        ToastBorder.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        transform.BeginAnimation(TranslateTransform.YProperty, slideUp);
    }

    private void NavigateStart_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 0;

    private void NavigateSettings_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 1;

    private void NavigateLogs_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 2;

    private void NavigateHelp_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 3;

    private void NavigateCredits_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 4;

    private async void InstallSandboxie_Click(object sender, RoutedEventArgs e)
    {
        InstallSandboxieButton.IsEnabled = false;
        using var animationCancellation = new CancellationTokenSource();
        var animationTask = AnimateInstallerButtonAsync(InstallSandboxieButton, animationCancellation.Token);
        AddLog("Запрошена загрузка и установка Sandboxie Plus.");
        try
        {
            var result = await new SandboxieInstallerService().DownloadAndLaunchAsync(
                status => AddLog($"Sandboxie Plus: {status}"));
            AddLog($"Sandboxie Plus {result.Version}: установщик запущен. Ожидание завершения установки...");
            using (result.Process)
            {
                await result.Process.WaitForExitAsync();
                int exitCode = result.Process.ExitCode;
                AddLog($"Установщик Sandboxie Plus завершил работу с кодом {exitCode}.");
                ShowToast(exitCode == 0 ? "Установка Sandboxie Plus завершена." : "Установщик Sandboxie Plus закрыт.", success: exitCode == 0);
                if (exitCode == 0)
                    SaveDetectedSandboxiePath();
            }
        }
        catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            AddLog("Пользователь отменил запрос UAC для установщика Sandboxie Plus.");
            ShowToast("Запуск установщика отменён.", success: false);
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка установки Sandboxie Plus: {exception}");
            ShowToast($"Не удалось установить Sandboxie Plus: {exception.Message}", success: false);
        }
        finally
        {
            animationCancellation.Cancel();
            await animationTask;
            InstallSandboxieButton.Content = "Скачать и установить Sandboxie Plus v1.19.1";
            InstallSandboxieButton.IsEnabled = true;
        }
    }

    private async void InstallObs_Click(object sender, RoutedEventArgs e)
    {
        InstallObsButton.IsEnabled = false;
        using var animationCancellation = new CancellationTokenSource();
        var animationTask = AnimateInstallerButtonAsync(InstallObsButton, animationCancellation.Token);
        AddLog("Запрошена загрузка и установка OBS Studio.");
        try
        {
            var result = await new ObsInstallerService().DownloadAndLaunchAsync(
                status => AddLog($"OBS Studio: {status}"));
            AddLog($"OBS Studio {result.Version}: установщик запущен. Ожидание завершения установки...");
            using (result.Process)
            {
                await result.Process.WaitForExitAsync();
                int exitCode = result.Process.ExitCode;
                AddLog($"Установщик OBS Studio завершил работу с кодом {exitCode}.");
                ShowToast(exitCode == 0 ? "Установка OBS Studio завершена." : "Установщик OBS Studio закрыт.", success: exitCode == 0);
                if (exitCode == 0)
                    SaveDetectedObsPath();
            }
        }
        catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            AddLog("Пользователь отменил запрос UAC для установщика OBS Studio.");
            ShowToast("Запуск установщика отменён.", success: false);
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка установки OBS Studio: {exception}");
            ShowToast($"Не удалось установить OBS Studio: {exception.Message}", success: false);
        }
        finally
        {
            animationCancellation.Cancel();
            await animationTask;
            InstallObsButton.Content = "Скачать и установить OBS Studio 33.0.3";
            InstallObsButton.IsEnabled = true;
        }
    }


    private async void InstallToolkit_Click(object sender, RoutedEventArgs e)
    {
        string configuredPath = CheatsPathTextBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (File.Exists(configuredPath))
            {
                ShowToast("Путь к PvZ Toolkit уже указан. Установка не требуется.", success: true);
                return;
            }

            AddLog($"Установка PvZ Toolkit не запущена: указанный путь не найден: {configuredPath}");
            ShowToast("Указанный путь к PvZ Toolkit не найден. Исправьте путь в настройках или очистите поле, чтобы установить Toolkit.", success: false);
            return;
        }

        InstallToolkitButton.IsEnabled = false;
        using var animationCancellation = new CancellationTokenSource();
        var animationTask = AnimateInstallerButtonAsync(InstallToolkitButton, animationCancellation.Token);
        AddLog("Запрошена загрузка и распаковка PvZ Toolkit.");
        try
        {
            var result = await new ToolkitInstallerService().DownloadAndExtractAsync(
                status => AddLog($"PvZ Toolkit: {status}"));

            bool hadUnsavedSettings = HasUnsavedSettings();
            _config.Cheats.Executable = result.ExecutablePath;
            _configService.Save(_config);
            CheatsPathTextBox.Text = result.ExecutablePath;

            if (!hadUnsavedSettings)
                _lastSavedSettingsSnapshot = CaptureSettingsSnapshot();

            UpdateSaveButtonState();
            AddLog($"PvZ Toolkit {result.Version} распакован: {result.ExecutablePath}");
            ShowToast("PvZ Toolkit установлен. Путь сохранён в настройках.", success: true);
        }
        catch (Exception exception)
        {
            AddLog($"Ошибка установки PvZ Toolkit: {exception}");
            ShowToast($"Не удалось установить PvZ Toolkit: {exception.Message}", success: false);
        }
        finally
        {
            animationCancellation.Cancel();
            await animationTask;
            InstallToolkitButton.Content = "Скачать и установить PvZ Toolkit v1.22.0";
            InstallToolkitButton.IsEnabled = true;
        }
    }

    private void SaveDetectedSandboxiePath()
    {
        string? detectedPath = InstalledApplicationLocator.FindSandboxieDirectory();
        if (string.IsNullOrWhiteSpace(detectedPath))
        {
            AddLog("Автоопределение Sandboxie Plus: папка с Start.exe и SbieIni.exe не найдена.");
            return;
        }

        if (string.Equals(SandboxiePathTextBox.Text.Trim(), detectedPath, StringComparison.OrdinalIgnoreCase))
            return;

        bool hadUnsavedSettings = HasUnsavedSettings();
        _config.Sandboxie.Path = detectedPath;
        _configService.Save(_config);
        SandboxiePathTextBox.Text = detectedPath;
        if (!hadUnsavedSettings)
            _lastSavedSettingsSnapshot = CaptureSettingsSnapshot();
        UpdateSaveButtonState();
        AddLog($"Путь к Sandboxie Plus автоматически определён и сохранён: {detectedPath}");
    }

    private void SaveDetectedObsPath()
    {
        string? detectedPath = InstalledApplicationLocator.FindObsExecutable();
        if (string.IsNullOrWhiteSpace(detectedPath))
        {
            AddLog("Автоопределение OBS Studio: obs64.exe не найден.");
            return;
        }

        if (string.Equals(ObsPathTextBox.Text.Trim(), detectedPath, StringComparison.OrdinalIgnoreCase))
            return;

        bool hadUnsavedSettings = HasUnsavedSettings();
        _config.Obs.Executable = detectedPath;
        _configService.Save(_config);
        ObsPathTextBox.Text = detectedPath;
        if (!hadUnsavedSettings)
            _lastSavedSettingsSnapshot = CaptureSettingsSnapshot();
        UpdateSaveButtonState();
        AddLog($"Путь к OBS Studio автоматически определён и сохранён: {detectedPath}");
    }

    private async Task AnimateInstallerButtonAsync(Button button, CancellationToken cancellationToken)
    {
        int dots = 1;
        try
        {
            while (true)
            {
                button.Content = $"Установка{new string('.', dots)}";
                await Task.Delay(400, cancellationToken);
                dots = dots % 3 + 1;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Animation ends when the installer closes or the launch is cancelled.
        }
    }

    private void OfficialSiteLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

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
        CreditsNavButton.Tag = selectedIndex == 4 ? "Active" : null;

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

    private void ShowAppDialog(string title, string message)
    {
        AppDialogTitle.Text = title;
        AppDialogMessage.Text = message;
        AppDialogOverlay.Visibility = Visibility.Visible;
        AppDialogOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        AppDialogOverlay.Opacity = 0;
        AppDialogOverlay.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        AppDialogCard.RenderTransform = new ScaleTransform(0.96, 0.96);
        if (AppDialogCard.RenderTransform is ScaleTransform scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(210))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(210))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private void HideAppDialog()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => AppDialogOverlay.Visibility = Visibility.Collapsed;
        AppDialogOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void AppDialogClose_Click(object sender, RoutedEventArgs e) => HideAppDialog();

    private Task<bool> ShowShutdownRecordingDialogAsync(string message)
    {
        ShutdownRecordingMessage.Text = message;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _shutdownRecordingDialogCompletion = completion;

        ShutdownRecordingOverlay.Visibility = Visibility.Visible;
        ShutdownRecordingOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        ShutdownRecordingOverlay.Opacity = 0;
        ShutdownRecordingOverlay.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        ShutdownRecordingDialogCard.RenderTransform = new ScaleTransform(0.96, 0.96);
        if (ShutdownRecordingDialogCard.RenderTransform is ScaleTransform scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(210))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(210))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        return completion.Task;
    }

    private void CompleteShutdownRecordingDialog(bool force)
    {
        var completion = _shutdownRecordingDialogCompletion;
        _shutdownRecordingDialogCompletion = null;

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => ShutdownRecordingOverlay.Visibility = Visibility.Collapsed;
        ShutdownRecordingOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
        completion?.TrySetResult(force);
    }

    private void ShutdownRecordingForce_Click(object sender, RoutedEventArgs e)
        => CompleteShutdownRecordingDialog(true);

    private void ShutdownRecordingCancel_Click(object sender, RoutedEventArgs e)
        => CompleteShutdownRecordingDialog(false);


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
            LoadingLogText.Text = message;
        }
    }

    private void BeginProgress(int totalSteps)
    {
        _operationFinalStatus = string.Empty;
        _progressTotalSteps = Math.Max(1, totalSteps);
        _progressCompletedSteps = 0;
        SetProgress(0);
    }

    private void AdvanceProgress()
    {
        if (_progressTotalSteps <= 0)
            return;

        _progressCompletedSteps = Math.Min(_progressCompletedSteps + 1, _progressTotalSteps);
        SetProgress(100.0 * _progressCompletedSteps / _progressTotalSteps);
    }

    private void AdvanceProgressFromAnyThread()
    {
        if (Dispatcher.CheckAccess())
            AdvanceProgress();
        else
            Dispatcher.BeginInvoke(new Action(AdvanceProgress));
    }

    private void SetStatus(string status, string stage)
    {
        if (_isOperationRunning)
        {
            ProgressStageText.Text = _lastLogMessage;
            LoadingLogText.Text = _lastLogMessage;
        }
    }

    private void SetProgress(double value)
    {
        value = Math.Clamp(value, OperationProgress.Minimum, OperationProgress.Maximum);
        if (_isOperationRunning && value >= 99.9)
            _operationFinalStatus = "Процесс завершен";
        double currentValue = OperationProgress.Value;
        OperationProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);

        var animation = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = currentValue,
            To = value,
            Duration = TimeSpan.FromMilliseconds(Math.Clamp(Math.Abs(value - currentValue) * 12, 160, 360)),
            EasingFunction = new System.Windows.Media.Animation.QuadraticEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
            },
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
        };
        animation.Completed += (_, _) => OperationProgress.Value = value;
        OperationProgress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, animation);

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
        if (!_isOperationRunning && ProgressStageText is not null)
        {
            string finalStatus = !string.IsNullOrEmpty(_operationFinalStatus)
                ? _operationFinalStatus
                : e.NewValue >= 99.9 ? "Процесс завершен" : string.Empty;
            ProgressStageText.Text = finalStatus;
            if (LoadingLogText is not null)
                LoadingLogText.Text = finalStatus;
        }
    }

    private void UpdateLoadingRing(double value)
    {
        if (LoadingRingProgress is null)
            return;

        const double fallbackSize = 280;
        double width = LoadingRingProgress.ActualWidth > 0 ? LoadingRingProgress.ActualWidth : fallbackSize;
        double height = LoadingRingProgress.ActualHeight > 0 ? LoadingRingProgress.ActualHeight : fallbackSize;
        double centerX = width / 2;
        double centerY = height / 2;
        double radius = Math.Min(width, height) / 2 - 4;
        double angle = Math.Clamp(value, 0, 100) / 100.0 * 360.0;

        double startRadians = -Math.PI / 2;
        double endRadians = startRadians + Math.Min(angle, 359.99) * Math.PI / 180.0;
        var geometry = new System.Windows.Media.StreamGeometry();
        if (angle > 0.01)
        {
            var start = new Point(centerX + radius * Math.Cos(startRadians), centerY + radius * Math.Sin(startRadians));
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
        if (LoadingRingProgress is not null)
        {
            LoadingRingProgress.Stroke = new SolidColorBrush(
                System.Windows.Media.Color.FromRgb(12, 12, 12));
        }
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
        string finalStatus = !string.IsNullOrEmpty(_operationFinalStatus)
            ? _operationFinalStatus
            : OperationProgress.Value >= 99.9 ? "Процесс завершен" : string.Empty;
        ProgressStageText.Text = running ? _lastLogMessage : finalStatus;
        LoadingLogText.Text = running ? _lastLogMessage : finalStatus;


        if (running)
        {
            _loadingDotCount = -1;
            LoadingDotsText.Text = string.Empty;
            _loadingDotsTimer.Start();
            OperationProgress.BeginAnimation(RangeBase.ValueProperty, null);
            OperationProgress.Value = 0;
            UpdateLoadingRing(0);
        }
        else
        {
            _loadingDotsTimer.Stop();
            LoadingDotsText.Text = string.Empty;
            _progressTotalSteps = 0;
            _progressCompletedSteps = 0;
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
        RecordingToggleButton.IsEnabled = !running;
        ShutdownButton.IsEnabled = !running;
        CancelOperationButton.IsEnabled = running && !(_operationCts?.IsCancellationRequested ?? true);
        StartProcessButton.Opacity = running ? 0.52 : 1;
        RecordingToggleButton.Opacity = running ? 0.52 : 1;
        ShutdownButton.Opacity = running ? 0.52 : 1;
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
        BeginProgress(4 + _config.Game.Instances +
            (_config.Cheats.Enabled ? 1 + _config.Game.Instances : 0) +
            (_config.Obs.Enabled ? _config.Game.Instances : 0));
        CancellationToken token = _operationCts!.Token;
        AddLog("Запрошена подготовка песочниц Sandboxie.");
        SetStatus("Подготовка", "Проверка установки Sandboxie Plus");
        AddLog("Инициализация конфигурации и проверка доступности Sandboxie.");

        bool launchCompleted = false;
        try
        {
            var sandboxieService = new SandboxieService(_config.Sandboxie);
            AddLog("Проверка установки Sandboxie Plus...");
            await sandboxieService.CheckInstallationAsync(token);
            AddLog("Sandboxie отвечает. Проверяем службу и доступность API.");
            AdvanceProgress();
            AddLog("Установка Sandboxie найдена. Получение списка песочниц...");

            AddLog("Отправлен запрос списка существующих песочниц.");
            var existingBoxes = await sandboxieService.QueryBoxesAsync(token);
            AdvanceProgress();
            AddLog(existingBoxes.Count == 0
                ? "Существующие песочницы не обнаружены."
                : $"Найдено песочниц: {existingBoxes.Count}. " + string.Join(", ", existingBoxes));

            SetStatus("Подготовка", $"Создание/проверка {_config.Game.Instances} песочниц");
            AddLog($"Проверяем и при необходимости создаём {_config.Game.Instances} песочниц.");
            var sandboxes = await sandboxieService.EnsureSandboxesAsync(_config.Game.Instances, token);
            AdvanceProgress();
            AddLog("Список песочниц сформирован. Проверяем пути запуска.");
            AddLog($"Подготовка завершена. Готовы песочницы: {string.Join(", ", sandboxes)}");

            var gameService = new GameService(_config.Game, _config.Sandboxie);
            AddLog($"Проверка файла игры: {_config.Game.Executable}");
            await gameService.ValidateGameAsync();
            AdvanceProgress();

            SetStatus("Запуск игры", $"Запуск экземпляров: {sandboxes.Count}");
            AddLog("Начинаем последовательный запуск Plants vs. Zombies...");

            var results = await gameService.LaunchAllInstancesAsync(
                sandboxes,
                result =>
                {
                    AddLog(result.Success
                        ? $"[{result.Index}/{sandboxes.Count}] {result.BoxName}: команда запуска отправлена."
                        : $"[{result.Index}/{sandboxes.Count}] {result.BoxName}: ошибка запуска — {result.Error}");

                    AdvanceProgress();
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
                AdvanceProgress();

                SetStatus("Запуск читов", $"Запуск читов: {sandboxes.Count}");
                AddLog("Начинаем последовательный запуск читов...");

                var cheatResults = await cheatService.LaunchAllInstancesAsync(
                    sandboxes,
                    result =>
                    {
                        AddLog(result.Success
                            ? $"[Читы {result.Index}/{sandboxes.Count}] {result.BoxName}: команда запуска отправлена."
                            : $"[Читы {result.Index}/{sandboxes.Count}] {result.BoxName}: ошибка запуска — {result.Error}");

                        AdvanceProgress();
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
                AddLog("Запуск читов отключён в настройках.");
            }

            if (_config.Obs.Enabled)
            {
                if (string.IsNullOrWhiteSpace(_config.Obs.Executable))
                    throw new InvalidOperationException("OBS включён, но путь к OBS Studio не указан. Укажите путь в настройках.");
                var obsService = new ObsService(_config.Obs, _config.Sandboxie);
                SetStatus("Подготовка OBS", $"Запуск и настройка {sandboxes.Count} экземпляров");
                AddLog("Запускаем OBS в песочницах и полностью настраиваем сцены. Запись пока не запускается.");
                var obsResults = await obsService.PrepareAsync(
                    sandboxes, AddLog, token, _ => AdvanceProgressFromAnyThread());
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
            launchCompleted = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _operationFinalStatus = "Процесс прерван";
            SetStatus("Прервано", "Процесс остановлен по запросу пользователя");
            AddLog("Текущий процесс прерван пользователем.");
        }
        catch (Exception exception)
        {
            SetProgress(0);
            AddLog($"Ошибка запуска процесса: {exception.Message}");
            SetStatus("Ошибка", "Не удалось подготовить или запустить игру");
            ShowAppDialog("Ошибка запуска", exception.Message);
        }
        finally
        {
            SetOperationRunning(false);
        }

        if (launchCompleted && _config.Obs.Enabled && _config.Obs.AutoStartRecording)
        {
            AddLog("Автоматический запуск записи включён. Запускаем запись после завершения подготовки процессов...");
            RecordingToggle_Click(RecordingToggleButton, new RoutedEventArgs());
        }
    }

    private void UpdateRecordingButtonAppearance()
    {
        if (RecordingButtonLabel is null || RecordingAccent is null)
            return;

        RecordingButtonLabel.Text = _isRecording ? "ОСТАНОВИТЬ ЗАПИСЬ" : "НАЧАТЬ ЗАПИСЬ";
        var accent = _isRecording
            ? Color.FromRgb(231, 76, 60)
            : Color.FromRgb(40, 180, 99);
        RecordingButtonLabel.Foreground = Brushes.White;
        RecordingAccent.Background = new SolidColorBrush(accent);
        RecordingToggleButton.BorderThickness = new Thickness(1.5);
        RecordingToggleButton.BorderBrush = CreateMetallicAccentBrush(accent);
    }

    private static LinearGradientBrush CreateMetallicAccentBrush(Color accent)
    {
        var dark = Color.FromRgb(
            (byte)(accent.R * 0.55),
            (byte)(accent.G * 0.55),
            (byte)(accent.B * 0.55));
        var light = Color.FromRgb(
            (byte)Math.Min(255, accent.R + (255 - accent.R) * 0.55),
            (byte)Math.Min(255, accent.G + (255 - accent.G) * 0.55),
            (byte)Math.Min(255, accent.B + (255 - accent.B) * 0.55));

        return new LinearGradientBrush(
            new GradientStopCollection
            {
                new GradientStop(light, 0),
                new GradientStop(accent, 0.28),
                new GradientStop(dark, 0.52),
                new GradientStop(accent, 0.76),
                new GradientStop(light, 1)
            },
            new Point(0, 0),
            new Point(1, 1));
    }

    private async void RecordingToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isOperationRunning)
            return;

        if (!ApplySettingsFromUi())
        {
            AddLog(_isRecording
                ? "Остановка записей отменена: проверьте настройки."
                : "Запуск OBS отменён: проверьте настройки.");
            return;
        }

        if (!_config.Obs.Enabled)
        {
            AddLog(_isRecording
                ? "Остановка записей невозможна: OBS отключён в настройках."
                : "Запуск OBS отменён: OBS отключён в настройках.");
            return;
        }

        SetOperationRunning(true);
        BeginProgress(_config.Game.Instances);
        CancellationToken token = _operationCts!.Token;
        DispatcherTimer? uiHeartbeat = null;
        try
        {
            var names = Enumerable.Range(1, _config.Game.Instances)
                .Select(i => $"PvZ_{i}")
                .ToArray();
            var service = new ObsService(_config.Obs, _config.Sandboxie);

            if (_isRecording)
            {
                SetStatus("Остановка записи", "Подключение к экземплярам OBS");
                AddLog("Подключаемся к OBS и останавливаем все активные записи...");
                var results = await service.StopAndCollectAsync(
                    names, AddLog, token, _ => AdvanceProgressFromAnyThread());
                SetProgress(100);
                int saved = results.Count(x => x.Success);
                int errors = results.Count - saved;

                if (errors == 0)
                {
                    _isRecording = false;
                    UpdateRecordingButtonAppearance();
                }

                AddLog($"Сохранение записей завершено. Успешно: {saved}; ошибок: {errors}.");
                SetStatus(errors == 0 ? "Готово" : "Завершено с ошибками",
                    $"Видео сохранено: {saved}; ошибок: {errors}");
            }
            else
            {
                SetStatus("Запуск записи", $"Подключение к {names.Length} подготовленным экземплярам OBS");
                AddLog("Подключаемся к уже запущенным экземплярам OBS и отправляем только команду запуска записи...");

                var lastUiTick = Stopwatch.StartNew();
                uiHeartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                uiHeartbeat.Tick += (_, _) =>
                {
                    long delayMs = lastUiTick.ElapsedMilliseconds;
                    lastUiTick.Restart();
                    if (delayMs >= 1500)
                        AddLog($"ДИАГНОСТИКА UI: задержка Dispatcher {delayMs} мс во время запуска записи (поток {Environment.CurrentManagedThreadId}).");
                };
                uiHeartbeat.Start();
                AddLog($"ДИАГНОСТИКА UI: запуск записи выполняется в фоне; UI-поток {Environment.CurrentManagedThreadId}.");

                var results = await Task.Run(async () =>
                    await service.StartRecordingAsync(names, message =>
                    {
                        Dispatcher.BeginInvoke(new Action(() => AddLog(message)));
                    }, token, _ => AdvanceProgressFromAnyThread()), token);

                int started = results.Where(x => x.Success)
                    .Select(x => x.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                int errors = names.Length - started;

                if (started > 0)
                {
                    _isRecording = true;
                    UpdateRecordingButtonAppearance();
                }

                SetProgress(100);
                SetStatus(errors == 0 ? "Запись активна" : "Запись запущена с ошибками",
                    $"Активных записей: {started}; ошибок: {errors}");
                AddLog($"Итог запуска OBS: активных записей {started} из {names.Length}; ошибок {errors}.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _operationFinalStatus = "Процесс прерван";
            SetStatus("Прервано", "Процесс остановлен по запросу пользователя");
            AddLog("Текущий процесс прерван пользователем.");
        }
        catch (Exception exception)
        {
            SetProgress(0);
            AddLog($"Ошибка OBS: {exception.Message}");
            SetStatus("Ошибка OBS", _isRecording
                ? "Не удалось остановить или сохранить записи"
                : "Не удалось подключиться или запустить запись");
            ShowAppDialog("Ошибка OBS", exception.Message);
        }
        finally
        {
            uiHeartbeat?.Stop();
            SetOperationRunning(false);
        }
    }

    private async void Shutdown_Click(object sender, RoutedEventArgs e)
    {
        if (_isOperationRunning)
            return;

        // Для завершения процессов не нужны путь к игре и остальные настройки запуска.
        // Если текущие поля заполнены корректно, используем их; иначе сохраняем ранее загруженную конфигурацию.
        if (!ApplySettingsFromUi())
            AddLog("Некоторые поля настроек некорректны. Для завершения используются последние корректные настройки.");

        SetOperationRunning(true);
        CancellationToken token = _operationCts!.Token;

        try
        {
            var sandboxieService = new SandboxieService(_config.Sandboxie);

            SetProgress(0);
            AddLog("Запрошено полное завершение работы.");
            SetStatus("Завершение", "Поиск существующих PvZ-песочниц");

            await sandboxieService.CheckInstallationAsync(token);
            var names = await sandboxieService.QueryPvzSandboxNamesAsync(token);

            if (names.Count == 0)
            {
                SetProgress(100);
                SetStatus("Готово", "Запущенные PvZ-песочницы не найдены");
                AddLog("Sandboxie: песочницы с именами PvZ_1, PvZ_2 и т. д. не найдены. Другие песочницы не затронуты.");
                return;
            }

            BeginProgress(names.Count * (_config.Obs.Enabled ? 2 : 1) + 1);
            AddLog($"Найдено PvZ-песочниц: {names.Count}. Список: {string.Join(", ", names)}.");

            if (_config.Obs.Enabled &&
                !string.IsNullOrWhiteSpace(_config.Obs.Executable))
            {
                SetStatus("Завершение", "Проверка запущенных экземпляров OBS");
                string obsProcessName = System.IO.Path.GetFileNameWithoutExtension(_config.Obs.Executable);
                AddLog($"Проверяем, в каких PvZ-песочницах запущен {obsProcessName}.");

                var runningObsSandboxes = await sandboxieService.GetSandboxesRunningProcessAsync(
                    names, obsProcessName, AddLog, token);

                if (runningObsSandboxes.Count == 0)
                {
                    AddLog("Запущенные экземпляры OBS не обнаружены. Остановка записей пропущена.");
                }
                else
                {
                    SetStatus("Завершение", $"Остановка записей в {runningObsSandboxes.Count} экземплярах OBS");
                    var obsService = new ObsService(_config.Obs, _config.Sandboxie);
                    AddLog($"Найдено OBS: {string.Join(", ", runningObsSandboxes)}. Отправляем штатные команды остановки записи.");

                    var recordingResults = await obsService.StopActiveAndCollectAsync(
                        runningObsSandboxes, AddLog, token, _ => AdvanceProgressFromAnyThread());
                    var recordingErrors = recordingResults.Where(x => !x.Success).ToArray();

                    if (recordingErrors.Length > 0)
                    {
                        string details = string.Join(Environment.NewLine,
                            recordingErrors.Select(x => $"{x.Name}: {x.Error}"));
                        AddLog($"Не удалось штатно остановить запись в {recordingErrors.Length} экземплярах OBS.");

                        CancelOperationButton.IsEnabled = false;
                        bool forceShutdown;
                        try
                        {
                            forceShutdown = await ShowShutdownRecordingDialogAsync(
                                "Не удалось остановить запись во всех экземплярах OBS. Если продолжить, несохранённые видео могут быть потеряны."
                                + Environment.NewLine + Environment.NewLine + details);
                        }
                        finally
                        {
                            CancelOperationButton.IsEnabled = true;
                        }

                        if (!forceShutdown)
                        {
                            SetProgress(0);
                            SetStatus("Завершение отменено", "Программы оставлены запущенными");
                            AddLog("Пользователь отменил завершение работы. Остальные приложения не остановлены.");
                            return;
                        }

                        AddLog("Пользователь подтвердил завершение, несмотря на ошибки остановки записи.");
                    }
                    else
                    {
                        AddLog("Все записи OBS остановлены или уже были остановлены ранее.");
                    }
                }
            }
            else
            {
                AddLog("Штатная остановка OBS пропущена: OBS отключён или путь к нему не указан. Процессы в PvZ-песочницах всё равно будут завершены.");
            }

            SetStatus("Завершение", $"Остановка процессов в {names.Count} PvZ-песочницах");
            await sandboxieService.StopProcessesAsync(
                names, AddLog, token, _ => AdvanceProgressFromAnyThread());

            _isRecording = false;
            UpdateRecordingButtonAppearance();

            SetProgress(100);
            SetStatus("Завершено", "Процессы во всех PvZ-песочницах остановлены");
            AddLog("Завершение выполнено. Обрабатывались только найденные PvZ-песочницы; DefaultBox и остальные песочницы не затронуты.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _operationFinalStatus = "Процесс прерван";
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

}