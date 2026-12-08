// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RestlessMoon.Server.Runtime;

namespace RestlessMoon.Server.Mcp;

public sealed class McpToken
{
    public string Name { get; set; } = "";
    public McpScope Scope { get; set; } = McpScope.ReadOnly;
    /// <summary>SHA-256 of the token, hex. The token itself is shown once and never stored.</summary>
    public string Hash { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public string CreatedBy { get; set; } = "";
}

/// <summary>Access tokens for the MCP endpoint, in data/mcp-tokens.json (hashes only).</summary>
public sealed class McpTokens
{
    public const string Prefix = "rm_mcp_";
    private readonly string _path;
    private readonly object _gate = new();
    private List<McpToken> _tokens;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastUsed = new(StringComparer.OrdinalIgnoreCase);

    public McpTokens(string dataDir)
    {
        _path = Path.Combine(dataDir, "mcp-tokens.json");
        _tokens = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<McpToken>>(File.ReadAllText(_path), SettingsStore.Json) ?? new()
            : new();
    }

    public IReadOnlyList<(McpToken Token, DateTimeOffset? LastUsed)> List()
    {
        lock (_gate)
            return _tokens.Select(t => (t, _lastUsed.TryGetValue(t.Name, out var d) ? d : (DateTimeOffset?)null)).ToList();
    }

    /// <summary>Makes a token; returns an error, or null and the token text (shown to the owner once).</summary>
    public string? Create(string name, McpScope scope, string by, out string token)
    {
        token = "";
        name = name.Trim();
        if (name.Length is < 1 or > 40 || !name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ' '))
            return "Give the token a name of 1-40 letters, digits, spaces, '-', '_' or '.'.";
        lock (_gate)
        {
            if (_tokens.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return "A token with that name exists.";
            token = Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            _tokens.Add(new McpToken { Name = name, Scope = scope, Hash = HashOf(token), CreatedBy = by });
            Save();
        }
        return null;
    }

    public bool Revoke(string name)
    {
        lock (_gate)
        {
            if (_tokens.RemoveAll(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == 0) return false;
            Save();
        }
        _lastUsed.TryRemove(name, out _);
        return true;
    }

    public McpToken? Verify(string presented)
    {
        if (!presented.StartsWith(Prefix, StringComparison.Ordinal) || presented.Length > 100) return null;
        var h = Convert.FromHexString(HashOf(presented));
        McpToken? hit = null;
        lock (_gate)
            foreach (var t in _tokens)
                if (CryptographicOperations.FixedTimeEquals(h, Convert.FromHexString(t.Hash))) hit = t;
        if (hit != null) _lastUsed[hit.Name] = DateTimeOffset.Now;
        return hit;
    }

    private static string HashOf(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private void Save()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_tokens, SettingsStore.Json));
        File.Move(tmp, _path, overwrite: true);
        FilePerms.OwnerOnly(_path);
    }
}
