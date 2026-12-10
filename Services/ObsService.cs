using System.IO;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PvzMultipleLauncher.Models;

namespace PvzMultipleLauncher.Services;

public sealed class ObsService
{
    private readonly ObsSettings _settings;
    private readonly SandboxieSettings _sandboxie;
    private readonly string _startExe;
    private readonly List<ObsInstance> _instances = [];

    public ObsService(ObsSettings settings, SandboxieSettings sandboxie)
    {
        _settings = settings;
        _sandboxie = sandboxie;
        _startExe = Path.Combine(sandboxie.Path, "Start.exe");
    }

    public async Task<IReadOnlyList<ObsInstanceResult>> PrepareAsync(
        IReadOnlyList<string> sandboxNames,
        Action<string>? log = null,
        CancellationToken cancellationToken = default,
        Action<ObsInstanceResult>? onInstanceCompleted = null)
    {
        Validate(sandboxNames, requireExecutable: true, requireStartExe: true);
        var allResults = new List<ObsInstanceResult>();
        int batchSize = _settings.BatchSize;
        int totalBatches = (int)Math.Ceiling((double)sandboxNames.Count / batchSize);

        for (int offset = 0; offset < sandboxNames.Count; offset += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = sandboxNames.Skip(offset).Take(batchSize).ToArray();
            int batchNumber = offset / batchSize + 1;
            log?.Invoke($"OBS: подготовка пакета {batchNumber}/{totalBatches}: {string.Join(", ", batch)}");

            var results = await Task.WhenAll(batch.Select(async name =>
            {
                int index = Array.IndexOf(sandboxNames.ToArray(), name);
                int port = _settings.BasePort + index;
                string password = $"{_settings.Password}_{index + 1}";
                var client = new ObsWebSocketClient(name, log);

                try
                {
                    log?.Invoke($"OBS {name}: создаём папку записи и проверяем OpenFilePath.");
                    await ConfigureRecordingAccessAsync(name, cancellationToken);

                    log?.Invoke($"OBS {name}: проверяем, запущен ли WebSocket на порту {port}.");
                    bool connected = false;
                    try
                    {
                        await client.ConnectWithRetryAsync(port, password, name, log, cancellationToken, 2, 250);
                        connected = true;
                        log?.Invoke($"OBS {name}: уже запущен, повторный запуск не требуется.");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        log?.Invoke($"OBS {name}: действующего подключения нет ({ex.Message}). Запускаем новый экземпляр.");
                    }

                    if (!connected)
                    {
                        await LaunchObsAsync(name, port, password, log, cancellationToken);
                        if (_settings.LaunchDelay > 0)
                            await Task.Delay(TimeSpan.FromSeconds(_settings.LaunchDelay), cancellationToken);
                        await client.ConnectWithRetryAsync(port, password, name, log, cancellationToken);
                    }

                    await ConfigureInstanceAsync(client, name, log, cancellationToken);
                    log?.Invoke($"OBS {name}: полностью подготовлен; запись пока не запускалась.");
                    var result = new ObsInstanceResult(name, true, null);
                    onInstanceCompleted?.Invoke(result);
                    return result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"OBS {name}: ошибка подготовки — {ex.Message}");
                    var result = new ObsInstanceResult(name, false, ex.Message);
                    onInstanceCompleted?.Invoke(result);
                    return result;
                }
                finally
                {
                    await client.DisposeAsync();
                }
            }));

            allResults.AddRange(results);
            var failed = results.Where(x => !x.Success).ToArray();
            if (failed.Length > 0)
            {
                throw new InvalidOperationException(
                    $"Подготовка OBS остановлена на пакете {batchNumber}/{totalBatches}. " +
                    string.Join(" | ", failed.Select(x => $"{x.Name}: {x.Error}")));
            }

            log?.Invoke($"OBS: пакет {batchNumber}/{totalBatches} успешно подготовлен.");
        }

