// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RestlessMoon.Logging;
using RestlessMoon.Server.Runtime;

namespace RestlessMoon.Server.Admin;

public enum AdminRole { Owner, Admin, Viewer }

public sealed class AdminAccount
{
    public string Username { get; set; } = "";
    public AdminRole Role { get; set; } = AdminRole.Admin;
    public string PasswordHash { get; set; } = "";
    /// <summary>Changes whenever the password changes; logged-in cookies carry it, so old sessions end.</summary>
    public string Stamp { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastLogin { get; set; }
}

/// <summary>
/// Admin accounts in data/admins.json. Passwords are PBKDF2-SHA256 (210,000 rounds,
/// 16-byte salt). Failed logins lock an account name and a source address for 10
/// minutes after 5 tries from one address (20 tries for any names from one address). With no accounts yet, a one-time setup code is printed to
/// the console and written to data/setup-code.txt; it is needed to create the first
/// (owner) account, so a stranger can't claim a freshly installed server.
/// </summary>
public sealed class AdminAccounts
{
    private const int Iterations = 210_000;
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(10);
    public const int MinPasswordLength = 10;

    private readonly string _path, _setupPath;
    private readonly object _gate = new();
    private List<AdminAccount> _accounts;
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> _failures = new();

    public string? SetupCode { get; private set; }

    public AdminAccounts(string dataDir)
    {
        _path = Path.Combine(dataDir, "admins.json");
        _setupPath = Path.Combine(dataDir, "setup-code.txt");
        _accounts = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<AdminAccount>>(File.ReadAllText(_path), SettingsStore.Json) ?? new()
            : new();
        if (_accounts.Count == 0)
        {
            SetupCode = RandomCode();
            File.WriteAllText(_setupPath, SetupCode + Environment.NewLine);
            FilePerms.OwnerOnly(_setupPath);
        }
        else if (File.Exists(_setupPath)) File.Delete(_setupPath);
    }

    public bool NeedsSetup { get { lock (_gate) return _accounts.Count == 0; } }

    public IReadOnlyList<AdminAccount> List() { lock (_gate) return _accounts.Select(Copy).ToList(); }

    public AdminAccount? Find(string username)
    {
        lock (_gate) return _accounts.FirstOrDefault(a => a.Username.Equals(username, StringComparison.OrdinalIgnoreCase)) is { } a ? Copy(a) : null;
    }

    // ---------------------------------------------------------------- login

    public bool IsLocked(string key, int max)
    {
        if (!_failures.TryGetValue(key, out var f)) return false;
        if (DateTimeOffset.Now - f.Since > LockTime) { _failures.TryRemove(key, out _); return false; }
        return f.Count >= max;
    }

    private void Fail(string key)
        => _failures.AddOrUpdate(key, _ => (1, DateTimeOffset.Now),
            (_, f) => DateTimeOffset.Now - f.Since > LockTime ? (1, DateTimeOffset.Now) : (f.Count + 1, f.Since));

