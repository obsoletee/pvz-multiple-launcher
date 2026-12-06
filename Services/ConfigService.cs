using System.IO;
using System.Text.Json;
using PvzMultipleLauncher.Models;

namespace PvzMultipleLauncher.Services;

public class ConfigService
{
    private readonly string _configPath;

    private readonly JsonSerializerOptions _options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public ConfigService(string? configPath = null)
    {
        _configPath = configPath ?? Path.Combine(
            AppContext.BaseDirectory,
            "config.json"
        );
    }

    public string ConfigPath => _configPath;

    public LauncherConfig LoadOrCreate()
    {
        if (!File.Exists(_configPath))
        {
            var defaultConfig = new LauncherConfig();
            Save(defaultConfig);
            return defaultConfig;
        }

        return Load();
    }

    public LauncherConfig Load()
    {
        if (!File.Exists(_configPath))
        {
            throw new FileNotFoundException(
                $"Файл config.json не найден: {_configPath}."
            );
        }

        try
        {
            string json = File.ReadAllText(_configPath);

            var config = JsonSerializer.Deserialize<LauncherConfig>(
                json,
                _options
            );

            if (config is null)
            {
                throw new InvalidDataException(
                    "Файл config.json не содержит корректную конфигурацию."
                );
            }

            MigrateLegacyDelayValues(config);
            Validate(config);
            return config;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Не удалось разобрать config.json: {exception.Message}",
                exception
            );
        }
    }

    public void Save(LauncherConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Validate(config);

        string? directory = Path.GetDirectoryName(_configPath);

        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(config, _options);
        string temporaryPath = _configPath + ".tmp";

        File.WriteAllText(temporaryPath, json);

        if (File.Exists(_configPath))
        {
            File.Replace(temporaryPath, _configPath, null);
        }
        else
        {
            File.Move(temporaryPath, _configPath);
        }
    }

    private static void MigrateLegacyDelayValues(LauncherConfig config)
    {
        // Previous versions stored delay in milliseconds; convert those values to seconds.
        if (config.LaunchDelay > 60) config.LaunchDelay /= 1000d;
        if (config.Game is not null && config.Game.LaunchDelay > 60) config.Game.LaunchDelay /= 1000d;
        if (config.Cheats is not null && config.Cheats.LaunchDelay > 60) config.Cheats.LaunchDelay /= 1000d;
        if (config.Obs is not null && config.Obs.LaunchDelay > 60) config.Obs.LaunchDelay /= 1000d;
    }

    private static bool IsValidDelay(double seconds) =>
        double.IsFinite(seconds) && seconds is >= 0 and <= 60;

    public static void Validate(LauncherConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.Sandboxie is null ||
            string.IsNullOrWhiteSpace(config.Sandboxie.Path))
        {
            throw new InvalidDataException("Не указан путь к Sandboxie Plus.");
        }

        if (config.Game is null)
            throw new InvalidDataException("Отсутствует секция game в конфигурации.");

        if (config.Game.Instances is < 1 or > 20)
            throw new InvalidDataException(
                "Количество экземпляров игры должно быть целым числом от 1 до 20."
            );

        if (!IsValidDelay(config.LaunchDelay) ||
            !IsValidDelay(config.Game.LaunchDelay))
            throw new InvalidDataException(
                "Задержка между запусками должна быть от 0 до 60 секунд."
            );

        if (config.Cheats is null)
            throw new InvalidDataException("Отсутствует секция cheats в конфигурации.");

        if (!IsValidDelay(config.Cheats.LaunchDelay))
            throw new InvalidDataException(
                "Задержка запуска читов должна быть от 0 до 60 секунд."
            );

        if (config.Obs is null)
            throw new InvalidDataException("Отсутствует секция obs в конфигурации.");

        if (!IsValidDelay(config.Obs.LaunchDelay))
            throw new InvalidDataException(
                "Задержка запуска OBS должна быть от 0 до 60 секунд."
            );

        // OBS path is optional in saved settings. It is required only when an OBS operation starts.
        if (!config.Obs.Enabled)
            return;

        if (config.Obs.BatchSize < 1)
            throw new InvalidDataException(
                "Размер пакета OBS должен быть целым числом больше нуля."
            );

        if (config.Obs.BasePort < 1 ||
            config.Obs.BasePort + config.Game.Instances - 1 > 65535)
        {
            throw new InvalidDataException("Некорректный диапазон портов OBS.");
        }

        if (string.IsNullOrWhiteSpace(config.Obs.Password))
            throw new InvalidDataException("Не указан пароль WebSocket OBS.");


    }
}
