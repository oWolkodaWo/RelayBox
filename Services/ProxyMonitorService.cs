using System.Net.Sockets;

namespace ProxiGUI.Services;

/// <summary>
/// Фоновая проверка доступности SOCKS5-endpoint: раз в 3 секунды
/// пытается установить TCP-соединение (с таймаутом 1.5 с).
/// </summary>
public sealed class ProxyMonitorService
{
    public static ProxyMonitorService Instance { get; } = new();

    public enum ProxyState
    {
        Unknown,    // endpoint ещё не задан / пустой
        Checking,   // проверка идёт прямо сейчас
        Up,         // прокси отвечает
        Down        // прокси недоступен
    }

    private readonly object _sync = new();
    private string _endpoint = string.Empty;
    private CancellationTokenSource? _cts;

    public ProxyState Current { get; private set; } = ProxyState.Unknown;

    public event EventHandler? StateChanged;

    private ProxyMonitorService() { }

    /// <summary>Вызывать при изменении адреса: перезапускает цикл проверки для нового endpoint.</summary>
    public void SetEndpoint(string? endpoint)
    {
        endpoint = endpoint?.Trim() ?? string.Empty;
        lock (_sync)
        {
            if (string.Equals(_endpoint, endpoint, StringComparison.OrdinalIgnoreCase))
                return;
            _endpoint = endpoint;
        }
        RestartLoop();
    }

    public void RefreshNow() => RestartLoop();

    private void RestartLoop()
    {
        lock (_sync)
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
        }
        SetState(string.IsNullOrEmpty(_endpoint) ? ProxyState.Unknown : ProxyState.Checking);

        var token = _cts.Token;
        var endpoint = _endpoint;
        if (string.IsNullOrEmpty(endpoint)) return;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                var up = await ProbeAsync(endpoint, token);
                if (token.IsCancellationRequested) return;
                SetState(up ? ProxyState.Up : ProxyState.Down);
                try { await Task.Delay(3000, token); }
                catch (OperationCanceledException) { return; }
            }
        }, token);
    }

    private static async Task<bool> ProbeAsync(string endpoint, CancellationToken token)
    {
        if (!TryParse(endpoint, out var host, out var port)) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(1500);
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeout.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParse(string endpoint, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        var idx = endpoint.LastIndexOf(':');
        if (idx <= 0 || idx == endpoint.Length - 1) return false;
        host = endpoint[..idx].Trim('[', ']');
        return int.TryParse(endpoint[(idx + 1)..], out port) && port is > 0 and <= 65535;
    }

    private void SetState(ProxyState state)
    {
        if (Current == state) return;
        Current = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
