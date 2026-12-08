// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

namespace RestlessMoon.BlazeProtocol;

/// <summary>
/// Blaze component and message-type identifiers.
///
/// IMPORTANT: These IDs are reconstructed from community Blaze 3.x references
/// (Pocket Relay / blaze-pk / Aim4kill BlazeSDK). The EBOOT reports BlazeSDK
/// 3.19.08.0. Treat anything not yet seen in a live capture as "assumed" and
/// verify against the first Wireshark/log capture from the retail game.
/// </summary>
public static class BlazeComponents
{
    // Core components (Blaze 3.x)
    public const ushort Authentication = 0x0001; // login, ps3Login, listUserEntitlements
    public const ushort GameManager    = 0x0004; // create/join/find game, matchmaking lives here
    public const ushort Redirector     = 0x0005; // getServerInstance -> points client at the Blaze server
    public const ushort PlayGroups     = 0x0006; // Fuse co-op party (BlazeSDK playgroups)
    public const ushort Stats          = 0x0007;
    public const ushort Util           = 0x0009; // preAuth, postAuth, ping, fetchClientConfig, userSettings
    public const ushort Messaging      = 0x000F;
    public const ushort AssociationLists = 0x0019;
    public const ushort GameReporting  = 0x001C;
    public const ushort UserSessions   = 0x7802; // notifications, session state

    public static string Name(ushort component) => component switch
    {
        Authentication => "Authentication",
        GameManager => "GameManager",
        Redirector => "Redirector",
        PlayGroups => "PlayGroups",
        Stats => "Stats",
        Util => "Util",
        Messaging => "Messaging",
        AssociationLists => "AssociationLists",
        GameReporting => "GameReporting",
        UserSessions => "UserSessions",
        _ => $"Component_0x{component:X4}"
    };
}

/// <summary>Blaze message type (top of the 16-bit "qtype" field). Assumed; verify.</summary>
public enum BlazeMessageType : ushort
{
    Request = 0x0000,
    Response = 0x1000,
    Notification = 0x2000,
    Error = 0x3000
}

/// <summary>Well-known Redirector commands.</summary>
public static class RedirectorCommands
{
    public const ushort GetServerInstance = 0x0001;
}

/// <summary>Well-known Util commands (assumed from Blaze 3.x).</summary>
public static class UtilCommands
{
    public const ushort FetchClientConfig = 0x0001;
    public const ushort Ping = 0x0002;
    public const ushort SetClientData = 0x0003;
    public const ushort PreAuth = 0x0007;
    public const ushort PostAuth = 0x0008;
    public const ushort UserSettingsLoad = 0x000B;
    public const ushort UserSettingsSave = 0x000C;
}

/// <summary>Well-known Authentication commands (assumed from Blaze 3.x).</summary>
public static class UserSessionsCommands
{
    // Component 0x7802. Server->client notifications (msg type Notification) plus
    // the client-initiated updateNetworkInfo. IDs from a sister PS3 Blaze server.
    public const ushort UserSessionExtendedDataUpdate = 0x0001; // notify
    public const ushort NotifyUserAdded               = 0x0002; // notify
    public const ushort UserUpdated                   = 0x0005; // notify
    public const ushort UserAuthenticated             = 0x0008; // notify
    public const ushort UpdateNetworkInfo             = 0x0014; // client request
    public const ushort ResumeSession                 = 0x0023; // client request: ResumeSessionRequest { SKEY }
}

public static class AuthCommands
{
    public const ushort Login = 0x0001;
    // The retail PS3 client sends its ticket login to command 0x00C8 (200) -
    // observed live: Authentication(0x0001).cmd 0x00C8 carrying PASS + TCKT.
    public const ushort ConsoleLogin = 0x00C8;
    public const ushort Ps3Login = 0x0032;       // "ps3Login" seen in EBOOT strings
    public const ushort LoginPersona = 0x000E;
    public const ushort ListUserEntitlements2 = 0x001D;
    public const ushort GetTermsOfService = 0x0009;
    public const ushort GetPrivacyPolicy = 0x000A;
    public const ushort ExpressLogin = 0x0003;   // "expressLogin" seen in EBOOT strings
    // getAuthToken: empty request, returns GetAuthTokenResponse { AUTH }. Observed
    // live when the client creates a joinable co-op session (cmd 0x0046 = 70).
    public const ushort GetAuthToken = 0x0046;
}
