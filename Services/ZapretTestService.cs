using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;

namespace ProxiGUI.Services;

/// <summary>Статус проверки одной цели.</summary>
public enum ZapretTargetStatus { Ok, Failed }

/// <summary>Результат проверки одной цели из targets.txt (или добавленной пользователем).</summary>
public sealed record ZapretTargetResult(
    string Name,
    string Address,
    string Group,
    bool Required,
    bool IsPing,
    ZapretTargetStatus Status,
    int PingMs = -1,
    string Note = "")
{
    public bool IsOk => Status == ZapretTargetStatus.Ok;
}

/// <summary>
/// Итог теста одной стратегии. «Обязательные» цели (Discord/YouTube, включаются
/// тумблерами) определяют вердикт; «дополнительные» — только справка.
/// </summary>
public sealed record ZapretTestResult
{
    /// <summary>Результаты по всем проверенным целям.</summary>
    public IReadOnlyList<ZapretTargetResult> Targets { get; init; } = Array.Empty<ZapretTargetResult>();

    /// <summary>Ошибки запуска/останова движка (список целей при этом пуст).</summary>
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    public bool HasError => Errors.Count > 0;

    public int RequiredTotal => Targets.Count(t => t.Required);
    public int RequiredOk => Targets.Count(t => t.Required && t.IsOk);
    public int OptionalTotal => Targets.Count(t => !t.Required);
    public int OptionalOk => Targets.Count(t => !t.Required && t.IsOk);
    public int Ok => Targets.Count(t => t.IsOk);
    public int Total => Targets.Count;

    /// <summary>Обязательные группы (YouTube/Discord) и признак, что группа «работает» (≥1 цель ок).</summary>
    public IReadOnlyList<(string Group, bool Ok)> RequiredGroups => Targets
        .Where(t => t.Required)
        .GroupBy(t => t.Group)
        .Select(g => (Group: g.Key, Ok: g.Any(t => t.IsOk)))
        .ToList();

    /// <summary>
    /// Вердикт по группам: YouTube и Discord «работают», если открылся хотя бы один
    /// их адрес (отдельные поддомены бывают капризными). Если обязательных нет — хоть что-то открылось.
    /// </summary>
    public bool Passed
    {
        get
        {
            var groups = RequiredGroups;
            return groups.Count > 0 ? groups.All(g => g.Ok) : Ok > 0;
        }
    }

    /// <summary>Стратегия не запустилась / тест отменён и т.п.</summary>
    public static ZapretTestResult Error(params string[] reasons) => new() { Errors = reasons };
}

/// <summary>Загруженная цель: имя из targets.txt, адрес и признак «обязательная».</summary>
public sealed record ZapretTarget(
    string Name,
    string Address,
    string? Url,
    string? PingHost,
    string Group,
    bool Required);

/// <summary>
/// Тест стратегий Zapret без консоли: временно запускает winws2.exe с аргументами
/// стратегии и параллельно проверяет цели из zapret\utils\targets.txt (системный
/// WinDivert-фильтр действует и на наши запросы). Discord и YouTube по умолчанию
/// обязательные (включаются тумблерами), остальные — дополнительная информация.
/// </summary>
public sealed class ZapretTestService
{
    public static ZapretTestService Instance { get; } = new();

    private ZapretTestService() { }

    private const string GroupDiscord = "Discord";
    private const string GroupYouTube = "YouTube";