        log?.Invoke("Все экземпляры OBS запущены и настроены. Запись ожидает отдельной команды.");
        return allResults;
    }

    public async Task<IReadOnlyList<ObsInstanceResult>> StartRecordingAsync(
        IReadOnlyList<string> sandboxNames,
        Action<string>? log = null,
        CancellationToken cancellationToken = default,
        Action<ObsInstanceResult>? onInstanceCompleted = null)
    {
        Validate(sandboxNames, requireExecutable: false, requireStartExe: false);
        // Не создаём десятки одновременных WebSocket-сессий: это может перегружать OBS.
        using var semaphore = new SemaphoreSlim(2, 2);
        var results = await Task.WhenAll(sandboxNames.Select(async (name, index) =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
            int instanceNumber = name.StartsWith("PvZ_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name["PvZ_".Length..], out int parsedNumber) && parsedNumber > 0
                    ? parsedNumber
                    : index + 1;
            int port = _settings.BasePort + instanceNumber - 1;
            string password = $"{_settings.Password}_{instanceNumber}";
            await using var client = new ObsWebSocketClient(name, log);

            try
            {
                log?.Invoke($"OBS {name}: подключаемся к уже запущенному экземпляру на порту {port}.");
                await client.ConnectWithRetryAsync(port, password, name, log, cancellationToken, 10, 500);
                var instanceTimer = Stopwatch.StartNew();
                log?.Invoke($"OBS {name}: WebSocket подключён; проверяем состояние записи (поток {Environment.CurrentManagedThreadId}).");
                var statusTimer = Stopwatch.StartNew();
                var status = await client.CallAsync("GetRecordStatus", cancellationToken: cancellationToken);
                bool initiallyActive = status["outputActive"]?.GetValue<bool>() == true;
                log?.Invoke($"OBS {name}: GetRecordStatus завершён за {statusTimer.ElapsedMilliseconds} мс; outputActive={initiallyActive}.");
                if (initiallyActive)
                {
                    log?.Invoke($"OBS {name}: запись уже активна.");
                    var result = new ObsInstanceResult(name, true, null);
                    onInstanceCompleted?.Invoke(result);
                    return result;
                }

                try
                {
                    var startTimer = Stopwatch.StartNew();
                    log?.Invoke($"OBS {name}: отправляем StartRecord (прошло {instanceTimer.ElapsedMilliseconds} мс с начала операции; поток {Environment.CurrentManagedThreadId}).");
                    await client.CallAsync("StartRecord", cancellationToken: cancellationToken);
                    log?.Invoke($"OBS {name}: StartRecord успешно завершён за {startTimer.ElapsedMilliseconds} мс.");
                }
                catch (Exception qsvError) when (qsvError is not OperationCanceledException)
                {
                    log?.Invoke($"OBS {name}: StartRecord завершился ошибкой через {instanceTimer.ElapsedMilliseconds} мс: {qsvError.GetType().Name}: {qsvError.Message}");
                    var encoder = await client.CallAsync("GetProfileParameter", new
                    {
                        parameterCategory = "SimpleOutput",
                        parameterName = "RecEncoder"
                    }, cancellationToken);

                    string? selectedEncoder = encoder["parameterValue"]?.GetValue<string>();
                    if (!string.Equals(selectedEncoder, "qsv", StringComparison.OrdinalIgnoreCase))
                        throw;

                    log?.Invoke($"OBS {name}: QSV не смог запустить запись ({qsvError.Message}). Переключаем этот экземпляр на x264 и повторяем запуск.");
                    await client.CallAsync("SetProfileParameter", new
                    {
                        parameterCategory = "SimpleOutput",
                        parameterName = "RecEncoder",
                        parameterValue = "x264"
                    }, cancellationToken);
                    var retryTimer = Stopwatch.StartNew();
                    log?.Invoke($"OBS {name}: повторно отправляем StartRecord с x264.");
                    await client.CallAsync("StartRecord", cancellationToken: cancellationToken);
                    log?.Invoke($"OBS {name}: повторный StartRecord с x264 завершён за {retryTimer.ElapsedMilliseconds} мс.");
                }

                for (int attempt = 1; attempt <= 30; attempt++)
                {
                    await Task.Delay(1000, cancellationToken);
                    statusTimer.Restart();
                    status = await client.CallAsync("GetRecordStatus", cancellationToken: cancellationToken);
                    bool outputActive = status["outputActive"]?.GetValue<bool>() == true;
                    if (attempt == 1 || attempt % 5 == 0 || outputActive)
                        log?.Invoke($"OBS {name}: проверка записи {attempt}/30 — outputActive={outputActive}, ответ API {statusTimer.ElapsedMilliseconds} мс, всего {instanceTimer.ElapsedMilliseconds} мс.");
                    if (outputActive)
                    {
                        log?.Invoke($"OBS {name}: запись подтверждена за {instanceTimer.ElapsedMilliseconds} мс.");
                        var inactiveResult = new ObsInstanceResult(name, true, null);
                        onInstanceCompleted?.Invoke(inactiveResult);
                        return inactiveResult;
                    }
                }

                log?.Invoke($"OBS {name}: тайм-аут подтверждения записи; общее время операции {instanceTimer.ElapsedMilliseconds} мс.");
                throw new TimeoutException("OBS не подтвердил запуск записи за 30 секунд.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log?.Invoke($"OBS {name}: не удалось запустить запись — {ex.Message}");
                var result = new ObsInstanceResult(name, false, ex.Message);
                onInstanceCompleted?.Invoke(result);
                return result;
            }
        }));

        return results;
    }

    public Task<IReadOnlyList<ObsInstanceResult>> StopAndCollectAsync(
        IReadOnlyList<string> sandboxNames,
        Action<string>? log = null,
        CancellationToken cancellationToken = default,
        Action<ObsInstanceResult>? onInstanceCompleted = null)
        => StopAndCollectCoreAsync(sandboxNames, false, log, cancellationToken, onInstanceCompleted);

    public Task<IReadOnlyList<ObsInstanceResult>> StopActiveAndCollectAsync(
        IReadOnlyList<string> sandboxNames,
        Action<string>? log = null,
        CancellationToken cancellationToken = default,
        Action<ObsInstanceResult>? onInstanceCompleted = null)
        => StopAndCollectCoreAsync(sandboxNames, true, log, cancellationToken, onInstanceCompleted);

    private async Task<IReadOnlyList<ObsInstanceResult>> StopAndCollectCoreAsync(
        IReadOnlyList<string> sandboxNames,
        bool allowInactive,
        Action<string>? log,
        CancellationToken cancellationToken,
        Action<ObsInstanceResult>? onInstanceCompleted)
    {
        Validate(sandboxNames, requireExecutable: false, requireStartExe: false);
        var results = await Task.WhenAll(sandboxNames.Select(async (name, index) =>
        {
            int instanceNumber = name.StartsWith("PvZ_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name["PvZ_".Length..], out int parsedNumber) && parsedNumber > 0
                    ? parsedNumber
                    : index + 1;
            int port = _settings.BasePort + instanceNumber - 1;
            string password = $"{_settings.Password}_{instanceNumber}";
            await using var client = new ObsWebSocketClient(name, log);
            try
            {
                await client.ConnectWithRetryAsync(port, password, name, log, cancellationToken, 3, 300);
                var status = await client.CallAsync("GetRecordStatus", cancellationToken: cancellationToken);
                if (status["outputActive"]?.GetValue<bool>() != true)
                {
                    if (allowInactive)
                    {
                        log?.Invoke($"OBS {name}: запись уже остановлена вручную.");
                        var inactiveResult = new ObsInstanceResult(name, true, null);
                        onInstanceCompleted?.Invoke(inactiveResult);
                        return inactiveResult;
                    }
                    throw new InvalidOperationException("Запись не активна; OBS не подтвердил файл для сохранения.");
                }

                var stopped = await client.CallAsync("StopRecord", cancellationToken: cancellationToken);
                string outputPath = stopped["outputPath"]?.GetValue<string>()
                    ?? throw new InvalidOperationException("OBS не вернул путь outputPath.");

                bool isStopped = false;
                for (int attempt = 1; attempt <= 60; attempt++)
                {
                    await Task.Delay(1000, cancellationToken);
                    var current = await client.CallAsync("GetRecordStatus", cancellationToken: cancellationToken);
                    if (current["outputActive"]?.GetValue<bool>() == false) { isStopped = true; break; }
                }
                if (!isStopped) throw new TimeoutException("OBS не подтвердил остановку записи за 60 секунд.");

                string source = ResolveSandboxedPath(name, outputPath);
                await WaitForStableFileAsync(source, cancellationToken);
                string targetDirectory = Path.GetFullPath(Path.Combine(_settings.RecordingPath, name));
                Directory.CreateDirectory(targetDirectory);
                string target = Path.Combine(targetDirectory, Path.GetFileName(outputPath));
                if (!Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    File.Copy(source, target, true);
                await WaitForStableFileAsync(target, cancellationToken);
                var file = new FileInfo(target);
                log?.Invoke($"{name}: видео сохранено — {target} ({file.Length / 1024d / 1024d:F2} MB)");
                var result = new ObsInstanceResult(name, true, null, target);
                onInstanceCompleted?.Invoke(result);
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log?.Invoke($"OBS {name}: ошибка остановки/сохранения — {ex.Message}");
                var result = new ObsInstanceResult(name, false, ex.Message);
                onInstanceCompleted?.Invoke(result);
                return result;
            }
            }
            finally
            {
                semaphore.Release();
            }
        }));
        return results;
    }

    private void Validate(IReadOnlyList<string> names, bool requireExecutable, bool requireStartExe)
    {
        if (!_settings.Enabled) throw new InvalidOperationException("OBS отключён в настройках.");
        if (requireExecutable && (string.IsNullOrWhiteSpace(_settings.Executable) || !File.Exists(_settings.Executable)))
            throw new FileNotFoundException("OBS включён, но путь к OBS Studio не указан или файл не найден.", _settings.Executable);
        if (requireStartExe && !File.Exists(_startExe)) throw new FileNotFoundException("Не найден Start.exe Sandboxie.", _startExe);
        if (string.IsNullOrWhiteSpace(_settings.Password)) throw new InvalidOperationException("Не задан пароль WebSocket OBS.");
        if (_settings.BatchSize < 1) throw new InvalidOperationException("Размер пакета OBS должен быть больше нуля.");
        if (_settings.BasePort < 1 || _settings.BasePort + names.Count - 1 > 65535)
            throw new InvalidOperationException("Диапазон портов OBS выходит за допустимые пределы.");
        if (!double.IsFinite(_settings.LaunchDelay) || _settings.LaunchDelay is < 0 or > 60) throw new InvalidOperationException("Задержка запуска OBS должна быть от 0 до 60 секунд.");
        if (names.Count == 0) throw new InvalidOperationException("Нет песочниц для запуска OBS.");
    }

    private async Task LaunchObsAsync(string box, int port, string password, Action<string>? log, CancellationToken token)
    {
        string obsPath = Path.GetFullPath(_settings.Executable);
        string boxPath = Path.Combine(_sandboxie.Root, Environment.UserName, box, "user", "current",
            "AppData", "Roaming", "obs-studio", "plugin_config", "obs-websocket", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(boxPath)!);
        var websocketConfig = new
        {
            alerts_enabled = false, auth_required = true, first_load = false,
            server_enabled = true, server_password = password, server_port = port
        };
        log?.Invoke($"OBS {box}: записываем WebSocket-конфигурацию (порт {port}) в {boxPath}.");
        await File.WriteAllTextAsync(boxPath, JsonSerializer.Serialize(websocketConfig, new JsonSerializerOptions { WriteIndented = true }), token);
        log?.Invoke($"OBS {box}: WebSocket-конфигурация сохранена.");
        await ConfigureRecordingAccessAsync(box, token);
        await DisablePreviewAsync(box, log, token);

        var start = new ProcessStartInfo
        {
            FileName = _startExe,
            WorkingDirectory = Path.GetDirectoryName(obsPath)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add($"/box:{box}");
        start.ArgumentList.Add(obsPath);
        start.ArgumentList.Add("--multi");
        log?.Invoke($"OBS {box}: запускаем {obsPath} через {_startExe} в песочнице {box}.");
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Не удалось запустить OBS в {box}.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* Процесс мог завершиться одновременно с отменой. */ }
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"Start.exe для OBS {box} не завершился за 30 секунд. Процесс не принудительно завершаем, чтобы не закрыть сам OBS.");
        }
        log?.Invoke($"OBS {box}: Start.exe завершился с кодом {process.ExitCode}.");
        if (process.ExitCode != 0) throw new InvalidOperationException($"Start.exe для OBS {box} завершился с кодом {process.ExitCode}.");
    }

    private async Task ConfigureRecordingAccessAsync(string box, CancellationToken token)
    {
        string sbieIni = Path.Combine(_sandboxie.Path, "SbieIni.exe");
        string recordingDirectory = Path.GetFullPath(Path.Combine(_settings.RecordingPath, box));
        Directory.CreateDirectory(recordingDirectory);
        string rule = $"obs64.exe,{recordingDirectory}\\";
        var query = new ProcessStartInfo
        {
            FileName = sbieIni,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        query.ArgumentList.Add("query");
        query.ArgumentList.Add(box);
        query.ArgumentList.Add("OpenFilePath");
        using var process = Process.Start(query) ?? throw new InvalidOperationException("Не удалось проверить OpenFilePath Sandboxie.");
        string output;
        string error;
        try
        {
            output = await process.StandardOutput.ReadToEndAsync(token);
            error = await process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* Процесс мог завершиться одновременно с отменой. */ }
            throw;
        }
        if (process.ExitCode != 0) throw new InvalidOperationException($"SbieIni query завершился с кодом {process.ExitCode}: {error}");
        string Normalize(string value) => value.Trim().Replace("/", "\\").TrimEnd('\\').ToLowerInvariant();
        if (output.Split(["\\r\\n", "\\n"], StringSplitOptions.RemoveEmptyEntries)
            .Any(line => Normalize(line).Contains(Normalize(rule), StringComparison.Ordinal)))
            return;

        var append = new ProcessStartInfo
        {
            FileName = sbieIni,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in new[] { "append", box, "OpenFilePath", rule })
            append.ArgumentList.Add(arg);
        using var appendProcess = Process.Start(append) ?? throw new InvalidOperationException("Не удалось добавить OpenFilePath Sandboxie.");
        try
        {
            await appendProcess.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            try { if (!appendProcess.HasExited) appendProcess.Kill(entireProcessTree: true); }
            catch { /* Процесс мог завершиться одновременно с отменой. */ }
            throw;
        }
        if (appendProcess.ExitCode != 0)
            throw new InvalidOperationException($"Не удалось разрешить OBS доступ к папке записей для {box}. {error}");
    }

    private async Task ConfigureInstanceAsync(ObsWebSocketClient client, string box, Action<string>? log, CancellationToken token)
    {
        string scene = $"PvZ_Recording_{box}";
        string input = $"PvZ_Window_{box}";
        var record = await WaitUntilObsReadyAsync(client, box, log, token);
        if (record["outputActive"]?.GetValue<bool>() == true)
            throw new InvalidOperationException($"OBS {box}: запись уже активна.");

        log?.Invoke($"OBS {box}: запрашиваем параметры видео.");
        var video = await client.CallAsync("GetVideoSettings", cancellationToken: token);
        if (video["baseWidth"]?.GetValue<int>() != _settings.Width ||
            video["baseHeight"]?.GetValue<int>() != _settings.Height ||
            video["outputWidth"]?.GetValue<int>() != _settings.Width ||
            video["outputHeight"]?.GetValue<int>() != _settings.Height ||
            video["fpsNumerator"]?.GetValue<int>() != _settings.Fps ||
            video["fpsDenominator"]?.GetValue<int>() != 1)
        {
            await Step(client, box, log, "SetVideoSettings", new
            {
                baseWidth = _settings.Width, baseHeight = _settings.Height,
                outputWidth = _settings.Width, outputHeight = _settings.Height,
                fpsNumerator = _settings.Fps, fpsDenominator = 1
            }, token);
        }

        var scenes = await Step(client, box, log, "GetSceneList", null, token);
        if (!(scenes["scenes"]?.AsArray().Any(s => s?["sceneName"]?.GetValue<string>() == scene) ?? false))
            await Step(client, box, log, "CreateScene", new { sceneName = scene }, token);

        var inputs = await Step(client, box, log, "GetInputList", null, token);
        if (!(inputs["inputs"]?.AsArray().Any(s => s?["inputName"]?.GetValue<string>() == input) ?? false))
            await Step(client, box, log, "CreateInput", new
            {
                sceneName = scene, inputName = input, inputKind = "window_capture",
                inputSettings = new { cursor = false, client_area = true }, sceneItemEnabled = true
            }, token);

        var item = await Step(client, box, log, "GetSceneItemId", new { sceneName = scene, sourceName = input }, token);
        string outputDir = Path.GetFullPath(Path.Combine(_settings.RecordingPath, box));
        Directory.CreateDirectory(outputDir);

        await Step(client, box, log, "SetInputSettings", new
        {
            inputName = input,
            inputSettings = new { window = "Plants vs. Zombies:MainWindow:PlantsVsZombies.exe", cursor = false, client_area = true },
            overlay = true
        }, token);
        await Step(client, box, log, "SetSceneItemTransform", new
        {
            sceneName = scene, sceneItemId = item["sceneItemId"]!.GetValue<int>(),
            sceneItemTransform = new
            {
                alignment = 5, positionX = 0, positionY = 0, boundsType = "OBS_BOUNDS_STRETCH",
                boundsWidth = _settings.Width, boundsHeight = _settings.Height, boundsAlignment = 5
            }
        }, token);
        await Step(client, box, log, "SetCurrentProgramScene", new { sceneName = scene }, token);
        await Step(client, box, log, "SetProfileParameter", new
        {
            parameterCategory = "SimpleOutput", parameterName = "RecFormat2", parameterValue = _settings.Format
        }, token);

        string obsDirectory = Path.GetDirectoryName(Path.GetFullPath(_settings.Executable))!;
        string qsvPlugin = Path.Combine(obsDirectory, "obs-plugins", "64bit", "obs-qsv11.dll");
        string encoderId = File.Exists(qsvPlugin) ? "qsv" : "x264";
        string encoderReason = File.Exists(qsvPlugin)
            ? $"обнаружен модуль OBS QSV ({qsvPlugin})"
            : "модуль OBS QSV не найден";

        await Step(client, box, log, "SetProfileParameter", new
        {
            parameterCategory = "SimpleOutput",
            parameterName = "RecEncoder",
            parameterValue = encoderId
        }, token);

        log?.Invoke($"OBS {box}: проверяем применённый кодировщик.");
        var selectedEncoder = await client.CallAsync("GetProfileParameter", new
        {
            parameterCategory = "SimpleOutput",
            parameterName = "RecEncoder"
        }, token);
        string actualEncoder = selectedEncoder["parameterValue"]?.GetValue<string>() ?? "неизвестно";
        if (!string.Equals(actualEncoder, encoderId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"OBS {box}: не удалось применить кодировщик {encoderId}; OBS вернул {actualEncoder}.");

        await Step(client, box, log, "SetRecordDirectory", new { recordDirectory = outputDir }, token);

        log?.Invoke($"OBS {box}: источник захвата оставлен включённым; предпросмотр отключён настройкой user.ini.");
        log?.Invoke($"OBS {box}: сцена и захват окна настроены. Кодировщик записи: {actualEncoder} ({encoderReason}).");
    }

    private async Task DisablePreviewAsync(string box, Action<string>? log, CancellationToken token)
    {
        string userIni = Path.Combine(_sandboxie.Root, Environment.UserName, box, "user", "current",
            "AppData", "Roaming", "obs-studio", "user.ini");
        string? directory = Path.GetDirectoryName(userIni);
        if (directory is null) throw new InvalidOperationException($"Не удалось определить папку настроек OBS {box}.");
        Directory.CreateDirectory(directory);

        var lines = File.Exists(userIni)
            ? (await File.ReadAllLinesAsync(userIni, token)).ToList()
            : new List<string>();

        int sectionStart = lines.FindIndex(line => line.Trim().Equals("[BasicWindow]", StringComparison.OrdinalIgnoreCase));
        if (sectionStart < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
                lines.Add(string.Empty);
            lines.Add("[BasicWindow]");
            lines.Add("PreviewEnabled=false");
        }
        else
        {
            int sectionEnd = lines.FindIndex(sectionStart + 1, line =>
                line.TrimStart().StartsWith("[", StringComparison.Ordinal) &&
                line.TrimEnd().EndsWith("]", StringComparison.Ordinal));
            if (sectionEnd < 0) sectionEnd = lines.Count;

            int previewLine = lines.FindIndex(sectionStart + 1, sectionEnd - sectionStart - 1, line =>
                line.TrimStart().StartsWith("PreviewEnabled=", StringComparison.OrdinalIgnoreCase));
            if (previewLine >= 0)
            {
                lines[previewLine] = "PreviewEnabled=false";
            }
            else
            {
                lines.Insert(sectionEnd, "PreviewEnabled=false");
            }
        }

        await File.WriteAllLinesAsync(userIni, lines, token);
        log?.Invoke($"OBS {box}: предпросмотр отключён через [BasicWindow] PreviewEnabled=false в {userIni}.");
    }

    private static async Task<JsonObject> WaitUntilObsReadyAsync(
        ObsWebSocketClient client,
        string box,
        Action<string>? log,
        CancellationToken token)
    {
        Exception? lastError = null;

        for (int attempt = 1; attempt <= 60; attempt++)
        {
            token.ThrowIfCancellationRequested();

            try
            {
                var status = await client.CallAsync("GetRecordStatus", cancellationToken: token);
                if (attempt > 1)
                    log?.Invoke($"OBS {box}: API готов к работе (попытка {attempt}/60).");
                return status;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                if (attempt == 1 || attempt % 5 == 0)
                    log?.Invoke($"OBS {box}: приложение ещё загружается, API пока не готов ({attempt}/60): {ex.Message}");
                if (attempt < 60)
                    await Task.Delay(1000, token);
            }
        }

        throw new TimeoutException(
            $"OBS {box} установил WebSocket-соединение, но API не стало готовым за 60 секунд. Последняя ошибка: {lastError?.Message}",
            lastError);
    }

    private static async Task<JsonObject> Step(
        ObsWebSocketClient client,
        string box,
        Action<string>? log,
        string request,
        object? data,
        CancellationToken token)
    {
        log?.Invoke($"OBS {box}: выполняем запрос {request}.");
        var result = await client.CallAsync(request, data, token);
        log?.Invoke($"OBS {box}: запрос {request} выполнен.");
        await Task.Delay(500, token);
        return result;
    }

    private string ResolveSandboxedPath(string box, string obsPath)
    {
        string full = Path.GetFullPath(obsPath);
        if (File.Exists(full)) return full;
        string root = Path.Combine(_sandboxie.Root, Environment.UserName, box, "drive");
        string drive = Path.GetPathRoot(full)?.TrimEnd('\\', ':') ?? "C";
        string relative = full.Length >= 3 ? full[3..] : "";
        string candidate = Path.Combine(root, drive, relative);
        if (File.Exists(candidate)) return candidate;
        throw new FileNotFoundException($"Запись OBS {box} не найдена ни по пути {full}, ни внутри песочницы ({candidate}).");
    }

    private static async Task WaitForStableFileAsync(string path, CancellationToken token)
    {
        long previous = -1;
        int stable = 0;
        for (int attempt = 0; attempt < 90; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(path))
            {
                long size = new FileInfo(path).Length;
                stable = size > 0 && size == previous ? stable + 1 : 0;
                previous = size;
                if (stable >= 3) return;
            }
            await Task.Delay(1000, token);
        }
        throw new TimeoutException($"Файл не появился или его размер не стабилизировался: {path}");
    }

    private async Task DisconnectAllAsync()
    {
        ObsInstance[] snapshot;
        lock (_instances) { snapshot = _instances.ToArray(); _instances.Clear(); }
        await Task.WhenAll(snapshot.Select(x => x.Client.DisposeAsync().AsTask()));
    }

    public sealed record ObsInstanceResult(string Name, bool Success, string? Error, string? OutputPath = null);
    private sealed record ObsInstance(string Name, int Index, int Port, string Password, ObsWebSocketClient Client);
}

