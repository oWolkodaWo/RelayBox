using System.IO;
using System.Net.Http;

namespace ProxiGUI.Services;

public sealed record ZapretTestResult(int Ok, int Total, IReadOnlyList<string> Failed, IReadOnlyList<string>? Skipped = null)
{
    public string ShortText => $"{Ok}/{Total}";
}

/// <summary>
/// Тест стратегий Zapret без консоли: временно запускает winws2.exe с аргументами
/// стратегии и параллельно проверяет контрольные адреса (системный WinDivert-фильтр
/// действует и на наши запросы). Список адресов — из zapret/lists/list-general.txt,
/// а если сборка ещё не скачана — встроенный резервный.
/// </summary>
public sealed class ZapretTestService
{
    public static ZapretTestService Instance { get; } = new();

    private ZapretTestService() { }

    private static readonly string[] BuiltinUrls =
    {
        "https://www.youtube.com/generate_204",
        "https://www.google.com/generate_204",
        "https://discord.com",
        "https://discord.gg",
        "https://discord.media",
        "https://googlevideo.com",
        "https://gstatic.com",
        "https://cloudflare.com",
        "https://x.com",
        "https://instagram.com",
        "https://facebook.com",
        "https://rutracker.org"
    };

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RelayBox/1.0");
        return client;
    }

    public Dictionary<string, ZapretTestResult> Results { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Контрольные адреса: из list-general.txt (первые 15 доменов) или встроенные.</summary>
    public IReadOnlyList<string> GetControlUrls(string zapretDirectory)
    {
        try
        {
            var listFile = Path.Combine(zapretDirectory, "lists", "list-general.txt");
            if (File.Exists(listFile))
            {
                var domains = File.ReadAllLines(listFile)
                    .Select(l => l.Trim())
                    // ^ — маркер точного совпадения хоста в zapret, * — маска поддоменов.
                    .Select(l => l.TrimStart('^', '*', '.'))
                    .Where(l => l.Length > 2 && !l.StartsWith('#') && l.Contains('.')
                                && Uri.TryCreate("https://" + l, UriKind.Absolute, out _))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(15)
                    .Select(d => "https://" + d)
                    .ToList();
                if (domains.Count >= 5)
                    return domains;
            }
        }
        catch { }
        return BuiltinUrls;
    }

    /// <summary>
    /// Проверяет одну стратегию: останавливает текущий движок, запускает тестируемый,
    /// прогоняет контрольные адреса, возвращает прежнее состояние.
    /// Никогда не бросает исключений — причина ошибки попадает в Failed.
    /// </summary>
    public async Task<ZapretTestResult> TestStrategyAsync(
        ZapretStrategy strategy, CancellationToken token = default)
    {
        var engine = ZapretService.Instance;
        var wasRunning = engine.IsRunning;
        var previousStrategy = engine.ActiveStrategy;

        ZapretTestResult result;
        try
        {
            engine.Stop();
            if (!engine.Start(strategy, out var startError))
            {
                result = new ZapretTestResult(0, 0,
                    new List<string> { startError ?? "не удалось запустить winws2.exe" });
            }
            else
            {
                await Task.Delay(1500, token); // даём фильтру подняться
                if (!engine.IsRunning)
                {
                    var reasons = new List<string> { "winws2.exe завершился сразу после старта" };
                    var output = engine.LastOutput;
                    if (!string.IsNullOrWhiteSpace(output))
                        reasons.AddRange(output.Split('\n').TakeLast(6));
                    result = new ZapretTestResult(0, 0, reasons);
                }
                else
                {
                    result = await ProbeAsync(engine.ZapretDirectory, token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            result = new ZapretTestResult(0, 0, new List<string> { "тест отменён" });
        }
        catch (Exception ex)
        {
            result = new ZapretTestResult(0, 0, new List<string> { ex.Message });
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

    private static async Task<ZapretTestResult> ProbeAsync(string zapretDirectory, CancellationToken token)
    {
        var urls = Instance.GetControlUrls(zapretDirectory);

        // Сначала DNS: домен, который вообще не резолвится (например, «про запас»
        // добавленные cloudflareapps.com), не откроется ни через одну стратегию —
        // такие пропускаем, чтобы не портить статистику.
        var dnsChecks = urls.Select(async url =>
        {
            var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(3000);
                var addresses = await System.Net.Dns.GetHostAddressesAsync(host, cts.Token);
                return (Url: url, Resolves: addresses.Length > 0);
            }
            catch
            {
                return (Url: url, Resolves: false);
            }
        }).ToArray();

        var dns = await Task.WhenAll(dnsChecks);
        var alive = dns.Where(d => d.Resolves).Select(d => d.Url).ToList();
        var skipped = dns.Where(d => !d.Resolves)
            .Select(d => Uri.TryCreate(d.Url, UriKind.Absolute, out var u) ? u.Host : d.Url)
            .ToList();

        // Если резолвится совсем мало — что-то не так с DNS, тестируем как есть.
        if (alive.Count < 5) { alive = urls.ToList(); skipped.Clear(); }

        var tasks = alive.Select(async url =>
        {
            try
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                return (Url: url, Ok: true);
            }
            catch
            {
                return (Url: url, Ok: false);
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks);
        var failed = results.Where(r => !r.Ok)
            .Select(r => Uri.TryCreate(r.Url, UriKind.Absolute, out var uri) ? uri.Host : r.Url)
            .ToList();
        return new ZapretTestResult(results.Count(r => r.Ok), results.Length, failed, skipped);
    }
}
