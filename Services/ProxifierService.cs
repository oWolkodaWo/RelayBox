using System.Diagnostics;
using System.IO;

namespace ProxiGUI.Services;

/// <summary>
/// Управляет скрытым дочерним процессом core\ProxiFyre.exe:
/// запуск/остановка/горячий перезапуск без окна консоли и корректное
/// завершение при выходе GUI.
/// </summary>
public sealed class ProxifierService
{
    public static ProxifierService Instance { get; } = new();

    private const int RecentOutputCap = 50;

    private Process? _process;
    private readonly List<string> _recentOutput = new();

    public string CoreDirectory { get; set; } = string.Empty;

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Последние строки вывода движка (для диагностики быстрых падений).</summary>
    public string LastOutput
    {
        get { lock (_recentOutput) return string.Join('\n', _recentOutput); }
    }

    /// <summary>Вызывается при любом изменении состояния процесса (в т.ч. при его самостоятельном выходе).</summary>
    public event EventHandler? StateChanged;

    private ProxifierService() { }

    /// <summary>
    /// Если ProxiFyre.exe из нашей папки core уже запущен (например, GUI перезапустили),
    /// "усыновляем" его, чтобы статус и кнопка показывали правду.
    /// </summary>
    public void TryAdoptRunning()
    {
        if (IsRunning) return;
        var exePath = Path.GetFullPath(Path.Combine(CoreDirectory, "ProxiFyre.exe"));
        foreach (var p in Process.GetProcessesByName("ProxiFyre"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path is not null && string.Equals(Path.GetFullPath(path), exePath, StringComparison.OrdinalIgnoreCase))
                {
                    _process = p;
                    _process.EnableRaisingEvents = true;
                    _process.Exited += OnExited;
                    StateChanged?.Invoke(this, EventArgs.Empty);
                    return;
                }
            }
            catch { }
            finally
            {
                if (!ReferenceEquals(_process, p)) p.Dispose();
            }
        }
    }

    public bool Start(out string? error)
    {
        error = null;
        if (IsRunning) return true;

        // Установленный «большой» ProxiFyre (служба ProxiFyreService из C:\Program Files)
        // конфликтует с нашим движком: тот падает с кодом 1056 (уже запущено).
        if (StopConflictingInstances())
        {
            MainWindow.Toast(
                ProxiGUI.Localization.Loc.T("PfConflictTitle"),
                ProxiGUI.Localization.Loc.T("PfConflictText"),
                Wpf.Ui.Controls.ControlAppearance.Caution);
        }

        // Не даём старому логу (например, от прошлого Debug) разрастаться:
        // перед стартом движка удаляем logfile.txt, если он больше 5 МБ.
        NLogConfigService.CleanupOversizedLog(CoreDirectory);

        var exe = Path.Combine(CoreDirectory, "ProxiFyre.exe");
        if (!File.Exists(exe))
        {
            error = $"Не найден файл: {exe}";
            return false;
        }

        Process p;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = CoreDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            // Вывод движка складываем в кольцевой буфер: если движок упадёт
            // сразу после старта, причину можно будет показать пользователю.
            lock (_recentOutput) _recentOutput.Clear();
            p.OutputDataReceived += (_, ev) => AppendOutput(ev.Data);
            p.ErrorDataReceived += (_, ev) => AppendOutput(ev.Data);
            p.Exited += OnExited;

            if (!p.Start())
            {
                error = "Не удалось запустить ProxiFyre.exe";
                p.Dispose();
                return false;
            }

            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _process = p;
            // Привязываем к Job Object: при закрытии RelayBox ОС убьёт движок сама.
            JobObjectService.Assign(p);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        // Движок может упасть мгновенно (битый конфиг, конфликт, нет драйвера).
        // Ждём секунду и проверяем: упал — отдаём причину наружу.
        if (p.WaitForExit(1000))
        {
            _process = null;
            var output = LastOutput;
            error = $"ProxiFyre.exe завершился сразу после старта (код {p.ExitCode}).";
            if (!string.IsNullOrWhiteSpace(output))
                error += "\n\n" + output;
            try { p.Dispose(); } catch { }
            StateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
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

    /// <summary>
    /// Останавливает конфликтующие экземпляры «чужого» ProxiFyre:
    /// службу ProxiFyreService (из MSI-установщика) и процессы ProxiFyre.exe
    /// не из нашей папки core. Возвращает true, если конфликт был найден.
    /// </summary>
    private bool StopConflictingInstances()
    {
        var conflict = false;

        // 1. Служба ProxiFyreService (ставится официальным MSI в C:\Program Files\ProxiFyre).
        try
        {
            var query = RunHidden("sc.exe", "query ProxiFyreService", out var queryOut);
            if (query == 0)
            {
                // Конфликт — только если служба реально РАБОТАЕТ.
                // Сам факт её наличия в остановленном виде нам не мешает.
                var running = queryOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase)
                              && !queryOut.Contains("NOT_RUNNING", StringComparison.OrdinalIgnoreCase)
                              || queryOut.Contains("START_PENDING", StringComparison.OrdinalIgnoreCase);
                if (running)
                {
                    conflict = true;
                    RunHidden("sc.exe", "stop ProxiFyreService", out _);
                    // Даём службе остановиться.
                    for (var i = 0; i < 20; i++)
                    {
                        Thread.Sleep(500);
                        RunHidden("sc.exe", "query ProxiFyreService", out var state);
                        if (state.Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) break;
                    }
                }

                // Если служба стоит в автозапуске — тихо переводим в ручной режим,
                // чтобы после перезагрузки она снова не перехватила драйвер.
                // Это не конфликт, уведомление не показываем.
                if (RunHidden("sc.exe", "qc ProxiFyreService", out var qc) == 0
                    && qc.Contains("AUTO_START", StringComparison.OrdinalIgnoreCase))
                {
                    RunHidden("sc.exe", "config ProxiFyreService start= demand", out _);
                }
            }
        }
        catch { }

        // 2. Чужие процессы ProxiFyre.exe (не из нашей папки core).
        var ourExe = Path.GetFullPath(Path.Combine(CoreDirectory, "ProxiFyre.exe"));
        foreach (var proc in Process.GetProcessesByName("ProxiFyre"))
        {
            try
            {
                var path = proc.MainModule?.FileName;
                if (path is null || string.Equals(
                        Path.GetFullPath(path), ourExe, StringComparison.OrdinalIgnoreCase))
                    continue;

                conflict = true;
                proc.Kill();
                proc.WaitForExit(3000);
            }
            catch { }
            finally { proc.Dispose(); }
        }

        return conflict;
    }

    private static int RunHidden(string fileName, string arguments, out string output)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi)!;
            output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
            proc.WaitForExit(10000);
            return proc.ExitCode;
        }
        catch (Exception ex)
        {
            output = ex.Message;
            return -1;
        }
    }

    public void Stop()
    {
        var p = _process;
        _process = null;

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
            }
            catch { }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Горячий перезапуск: новые правила подхватываются за доли секунды.</summary>
    public void Restart(out string? error)
    {
        Stop();
        Start(out error);
    }

    public void ShutdownChild()
    {
        Stop();
        // Страховка: добиваем любые ProxiFyre.exe именно из нашей папки core.
        KillByPath(Path.Combine(CoreDirectory, "ProxiFyre.exe"));
    }

    /// <summary>Завершить все процессы с указанным путём к exe (игнорируя чужие).</summary>
    public static void KillByPath(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return;
        string full;
        try { full = Path.GetFullPath(exePath); } catch { return; }
        var name = Path.GetFileNameWithoutExtension(full);
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path is not null && string.Equals(Path.GetFullPath(path), full, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    private void OnExited(object? sender, EventArgs e)
        => StateChanged?.Invoke(this, EventArgs.Empty);
}
