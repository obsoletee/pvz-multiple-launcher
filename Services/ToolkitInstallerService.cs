using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace PvzMultipleLauncher.Services;

public sealed class ToolkitInstallerService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/lmintlcx/pvztoolkit/releases/latest";
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public async Task<ToolkitInstallResult> DownloadAndExtractAsync(
        Action<string>? reportStatus = null,
        CancellationToken cancellationToken = default)
    {
        reportStatus?.Invoke("Получение информации о последнем релизе PvZ Toolkit...");
        using var releaseResponse = await HttpClient.GetAsync(
            LatestReleaseApi, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        releaseResponse.EnsureSuccessStatusCode();

        await using var releaseStream = await releaseResponse.Content.ReadAsStreamAsync(cancellationToken);
        using var releaseJson = await JsonDocument.ParseAsync(releaseStream, cancellationToken: cancellationToken);

        string version = releaseJson.RootElement.GetProperty("tag_name").GetString()
            ?? throw new InvalidOperationException("GitHub не вернул номер версии PvZ Toolkit.");

        JsonElement asset = releaseJson.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(item =>
            {
                string name = item.GetProperty("name").GetString() ?? string.Empty;
                return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && name.StartsWith("PvZ_Toolkit_", StringComparison.OrdinalIgnoreCase);
            });

        if (asset.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException("В последнем релизе PvZ Toolkit не найден ZIP-архив.");

        string assetName = asset.GetProperty("name").GetString()
            ?? throw new InvalidOperationException("Архив PvZ Toolkit не имеет имени.");
        string downloadUrl = asset.GetProperty("browser_download_url").GetString()
            ?? throw new InvalidOperationException("GitHub не вернул ссылку на архив PvZ Toolkit.");

        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var downloadUri)
            || downloadUri.Scheme != Uri.UriSchemeHttps
            || !downloadUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GitHub вернул некорректную ссылку на архив PvZ Toolkit.");

        string applicationDirectory = AppContext.BaseDirectory;
        string targetDirectory = Path.Combine(applicationDirectory, "PvZ Toolkit");
        if (Directory.Exists(targetDirectory) && Directory.EnumerateFileSystemEntries(targetDirectory).Any())
            throw new IOException($"Папка «PvZ Toolkit» уже существует и не пуста: {targetDirectory}. Удалите или переименуйте её перед установкой.");

        string temporaryRoot = Path.Combine(Path.GetTempPath(), "PvzMultipleLauncher", "Installers");
        Directory.CreateDirectory(temporaryRoot);
        string archivePath = Path.Combine(temporaryRoot, $"{Guid.NewGuid():N}_{Path.GetFileName(assetName)}");
        string stagingDirectory = Path.Combine(applicationDirectory, $".PvZ Toolkit.installing_{Guid.NewGuid():N}");

        try
        {
            reportStatus?.Invoke($"Скачивание PvZ Toolkit {version}...");
            using (var downloadResponse = await HttpClient.GetAsync(
                downloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                downloadResponse.EnsureSuccessStatusCode();
                await using var input = await downloadResponse.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = new FileStream(
                    archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }

            reportStatus?.Invoke("Распаковка PvZ Toolkit...");
            Directory.CreateDirectory(stagingDirectory);
            ExtractArchiveSafely(archivePath, stagingDirectory);

            string? executablePath = FindEnglishExecutable(stagingDirectory);
            if (executablePath is null)
                throw new InvalidDataException("В архиве PvZ Toolkit не найден английский исполняемый файл (*_EN.exe).");

            Directory.CreateDirectory(Path.GetDirectoryName(targetDirectory)!);
            if (Directory.Exists(targetDirectory) && !Directory.EnumerateFileSystemEntries(targetDirectory).Any())
                Directory.Delete(targetDirectory);

            Directory.Move(stagingDirectory, targetDirectory);
            string relativeExecutable = Path.GetRelativePath(stagingDirectory, executablePath);
            string finalExecutablePath = Path.Combine(targetDirectory, relativeExecutable);

            reportStatus?.Invoke("PvZ Toolkit распакован.");
            return new ToolkitInstallResult(version, finalExecutablePath, targetDirectory);
        }
        catch
        {
            try { if (Directory.Exists(stagingDirectory)) Directory.Delete(stagingDirectory, recursive: true); }
            catch { /* Preserve the original exception. */ }
            throw;
        }
        finally
        {
            try { if (File.Exists(archivePath)) File.Delete(archivePath); }
            catch { /* Temporary archive cleanup is best effort. */ }
        }
    }

    private static void ExtractArchiveSafely(string archivePath, string destinationDirectory)
    {
        string destinationRoot = Path.GetFullPath(destinationDirectory) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            int unixFileType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixFileType == 0xA000)
                throw new InvalidDataException("Архив PvZ Toolkit содержит символическую ссылку. Распаковка отменена.");

            string destinationPath = Path.GetFullPath(Path.Combine(destinationDirectory, entry.FullName));
            if (!destinationPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Архив PvZ Toolkit содержит недопустимый путь. Распаковка отменена.");

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            using Stream input = entry.Open();
            using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    private static string? FindEnglishExecutable(string directory)
    {
        return Directory.EnumerateFiles(directory, "*_EN.exe", SearchOption.AllDirectories)
            .OrderBy(path => path.Contains($"{Path.DirectorySeparatorChar}NT5{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PvZ-Multiple-Launcher");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}

public sealed record ToolkitInstallResult(string Version, string ExecutablePath, string InstallDirectory);
