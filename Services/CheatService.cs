using System.Diagnostics;
using System.IO;
using PvzMultipleLauncher.Models;

namespace PvzMultipleLauncher.Services;

public sealed class CheatService
{
    private readonly CheatsSettings _cheatsSettings;
    private readonly SandboxieSettings _sandboxieSettings;

    public CheatService(CheatsSettings cheatsSettings, SandboxieSettings sandboxieSettings)
    {
        ArgumentNullException.ThrowIfNull(cheatsSettings);
        ArgumentNullException.ThrowIfNull(sandboxieSettings);

        _cheatsSettings = cheatsSettings;
        _sandboxieSettings = sandboxieSettings;
    }

    public Task ValidateCheatAsync()
    {
        if (!_cheatsSettings.Enabled)
            return Task.CompletedTask;

        if (string.IsNullOrWhiteSpace(_cheatsSettings.Executable))
            throw new InvalidOperationException("Не указан путь к исполняемому файлу чита.");

        if (!File.Exists(_cheatsSettings.Executable))
            throw new FileNotFoundException("Файл чита не найден.", _cheatsSettings.Executable);

        if (_cheatsSettings.LaunchDelay < 0)
            throw new InvalidOperationException("Задержка между запусками читов не может быть отрицательной.");

        string startPath = Path.Combine(_sandboxieSettings.Path, "Start.exe");
        if (!File.Exists(startPath))
            throw new FileNotFoundException("Не найден Start.exe.", startPath);

        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<CheatLaunchResult>> LaunchAllInstancesAsync(
        IReadOnlyList<string> sandboxNames,
        Action<CheatLaunchResult>? onInstanceCompleted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sandboxNames);

        if (!_cheatsSettings.Enabled)
            return [];

        if (sandboxNames.Count == 0)
            throw new ArgumentException("Список песочниц пуст.", nameof(sandboxNames));

        await ValidateCheatAsync();

        var results = new List<CheatLaunchResult>(sandboxNames.Count);

        for (int index = 0; index < sandboxNames.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string boxName = sandboxNames[index];
            CheatLaunchResult result;

            try
            {
                await LaunchInstanceAsync(boxName, cancellationToken);
                result = new CheatLaunchResult(index + 1, boxName, true, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                result = new CheatLaunchResult(index + 1, boxName, false, exception.Message);
            }

            results.Add(result);
            onInstanceCompleted?.Invoke(result);

            if (index < sandboxNames.Count - 1 && _cheatsSettings.LaunchDelay > 0)
                await Task.Delay(TimeSpan.FromSeconds(_cheatsSettings.LaunchDelay), cancellationToken);
        }

        return results;
    }

    private async Task LaunchInstanceAsync(string boxName, CancellationToken cancellationToken)
    {
        string cheatPath = Path.GetFullPath(_cheatsSettings.Executable);
        string cheatDirectory = Path.GetDirectoryName(cheatPath)
            ?? throw new InvalidOperationException("Не удалось определить папку чита.");

        string startPath = Path.Combine(_sandboxieSettings.Path, "Start.exe");

        var startInfo = new ProcessStartInfo
        {
            FileName = startPath,
            WorkingDirectory = cheatDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add($"/box:{boxName}");
        startInfo.ArgumentList.Add(cheatPath);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Sandboxie не удалось запустить чит.");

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

                throw new TimeoutException($"Истекло время ожидания запуска чита в {boxName}.");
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
                $"Ошибка запуска чита в {boxName}: {exception.Message}",
                exception
            );
        }
    }
}

public sealed record CheatLaunchResult(
    int Index,
    string BoxName,
    bool Success,
    string? Error
);
