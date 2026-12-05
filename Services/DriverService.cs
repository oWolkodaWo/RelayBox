using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ProxiGUI.Services;

/// <summary>
/// Проверка и установка драйвера перехвата Windows Packet Filter (ndisrd),
/// необходимого ProxiFyre. Источник установщика — GitHub Releases
/// wiresock/ndisapi (MSI x64). Временные файлы удаляются в finally.
/// </summary>
public sealed class DriverService
{
    public static DriverService Instance { get; } = new();

    private const string RepoApi =
        "https://api.github.com/repos/wiresock/ndisapi/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RelayBox", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public sealed record ReleaseInfo(string Tag, string AssetUrl, string AssetName, long Size);

    private DriverService() { }

    public static string SysFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "drivers", "ndisrd.sys");

    // ---------------- Состояние ----------------

    /// <summary>Служба ndisrd существует в системе.</summary>
    public bool IsServicePresent()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("sc.exe", "query ndisrd")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null) return false;
            p.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>Версия установленного драйвера по файлу ndisrd.sys; null — не установлен.</summary>
    public string? GetInstalledVersion()
    {
        try
        {
            if (!File.Exists(SysFilePath)) return null;
            var info = FileVersionInfo.GetVersionInfo(SysFilePath);
            return info.FileVersion ?? info.ProductVersion;
        }
        catch { return null; }
    }

    public bool IsInstalled => IsServicePresent() && GetInstalledVersion() is not null;

    // ---------------- GitHub ----------------

    /// <summary>Последний релиз драйвера; null, если x64-установщик не найден.</summary>
    public async Task<ReleaseInfo?> CheckAsync(CancellationToken token = default)
    {
        using var response = await Http.GetAsync(RepoApi, token);
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";

        ReleaseInfo? fallback = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            var isMsi = name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
            var isExe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            if (!isMsi && !isExe) continue;
            if (name.Contains("ARM64", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains("x86", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("x64", StringComparison.OrdinalIgnoreCase)) continue;

            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var size = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            var info = new ReleaseInfo(tag, url, name, size);
            if (isMsi) return info; // MSI предпочтительнее
            fallback ??= info;
        }
        return fallback;
    }

    // ---------------- Скачивание и установка ----------------

    /// <summary>
    /// Скачивает установщик в %TEMP%, запускает с ожиданием завершения
    /// (MSI — через msiexec /passive), гарантированно удаляет временный файл.
    /// </summary>
    public async Task DownloadAndInstallAsync(ReleaseInfo release, IProgress<int> progress,
        CancellationToken token = default)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), release.AssetName);
        try
        {
            using (var response = await Http.GetAsync(release.AssetUrl,
                       HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? release.Size;
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = File.Create(tempPath);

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
            }

            var isMsi = tempPath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
            var psi = isMsi
                ? new ProcessStartInfo("msiexec.exe", $"/i \"{tempPath}\" /passive /norestart")
                : new ProcessStartInfo(tempPath);
            psi.UseShellExecute = true; // установщику может понадобиться свой UI/UAC
            psi.Verb = "runas";

            using var installer = Process.Start(psi)
                ?? throw new InvalidOperationException("Не удалось запустить установщик драйвера");
            await installer.WaitForExitAsync(token);
        }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }
    }
}
