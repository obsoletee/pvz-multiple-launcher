using System.Diagnostics;
using System.IO;
using PvzMultipleLauncher.Models;

namespace PvzMultipleLauncher.Services;

public sealed class GameService
{
    private readonly GameSettings _gameSettings;
    private readonly SandboxieSettings _sandboxieSettings;

    public GameService(GameSettings gameSettings, SandboxieSettings sandboxieSettings)
    {
        ArgumentNullException.ThrowIfNull(gameSettings);
        ArgumentNullException.ThrowIfNull(sandboxieSettings);

        _gameSettings = gameSettings;
        _sandboxieSettings = sandboxieSettings;
    }

    public Task ValidateGameAsync()
    {
        if (string.IsNullOrWhiteSpace(_gameSettings.Executable))
            throw new InvalidOperationException("Не указан путь к исполняемому файлу игры.");

        if (!File.Exists(_gameSettings.Executable))
            throw new FileNotFoundException("Файл Plants vs. Zombies не найден.", _gameSettings.Executable);

        if (_gameSettings.LaunchDelay < 0)
            throw new InvalidOperationException("Задержка между запусками не может быть отрицательной.");

        string startPath = Path.Combine(_sandboxieSettings.Path, "Start.exe");
        if (!File.Exists(startPath))
            throw new FileNotFoundException("Не найден Start.exe.", startPath);

        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<GameLaunchResult>> LaunchAllInstancesAsync(
        IReadOnlyList<string> sandboxNames,
        Action<GameLaunchResult>? onInstanceCompleted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sandboxNames);

        if (sandboxNames.Count == 0)
            throw new ArgumentException("Список песочниц пуст.", nameof(sandboxNames));

        await ValidateGameAsync();

        var results = new List<GameLaunchResult>(sandboxNames.Count);

        for (int index = 0; index < sandboxNames.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string boxName = sandboxNames[index];
            GameLaunchResult result;

            try
            {
                await LaunchInstanceAsync(boxName, cancellationToken);
                result = new GameLaunchResult(index + 1, boxName, true, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                result = new GameLaunchResult(index + 1, boxName, false, exception.Message);
            }

            results.Add(result);
            onInstanceCompleted?.Invoke(result);

            if (index < sandboxNames.Count - 1 && _gameSettings.LaunchDelay > 0)
                await Task.Delay(TimeSpan.FromSeconds(_gameSettings.LaunchDelay), cancellationToken);
        }

        return results;
    }

    private async Task LaunchInstanceAsync(string boxName, CancellationToken cancellationToken)
    {
        string gamePath = Path.GetFullPath(_gameSettings.Executable);
        string gameDirectory = Path.GetDirectoryName(gamePath)
            ?? throw new InvalidOperationException("Не удалось определить папку игры.");

        string startPath = Path.Combine(_sandboxieSettings.Path, "Start.exe");

        var startInfo = new ProcessStartInfo
        {
            FileName = startPath,
            WorkingDirectory = gameDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add($"/box:{boxName}");
        startInfo.ArgumentList.Add(gamePath);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Sandboxie не удалось запустить команду игры.");

            Task<string> outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); }
                catch { /* Процесс мог завершиться одновременно с отменой. */ }

                throw new TimeoutException($"Истекло время ожидания запуска игры в {boxName}.");
            }

            string standardOutput = await outputTask;
            string standardError = await errorTask;

            if (process.ExitCode != 0)
            {
                string details = string.IsNullOrWhiteSpace(standardError)
                    ? standardOutput
                    : standardError;

                throw new InvalidOperationException(
                    $"Start.exe завершился с кодом {process.ExitCode}. {details.Trim()}"
                );
            }
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* Процесс мог завершиться одновременно с отменой. */ }
            throw;
        }
        catch (Exception exception) when (
            exception is not InvalidOperationException &&
            exception is not TimeoutException)
        {
            throw new InvalidOperationException(
                $"Ошибка запуска игры в {boxName}: {exception.Message}",
                exception
            );
        }
    }
}

public sealed record GameLaunchResult(
    int Index,
    string BoxName,
    bool Success,
    string? Error
);
