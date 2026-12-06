using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ProxiGUI.Services;

/// <summary>
/// Скачивание и обновление сборки Zapret (Flowseal/zapret-discord-youtube)
/// из GitHub Releases: ZIP во временную папку, распаковка, копирование
/// содержимого в ./zapret/. Перед заменой движок останавливается,
/// пользовательские настройки (game filter, ipset, активная стратегия)
/// сохраняются и применяются заново.
/// </summary>
public sealed class ZapretUpdateService
{
    public static ZapretUpdateService Instance { get; } = new();

    private const string RepoApi =
        "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RelayBox", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public sealed record ReleaseInfo(string Tag, string AssetUrl, string AssetName, long Size);

    private ZapretUpdateService() { }

    /// <summary>Информация о последнем релизе; null, если ZIP-ассет не найден.</summary>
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
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;

            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var size = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            return new ReleaseInfo(tag, url, name, size);
        }
        return null;
    }

    public async Task<string> DownloadAsync(ReleaseInfo release, IProgress<int> progress, CancellationToken token = default)
    {
        var zipPath = Path.Combine(Path.GetTempPath(), "zapret-update.zip");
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
            try { File.Delete(zipPath); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Распаковывает сборку в ./zapret/ (zip содержит вложенную корневую папку —
    /// ищем уровень с bin\\winws2.exe). Все временные файлы чистятся в finally.
    /// </summary>
    public async Task ApplyAsync(string zipPath, string tag)
    {
        var zp = ZapretService.Instance;
        var targetDir = zp.ZapretDirectory;
        var extractDir = Path.Combine(Path.GetTempPath(), "zapret-extract-" + Guid.NewGuid().ToString("N"));

        // Снапшот пользовательских настроек, чтобы не потерять при обновлении.
        var wasRunning = zp.IsRunning;
        var activeStrategy = zp.ActiveStrategy ?? SettingsService.Current.ZapretStrategy;
        var gameFilter = zp.IsInstalled && zp.IsGameFilterEnabled;
        var ipsetMode = zp.IsInstalled ? zp.GetIPSetMode() : IPSetMode.Loaded;

        if (wasRunning) zp.Stop();

        // Драйвер держит bin\WinDivert64.sys — останавливаем (без удаления службы!),
        // иначе файлы сборки не перезаписать.
        ZapretService.StopWinDivertDriver();

        try
        {
            ZipFile.ExtractToDirectory(zipPath, extractDir);

            // В zip корень может быть вложенной папкой — ищем, где лежит bin\\winws2.exe.
            var root = FindBuildRoot(extractDir)
                ?? throw new InvalidOperationException("В архиве не найден bin\\winws2.exe");

            Directory.CreateDirectory(targetDir);
            CopyDirectory(root, targetDir);

            // Возвращаем пользовательские настройки поверх свежей сборки.
            zp.SetGameFilter(gameFilter);
            zp.SetIPSetMode(ipsetMode);
            zp.EnsureUserLists();

            var settings = SettingsService.Current;
            settings.ZapretVersion = tag;
            if (!string.IsNullOrEmpty(activeStrategy))
                settings.ZapretStrategy = activeStrategy;
            SettingsService.Save();
        }
        finally
        {
            // Чистим %TEMP%: и архив, и папку распаковки.
            try { File.Delete(zipPath); } catch { }
            try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, recursive: true); } catch { }

            if (wasRunning && zp.IsInstalled)
                zp.RestartActive();
        }

        await Task.CompletedTask;
    }

    private static string? FindBuildRoot(string dir)
    {
        if (File.Exists(Path.Combine(dir, "bin", "winws2.exe"))) return dir;
        foreach (var sub in Directory.GetDirectories(dir))
        {
            var found = FindBuildRoot(sub);
            if (found is not null) return found;
        }
        return null;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            var dest = Path.Combine(target, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        }
    }
}
