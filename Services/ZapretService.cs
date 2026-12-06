using System.Diagnostics;
using System.IO;
using System.Text;

namespace ProxiGUI.Services;

public sealed record ZapretStrategy(string Name, string FilePath);

public enum IPSetMode { Loaded, Any, None }

/// <summary>
/// Управление Zapret (DPI-обход): сканирование стратегий (*.bat в ./zapret/),
/// парсинг аргументов winws2.exe по логике service.bat из сборки
/// Flowseal/zapret-discord-youtube, скрытый запуск/остановка движка,
/// а также файлы-флаги game_filter.enabled и режим IPSet.
/// </summary>
public sealed class ZapretService
{
    public static ZapretService Instance { get; } = new();

    private Process? _process;

    /// <summary>Последние строки вывода winws2 — для диагностики мгновенного вылета.</summary>
    private readonly List<string> _recentOutput = new();
    private const int RecentOutputCap = 30;

    /// <summary>Текст вывода последнего запуска (для сообщений об ошибках).</summary>
    public string LastOutput
    {
        get { lock (_recentOutput) return string.Join("\n", _recentOutput); }
    }

    public string ZapretDirectory { get; set; } = string.Empty;

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Имя стратегии, которую запустили мы (null — не запущена / чужая).</summary>
    public string? ActiveStrategy { get; private set; }

    public event EventHandler? StateChanged;

    private ZapretService() { }

    public bool IsInstalled =>
        !string.IsNullOrEmpty(ZapretDirectory) &&
        File.Exists(Path.Combine(ZapretDirectory, "bin", "winws2.exe"));

    // ---------------- Стратегии ----------------

    /// <summary>Все .bat в корне ./zapret/, кроме service*.bat, с «натуральной» сортировкой чисел.</summary>
    public List<ZapretStrategy> ScanStrategies()
    {
        var result = new List<ZapretStrategy>();
        if (string.IsNullOrEmpty(ZapretDirectory) || !Directory.Exists(ZapretDirectory))
            return result;

        foreach (var file in Directory.GetFiles(ZapretDirectory, "*.bat"))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("service", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(new ZapretStrategy(Path.GetFileNameWithoutExtension(file), file));
        }

        result.Sort((a, b) => StringLogicalComparer(a.Name, b.Name));
        return result;
    }

