using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ProxiGUI.Services;

/// <summary>
/// Проверка и установка обновлений ядра ProxiFyre из GitHub Releases
/// (репозиторий wiresock/proxifyre, x64 ZIP). Перед заменой файлов движок
/// останавливается, после — запускается снова, если работал.
/// </summary>
public sealed class UpdateService
{
    private const string RepoApi = "https://api.github.com/repos/wiresock/proxifyre/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RelayBox", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public sealed record ReleaseInfo(string Tag, string AssetUrl, string AssetName, long Size);

    public string CoreDirectory { get; set; } = string.Empty;

    public string GetCurrentVersion()
    {
        try
        {
            var exe = Path.Combine(CoreDirectory, "ProxiFyre.exe");
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
            return info.ProductVersion ?? info.FileVersion ?? "unknown";
        }
        catch
        {
            return "unknown";
        }
    }

    /// <summary>Информация о последнем релизе; null, если x64 ZIP не найден.</summary>
    public async Task<ReleaseInfo?> CheckAsync(CancellationToken token = default)
    {
        using var response = await Http.GetAsync(RepoApi, token);
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            // Нас интересует portable ZIP для x64.
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.Contains("x64", StringComparison.OrdinalIgnoreCase)) continue;

            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var size = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            return new ReleaseInfo(tag, url, name, size);
        }
        return null;
    }

    public async Task<string> DownloadAsync(ReleaseInfo release, IProgress<int> progress, CancellationToken token = default)
    {
        var zipPath = Path.Combine(Path.GetTempPath(), "proxifyre-update.zip");
        try
        {
            using var response = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? release.Size;
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using var output = File.Create(zipPath);

            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, token)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), token);
                read += n;
                if (total > 0)
                    progress.Report((int)(read * 100 / total));
            }
            return zipPath;
        }
        catch
        {
            // Не оставляем обрубок архива во временной папке.
            try { File.Delete(zipPath); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Распаковывает из ZIP только файлы движка (ProxiFyre.exe, *.dll, *.config, NLog.config)
    /// в ./core/. Движок останавливается перед заменой и запускается снова, если работал.
    /// </summary>
    public async Task ApplyAsync(string zipPath)
    {
        var wasRunning = ProxifierService.Instance.IsRunning;
        if (wasRunning)
            ProxifierService.Instance.Stop();

        // Даём ОС отпустить файлы.
        await Task.Delay(500);

        try
        {
            Directory.CreateDirectory(CoreDirectory);
            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                var name = Path.GetFileName(entry.FullName);
                if (string.IsNullOrEmpty(name)) continue;

                var isEngineFile =
                    name.Equals("ProxiFyre.exe", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".config", StringComparison.OrdinalIgnoreCase);
                if (!isEngineFile) continue;

                // Не трогаем пользовательский конфиг приложения.
                if (name.Equals("app-config.json", StringComparison.OrdinalIgnoreCase)) continue;

                var target = Path.Combine(CoreDirectory, name);
                entry.ExtractToFile(target, overwrite: true);
            }
        }
        finally
        {
            try { File.Delete(zipPath); } catch { }
            // Обновление могло притащить старый NLog.config — возвращаем жёсткие лимиты.
            NLogConfigService.EnsureConfig(CoreDirectory);
            if (wasRunning)
                ProxifierService.Instance.Start(out _);
        }
    }
}
