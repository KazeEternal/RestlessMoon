// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.Auth.Services;
using RestlessMoon.BlazeProtocol;
using RestlessMoon.Logging;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// Routes decoded Blaze packets to handlers. A handler returns an ordered list of
/// packets: the RPC response first, then any asynchronous notifications the server
/// must push (Blaze login, for example, is only "complete" on the client once the
/// server pushes UserSessions notifications after the login response).
///
/// Response TDF shapes are reconstructed from community PS3 Blaze servers of the
/// same BlazeSDK 3.x era; confirmed field-by-field against the live capture.
/// </summary>
public sealed partial class BlazeDispatcher
{
    private readonly AuthenticationService _auth;
    private readonly BlazeServerOptions _options;

    public bool AnswerUnknownWithSuccess { get; set; } = true;

    public BlazeDispatcher(AuthenticationService auth, BlazeServerOptions options)
    {
        _auth = auth;
        _options = options;
    }

    public List<BlazePacket> Handle(BlazeConnection conn, BlazePacket req)
    {
        var outbox = new List<BlazePacket>();
        if (req.MessageType != BlazeMessageType.Request)
            return outbox;

        BlazePacket? resp = req.Component switch
        {
            BlazeComponents.Redirector   => HandleRedirector(req),
            BlazeComponents.Util         => HandleUtil(req),
            BlazeComponents.Authentication => HandleAuth(conn, req, outbox),
            BlazeComponents.UserSessions => HandleUserSessions(conn, req, outbox),
            BlazeComponents.AssociationLists => HandleAssociationLists(conn, req),
            BlazeComponents.GameManager  => HandleGameManager(conn, req, outbox),
            BlazeComponents.Stats        => HandleStats(conn, req, outbox),
            BlazeComponents.PlayGroups   => HandlePlayGroups(conn, req, outbox),
            BlazeComponents.GameReporting => HandleGameReporting(conn, req, outbox),
            _ => HandleUnknown(req)
        };

        var result = new List<BlazePacket>();
        if (resp != null) result.Add(resp);   // RPC response first
        result.AddRange(outbox);               // then async notifications
        return result;
    }

    // ---- Redirector ----

    private BlazePacket? HandleRedirector(BlazePacket req)
    {
        if (req.Command != RedirectorCommands.GetServerInstance)
            return HandleUnknown(req);

        uint ip = IpToUInt(_options.AdvertisedHost);
        // ADDR = Blaze Redirector::ServerAddress UNION. 0x00 = IpAddress (VALU:
        // HOST/IP/PORT). HOST must match the served cert CN or the reconnect cert
        // check fails.
        var tdf = new TdfBuilder()
            .Union("ADDR", 0x00, u => u
                .Struct("VALU", v => v
                    .String("HOST", _options.AdvertisedHostName)
                    .Int("IP", ip)
                    .Int("PORT", _options.AdvertisedPort)))
            .Int("SECU", _options.AdvertisedSecure ? 1 : 0)
            .Int("XDNS", 0)
            .Build();
        Logger.Info("[Redirector] -> advertise {0}:{1} secure={2}", _options.AdvertisedHostName, _options.AdvertisedPort, _options.AdvertisedSecure);
        return req.MakeResponse(tdf);
    }

    // ---- Util ----

