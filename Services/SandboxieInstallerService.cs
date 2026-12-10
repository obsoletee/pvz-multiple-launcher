using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace PvzMultipleLauncher.Services;

public sealed class SandboxieInstallerService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/sandboxie-plus/Sandboxie/releases/latest";
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public async Task<SandboxieInstallResult> DownloadAndLaunchAsync(
        Action<string>? reportStatus = null,
        CancellationToken cancellationToken = default)
    {
        string architecture = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "ARM64",
            Architecture.X86 => throw new PlatformNotSupportedException(
                "Для 32-разрядной Windows установщик Sandboxie Plus этим способом не поддерживается."),
            var value => throw new PlatformNotSupportedException(
                $"Архитектура Windows не поддерживается: {value}.")
        };

        reportStatus?.Invoke("Получение информации о последнем релизе Sandboxie Plus...");
        using var releaseResponse = await HttpClient.GetAsync(
            LatestReleaseApi, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        releaseResponse.EnsureSuccessStatusCode();

        await using var releaseStream = await releaseResponse.Content.ReadAsStreamAsync(cancellationToken);
        using var releaseJson = await JsonDocument.ParseAsync(releaseStream, cancellationToken: cancellationToken);

        string version = releaseJson.RootElement.GetProperty("tag_name").GetString()
            ?? throw new InvalidOperationException("GitHub не вернул номер версии Sandboxie Plus.");

        var assets = releaseJson.RootElement.GetProperty("assets").EnumerateArray();
        JsonElement installerAsset = assets.FirstOrDefault(asset =>
        {
            string name = asset.GetProperty("name").GetString() ?? string.Empty;
            return name.StartsWith($"Sandboxie-Plus-{architecture}-", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        });

        if (installerAsset.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException(
                $"В последнем релизе Sandboxie Plus не найден установщик для архитектуры {architecture}.");

        string assetName = installerAsset.GetProperty("name").GetString()
            ?? throw new InvalidOperationException("Установщик не имеет имени.");
        string downloadUrl = installerAsset.GetProperty("browser_download_url").GetString()
            ?? throw new InvalidOperationException("GitHub не вернул ссылку на установщик.");
        string digest = installerAsset.TryGetProperty("digest", out var digestElement)
            ? digestElement.GetString() ?? string.Empty
            : string.Empty;

        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !downloadUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("GitHub вернул некорректную ссылку на установщик.");
        }

        const string digestPrefix = "sha256:";
        if (!digest.StartsWith(digestPrefix, StringComparison.OrdinalIgnoreCase) ||
            digest.Length != digestPrefix.Length + 64)
        {
            throw new InvalidOperationException(
                "Для установщика отсутствует корректная SHA-256 контрольная сумма в GitHub Release.");
        }

        string expectedHash = digest[digestPrefix.Length..];
        string downloadDirectory = Path.Combine(Path.GetTempPath(), "PvzMultipleLauncher", "Installers");
        Directory.CreateDirectory(downloadDirectory);
        string installerPath = Path.Combine(downloadDirectory, Path.GetFileName(assetName));

        try
        {
            reportStatus?.Invoke($"Скачивание Sandboxie Plus {version}...");
            using (var downloadResponse = await HttpClient.GetAsync(
                downloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                downloadResponse.EnsureSuccessStatusCode();

                await using var input = await downloadResponse.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = new FileStream(
                    installerPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }

            reportStatus?.Invoke("Проверка целостности установщика (SHA-256)...");
            await using var installerStream = new FileStream(
                installerPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            byte[] actualHash = await SHA256.HashDataAsync(installerStream, cancellationToken);
            byte[] expectedHashBytes = Convert.FromHexString(expectedHash);

            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHashBytes))
                throw new CryptographicException(
                    "Контрольная сумма установщика не совпадает с опубликованной GitHub. Запуск отменён.");

            reportStatus?.Invoke("Проверка завершена. Запуск установщика...");
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (process is null)
                throw new InvalidOperationException("Windows не смогла запустить установщик Sandboxie Plus.");

            process.Dispose();
            return new SandboxieInstallResult(version, installerPath);
        }
        catch
        {
            try
            {
                if (File.Exists(installerPath))
                    File.Delete(installerPath);
            }
            catch
            {
                // Не скрываем исходную ошибку, если временный файл не удалось удалить.
            }

            throw;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PvZ-Multiple-Launcher");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}

public sealed record SandboxieInstallResult(string Version, string InstallerPath);