internal sealed class ObsWebSocketClient : IAsyncDisposable
{
    private readonly string _name;
    private readonly Action<string>? _log;
    private ClientWebSocket _socket = new();
    private int _requestId;

    public ObsWebSocketClient(string name, Action<string>? log)
    {
        _name = name;
        _log = log;
    }

    private void Trace(string message)
        => _log?.Invoke($"[OBS WS {_name}] {DateTimeOffset.Now:HH:mm:ss.fff zzz} {message}");

    private static string Describe(JsonObject message)
    {
        int? op = message["op"]?.GetValue<int>();
        var data = message["d"] as JsonObject;
        string details = op switch
        {
            0 => "Hello",
            1 => "Identify",
            2 => "Identified",
            5 => $"Event eventType={data?["eventType"]?.GetValue<string>() ?? "unknown"}",
            6 => $"Request requestType={data?["requestType"]?.GetValue<string>() ?? "unknown"} requestId={data?["requestId"]?.GetValue<string>() ?? "unknown"}",
            7 => $"Response requestType={data?["requestType"]?.GetValue<string>() ?? "unknown"} requestId={data?["requestId"]?.GetValue<string>() ?? "unknown"} result={data?["requestStatus"]?["result"]?.ToJsonString() ?? "unknown"} code={data?["requestStatus"]?["code"]?.ToJsonString() ?? "unknown"}",
            _ => $"Unknown frame"
        };
        return $"op={op?.ToString() ?? "unknown"} {details}";
    }

