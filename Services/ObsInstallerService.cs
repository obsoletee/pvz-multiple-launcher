using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace PvzMultipleLauncher.Services;

public sealed class ObsInstallerService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/obsproject/obs-studio/releases/latest";
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public async Task<ObsInstallResult> DownloadAndLaunchAsync(
        Action<string>? reportStatus = null,
        CancellationToken cancellationToken = default)
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("Автоматическая установка OBS Studio сейчас поддерживается только на Windows x64.");

        reportStatus?.Invoke("Получение информации о последнем релизе OBS Studio...");
        using var response = await HttpClient.GetAsync(LatestReleaseApi, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        string version = json.RootElement.GetProperty("tag_name").GetString()
            ?? throw new InvalidOperationException("GitHub не вернул номер версии OBS Studio.");
        JsonElement asset = json.RootElement.GetProperty("assets").EnumerateArray().FirstOrDefault(item =>
        {
            string name = item.GetProperty("name").GetString() ?? string.Empty;
            return name.StartsWith($"OBS-Studio-{version}-Windows-x64-Installer", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        });
        if (asset.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException("В последнем релизе OBS Studio не найден установщик Windows x64.");

        string assetName = asset.GetProperty("name").GetString()
            ?? throw new InvalidOperationException("Установщик OBS Studio не имеет имени.");
        string url = asset.GetProperty("browser_download_url").GetString()
            ?? throw new InvalidOperationException("GitHub не вернул ссылку на установщик OBS Studio.");
        string digest = asset.TryGetProperty("digest", out var digestElement) ? digestElement.GetString() ?? string.Empty : string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !downloadUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GitHub вернул некорректную ссылку на установщик OBS Studio.");

        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || digest.Length != prefix.Length + 64)
            throw new InvalidOperationException("Для установщика OBS Studio отсутствует корректная SHA-256 контрольная сумма в GitHub Release.");

        string path = Path.Combine(Path.GetTempPath(), "PvzMultipleLauncher", "Installers", Path.GetFileName(assetName));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            reportStatus?.Invoke($"Скачивание OBS Studio {version}...");
            using (var download = await HttpClient.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                download.EnsureSuccessStatusCode();
                await using var input = await download.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }

            reportStatus?.Invoke("Проверка целостности установщика OBS Studio (SHA-256)...");
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            byte[] actual = await SHA256.HashDataAsync(file, cancellationToken);
            byte[] expected = Convert.FromHexString(digest[prefix.Length..]);
            if (!CryptographicOperations.FixedTimeEquals(actual, expected))
                throw new CryptographicException("Контрольная сумма установщика OBS Studio не совпадает с опубликованной GitHub. Запуск отменён.");

            reportStatus?.Invoke("Проверка завершена. Запуск установщика OBS Studio...");
            using var process = Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true, Verb = "runas" });
            if (process is null)
                throw new InvalidOperationException("Windows не смогла запустить установщик OBS Studio.");
            return new ObsInstallResult(version, path, process);
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { /* Preserve the original exception. */ }
            throw;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PvZ-Multiple-Launcher");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}

public sealed record ObsInstallResult(string Version, string InstallerPath, Process Process);
