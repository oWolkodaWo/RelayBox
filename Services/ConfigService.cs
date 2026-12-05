using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProxiGUI.Models;

namespace ProxiGUI.Services;

/// <summary>Сетевая часть правил-шаблона (применяется ко всем правилам).</summary>
public sealed class NetworkOptions
{
    public bool Tcp { get; set; } = true;
    public bool Udp { get; set; } = true;
    public bool IPv4 { get; set; } = true;
    public bool IPv6 { get; set; } = true;
    public bool BypassLan { get; set; }

    public string Transport { get; set; } = "TCP"; // TCP / TLS
    public string TlsServerName { get; set; } = "";
    public string TlsPinnedSha256 { get; set; } = "";
    public bool TlsAllowInvalidCertificate { get; set; }
}

/// <summary>
/// Читает и пишет ./core/app-config.json, сохраняя формат файла ProxiFyre:
/// посторонние ключи (dns, excludes и т.д.) остаются нетронутыми.
/// Модель: один шаблон правила (endpoint, auth, сеть, TLS) + массив proxies,
/// который пересобирается из списка карточек GUI.
/// </summary>
public sealed class ConfigService
{
    public const string DefaultEndpoint = "127.0.0.1:6622";

    public string CoreDirectory { get; }
    public string ConfigPath { get; }

    private JsonObject _doc = new();
    private JsonObject? _templateRule;

    public ConfigService()
    {
        CoreDirectory = ResolveCoreDirectory();
        ConfigPath = Path.Combine(CoreDirectory, "app-config.json");
    }

