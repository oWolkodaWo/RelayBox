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

    private Process? _process;

    public string CoreDirectory { get; set; } = string.Empty;

    public bool IsRunning => _process is { HasExited: false };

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

        // Не даём старому логу (например, от прошлого Debug) разрастаться:
        // перед стартом движка удаляем logfile.txt, если он больше 5 МБ.
        NLogConfigService.CleanupOversizedLog(CoreDirectory);

        var exe = Path.Combine(CoreDirectory, "ProxiFyre.exe");
        if (!File.Exists(exe))
        {
            error = $"Не найден файл: {exe}";
            return false;
        }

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
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            // Вывод движка читаем в никуда, чтобы дочерний процесс не встал на полном буфере.
            p.OutputDataReceived += (_, _) => { };
            p.ErrorDataReceived += (_, _) => { };
            p.Exited += OnExited;

            if (!p.Start())
            {
                error = "Не удалось запустить ProxiFyre.exe";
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

        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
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
