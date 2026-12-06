using System.Diagnostics;

namespace ProxiGUI.Services;

/// <summary>
/// Автозапуск через Планировщик задач Windows (ONLOGON + наивысшие права):
/// при входе в систему ProxiGUI стартует уже от администратора, без окна UAC.
/// </summary>
public static class AutorunService
{
    private const string TaskName = "RelayBox";
    private const string LegacyTaskName = "ProxiGUI";

    public static bool IsEnabled()
    {
        var (code, _) = RunSchtasks($"/Query /TN \"{TaskName}\"");
        return code == 0;
    }

    public static bool Enable(out string? error)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            error = "Не удалось определить путь к RelayBox.exe";
            return false;
        }

        // Убираем задачу от старого имени приложения, чтобы не стартовали обе.
        RunSchtasks($"/Delete /TN \"{LegacyTaskName}\" /F");

        var (code, output) = RunSchtasks(
            $"/Create /TN \"{TaskName}\" /SC ONLOGON /RL HIGHEST /F /TR \"\\\"{exe}\\\" --minimized\"");
        error = code == 0 ? null : output;
        if (code == 0)
        {
            SettingsService.Current.AutorunExePath = exe;
            SettingsService.Save();
        }
        return code == 0;
    }

    public static bool Disable(out string? error)
    {
        var (code, output) = RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
        error = code == 0 ? null : output;
        if (code == 0)
        {
            SettingsService.Current.AutorunExePath = "";
            SettingsService.Save();
        }
        return code == 0;
    }

    /// <summary>
    /// Самолечение автозапуска: вызывается при старте программы.
    /// Если программу перенесли в другую папку (задача ссылается на старый путь)
    /// или задача пропала, а автозапуск был включён — пересоздаём задачу тихо.
    /// </summary>
    public static void EnsureUpToDate()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            var registered = SettingsService.Current.AutorunExePath;
            var taskExists = IsEnabled();

            // Автозапуск не включался — нечего чинить.
            if (!taskExists && string.IsNullOrEmpty(registered)) return;

            // Путь совпадает и задача жива — всё хорошо.
            if (taskExists && string.Equals(registered, exe, StringComparison.OrdinalIgnoreCase)) return;

            // Перенос папки или потерянная задача: пересоздаём с текущим путём.
            Enable(out _);
        }
        catch { }
    }

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            return (p.ExitCode, output.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
