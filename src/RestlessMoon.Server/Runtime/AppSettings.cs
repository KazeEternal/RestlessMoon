// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Text.Json;
using System.Text.Json.Serialization;
using RestlessMoon.Dns;
using RestlessMoon.Logging;

namespace RestlessMoon.Server.Runtime;

public enum PlayerAccessMode { Open, BanList, AllowList }
public enum AdminAllowFrom { Local, Private, Any }
public enum CertificateMode { SelfSigned, File, LetsEncrypt }
public enum McpScope { ReadOnly, Admin }

/// <summary>The MCP endpoint (/mcp) that lets AI assistants read the server and, with an
/// admin-scope token, act on it. Tokens live in data/mcp-tokens.json.</summary>
public sealed class McpSettings
{
    public bool Enabled { get; set; }
    /// <summary>Who may reach /mcp. Plain HTTP is accepted only from this machine.</summary>
    public AdminAllowFrom AllowFrom { get; set; } = AdminAllowFrom.Local;
}

public sealed class PlayerAccessSettings
{
    /// <summary>Open: anyone plays. BanList: anyone except banned. AllowList: only listed players.</summary>
    public PlayerAccessMode Mode { get; set; } = PlayerAccessMode.Open;
    /// <summary>Entries: a PSN online id ("SomePlayer_123"), "id:&lt;PSN user id&gt;", or "ip:&lt;address&gt;".</summary>
    public List<string> Banned { get; set; } = new();
    public List<string> Allowed { get; set; } = new();
}

public sealed class CertificateSettings
{
    public CertificateMode Mode { get; set; } = CertificateMode.SelfSigned;
    /// <summary>File mode: a .pfx, or a PEM certificate (with <see cref="KeyPath"/>).</summary>
    public string Path { get; set; } = "";
    public string KeyPath { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>Let's Encrypt: the domain that points at this server, and a contact e-mail.</summary>
    public string Domain { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>Let's Encrypt: must be true (you accept their subscriber agreement).</summary>
    public bool AcceptTerms { get; set; }
    /// <summary>Let's Encrypt: use the staging CA (untrusted certs, generous limits) while testing.</summary>
    public bool UseStaging { get; set; }
}

public sealed class AdminSettings
{
    /// <summary>Plain HTTP port: game HTTP endpoints, and a redirect to HTTPS for the admin site.</summary>
    public int HttpPort { get; set; } = 8077;
    public int HttpsPort { get; set; } = 8443;
    /// <summary>Local: this machine only. Private: this machine, the LAN and VPN addresses. Any: everyone.</summary>
    public AdminAllowFrom AllowFrom { get; set; } = AdminAllowFrom.Private;
    public bool RequireHttps { get; set; } = true;
    /// <summary>Hide player IP addresses on the admin pages.</summary>
    public bool HidePlayerIps { get; set; }
    public CertificateSettings Certificate { get; set; } = new();
    public McpSettings Mcp { get; set; } = new();
}

public sealed class MatchmakingSettings
{
    /// <summary>Quick match may also put strangers in "Friends Can Join" lobbies. Off: only
    /// crewmates (and admin placements) reach those.</summary>
    public bool FillFriendsLobbies { get; set; }
}

public sealed class AppSettings
{
    public DnsOptions Dns { get; set; } = new();
    public PlayerAccessSettings PlayerAccess { get; set; } = new();
    public AdminSettings Admin { get; set; } = new();
    public MatchmakingSettings Matchmaking { get; set; } = new();
}

/// <summary>Loads and saves data/settings.json. Updates replace the whole object.</summary>
public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;
    private readonly object _gate = new();
    public string DataDir { get; }
    public AppSettings Current { get; private set; }
    public event Action<AppSettings, AppSettings>? Changed;

    public SettingsStore(string dataDir)
    {
        DataDir = dataDir;
        Directory.CreateDirectory(dataDir);
        _path = System.IO.Path.Combine(dataDir, "settings.json");
        Current = Load();
    }

    private AppSettings Load()
    {
        if (File.Exists(_path))
        {
            try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new(); }
            catch (Exception ex)
            {
                Logger.Error("[Settings] {0} is not valid ({1}); using defaults. Fix or delete the file.", _path, ex.Message);
                return new AppSettings();
            }
        }
        var s = new AppSettings();
        Write(s);
        Logger.Info("[Settings] created {0} with defaults", _path);
        return s;
    }

    public void Update(AppSettings next)
    {
        AppSettings prev;
        lock (_gate)
        {
            prev = Current;
            Write(next);
            Current = next;
        }
        Changed?.Invoke(prev, next);
    }

    /// <summary>Deep copy, for editing without touching the live object.</summary>
    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(Current, Json), Json)!;

    private void Write(AppSettings s)
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, _path, overwrite: true);
        FilePerms.OwnerOnly(_path);
    }
}

public static class FilePerms
{
    /// <summary>On Linux/macOS, restrict a secrets file to its owner (chmod 600).</summary>
    public static void OwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    }
}
