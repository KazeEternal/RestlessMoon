# AI assistants (MCP)

RestlessMoon can let an AI assistant connect to it through the **Model Context Protocol (MCP)**.
Assistants that support MCP include Claude Code, Claude Desktop, ChatGPT and VS Code.
The assistant can see the server's state and read the log. With an admin token it can also act on the server.
This helps when you're testing or troubleshooting: ask "what happened to KazeEternal's last quick match?" and the
assistant reads the log itself, instead of you copying it out.

**It is off by default.** Only an **owner** can turn it on and make tokens.

## Turning it on

1. Sign in to the admin site as an owner and open **Accounts > AI assistants (MCP)**.
2. Tick **Enable the MCP endpoint**, pick who may connect, and press **Save**.
3. Under **Make a token**, give the token a name (for example `claude-desktop`) and pick its access:
   - **Read-only:** the assistant can see players, games, quick-match searches and the log.
   - **Admin:** it can also place players in games, manage crews, close games, remove players from games and disconnect players.
4. Copy the token right away. The server stores only a hash of it, so it can't show the token again.
   If you lose it, revoke it and make a new one.

The endpoint is `http://localhost:8077/mcp`, or your HTTP port if you changed it.

## Connecting an assistant

**Claude Code** (the page shows this command with your token filled in):

```
claude mcp add --transport http restlessmoon http://localhost:8077/mcp --header "Authorization: Bearer rm_mcp_..."
```

If the `claude` command isn't installed (for example, you use only the desktop app), add the server to
`~/.claude.json` instead. For one project, put it under `projects["<project path>"].mcpServers`; for every
project, put it under the top-level `mcpServers`:

```json
"restlessmoon": {
  "type": "http",
  "url": "http://localhost:8077/mcp",
  "headers": { "Authorization": "Bearer rm_mcp_..." }
}
```

**Other clients:** add a "Streamable HTTP" MCP server with the URL above and the header
`Authorization: Bearer <token>`.

## Tools

| Tool | Token | What it does |
|---|---|---|
| `server_status` | any | Whether the game server and DNS are running, uptime, counts, addresses and ports. |
| `list_players` | any | Players seen since start: Blaze id, PSN/RPCN name, online state, current game and party. |
| `list_games` | any | Every game (state, host, settings, players and slots) and every party. |
| `list_matchmaking` | any | Quick-match searches that are waiting (with the rules the game sent), and admin placements waiting for a player's next quick match. |
| `list_crews` | any | Crews: saved groups of players that quick match keeps together. |
| `read_log` | any | Recent log lines, and Blaze traffic if asked, filtered by text and level. Each entry has a sequence number; call again with `after_seq` to follow a test live. |
| `place_player` | admin | Puts a player in a game: at once if they are searching, otherwise on their next quick match (within 15 minutes). |
| `save_crew` / `delete_crew` | admin | Creates, changes or deletes a crew. |
| `close_game` | admin | Ends a game for everyone in it. |
| `remove_player_from_game` | admin | Takes one player out of a game. |
| `disconnect_player` | admin | Drops a player's connection. They can sign in again. |

The assistant can't restart the server, change settings, manage admin accounts or tokens, or see passwords.
`read_log` keeps the last 30,000 log lines and 3,000 traffic events since the server started. Older history is
in the log files on disk.

## Security

- **Tokens:** every request needs a token. A wrong token gets `401` after a short delay and is logged.
  Revoking a token stops it at once.
- **Audit:**
  - A new connection is logged as `[MCP] '<token>' connected`.
  - Every admin action is logged as `[Admin] MCP:<token> ...`.
  - The Accounts page shows when each token was last used.
- **Where from:** by default only this machine can connect. Plain HTTP is accepted only from this machine. From the
  LAN or anywhere else, use HTTPS on the admin port, for example `https://<server>:8443/mcp`. The client must
  trust the certificate, so use Let's Encrypt or your own certificate rather than the self-signed one.
- **Web pages:** requests that carry a browser `Origin` from another site are refused. This stops a web page
  from reaching the endpoint through DNS rebinding.
- **Player IPs:** when **Hide player IP addresses** is on, the MCP tools hide them too.
- **Read-only tokens see what a Viewer sees:** the same lists and the same log as the admin site's Viewer role.

## Protocol notes

- It is a JSON-RPC 2.0 server on one endpoint, `POST /mcp`, using the Streamable HTTP transport.
- Replies are plain JSON. There are no server-sent event streams and no session ids. `GET` gets `405`.
- Supported protocol versions: 2025-11-25, 2025-06-18, 2025-03-26 and 2024-11-05.
- Methods: `initialize`, `ping`, `tools/list` and `tools/call`. Notifications get `202`.
- Code: `src/RestlessMoon.Server/Mcp/`.
