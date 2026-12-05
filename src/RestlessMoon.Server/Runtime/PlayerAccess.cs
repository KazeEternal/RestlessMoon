// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.Blaze.Server;

namespace RestlessMoon.Server.Runtime;

/// <summary>Who may play: evaluated for every Blaze login (see BlazeDispatcher.LoginGate).</summary>
public static class PlayerAccess
{
    public static bool Matches(string entry, LoginAttempt a)
    {
        var e = entry.Trim();
        if (e.Length == 0) return false;
        if (e.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(e[3..].Trim(), out var id) && id != 0 && id == a.PsnUserId;
        if (e.StartsWith("ip:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(e[3..].Trim(), a.Ip, StringComparison.OrdinalIgnoreCase);
        return a.OnlineId.Length > 0 && string.Equals(e, a.OnlineId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Null to allow; otherwise the reason for refusing.</summary>
    public static string? Check(PlayerAccessSettings s, LoginAttempt a)
    {
        switch (s.Mode)
        {
            case PlayerAccessMode.Open:
                return null;
            case PlayerAccessMode.BanList:
                var ban = s.Banned.FirstOrDefault(e => Matches(e, a));
                return ban == null ? null : $"banned ({ban})";
            case PlayerAccessMode.AllowList:
                if (s.Banned.Any(e => Matches(e, a))) return "banned";
                return s.Allowed.Any(e => Matches(e, a)) ? null : "not on the allow list";
            default:
                return null;
        }
    }
}
