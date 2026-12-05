using System.Diagnostics;
using System.IO;
using PvzMultipleLauncher.Models;

namespace PvzMultipleLauncher.Services;

public sealed class SandboxieService
{
    private readonly SandboxieSettings _settings;
    private readonly string _sbieIniPath;
    private readonly string _startPath;

    public SandboxieService(SandboxieSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;

        if (string.IsNullOrWhiteSpace(settings.Path))
            throw new ArgumentException("Не указан путь к Sandboxie Plus.", nameof(settings));

        _sbieIniPath = Path.Combine(settings.Path, "SbieIni.exe");
        _startPath = Path.Combine(settings.Path, "Start.exe");
    }

    public async Task CheckInstallationAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_settings.Path))
            throw new DirectoryNotFoundException($"Папка Sandboxie Plus не найдена: {_settings.Path}");

        if (!File.Exists(_sbieIniPath))
            throw new FileNotFoundException("Не найден SbieIni.exe.", _sbieIniPath);

        if (!File.Exists(_startPath))
            throw new FileNotFoundException("Не найден Start.exe.", _startPath);

        await RunProcessAsync(_sbieIniPath, ["query", "/boxes", "*"], cancellationToken);
    }

    public async Task<IReadOnlyList<string>> QueryBoxesAsync(
        CancellationToken cancellationToken = default)
    {
        var result = await RunProcessAsync(
            _sbieIniPath,
            ["query", "/boxes", "*"],
            cancellationToken
        );

        return result.StandardOutput
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyList<string>> EnsureSandboxesAsync(
        int instances,
        CancellationToken cancellationToken = default)
    {
        if (instances < 1)
            throw new ArgumentOutOfRangeException(nameof(instances), "Количество песочниц должно быть больше нуля.");

        await CheckInstallationAsync(cancellationToken);

        var existingBoxes = (await QueryBoxesAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var expectedNames = Enumerable.Range(1, instances)
            .Select(index => $"PvZ_{index}")
            .ToArray();

        foreach (string name in expectedNames)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (existingBoxes.Contains(name))
                continue;

            await RunProcessAsync(_sbieIniPath, ["set", name, "Enabled", "y"], cancellationToken);

            var updatedBoxes = await QueryBoxesAsync(cancellationToken);
            if (!updatedBoxes.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Sandboxie не подтвердил создание песочницы {name}.");

            existingBoxes.Add(name);
        }

        return expectedNames;
    }

    public async Task RemoveSandboxesAsync(
        IReadOnlyList<string> sandboxNames,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sandboxNames);
        if (sandboxNames.Count == 0)
            throw new ArgumentException("Список песочниц пуст.", nameof(sandboxNames));

        var existing = (await QueryBoxesAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = sandboxNames.Where(existing.Contains).ToArray();

        foreach (string name in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            log?.Invoke($"Sandboxie {name}: завершаем все процессы в песочнице.");
            await RunProcessAsync(_startPath, [$"/box:{name}", "/terminate"], cancellationToken);
            await Task.Delay(1500, cancellationToken);
        }

        foreach (string name in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            log?.Invoke($"Sandboxie {name}: отправляем содержимое на удаление.");
            await RunProcessAsync(_startPath, [$"/box:{name}", "delete_sandbox_phase1"], cancellationToken);
        }

        if (targets.Length > 0)
        {
            log?.Invoke("Sandboxie: запускаем финальную фазу удаления содержимого.");
            await RunProcessAsync(_startPath, ["delete_sandbox_phase2"], cancellationToken);
        }

        foreach (string name in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            log?.Invoke($"Sandboxie {name}: удаляем конфигурацию песочницы.");
            await RunProcessAsync(_sbieIniPath, ["set", name, "*", ""], cancellationToken);
        }

        var remaining = await QueryBoxesAsync(cancellationToken);
        var notRemoved = targets.Where(remaining.Contains).ToArray();
        if (notRemoved.Length > 0)
            throw new InvalidOperationException(
                "Sandboxie не подтвердил удаление конфигураций: " + string.Join(", ", notRemoved));

        log?.Invoke($"Sandboxie: удалены песочницы: {(targets.Length == 0 ? "нет" : string.Join(", ", targets))}.");
    }

    private static async Task<ProcessResult> RunProcessAsync(
        string executablePath,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
                throw new InvalidOperationException($"Не удалось запустить процесс: {executablePath}");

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

                throw new TimeoutException(
                    $"Превышено время ожидания ответа от {Path.GetFileName(executablePath)}."
                );
            }

            string standardOutput = await outputTask;
            string standardError = await errorTask;

            if (process.ExitCode != 0)
            {
                string details = string.IsNullOrWhiteSpace(standardError)
                    ? standardOutput
                    : standardError;

                throw new InvalidOperationException(
                    $"{Path.GetFileName(executablePath)} завершился с кодом {process.ExitCode}. {details.Trim()}"
                );
            }

            return new ProcessResult(standardOutput, standardError);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is not InvalidOperationException &&
            exception is not TimeoutException)
        {
            throw new InvalidOperationException(
                $"Ошибка выполнения {Path.GetFileName(executablePath)}: {exception.Message}",
                exception
            );
        }
    }

    private sealed record ProcessResult(string StandardOutput, string StandardError);
}