    public async Task ConnectWithRetryAsync(int port, string password, string name, Action<string>? log, CancellationToken token, int maxAttempts = 30, int delayMs = 1000)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                _socket.Dispose();
                _socket = new ClientWebSocket();
                Trace($"connect attempt={attempt}/{maxAttempts} endpoint=ws://127.0.0.1:{port} state={_socket.State}");
                await ConnectOnceAsync(port, password, token);
                Trace($"connected state={_socket.State}");
                log?.Invoke($"OBS {name}: WebSocket подключён (порт {port}).");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                Trace($"connect failed attempt={attempt}/{maxAttempts} state={_socket.State} error={ex.GetType().Name}: {ex.Message}");
                if (attempt < maxAttempts) await Task.Delay(delayMs, token);
            }
        }
        throw new InvalidOperationException($"Не удалось подключиться к OBS {name} на порту {port} за {maxAttempts} попыток: {last?.Message}", last);
    }

    private async Task ConnectOnceAsync(int port, string password, CancellationToken token)
    {
        var connectTimer = Stopwatch.StartNew();
        try
        {
            await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), token);
            Trace($"socket opened state={_socket.State} elapsed={connectTimer.ElapsedMilliseconds}ms");
            JsonObject hello = await ReceiveAsync(token);
            if (hello["op"]?.GetValue<int>() != 0) throw new InvalidOperationException("OBS не прислал Hello.");

            var data = hello["d"]!.AsObject();
            var auth = data["authentication"]?.AsObject();
            string? authentication = null;
            if (auth is not null)
            {
                string secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + auth["salt"]!.GetValue<string>())));
                authentication = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + auth["challenge"]!.GetValue<string>())));
            }
            var identify = new JsonObject
            {
                ["op"] = 1,
                ["d"] = new JsonObject
                {
                    ["rpcVersion"] = data["rpcVersion"]!.GetValue<int>(),
                    ["eventSubscriptions"] = 0
                }
            };
            if (authentication is not null) identify["d"]!["authentication"] = JsonValue.Create(authentication);
            await SendAsync(identify, token);
            JsonObject identified = await ReceiveAsync(token);
            if (identified["op"]?.GetValue<int>() != 2) throw new InvalidOperationException("OBS отклонил Identify WebSocket.");
            Trace($"identify completed elapsed={connectTimer.ElapsedMilliseconds}ms state={_socket.State}");
        }
        catch (Exception ex)
        {
            Trace($"handshake failed elapsed={connectTimer.ElapsedMilliseconds}ms state={_socket.State} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public async Task<JsonObject> CallAsync(string requestType, object? requestData = null, CancellationToken cancellationToken = default)
    {
        string id = Interlocked.Increment(ref _requestId).ToString();
        var timer = Stopwatch.StartNew();
        var data = new JsonObject
        {
            ["requestType"] = requestType,
            ["requestId"] = id
        };
        if (requestData is not null)
            data["requestData"] = JsonSerializer.SerializeToNode(requestData);

        Trace($"request start type={requestType} id={id} state={_socket.State}");
        try
        {
            await SendAsync(new JsonObject { ["op"] = 6, ["d"] = data }, cancellationToken);
            Trace($"request sent type={requestType} id={id} elapsed={timer.ElapsedMilliseconds}ms");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try
            {
                while (true)
                {
                    JsonObject message = await ReceiveAsync(timeout.Token);
                    int? op = message["op"]?.GetValue<int>();
                    if (op != 7)
                    {
                        Trace($"request wait type={requestType} id={id} received non-response: {Describe(message)} elapsed={timer.ElapsedMilliseconds}ms");
                        continue;
                    }

                    var response = message["d"]!.AsObject();
                    string? responseId = response["requestId"]?.GetValue<string>();
                    if (responseId != id)
                    {
                        Trace($"request wait type={requestType} id={id} received unmatched response responseId={responseId ?? "missing"} responseType={response["requestType"]?.GetValue<string>() ?? "unknown"} elapsed={timer.ElapsedMilliseconds}ms");
                        continue;
                    }

                    bool success = response["requestStatus"]?["result"]?.GetValue<bool>() == true;
                    int? code = response["requestStatus"]?["code"]?.GetValue<int>();
                    Trace($"request response type={requestType} id={id} success={success} code={code?.ToString() ?? "unknown"} elapsed={timer.ElapsedMilliseconds}ms");
                    if (!success)
                        throw new InvalidOperationException($"{requestType}: {response["requestStatus"]?["comment"]?.GetValue<string>() ?? "OBS вернул ошибку."}");
                    return response["responseData"]?.AsObject() ?? new JsonObject();
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Trace($"request timeout type={requestType} id={id} elapsed={timer.ElapsedMilliseconds}ms state={_socket.State}");
                throw new TimeoutException($"OBS не ответил на запрос {requestType} за 45 секунд.");
            }
        }
        catch (Exception ex)
        {
            Trace($"request failed type={requestType} id={id} elapsed={timer.ElapsedMilliseconds}ms state={_socket.State} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    private async Task SendAsync(JsonObject value, CancellationToken token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value.ToJsonString());
        string description = Describe(value);
        var timer = Stopwatch.StartNew();
        Trace($"send start {description} bytes={bytes.Length} state={_socket.State}");
        try
        {
            await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token);
            Trace($"send complete {description} bytes={bytes.Length} elapsed={timer.ElapsedMilliseconds}ms state={_socket.State}");
        }
        catch (Exception ex)
        {
            Trace($"send failed {description} bytes={bytes.Length} elapsed={timer.ElapsedMilliseconds}ms state={_socket.State} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    private async Task<JsonObject> ReceiveAsync(CancellationToken token)
    {
        using var stream = new MemoryStream();
        byte[] buffer = new byte[8192];
        WebSocketReceiveResult result;
        var timer = Stopwatch.StartNew();
        try
        {
            do
            {
                result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    Trace($"receive close frame status={result.CloseStatus} description={result.CloseStatusDescription ?? "none"} state={_socket.State}");
                    throw new WebSocketException("OBS закрыл WebSocket-соединение.");
                }
                stream.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            JsonObject message = JsonNode.Parse(stream.ToArray())!.AsObject();
            Trace($"receive complete {Describe(message)} bytes={stream.Length} elapsed={timer.ElapsedMilliseconds}ms state={_socket.State}");
            return message;
        }
        catch (Exception ex)
        {
            Trace($"receive failed bytes={stream.Length} elapsed={timer.ElapsedMilliseconds}ms state={_socket.State} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Trace($"dispose started state={_socket.State}");
        try
        {
            if (_socket.State == WebSocketState.Open)
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Launcher finished", CancellationToken.None);
        }
        catch (Exception ex)
        {
            Trace($"close failed state={_socket.State} error={ex.GetType().Name}: {ex.Message}");
        }
        _socket.Dispose();
        Trace($"disposed state={_socket.State}");
    }
}