    /// <summary>Встроенный резервный список — копия целей по умолчанию из test zapret.ps1.</summary>
    private static readonly TargetDef[] BuiltinTargets =
    {
        new("DiscordMain",          "discord.com",              "https://discord.com",                null, GroupDiscord),
        new("DiscordGateway",       "gateway.discord.gg",       "https://gateway.discord.gg",         null, GroupDiscord),
        new("DiscordCDN",           "cdn.discordapp.com",       "https://cdn.discordapp.com",         null, GroupDiscord),
        new("DiscordUpdates",       "updates.discord.com",      "https://updates.discord.com",        null, GroupDiscord),
        new("YouTubeWeb",           "www.youtube.com",          "https://www.youtube.com",            null, GroupYouTube),
        new("YouTubeShort",         "youtu.be",                 "https://youtu.be",                   null, GroupYouTube),
        new("YouTubeImage",         "i.ytimg.com",              "https://i.ytimg.com",                null, GroupYouTube),
        new("YouTubeVideoRedirect", "redirector.googlevideo.com", "https://redirector.googlevideo.com", null, GroupYouTube),
        new("GoogleMain",           "www.google.com",           "https://www.google.com",             null, "Google"),
        new("GoogleGstatic",        "www.gstatic.com",          "https://www.gstatic.com",            null, "Google"),
        new("CloudflareWeb",        "www.cloudflare.com",       "https://www.cloudflare.com",         null, "Cloudflare"),
        new("CloudflareCDN",        "cdnjs.cloudflare.com",     "https://cdnjs.cloudflare.com",       null, "Cloudflare"),
        new("CloudflareDNS1111",    "1.1.1.1",                  null,                                 "1.1.1.1", "DNS"),
        new("CloudflareDNS1001",    "1.0.0.1",                  null,                                 "1.0.0.1", "DNS"),
        new("GoogleDNS8888",        "8.8.8.8",                  null,                                 "8.8.8.8", "DNS"),
        new("GoogleDNS8844",        "8.8.4.4",                  null,                                 "8.8.4.4", "DNS")
    };

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5),
            // Цели вроде redirector.googlevideo.com плохо отвечают на HTTP/1.1 —
            // договариваемся по HTTP/2, с откатом на младшую версию.
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RelayBox/1.0");
        return client;
    }

    public Dictionary<string, ZapretTestResult> Results { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Цели для проверки: из utils\targets.txt (или встроенный дубль) + пользовательские
    /// дополнительные адреса. Discord/YouTube помечаются обязательными по тумблерам.
    /// </summary>
    public IReadOnlyList<ZapretTarget> GetTargets(string zapretDirectory)
    {
        var settings = SettingsService.Current;
        var list = new List<ZapretTarget>();

        foreach (var d in ReadTargetsFile(zapretDirectory))
        {
            var required = d.Group switch
            {
                GroupDiscord => settings.ZapretTestDiscord,
                GroupYouTube => settings.ZapretTestYouTube,
                _ => false
            };
            list.Add(new ZapretTarget(d.Name, d.Address, d.Url, d.PingHost, d.Group, required));
        }

        // Свои адреса — всегда дополнительные.
        foreach (var raw in settings.ZapretTestExtraUrls ?? new List<string>())
        {
            var url = NormalizeUrl(raw);
            if (url is null) continue;
            var host = HostOf(url);
            list.Add(new ZapretTarget(host, host, url, null, "Дополнительные", false));
        }

        return list;
    }

    /// <summary>
    /// Проверяет одну стратегию: останавливает текущий движок, запускает тестируемый,
    /// прогоняет цели, возвращает прежнее состояние.
    /// Никогда не бросает исключений — причина ошибки попадает в Errors.
    /// </summary>
    public async Task<ZapretTestResult> TestStrategyAsync(
        ZapretStrategy strategy, CancellationToken token = default)
    {
        var engine = ZapretService.Instance;
        var wasRunning = engine.IsRunning;
        var previousStrategy = engine.ActiveStrategy;

        Diag($"=== ТЕСТ '{strategy.Name}' (движок работал: {wasRunning}, curl: {CurlAvailable.Value})");

        ZapretTestResult result;
        try
        {
            engine.Stop();
            if (!engine.Start(strategy, out var startError))
            {
                Diag($"  Start() вернул false: {startError}");
                result = ZapretTestResult.Error(startError ?? "не удалось запустить winws2.exe");
            }
            else
            {
                await Task.Delay(1500, token); // даём фильтру подняться
                Diag($"  после старта движок работает: {engine.IsRunning}");
                if (!engine.IsRunning)
                {
                    var output = engine.LastOutput;
                    var reasons = new List<string>();
                    // Зависший драйвер WinDivert лечится только перезагрузкой — подскажем прямо.
                    if (output.Contains("windivert", StringComparison.OrdinalIgnoreCase))
                        reasons.Add("Драйвер WinDivert завис. Перезагрузите Windows и повторите тест.");
                    else
                        reasons.Add("winws2.exe завершился сразу после старта");
                    if (!string.IsNullOrWhiteSpace(output))
                        reasons.AddRange(output.Split('\n').TakeLast(6));
                    Diag("  winws2 завершился. LastOutput: " + output.Replace("\n", " | "));
                    result = ZapretTestResult.Error(reasons.ToArray());
                }
                else
                {
                    result = await ProbeAsync(engine.ZapretDirectory, token);
                    Diag($"  ProbeAsync: passed={result.Passed}, targets={result.Targets.Count}");
                    foreach (var t in result.Targets)
                        Diag($"    {(t.IsOk ? "OK  " : "FAIL")} {t.Name,-22} {t.Address,-30} {t.Note}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            result = ZapretTestResult.Error("тест отменён");
        }
        catch (Exception ex)
        {
            result = ZapretTestResult.Error(ex.Message);
        }
        finally
        {
            try { engine.Stop(); } catch { }
            // Возвращаем прежнее состояние: если движок работал — запускаем его стратегию снова.
            if (wasRunning && !string.IsNullOrEmpty(previousStrategy))
            {
                try
                {
                    var prev = engine.ScanStrategies().FirstOrDefault(s =>
                        string.Equals(s.Name, previousStrategy, StringComparison.OrdinalIgnoreCase));
                    if (prev is not null)
                        engine.Start(prev, out _);
                }
                catch { }
            }
        }

        Results[strategy.Name] = result;
        return result;
    }

    // ---------------- Проверка целей ----------------

    private static async Task<ZapretTestResult> ProbeAsync(string zapretDirectory, CancellationToken token)
    {
        var targets = Instance.GetTargets(zapretDirectory);
        if (targets.Count == 0)
            return ZapretTestResult.Error("список контрольных адресов пуст");

        var tasks = targets.Select(t => ProbeTargetAsync(t, token)).ToArray();
        var results = await Task.WhenAll(tasks);
        return new ZapretTestResult { Targets = results };
    }

    private static async Task<ZapretTargetResult> ProbeTargetAsync(ZapretTarget target, CancellationToken token)
    {
        if (target.PingHost is not null)
        {
            var ms = await PingAsync(target.PingHost);
            return new ZapretTargetResult(target.Name, target.Address, target.Group, target.Required, true,
                ms >= 0 ? ZapretTargetStatus.Ok : ZapretTargetStatus.Failed, ms);
        }

        // Веб-цели проверяем тем же способом, что и сам Zapret — через curl.exe:
        // у .NET-клиента TLS-рукопожатие через обход работает иначе и может не проходить.
        var (ok, note) = CurlAvailable.Value
            ? await CurlProbeAsync(target.Url!, token)
            : await DotNetProbeAsync(target.Url!, token);

        return new ZapretTargetResult(target.Name, target.Address, target.Group, target.Required, false,
            ok ? ZapretTargetStatus.Ok : ZapretTargetStatus.Failed, Note: note);
    }

    private static readonly Lazy<bool> CurlAvailable = new(DetectCurl);

    private static bool DetectCurl()
    {
        try
        {
            var psi = new ProcessStartInfo("curl.exe", "--version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            return p.WaitForExit(3000) && p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>HEAD-запрос через curl.exe (как в «test zapret.ps1»). Exit 0 — цель открылась.</summary>
    private static async Task<(bool Ok, string Note)> CurlProbeAsync(string url, CancellationToken token)
    {
        try
        {
            var psi = new ProcessStartInfo("curl.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var arg in new[]
            {
                "-q", "--noproxy", "*", "-I", "-s", "-m", "6",
                "--connect-timeout", "4", "-o", "NUL", "-w", "%{http_code}", url
            })
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null) return (false, "curl не запустился");

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            try
            {
                await proc.WaitForExitAsync(token);
            }
            catch (OperationCanceledException)
            {
                // Тест прервали — не оставляем висеть curl.
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            var code = (await stdoutTask).Trim();
            _ = await stderrTask;
            var exit = proc.ExitCode;

            if (exit == 0 && code.Length > 0 && code != "000")
                return (true, "");

            var note = exit == 28 ? "таймаут"
                : exit != 0 ? $"curl exit {exit}"
                : $"HTTP {code}";
            return (false, note);
        }
        catch
        {
            return (false, "");
        }
    }

    /// <summary>Резервная проверка через .NET HttpClient (если curl.exe недоступен).</summary>
    private static async Task<(bool Ok, string Note)> DotNetProbeAsync(string url, CancellationToken token)
    {
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, ex.GetType().Name);
        }
    }

    private static async Task<int> PingAsync(string host)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 1500);
            return reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : -1;
        }
        catch
        {
            return -1;
        }
    }

    // ---------------- Загрузка targets.txt ----------------

    private sealed record TargetDef(string Name, string Address, string? Url, string? PingHost, string Group);

    private static IReadOnlyList<TargetDef> ReadTargetsFile(string zapretDirectory)
    {
        try
        {
            var file = Path.Combine(zapretDirectory ?? "", "utils", "targets.txt");
            if (string.IsNullOrEmpty(zapretDirectory) || !File.Exists(file))
                return BuiltinTargets;

            var result = new List<TargetDef>();
            var section = "";
            foreach (var raw in File.ReadAllLines(file))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith("###"))
                {
                    section = line.TrimStart('#').Trim();
                    continue;
                }
                if (line.StartsWith('#')) continue;

                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var name = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim().Trim('"');
                if (!IsWord(name) || value.Length == 0) continue;

                var group = Classify(section, name);
                if (value.StartsWith("PING:", StringComparison.OrdinalIgnoreCase))
                {
                    var host = value[5..].Trim();
                    if (host.Length > 0)
                        result.Add(new TargetDef(name, host, null, host, group)); // ping-only
                }
                else
                {
                    var url = NormalizeUrl(value);
                    if (url is not null)
                        result.Add(new TargetDef(name, HostOf(url), url, null, group)); // HTTP-цель
                }
            }

            return result.Count > 0 ? result : BuiltinTargets;
        }
        catch
        {
            return BuiltinTargets;
        }
    }

    /// <summary>Определяет группу цели по секции «### …» и/или имени (Discord/YouTube/…).</summary>
    private static string Classify(string section, string? name)
    {
        var s = (section + " " + name).ToLowerInvariant();
        if (s.Contains("discord")) return GroupDiscord;
        if (s.Contains("youtube") || s.Contains("youtu") || s.Contains("ytimg") || s.Contains("googlevideo"))
            return GroupYouTube;
        if (s.Contains("dns")) return "DNS";
        if (s.Contains("cloudflare")) return "Cloudflare";
        if (s.Contains("google")) return "Google";
        return "Прочее";
    }

    private static bool IsWord(string s)
        => s.Length > 0 && s.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>Приводит строку к абсолютному URL (принимает и «youtube.com», и «https://…»).</summary>
    private static string? NormalizeUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var line = raw.Trim().TrimStart('^', '*', '.');
        if (line.Length == 0 || line.StartsWith('#')) return null;

        if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(line, UriKind.Absolute, out var abs) ? abs.ToString() : null;

        if (line.Length < 3 || !line.Contains('.')) return null;
        return Uri.TryCreate("https://" + line, UriKind.Absolute, out var uri) ? uri.ToString() : null;
    }

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    /// <summary>Диагностический лог теста (рядом с exe) — для разбора проблем на чужой машине.</summary>
    private static void Diag(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "zapret-test-diag.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch { }
    }
}
