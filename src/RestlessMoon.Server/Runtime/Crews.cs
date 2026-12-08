// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Text.Json;

namespace RestlessMoon.Server.Runtime;

public sealed class Crew
{
    public string Name { get; set; } = "";
    /// <summary>In-game names: PSN online ids and RPCN names, matched without regard to case.</summary>
    public List<string> Members { get; set; } = new();
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public string CreatedBy { get; set; } = "";
}

/// <summary>
/// Crews: saved groups of players (PSN and RPCN alike) that quick match keeps together.
/// A crew member's quick match prefers a game a crewmate is in, including a "Friends Can
/// Join" lobby. Stored in data/crews.json.
/// </summary>
public sealed class CrewStore
{
    public const int MaxMembers = 16;
    private readonly string _path;
    private readonly object _gate = new();
    private List<Crew> _crews;

    public CrewStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "crews.json");
        _crews = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<Crew>>(File.ReadAllText(_path), SettingsStore.Json) ?? new()
            : new();
    }

    public IReadOnlyList<Crew> List()
    {
        lock (_gate) return _crews.Select(c => new Crew { Name = c.Name, Members = c.Members.ToList(), Created = c.Created, CreatedBy = c.CreatedBy }).ToList();
    }

    /// <summary>Creates a crew, or replaces the members of the one with this name. Returns an error or null.</summary>
    public string? Save(string name, IEnumerable<string> members, string by)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 40) return "Give the crew a name of 1-40 characters.";
        var list = members.Select(m => m.Trim()).Where(m => m.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count < 2) return "A crew needs at least two players.";
        if (list.Count > MaxMembers) return $"A crew can have at most {MaxMembers} players.";
        if (list.Any(m => m.Length > 32 || m.Any(char.IsControl))) return "Player names are at most 32 characters.";
        lock (_gate)
        {
            var c = _crews.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (c == null) _crews.Add(new Crew { Name = name, Members = list, CreatedBy = by });
            else c.Members = list;
            Write();
        }
        return null;
    }

    public bool Delete(string name)
    {
        lock (_gate)
        {
            if (_crews.RemoveAll(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == 0) return false;
            Write();
        }
        return true;
    }

    public bool SameCrew(string a, string b)
    {
        lock (_gate)
            return _crews.Any(c => c.Members.Contains(a, StringComparer.OrdinalIgnoreCase) && c.Members.Contains(b, StringComparer.OrdinalIgnoreCase));
    }

    private void Write()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_crews, SettingsStore.Json));
        File.Move(tmp, _path, overwrite: true);
    }
}