    private static int StringLogicalComparer(string a, string b)
    {
        // Натуральная сортировка: "general (ALT 2)" < "general (ALT 10)".
        var na = System.Text.RegularExpressions.Regex.Replace(a, @"\d+", m => m.Value.PadLeft(8, '0'));
        var nb = System.Text.RegularExpressions.Regex.Replace(b, @"\d+", m => m.Value.PadLeft(8, '0'));
        return string.Compare(na, nb, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- Парсинг аргументов из .bat ----------------

    /// <summary>
    /// Порт логики service.bat: находим строку start ... winws2.exe", захватываем
    /// продолжения через ^, подставляем %BIN% / %LISTS% / %LUA% / %GameFilter*% /
    /// %YoutubeWSOptions% / %YoutubeWSProfile%.
    /// </summary>
    public string? ParseWinws2Args(string batPath)
    {
        string[] lines;
        try { lines = File.ReadAllLines(batPath); }
        catch { return null; }

        var capture = false;
        var finished = false;
        var sb = new StringBuilder();

        foreach (var raw in lines)
        {
            var line = raw;
            if (!capture)
            {
                if (!line.TrimStart().StartsWith("start ", StringComparison.OrdinalIgnoreCase))
                    continue;
                var idx = line.IndexOf("winws2.exe\"", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                line = line[(idx + "winws2.exe\"".Length)..];
                capture = true;
            }

            var trimmed = line.TrimEnd();
            var cont = trimmed.EndsWith('^');
            if (cont) trimmed = trimmed[..^1];
            trimmed = trimmed.Trim();
            if (trimmed.Length > 0)
                sb.Append(' ').Append(trimmed);

            if (!cont)
            {
                // Тонкость cmd: ^ переносит команду ЧЕРЕЗ пустые строки
                // (zapret разделяет ими блоки аргументов). Поэтому пустая
                // строка не завершает команду — просто пропускаем её.
                if (trimmed.Length == 0)
                    continue;
                finished = true;
                break;
            }
        }

        if (!capture || !finished) return null;

        var bin = Path.Combine(ZapretDirectory, "bin") + "\\";
        var lists = Path.Combine(ZapretDirectory, "lists") + "\\";
        var lua = Path.Combine(ZapretDirectory, "lua") + "\\";

        var args = sb.ToString()
            .Replace("%BIN%", bin)
            .Replace("%LISTS%", lists)
            .Replace("%LUA%", lua);

        var (gfTcp, gfUdp) = GetGameFilterRanges();
        args = args
            .Replace("%GameFilterTCP%", gfTcp)
            .Replace("%GameFilterUDP%", gfUdp)
            .Replace("%GameFilter%", gfTcp);

        var (wsOptions, wsProfile) = GetYoutubeWsArgs(lua);
        args = args
            .Replace("%YoutubeWSOptions%", wsOptions)
            .Replace("%YoutubeWSProfile%", wsProfile);

        return args.Trim();
    }

    // ---------------- Запуск / остановка ----------------

    /// <summary>
    /// Порт service.bat: user-списки должны существовать, иначе winws2 падает
    /// ("cannot access ipset file"). Создаём их с дефолтным содержимым.
    /// </summary>
    public void EnsureUserLists()
    {
        if (string.IsNullOrEmpty(ZapretDirectory)) return;
        try
        {
            var lists = Path.Combine(ZapretDirectory, "lists");
            Directory.CreateDirectory(lists);

            var ipsetUser = Path.Combine(lists, "ipset-exclude-user.txt");
            if (!File.Exists(ipsetUser))
                File.WriteAllText(ipsetUser, "203.0.113.113/32\n");

            var generalUser = Path.Combine(lists, "list-general-user.txt");
            if (!File.Exists(generalUser))
                File.WriteAllText(generalUser, "# Never leave this file empty\ndomain.example.abc\n");

            var excludeUser = Path.Combine(lists, "list-exclude-user.txt");
            if (!File.Exists(excludeUser))
                File.WriteAllText(excludeUser, "domain.example.abc\n");
        }
        catch { }
    }

    public bool Start(ZapretStrategy strategy, out string? error)
    {
        error = null;
        Stop();

        // Чужой winws2 (например, от службы zapret) конфликтует по драйверу WinDivert —
        // принудительно завершаем его перед запуском нового.
        KillStrayWinws2();

        EnsureUserLists();

        var exe = Path.Combine(ZapretDirectory, "bin", "winws2.exe");
        if (!File.Exists(exe))
        {
            error = $"Не найден файл: {exe}";
            return false;
        }

        var args = ParseWinws2Args(strategy.FilePath);
        if (string.IsNullOrEmpty(args))
        {
            error = $"Не удалось прочитать команду winws2 из {strategy.Name}.bat";
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = Path.Combine(ZapretDirectory, "bin"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            lock (_recentOutput) _recentOutput.Clear();
            p.OutputDataReceived += (_, ev) => AppendOutput(ev.Data);
            p.ErrorDataReceived += (_, ev) => AppendOutput(ev.Data);
            p.Exited += (_, _) =>
            {
                ActiveStrategy = null;
                StateChanged?.Invoke(this, EventArgs.Empty);
            };

            if (!p.Start())
            {
                error = "Не удалось запустить winws2.exe";
                return false;
            }

            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _process = p;
            ActiveStrategy = strategy.Name;
            // Привязываем к Job Object: при закрытии RelayBox ОС убьёт движок сама.
            JobObjectService.Assign(p);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Stop()
    {
        var p = _process;
        _process = null;
        ActiveStrategy = null;

        if (p is not null)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
                p.Dispose();

                // Драйвер WinDivert остаётся загруженным после смерти winws2 и
                // держит файлы (программу нельзя удалить). Выгружаем его —
                // как делает service.bat из zapret. При следующем старте
                // winws2 зарегистрирует драйвер заново.
                UnloadWinDivert(deleteService: false);
            }
            catch { }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Завершение при выходе GUI: свой процесс + страховка по пути.</summary>
    public void ShutdownChild()
    {
        Stop();
        KillStrayWinws2();
        if (!string.IsNullOrEmpty(ZapretDirectory))
            ProxifierService.KillByPath(Path.Combine(ZapretDirectory, "bin", "winws2.exe"));
        // При выходе удаляем и саму службу драйвера, чтобы система осталась чистой.
        UnloadWinDivert(deleteService: true);
    }

    /// <summary>
    /// Выгрузить драйвер WinDivert (его winws2 регистрирует заново при каждом старте).
    /// deleteService: true — удалить и запись о службе (при закрытии приложения).
    /// </summary>
    private static void UnloadWinDivert(bool deleteService)
    {
        foreach (var name in new[] { "WinDivert", "WinDivert14" })
        {
            RunSc($"stop {name}");
            if (deleteService)
                RunSc($"delete {name}");
        }
    }

    private static void RunSc(string arguments)
    {
        try
        {
            using var sc = Process.Start(new ProcessStartInfo("sc.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            sc?.WaitForExit(5000);
        }
        catch { }
    }

    private void AppendOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_recentOutput)
        {
            _recentOutput.Add(line.Trim());
            if (_recentOutput.Count > RecentOutputCap)
                _recentOutput.RemoveAt(0);
        }
    }

    /// <summary>Завершить все процессы winws2.exe, запущенные не нами, и остановить службу zapret.</summary>
    public void KillStrayWinws2()
    {
        // Служба zapret (ставится через service.bat) перезапускает winws2 после kill —
        // останавливаем её первой.
        try
        {
            var sc = Process.Start(new ProcessStartInfo("sc.exe", "stop zapret")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            sc?.WaitForExit(5000);
        }
        catch { }

        var ownPid = _process is { HasExited: false } own ? own.Id : 0;
        foreach (var p in Process.GetProcessesByName("winws2"))
        {
            try
            {
                if (p.Id == ownPid) continue;
                p.Kill();
                p.WaitForExit(3000);
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    /// <summary>Перезапуск активной стратегии (после смены game filter / ipset).</summary>
    public void RestartActive()
    {
        var name = ActiveStrategy ?? SettingsService.Current.ZapretStrategy;
        if (string.IsNullOrEmpty(name)) return;
        var strategy = ScanStrategies().FirstOrDefault(s =>
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (strategy is not null)
            Start(strategy, out _);
    }

    /// <summary>Если winws2 уже запущен не нами (через службу zapret или bat) — просто отражаем факт.</summary>
    public bool IsExternalWinws2Running()
    {
        if (IsRunning) return true;
        try { return Process.GetProcessesByName("winws2").Length > 0; }
        catch { return false; }
    }

    // ---------------- Game Filter ----------------

    public string GameFilterFlagPath =>
        Path.Combine(ZapretDirectory, "utils", "game_filter.enabled");

    public bool IsGameFilterEnabled => File.Exists(GameFilterFlagPath);

    public void SetGameFilter(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(GameFilterFlagPath)!);
                File.WriteAllText(GameFilterFlagPath, "mode=all\ntcp=1024-65535\nudp=1024-65535\n");
            }
            else if (File.Exists(GameFilterFlagPath))
            {
                File.Delete(GameFilterFlagPath);
            }
        }
        catch { }
    }

    /// <summary>Значения подстановки %GameFilterTCP%/%GameFilterUDP% по логике service.bat.</summary>
    public (string Tcp, string Udp) GetGameFilterRanges()
    {
        const string disabled = "12";
        const string defaultRange = "1024-65535";

        if (!IsGameFilterEnabled) return (disabled, disabled);

        var mode = "all";
        var tcp = defaultRange;
        var udp = defaultRange;
        try
        {
            foreach (var line in File.ReadAllLines(GameFilterFlagPath))
            {
                var idx = line.IndexOf('=');
                if (idx <= 0) continue;
                var key = line[..idx].Trim().ToLowerInvariant();
                var value = line[(idx + 1)..].Trim();
                switch (key)
                {
                    case "mode": mode = value; break;
                    case "tcp": if (value.Length > 0) tcp = value; break;
                    case "udp": if (value.Length > 0) udp = value; break;
                }
            }
        }
        catch { }

        return mode switch
        {
            "all" => (tcp, udp),
            "tcp" => (tcp, disabled),
            "udp" => (disabled, udp),
            _ => (disabled, disabled)
        };
    }

    // ---------------- IPSet ----------------

    public string IPSetListPath =>
        Path.Combine(ZapretDirectory, "lists", "ipset-all.txt");

    public IPSetMode GetIPSetMode()
    {
        try
        {
            if (!File.Exists(IPSetListPath)) return IPSetMode.Any;
            var text = File.ReadAllText(IPSetListPath);
            if (string.IsNullOrWhiteSpace(text)) return IPSetMode.Any;
            if (text.Contains("203.0.113.113/32")) return IPSetMode.None;
            return IPSetMode.Loaded;
        }
        catch { return IPSetMode.Any; }
    }

    /// <summary>Цикл Loaded ↔ None ↔ Any с файлом-заглушкой и .backup, как в service.bat.</summary>
    public void SetIPSetMode(IPSetMode mode)
    {
        var backup = IPSetListPath + ".backup";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IPSetListPath)!);
            switch (mode)
            {
                case IPSetMode.None:
                    if (File.Exists(IPSetListPath))
                    {
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(IPSetListPath, backup);
                    }
                    File.WriteAllText(IPSetListPath, "203.0.113.113/32\n");
                    break;

                case IPSetMode.Any:
                    File.WriteAllText(IPSetListPath, string.Empty);
                    break;

                case IPSetMode.Loaded:
                    if (File.Exists(backup))
                    {
                        if (File.Exists(IPSetListPath)) File.Delete(IPSetListPath);
                        File.Move(backup, IPSetListPath);
                    }
                    break;
            }
        }
        catch { }
    }

    // ---------------- YouTube WS (подстановки из service.bat) ----------------

    private (string Options, string Profile) GetYoutubeWsArgs(string luaDir)
    {
        var flagPath = Path.Combine(ZapretDirectory, "utils", "youtube_ws.enabled");

        var mode = "ws-disorder";
        try
        {
            if (File.Exists(flagPath))
            {
                foreach (var line in File.ReadAllLines(flagPath))
                    if (line.StartsWith("mode=", StringComparison.OrdinalIgnoreCase))
                        mode = line[5..].Trim();
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(flagPath)!);
                File.WriteAllText(flagPath, "mode=ws-disorder\n");
            }
        }
        catch { }

        string actions, extra;
        switch (mode)
        {
            case "disabled":
                return ("", "");
            case "ws-fake":
                actions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 " +
                          "--lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
                extra = " --blob=gz:0x00000000";
                break;
            case "ws-disorder2":
                actions = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
                extra = "";
                break;
            default: // ws-disorder
                actions = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
                extra = "";
                break;
        }

        var options = $"--wf-tcp-empty=1 --ipcache-hostname=1 " +
                      $"--lua-init=@\"{luaDir}wssize-compensate.lua\" " +
                      $"--lua-init=@\"{luaDir}wssize-retry.lua\"" + extra;

        var profile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com " +
                      "--payload=all --in-range=-s1 --lua-desync=wssize_first_retry " +
                      "--lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 " +
                      $"--payload=tls_client_hello {actions} --new";

        return (options, profile);
    }
}
