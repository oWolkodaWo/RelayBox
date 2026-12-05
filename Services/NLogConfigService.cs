using System.IO;

namespace ProxiGUI.Services;

/// <summary>
/// Жёсткое ограничение размера логов движка:
/// приводит ./core/NLog.config к каноническому виду (архивация после 1 МБ,
/// не более 5 архивных файлов) и удаляет раздутый logfile.txt (> 5 МБ).
/// Вызывается при старте GUI и после обновления ядра с GitHub.
/// </summary>
public static class NLogConfigService
{
    private const long MaxLogFileBytes = 5L * 1024 * 1024;

    private const string CanonicalConfig = """
        <?xml version="1.0" encoding="utf-8"?>

        <nlog xmlns="http://www.nlog-project.org/schemas/NLog.xsd"
              xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">

          <targets>
            <target name="file" xsi:type="File"
                    fileName="${basedir}/logs/logfile.txt"
                    archiveFileName="${basedir}/logs/archive/logfile_{#}.txt"
                    archiveAboveSize="1048576"
                    archiveNumbering="Rolling"
                    maxArchiveFiles="5" />
          </targets>

          <rules>
            <logger name="*" minlevel="Info" writeTo="file" />
          </rules>
        </nlog>

        """;

    /// <summary>Приводит NLog.config к каноническому виду, если лимиты отличаются.</summary>
    public static void EnsureConfig(string coreDirectory)
    {
        try
        {
            var path = Path.Combine(coreDirectory, "NLog.config");
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                if (text.Contains("archiveAboveSize=\"1048576\"") &&
                    text.Contains("maxArchiveFiles=\"5\""))
                    return; // уже в порядке
            }
            File.WriteAllText(path, CanonicalConfig);
        }
        catch { }
    }

    /// <summary>Удаляет logfile.txt, если он больше 5 МБ (файл может быть занят — тогда просто пропускаем).</summary>
    public static void CleanupOversizedLog(string coreDirectory)
    {
        try
        {
            var log = Path.Combine(coreDirectory, "logs", "logfile.txt");
            if (File.Exists(log) && new FileInfo(log).Length > MaxLogFileBytes)
                File.Delete(log);
        }
        catch { }
    }
}