    /// <summary>Checks a login. Returns the account, or null with a reason.</summary>
    public AdminAccount? Verify(string username, string password, string ip, out string? error)
    {
        error = null;
        // Lock per (name, address) so a stranger can't lock a real admin out from elsewhere,
        // plus a looser per-address limit against guessing many names.
        string userKey = "u:" + username.ToLowerInvariant() + "|" + ip, ipKey = "ip:" + ip;
        if (IsLocked(userKey, MaxFailures) || IsLocked(ipKey, MaxFailures * 4))
        {
            error = "Too many failed attempts. Try again in a few minutes.";
            return null;
        }
        AdminAccount? acct;
        lock (_gate) acct = _accounts.FirstOrDefault(a => a.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
        // Hash even for unknown names so timing doesn't reveal which names exist.
        bool ok = VerifyHash(password, acct?.PasswordHash ?? DummyHash);
        if (acct == null || !ok)
        {
            Fail(userKey); Fail(ipKey);
            Logger.Warning("[Admin] failed login for '{0}' from {1}", username, ip);
            error = "Wrong username or password.";
            return null;
        }
        _failures.TryRemove(userKey, out _);
        lock (_gate) { acct.LastLogin = DateTimeOffset.Now; Save(); }
        Logger.Info("[Admin] '{0}' logged in from {1}", acct.Username, ip);
        return Copy(acct);
    }

    // ---------------------------------------------------------------- changes

    public string? CreateFirst(string code, string username, string password)
    {
        lock (_gate)
        {
            if (_accounts.Count > 0 || SetupCode == null) return "Setup is already done.";
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant()), Encoding.UTF8.GetBytes(SetupCode)))
                return "That setup code is wrong. It is in data/setup-code.txt and in the server console.";
            var err = CheckNew(username, password);
            if (err != null) return err;
            _accounts.Add(NewAccount(username, password, AdminRole.Owner));
            Save();
            SetupCode = null;
            try { File.Delete(_setupPath); } catch { }
        }
        Logger.Warning("[Admin] first account '{0}' (owner) created", username);
        return null;
    }

    public string? Create(string username, string password, AdminRole role)
    {
        lock (_gate)
        {
            if (_accounts.Any(a => a.Username.Equals(username, StringComparison.OrdinalIgnoreCase))) return "That username is taken.";
            var err = CheckNew(username, password);
            if (err != null) return err;
            _accounts.Add(NewAccount(username, password, role));
            Save();
        }
        return null;
    }

    public string? Delete(string username)
    {
        lock (_gate)
        {
            var a = _accounts.FirstOrDefault(x => x.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            if (a == null) return "No such account.";
            if (a.Role == AdminRole.Owner && _accounts.Count(x => x.Role == AdminRole.Owner) == 1) return "You can't delete the last owner.";
            _accounts.Remove(a);
            Save();
        }
        return null;
    }

    public string? SetRole(string username, AdminRole role)
    {
        lock (_gate)
        {
            var a = _accounts.FirstOrDefault(x => x.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            if (a == null) return "No such account.";
            if (a.Role == AdminRole.Owner && role != AdminRole.Owner && _accounts.Count(x => x.Role == AdminRole.Owner) == 1)
                return "You can't demote the last owner.";
            a.Role = role;
            a.Stamp = NewStamp();
            Save();
        }
        return null;
    }

    public string? SetPassword(string username, string? current, string password)
    {
        lock (_gate)
        {
            var a = _accounts.FirstOrDefault(x => x.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            if (a == null) return "No such account.";
            if (current != null && !VerifyHash(current, a.PasswordHash)) return "Your current password is wrong.";
            if (password.Length < MinPasswordLength) return $"Use at least {MinPasswordLength} characters.";
            a.PasswordHash = Hash(password);
            a.Stamp = NewStamp();
            Save();
        }
        return null;
    }

    /// <summary>Is a logged-in cookie (username + stamp) still valid?</summary>
    public AdminAccount? Validate(string username, string stamp)
    {
        lock (_gate)
        {
            var a = _accounts.FirstOrDefault(x => x.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            return a != null && a.Stamp == stamp ? Copy(a) : null;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static string? CheckNew(string username, string password)
    {
        if (username.Length is < 3 or > 32 || !username.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.'))
            return "Usernames are 3 to 32 letters, digits, '_', '-' or '.'.";
        if (password.Length < MinPasswordLength) return $"Use at least {MinPasswordLength} characters for the password.";
        return null;
    }

    private static AdminAccount NewAccount(string u, string p, AdminRole r)
        => new() { Username = u, Role = r, PasswordHash = Hash(p), Stamp = NewStamp(), Created = DateTimeOffset.Now };

    private static AdminAccount Copy(AdminAccount a) => new()
    {
        Username = a.Username, Role = a.Role, PasswordHash = "", Stamp = a.Stamp, Created = a.Created, LastLogin = a.LastLogin
    };

    private void Save()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_accounts, SettingsStore.Json));
        File.Move(tmp, _path, overwrite: true);
        FilePerms.OwnerOnly(_path);
    }

    private static readonly string DummyHash = Hash("not-a-real-password");

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public static bool VerifyHash(string password, string stored)
    {
        var p = stored.Split('$');
        if (p.Length != 4 || p[0] != "pbkdf2-sha256" || !int.TryParse(p[1], out var it)) return false;
        var salt = Convert.FromBase64String(p[2]);
        var want = Convert.FromBase64String(p[3]);
        var got = Rfc2898DeriveBytes.Pbkdf2(password, salt, it, HashAlgorithmName.SHA256, want.Length);
        return CryptographicOperations.FixedTimeEquals(got, want);
    }

    private static string NewStamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12));

    private static string RandomCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // no 0/O/1/I
        var b = RandomNumberGenerator.GetBytes(10);
        return new string(b.Select(x => alphabet[x % alphabet.Length]).ToArray());
    }
}