    private BlazePacket? HandleUtil(BlazePacket req)
    {
        switch (req.Command)
        {
            case UtilCommands.PreAuth:
            case UtilCommands.PostAuth:
                // Minimal config. Real Blaze returns a large CONF map + telemetry +
                // ticker addresses; grow this from what the client rejects.
                return req.MakeResponse(new TdfBuilder().Int("ASRC", 0).Build());
            case UtilCommands.Ping:
                return req.MakeResponse(new TdfBuilder().Int("STIM", DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Build());
            case UtilCommands.FetchClientConfig:
            {
                // FetchConfigResponse { CONF: map<string,string> }. An empty map left
                // the client idling on "downloading data" right after this call. Serve
                // the generic OSDK core defaults plus NEW_THREAD_FOR_FE_INIT_STAGE3=0
                // (a same-era OSDK title loops its FE-init spinner when that key is
                // absent). Unknown keys are ignored by the client. Same set for any CFID.
                var f = TdfCodec.ReadTopLevel(req.Payload);
                string cfid = f.TryGetValue("CFID", out var c) ? c as string ?? "" : "";
                var conf = ClientConfigDefaults
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .ToArray();
                Logger.Info("[Util] fetchClientConfig CFID='{0}' -> {1} keys", cfid, conf.Length);
                return req.MakeResponse(new TdfBuilder().MapStringString("CONF", conf).Build());
            }
            case UtilUserSettingsLoad:
            {
                // Fuse's telemetry module (EBOOT FUN_005ab63c) sets a "loaded" flag
                // when it sends this request, and the lobby's "downloading data"
                // state (FUN_0028e6b0, state 0x12) only advances once the module's
                // "done" flag is set as well. The telemetryOptIn load callback
                // (FUN_005ab528) sets the opt-in state only when DATA is "YES" or
                // "NO", or when the error is 0x00C80009 (not found). An empty
                // success body leaves DATA as "", the state stays 0, "done" is
                // never set, and the spinner runs forever. So answer with a real
                // value. DATASHARE_CHECK_DONE: success means CHECKED
                // (FUN_0059b7b0), so a value of "1" is fine.
                var f = TdfCodec.ReadTopLevel(req.Payload);
                string key = f.TryGetValue("KEY", out var k) ? k as string ?? "" : "";
                string data = key switch
                {
                    "telemetryOptIn" => "NO",
                    "DATASHARE_CHECK_DONE" => "1",
                    "OVERSTRIKE_OPTIN" => "1",
                    _ => ""
                };
                Logger.Info("[Util] userSettingsLoad KEY='{0}' -> DATA='{1}'", key, data);
                return req.MakeResponse(new TdfBuilder()
                    .String("DATA", data)
                    .String("KEY", key)
                    .Build());
            }
            case UtilUserSettingsSave:
            {
                var f = TdfCodec.ReadTopLevel(req.Payload);
                Logger.Info("[Util] userSettingsSave KEY='{0}' DATA='{1}'",
                    f.TryGetValue("KEY", out var k) ? k : "", f.TryGetValue("DATA", out var d) ? d : "");
                return req.MakeResponse(Array.Empty<byte>());
            }
            default:
                return HandleUnknown(req);
        }
    }

    private const ushort UtilUserSettingsLoad = 0x000A;
    private const ushort UtilUserSettingsSave = 0x000B;

    // ---- Authentication ----

    private BlazePacket? HandleAuth(BlazeConnection conn, BlazePacket req, List<BlazePacket> outbox)
    {
        switch (req.Command)
        {
            case AuthCommands.ConsoleLogin: // 0x00C8 - retail PS3 ticket login
            case AuthCommands.Ps3Login:
            case AuthCommands.Login:
            case AuthCommands.ExpressLogin:
            {
                // Identity: the PSN account id from the NP ticket when it parses (stable
                // per PSN account, independent of which console), else the client IP.
                var tf = TdfCodec.ReadRawFields(req.Payload);
                byte[] tckt = tf.FirstOrDefault(x => x.Tag == "TCKT")?.AsBlob() ?? Array.Empty<byte>();
                var ticket = Ps3Ticket.TryParse(tckt);
                string identity = ticket != null ? $"psn_{ticket.UserId}" : $"ps3user_{conn.RemoteEndPoint.Address}";
                Logger.Info("[Auth] ticket ({0} bytes) {1}; identity keyed by {2}; ticket hex {3}", tckt.Length,
                    ticket != null ? $"online_id '{ticket.OnlineId}' user_id {ticket.UserId} region {Convert.ToHexString(ticket.Region)} domain '{ticket.Domain}'" : "NOT parsed",
                    ticket != null ? "PSN user_id" : "client IP", Convert.ToHexString(tckt));
                var refusal = LoginGate?.Invoke(new LoginAttempt(ticket?.OnlineId ?? "", ticket?.UserId ?? 0,
                    conn.RemoteEndPoint.Address.ToString()));
                if (refusal != null)
                {
                    Logger.Warning("[Auth] login refused for '{0}' (user_id {1}) from {2}: {3}",
                        ticket?.OnlineId ?? "?", ticket?.UserId ?? 0, conn.RemoteEndPoint.Address, refusal);
                    return req.MakeResponse(Array.Empty<byte>(), error: LoginRefusedError);
                }
                var (_, user, _) = _auth.Authenticate(identity + "@restlessmoon.local", "x", "PS3");
                var session = _auth.CreateSession(user!, conn.RemoteEndPoint.Address.ToString());
                long blazeId = (long)user!.BlazeId;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                string displayName = ticket?.OnlineId ?? $"RM_{blazeId}";
                string sessionKey = session.LoginKey ?? session.Token;
                string mail = user.Email;
                Logger.Info("[Auth] login (cmd 0x{0:X2}) -> BlazeId {1} persona '{2}'", req.Command, blazeId, displayName);
                conn.BlazeId = blazeId;
                conn.PersonaName = displayName;
                conn.ExternalId = ticket?.UserId ?? 0;
                conn.ExternalBlob = ticket?.ToSceNpId() ?? Array.Empty<byte>();
                RegisterConnection(conn);
                RememberUser(conn);
                SessionKeys[sessionKey] = blazeId;

                // ConsoleLoginResponse, verified field-by-field against Fuse's
                // EBOOT.elf TDF member tables (not guessed): the struct is
                // { AGUP, ANON, NTOS, SESS, SPAM, UNDR }; SESS (SessionInfo) is
                // { BUID, FRST, KEY, LLOG, MAIL, PDTL, UID }; PDTL (PersonaDetails)
                // is { DSNM, LAST, PID, XREF, XTYP }. Tags ascending (Blaze encodes
                // members in ascending packed-tag order).
                var login = new TdfBuilder()
                    .Int("AGUP", 0)
                    .Int("ANON", 0)
                    .Int("NTOS", 0)
                    .Struct("SESS", sess => sess
                        .Int("BUID", blazeId)
                        .Int("FRST", 0)
                        .String("KEY", sessionKey)
                        .Int("LLOG", now)
                        .String("MAIL", mail)
                        .Struct("PDTL", pd => pd
                            .String("DSNM", displayName)
                            .Int("LAST", now)
                            .Int("PID", blazeId)
                            .Int("XREF", 0)
                            .Int("XTYP", 0))
                        .Int("UID", blazeId))
                    .Int("SPAM", 1)
                    .Int("UNDR", 0)
                    .Build();

                // Post-login push notifications (UserSessions, 0x7802). The client's
                // login only "completes" once its local user session is established
                // by these; without them it logs in and then just heartbeats.
                // The SDK will not arm the online session (and thus never sends
                // Util::postAuth, so game modes hang on "connecting to EA") until it
                // receives the UserAuthenticated push carrying the full SessionInfo.
                // Order matches the live capture: 0x0008 first, then 0x0002, 0x0005.
                QueueUserAuthenticated(outbox, blazeId, displayName, sessionKey, mail, now);
                QueueUserAdded(outbox, blazeId, displayName, conn.ExternalId, conn.ExternalBlob);
                QueueUserUpdated(outbox, blazeId);

                return req.MakeResponse(login);
            }
            case AuthListUserEntitlements2: // 0x0020
            {
                // Request carries GNLS = entitlement group names. An empty reply
                // reads as "owns nothing"; return one ACTIVE entitlement per group.
                var f = TdfCodec.ReadTopLevel(req.Payload);
                var groups = f.TryGetValue("GNLS", out var g) && g is string[] arr && arr.Length > 0
                    ? arr : new[] { "OverstrikePS3" };
                long blazeId = ResolveBlazeId(conn);
                var items = groups.Select((name, i) => (Action<TdfBuilder>)(e => e
                    .String("GNAM", name)
                    .Int("ID", 1000 + i)
                    .Int("ISCO", 0)
                    .Int("PID", blazeId)
                    .String("PJID", "301216")   // product id next to the group names in the EBOOT
                    .String("PRID", name)
                    .Int("STAT", 1)      // ACTIVE
                    .String("TAG", name)
                    .Int("TYPE", 1)      // ONLINE_ACCESS (EBOOT enum: 1 ONLINE_ACCESS .. 5 DEFAULT)
                    .Int("UCNT", 0)
                    .Int("VER", 0))).ToArray();
                var tdf = new TdfBuilder().ListStructs("NLST", items).Build();
                Logger.Info("[Auth] listUserEntitlements2 groups=[{0}] -> {1} active entitlements TYPE=1 ONLINE_ACCESS PJID=301216 (PID {2})",
                    string.Join(",", groups), items.Length, blazeId);
                return req.MakeResponse(tdf);
            }
            case AuthCommands.GetTermsOfService:
            case AuthCommands.GetPrivacyPolicy:
                return req.MakeResponse(new TdfBuilder().String("TEXT", "").Int("VERS", 1).Build());
            default:
                return HandleUnknown(req);
        }
    }

    // ---- UserSessions ----

    private BlazePacket? HandleUserSessions(BlazeConnection conn, BlazePacket req, List<BlazePacket> outbox)
    {
        switch (req.Command)
        {
            case UserSessionsCommands.ResumeSession:
                return HandleResumeSession(conn, req);
            case UserSessionsCommands.UpdateNetworkInfo:
            {
                // The client reports its EXTERNAL address (EXIP) as 0.0.0.0:0 because
                // it does not know its own public address. Fuse's qosmanager then
                // waits for the server to supply it ("Replacing our 0.0.0.0 external
                // address with BlazeServer-provided %x:%d"); until it does, the co-op
                // lobby sits on LOBBY_DOWNLOADING_DATA forever. (Leaderboards don't
                // need a hostable address, which is why only co-op stalls here.)
                //
                // Fix: parse the client's reported internal address, then push a
                // UserSessionExtendedDataUpdate whose ADDR is a populated
                // IpPairAddress with EXIP resolved to the address we observe the
                // connection coming from. DATA{ADDR,SUBS}/USID wrapper matches the
                // live capture the client accepted.
                long blazeId = ResolveBlazeId(conn);

                var fields = TdfCodec.ReadIntLeavesByParent(req.Payload);
                long inIp = fields.TryGetValue("INIP.IP", out var ii) ? ii : 0;
                long inPort = fields.TryGetValue("INIP.PORT", out var ipr) ? ipr : 0;
                long dbps = fields.TryGetValue("NQOS.DBPS", out var db) ? db : 0;
                long ubps = fields.TryGetValue("NQOS.UBPS", out var ub) ? ub : 0;

                long exIp = IpToUInt(conn.RemoteEndPoint.Address.ToString());
                if (exIp == 0) exIp = inIp;          // fall back to reported internal
                if (inIp == 0) inIp = exIp;
                long exPort = inPort;                // no NAT translation visible on LAN

                // The extended-data update must also carry BPS (best ping-site alias)
                // and QDAT (NetworkQosData). Per a working PS3 Blaze server of this era
                // (fifa17-ps3), the co-op "connecting / downloading data" spinner waits
                // for the server to confirm the best ping site (BPS) and final QoS/NAT
                // (QDAT) before it clears -- sending only ADDR (as we did) leaves it
                // spinning. We echo the client's own measured QoS but force
                // NATT = 0 (Open): the game treats a strict/unknown NAT as "cannot host"
                // and never calls GameManager::createGame, so Open is what unlocks
                // hosting. Tag order inside DATA is ascending: ADDR, BPS, QDAT, SUBS.
                const string bestPingSite = "rm-lan";
                const long natOpen = 0;
                var data = new TdfBuilder()
                    .Struct("DATA", d => d
                        .Union("ADDR", 0x02, u => u  // IpPairAddress
                            .Struct("VALU", v => v
                                .Struct("EXIP", e => e.Int("IP", exIp).Int("PORT", exPort))
                                .Struct("INIP", n => n.Int("IP", inIp).Int("PORT", inPort))))
                        .String("BPS", bestPingSite)
                        .Struct("QDAT", q => q.Int("DBPS", dbps).Int("NATT", natOpen).Int("UBPS", ubps))
                        .Int("SUBS", 0))
                    .Int("USID", blazeId)
                    .Build();
                outbox.Add(BlazePacket.Notification(BlazeComponents.UserSessions,
                    UserSessionsCommands.UserSessionExtendedDataUpdate, data));
                RememberAddress(blazeId, exIp, exPort, inIp, inPort, dbps, ubps);
                Logger.Info("[UserSessions] updateNetworkInfo: EXIP {0}:{1} internal {2}:{3} QoS(DBPS={4},NATT={5}(Open),UBPS={6}) BPS={7} BlazeId {8}",
                    conn.RemoteEndPoint.Address, exPort, inIp, inPort, dbps, natOpen, ubps, bestPingSite, blazeId);
                return req.MakeResponse(Array.Empty<byte>());
            }
            case UsLookupUser:
                return HandleLookupUser(conn, req);
            default:
                return HandleUnknown(req);
        }
    }

    // UserSessions NotifyUserAuthenticated (0x0008). Payload is the SessionInfo
    // struct, identical to the SESS member of the ConsoleLogin response. Verified
    // byte-for-byte against the live capture that reached postAuth (len 149):
    // { BUID, FRST, KEY, LLOG, MAIL, PDTL{DSNM,LAST,PID,XREF,XTYP}, UID }.
    private static void QueueUserAuthenticated(List<BlazePacket> outbox, long blazeId,
        string name, string sessionKey, string mail, long now)
    {
        var tdf = new TdfBuilder()
            .Int("BUID", blazeId)
            .Int("FRST", 0)
            .String("KEY", sessionKey)
            .Int("LLOG", now)
            .String("MAIL", mail)
            .Struct("PDTL", pd => pd
                .String("DSNM", name)
                .Int("LAST", now)
                .Int("PID", blazeId)
                .Int("XREF", 0)
                .Int("XTYP", 0))
            .Int("UID", blazeId)
            .Build();
        outbox.Add(BlazePacket.Notification(BlazeComponents.UserSessions,
            UserSessionsCommands.UserAuthenticated, tdf));
    }

    private static void QueueUserAdded(List<BlazePacket> outbox, long blazeId, string name, ulong exid, byte[] exbb)
    {
        var tdf = new TdfBuilder()
            .Struct("DATA", d => d
                .Union("ADDR", 0x7F, _ => { })) // UserSessionExtendedData, address unset
            .Struct("USER", u => u              // UserIdentification
                .Int("AID", blazeId)
                .Int("ALOC", 0)
                .Blob("EXBB", exbb)
                .Int("EXID", (long)exid)
                .Int("ID", blazeId)
                .String("NAME", name)
                .String("NASP", "ps3")
                .Int("ORIG", 0)
                .Int("PIDI", blazeId))
            .Build();
        outbox.Add(BlazePacket.Notification(BlazeComponents.UserSessions,
            UserSessionsCommands.NotifyUserAdded, tdf));
    }

    private static void QueueUserUpdated(List<BlazePacket> outbox, long blazeId)
    {
        var tdf = new TdfBuilder()
            .Int("FLGS", 1)   // online
            .Int("ID", blazeId)
            .Build();
        outbox.Add(BlazePacket.Notification(BlazeComponents.UserSessions,
            UserSessionsCommands.UserUpdated, tdf));
    }

    // ---- Stats (0x0007) ----
    //
    // We don't yet serve real leaderboard data (parked behind co-op). But stat
    // SUBMISSIONS carry their own schema: an updateStats request packs the exact
    // stat names, key scopes and values the game reports after a match. Capturing
    // those payloads verbatim gives us ready-made templates if we ever light up
    // leaderboards. So: log the full payload hex of every Stats request, and flag
    // the write-path commands loudly, then answer empty-success. Read calls
    // (getStatGroup/getStats) stay empty for now.
    private BlazePacket? HandleStats(BlazeConnection conn, BlazePacket req, List<BlazePacket> outbox)
    {
        // Heuristic: a non-empty Stats request that isn't one of the known read
        // calls is almost certainly a submission (updateStats/updateStatsByGroup).
        bool looksLikeSubmission = req.Payload.Length > 0
            && req.Command != 0x0004   // getStatGroup
            && req.Command != 0x0010   // getStats
            && req.Command != 0x0005
            && req.Command != 0x0007
            && req.Command != 0x000F;
        if (looksLikeSubmission)
            Logger.Info("[Stats] *** possible SUBMISSION *** {0} from {1}", req.Describe(), conn.RemoteEndPoint.Address);
        if (req.Payload.Length > 0)
            Logger.Info("[Stats] cmd 0x{0:X4} payload hex ({1} bytes): {2}",
                req.Command, req.Payload.Length, Convert.ToHexString(req.Payload));

        switch (req.Command)
        {
            case StatsGetStatGroup:
            {
                // StatGroupResponse, tags ascending. No stat descriptors yet (STAT
                // empty) -- the client only needs a well-formed group to proceed.
                var f = TdfCodec.ReadTopLevel(req.Payload);
                string name = f.TryGetValue("NAME", out var n) ? n as string ?? "" : "";
                lock (conn.StatGroups) conn.StatGroups.Add(name);
                var tdf = new TdfBuilder()
                    .String("CNAM", "")
                    .String("DESC", "")
                    .ObjType("ETYP", 0, 0)
                    .MapStringInt("KSUM", Array.Empty<(string, long)>())
                    .String("META", "")
                    .String("NAME", name)
                    .ListStructs("STAT")
                    .Build();
                Logger.Info("[Stats] getStatGroup '{0}' -> empty StatGroupResponse", name);
                return req.MakeResponse(tdf);
            }
            case StatsGetKeyScopesMap:
                return req.MakeResponse(new TdfBuilder()
                    .MapStringStruct("KSIT", Array.Empty<(string, Action<TdfBuilder>)>())
                    .Build());
            case StatsGetStatsByGroupAsync:
            {
                // The async variant: the client accepts the RPC reply, then waits
                // for the data to arrive as GetStatsAsyncNotification (0x0032)
                // tagged with the same view id (VID). Without the notification the
                // "downloading data" spinner never clears. Reference behaviour:
                // send the KeyScopedStatValues as BOTH the reply and the push.
                var f = TdfCodec.ReadTopLevel(req.Payload);
                string group = f.TryGetValue("NAME", out var n) ? n as string ?? "" : "";
                long vid = f.TryGetValue("VID", out var v) && v is long lv ? lv : 0;
                if (string.IsNullOrEmpty(group))
                {
                    // NAME is empty on the wire; the client fetched N groups and
                    // then asks VID 1..N, so map VID n -> n-th requested group,
                    // falling back to the last one requested.
                    lock (conn.StatGroups)
                    {
                        if (vid >= 1 && vid <= conn.StatGroups.Count) group = conn.StatGroups[(int)vid - 1];
                        else if (conn.StatGroups.Count > 0) group = conn.StatGroups[^1];
                    }
                }
                var tdf = new TdfBuilder()
                    .String("GRNM", group)
                    .String("KEY", "")
                    .Int("LAST", 1)
                    .Struct("STS", s => s
                        .ListStructs("AGGR")
                        .ListStructs("STAT"))
                    .Int("VID", vid)
                    .Build();
                outbox.Add(BlazePacket.Notification(BlazeComponents.Stats, StatsGetStatsAsyncNotification, tdf));
                Logger.Info("[Stats] getStatsByGroupAsync VID {0} group '{1}' -> reply + async notification 0x{2:X4}",
                    vid, group, StatsGetStatsAsyncNotification);
                return req.MakeResponse(tdf);
            }
            default:
                return req.MakeResponse(Array.Empty<byte>());
        }
    }

    private static readonly (string Key, string Val)[] ClientConfigDefaults =
    {
        ("JOIN_GAME_TIMEOUT", "30"),
        ("MAX_PREGAME_TIMEOUT", "120"),
        ("NEW_THREAD_FOR_FE_INIT_STAGE3", "0"),
        ("OSDK_DISTBUFFERSIZE_IN", "16384"),
        ("OSDK_DISTBUFFERSIZE_OUT", "16384"),
        ("OSDK_KEEPALIVEINTERVAL", "30"),
        ("OSDK_MATCHUP_TIMEOUT", "30"),
        ("OSDK_MAXGAMES", "16"),
        ("OSDK_MAXROOMS", "16"),
        ("OSDK_PEERBUFFERSIZE", "16384"),
        ("OSDK_STATS_EMPTY_CELL", "-1"),
        ("OSDK_TICKER_COUNT", "10"),
        ("OSDK_USERROOM_PREFIX", "room"),
    };

    private const ushort AuthListUserEntitlements2 = 0x0020;
    private const ushort StatsGetStatGroup = 0x0004;
    private const ushort StatsGetKeyScopesMap = 0x000F;
    private const ushort StatsGetStatsByGroupAsync = 0x0010;
    private const ushort StatsGetStatsAsyncNotification = 0x0032;

    // GameManager (0x0004): see BlazeDispatcher.GameManager.cs

    private BlazePacket? HandleUnknown(BlazePacket req)
    {
        Logger.Warning("[Dispatch] No handler for {0} - {1}", req.Describe(),
            AnswerUnknownWithSuccess ? "answering empty-success to keep the game moving" : "no reply");
        return AnswerUnknownWithSuccess ? req.MakeResponse(Array.Empty<byte>()) : null;
    }

    private static uint IpToUInt(string ip)
    {
        if (System.Net.IPAddress.TryParse(ip, out var addr))
        {
            var b = addr.GetAddressBytes();
            if (b.Length == 4) return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }
        return 0;
    }
}