    private static string ResolveCoreDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "core", "ProxiFyre.exe")))
                return Path.Combine(dir.FullName, "core");
        }
        return Path.Combine(AppContext.BaseDirectory, "core");
    }

    // ---------------- Загрузка ----------------

    public (string Endpoint, List<AppEntry> Entries) Load()
    {
        if (File.Exists(ConfigPath))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(ConfigPath));
                if (node is JsonObject obj)
                    _doc = obj;
            }
            catch
            {
                // Битый JSON не трогаем, чтобы не затереть ручную правку.
                _doc = new JsonObject();
            }
        }

        if (_doc.Count == 0)
        {
            _doc = new JsonObject
            {
                ["logLevel"] = "Error",
                ["bypassLan"] = false,
                ["proxies"] = new JsonArray(),
                ["excludes"] = new JsonArray()
            };
        }

        var endpoint = DefaultEndpoint;
        var entries = new List<AppEntry>();

        var proxies = _doc["proxies"] as JsonArray;
        _templateRule = proxies?.OfType<JsonObject>().FirstOrDefault()?.DeepClone() as JsonObject;

        if (_templateRule?["socks5ProxyEndpoint"] is JsonValue ep &&
            ep.TryGetValue<string>(out var epStr) && !string.IsNullOrWhiteSpace(epStr))
        {
            endpoint = epStr;
        }

        if (proxies is not null)
        {
            foreach (var ruleNode in proxies)
            {
                if (ruleNode is not JsonObject rule) continue;

                var enabled = true;
                try
                {
                    if (rule["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var b))
                        enabled = b;
                }
                catch { }

                if (rule["appNames"] is not JsonArray appNames) continue;
                foreach (var appNameNode in appNames)
                {
                    try
                    {
                        var match = appNameNode?.GetValue<string>();
                        if (!string.IsNullOrEmpty(match))
                            entries.Add(AppEntry.FromMatch(match, enabled, SettingsService.LookupIconPath));
                    }
                    catch { }
                }
            }
        }

        return (endpoint, entries);
    }

    // ---------------- Чтение настроек из шаблона/документа ----------------

    public string GetLogLevel()
    {
        try
        {
            if (_doc["logLevel"] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                return s;
        }
        catch { }
        return "Error";
    }

    public (string Username, string Password) GetAuth()
    {
        var t = _templateRule;
        return (GetString(t, "username"), GetString(t, "password"));
    }

    public NetworkOptions GetNetworkOptions()
    {
        var t = _templateRule;
        var opts = new NetworkOptions();

        var protocols = GetStringArray(t, "supportedProtocols");
        if (protocols.Count > 0)
        {
            opts.Tcp = protocols.Contains("TCP");
            opts.Udp = protocols.Contains("UDP");
        }

        var families = GetStringArray(t, "supportedAddressFamilies");
        if (families.Count > 0)
        {
            opts.IPv4 = families.Contains("IPv4");
            opts.IPv6 = families.Contains("IPv6");
        }

        try
        {
            if (_doc["bypassLan"] is JsonValue b && b.TryGetValue<bool>(out var bv))
                opts.BypassLan = bv;
        }
        catch { }

        var transport = GetString(t, "socks5Transport");
        if (!string.IsNullOrWhiteSpace(transport))
            opts.Transport = transport;

        opts.TlsServerName = GetString(t, "tlsServerName");
        opts.TlsPinnedSha256 = GetString(t, "tlsPinnedSha256");
        try
        {
            if (t?["tlsAllowInvalidCertificate"] is JsonValue iv && iv.TryGetValue<bool>(out var ib))
                opts.TlsAllowInvalidCertificate = ib;
        }
        catch { }

        return opts;
    }

    // ---------------- Изменение настроек ----------------

    public void SetLogLevel(string level) => _doc["logLevel"] = level;

    public void SetAuth(string username, string password)
    {
        var t = EnsureTemplate();
        t["username"] = username;
        t["password"] = password;
    }

    public void SetNetworkOptions(NetworkOptions o)
    {
        _doc["bypassLan"] = o.BypassLan;

        var t = EnsureTemplate();
        var protocols = new JsonArray();
        if (o.Tcp) protocols.Add("TCP");
        if (o.Udp) protocols.Add("UDP");
        t["supportedProtocols"] = protocols;

        var families = new JsonArray();
        if (o.IPv4) families.Add("IPv4");
        if (o.IPv6) families.Add("IPv6");
        t["supportedAddressFamilies"] = families;

        t["socks5Transport"] = o.Transport == "TLS" ? "TLS" : "TCP";
        SetOrRemove(t, "tlsServerName", o.TlsServerName);
        SetOrRemove(t, "tlsPinnedSha256", o.TlsPinnedSha256);
        t["tlsAllowInvalidCertificate"] = o.TlsAllowInvalidCertificate;
    }

    public void SetEndpoint(string endpoint)
        => EnsureTemplate()["socks5ProxyEndpoint"] =
            string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();

    // ---------------- Сборка proxies из карточек ----------------

    /// <summary>Пересобирает массив proxies из списка карточек (каждая = отдельное правило-клон шаблона).</summary>
    public void SyncEntries(IEnumerable<AppEntry> entries)
    {
        var proxies = new JsonArray();
        foreach (var entry in entries)
        {
            var rule = EnsureTemplate().DeepClone() as JsonObject ?? CreateDefaultRule();
            rule.Remove("id");
            rule["appNames"] = new JsonArray(entry.Match);

            if (entry.Enabled)
                rule.Remove("enabled");
            else
                rule["enabled"] = false;

            proxies.Add(rule);
        }
        _doc["proxies"] = proxies;
    }

    /// <summary>Атомарная запись конфига на диск.</summary>
    public void Save()
    {
        var json = _doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        Directory.CreateDirectory(CoreDirectory);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, json + Environment.NewLine);
        File.Move(tmp, ConfigPath, true);
    }

    // ---------------- Внутреннее ----------------

    private JsonObject EnsureTemplate()
        => _templateRule ??= CreateDefaultRule();

    private static void SetOrRemove(JsonObject obj, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            obj.Remove(key);
        else
            obj[key] = value;
    }

    private static string GetString(JsonObject? obj, string key)
    {
        try
        {
            if (obj?[key] is JsonValue v && v.TryGetValue<string>(out var s))
                return s ?? "";
        }
        catch { }
        return "";
    }

    private static HashSet<string> GetStringArray(JsonObject? obj, string key)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (obj?[key] is JsonArray arr)
                foreach (var item in arr)
                    if (item is JsonValue v && v.TryGetValue<string>(out var s) && s is not null)
                        set.Add(s);
        }
        catch { }
        return set;
    }

    private static JsonObject CreateDefaultRule() => new()
    {
        ["appNames"] = new JsonArray(),
        ["socks5ProxyEndpoint"] = DefaultEndpoint,
        ["username"] = "",
        ["password"] = "",
        ["socks5Transport"] = "TCP",
        ["tlsAllowInvalidCertificate"] = false,
        ["supportedProtocols"] = new JsonArray("TCP", "UDP"),
        ["supportedAddressFamilies"] = new JsonArray("IPv4", "IPv6")
    };
}
