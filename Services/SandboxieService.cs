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

    public async Task<IReadOnlyList<string>> QueryPvzSandboxNamesAsync(
        CancellationToken cancellationToken = default)
    {
        var boxes = await QueryBoxesAsync(cancellationToken);

        return boxes
            .Where(name =>
                name.StartsWith("PvZ_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name.AsSpan(4), out int instanceNumber) &&
                instanceNumber > 0)
            .OrderBy(name => int.Parse(name.AsSpan(4)))
            .ToArray();
    }

    public async Task<IReadOnlyList<string>> GetSandboxesRunningProcessAsync(
        IReadOnlyList<string> sandboxNames,
        string processName,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sandboxNames);
        if (string.IsNullOrWhiteSpace(processName))
            throw new ArgumentException("Не указано имя процесса для проверки.", nameof(processName));

        string expectedName = Path.GetFileNameWithoutExtension(processName);
        var running = new List<string>();

        foreach (string box in sandboxNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await RunProcessAsync(_startPath, [$"/box:{box}", "/listpids"], cancellationToken);
            string[] lines = result.StandardOutput
                .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (lines.Length == 0 || !int.TryParse(lines[0], out int processCount) || processCount < 0 ||
                lines.Length - 1 < processCount)
            {
                throw new InvalidOperationException(
                    $"Sandboxie не вернул корректный список процессов песочницы {box}. Завершение отменено для безопасности.");
            }

            bool found = false;
            foreach (string line in lines.Skip(1).Take(processCount))
            {
                if (!int.TryParse(line, out int processId) || processId <= 0)
                    throw new InvalidOperationException($"Sandboxie вернул некорректный PID в песочнице {box}: {line}");

                try
                {
                    using var process = Process.GetProcessById(processId);
                    if (process.ProcessName.Equals(expectedName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
                catch (Exception exception) when (
                    exception is ArgumentException or InvalidOperationException)
                {
                    // Процесс мог завершиться между получением списка PID и проверкой.
                }
            }

            if (found)
            {
                running.Add(box);
                log?.Invoke($"Sandboxie {box}: найден запущенный процесс {expectedName}.");
            }
            else
            {
                log?.Invoke($"Sandboxie {box}: процесс {expectedName} не запущен.");
            }
        }

        return running;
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

    public async Task StopProcessesAsync(
        IReadOnlyList<string> sandboxNames,
        Action<string>? log = null,
        CancellationToken cancellationToken = default,
        Action<string>? onSandboxCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(sandboxNames);
        if (sandboxNames.Count == 0)
            throw new ArgumentException("Список песочниц пуст.", nameof(sandboxNames));

        await CheckInstallationAsync(cancellationToken);

        var existing = (await QueryBoxesAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var targets = sandboxNames
            .Where(name => existing.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (string name in sandboxNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (existing.Contains(name))
            {
                log?.Invoke($"Sandboxie {name}: отправляем запрос на завершение всех процессов.");
                await RunProcessAsync(_startPath, [$"/box:{name}", "/terminate"], cancellationToken);
                log?.Invoke($"Sandboxie {name}: запрос на завершение процессов выполнен.");
            }

            onSandboxCompleted?.Invoke(name);
        }

        log?.Invoke(targets.Length == 0
            ? "Sandboxie: среди указанных песочниц не найдено существующих."
            : $"Sandboxie: запросы на завершение отправлены для {targets.Length} песочниц: {string.Join(", ", targets)}. Конфигурация и файлы песочниц не изменялись.");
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
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* Процесс мог завершиться одновременно с отменой. */ }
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
