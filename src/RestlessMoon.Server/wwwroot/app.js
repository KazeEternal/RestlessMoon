// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

(() => {
  const $ = id => document.getElementById(id);
  let me = { name: '', role: 'Viewer' };
  let settingsCache = null;

  // ------------------------------------------------------------ helpers
  function h(tag, attrs, ...kids) {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k.startsWith('on')) el[k] = v;
      else el.setAttribute(k, v === true ? '' : v);
    }
    for (const kid of kids.flat()) {
      if (kid === null || kid === undefined || kid === false) continue;
      el.appendChild(kid instanceof Node ? kid : document.createTextNode(String(kid)));
    }
    return el;
  }
  const tag = (text, cls) => h('span', { class: 'tag ' + (cls || text) }, text);
  const time = ts => new Date(ts).toLocaleTimeString();
  const ago = ts => {
    const s = Math.max(0, (Date.now() - new Date(ts)) / 1000);
    if (s < 60) return Math.floor(s) + 's';
    if (s < 3600) return Math.floor(s / 60) + 'm';
    return Math.floor(s / 3600) + 'h ' + Math.floor((s % 3600) / 60) + 'm';
  };
  const can = role => role === 'Viewer' ? true : role === 'Admin' ? me.role !== 'Viewer' : me.role === 'Owner';

  function toast(msg, bad) {
    const t = $('toast');
    t.textContent = msg;
    t.className = 'toast show' + (bad ? ' bad' : '');
    clearTimeout(toast.timer);
    toast.timer = setTimeout(() => t.className = 'toast', bad ? 7000 : 3500);
  }

  async function api(method, url, body) {
    const opt = { method, credentials: 'same-origin', headers: { 'X-RM': '1' } };
    if (body !== undefined) { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(body); }
    const r = await fetch(url, opt);
    if (r.status === 401) { location.href = '/login.html'; throw new Error('signed out'); }
    let j = null; try { j = await r.json(); } catch {}
    if (!r.ok) throw new Error((j && j.error) || ('HTTP ' + r.status));
    return j;
  }
  const act = async (fn, okMsg) => {
    try { const r = await fn(); if (r && r.note) toast(r.note); else if (okMsg) toast(okMsg); refreshAll(); }
    catch (e) { toast(e.message, true); }
  };

  // ------------------------------------------------------------ tabs
  document.querySelectorAll('.tab').forEach(t => t.onclick = () => {
    document.querySelectorAll('.tab').forEach(x => x.classList.remove('active'));
    document.querySelectorAll('.view').forEach(x => x.classList.remove('active'));
    t.classList.add('active');
    $(t.dataset.v).classList.add('active');
    if (t.dataset.v === 'settings') loadSettings();
    if (t.dataset.v === 'accounts') { loadAdmins(); loadMcp(); }
    location.hash = t.dataset.v;
  });
  const openHash = () => {
    const t = location.hash && document.querySelector(`.tab[data-v="${location.hash.slice(1)}"]`);
    if (t && !t.classList.contains('active')) t.click();
  };
  window.addEventListener('hashchange', openHash);
  openHash();

  $('btnLogout').onclick = async () => { try { await api('POST', '/api/auth/logout'); } catch {} location.href = '/login.html'; };
  $('btnStart').onclick = () => act(() => api('POST', '/api/control/start'), 'Blaze server started.');
  $('btnStop').onclick = () => { if (confirm('Stop the Blaze server? Everyone connected will be dropped.')) act(() => api('POST', '/api/control/stop'), 'Blaze server stopped.'); };

  // ------------------------------------------------------------ status
  async function refreshStatus() {
    try {
      const r = await api('GET', '/api/status');
      const s = r.server;
      me = r.me;
      $('meName').textContent = me.name; $('meRole').textContent = me.role;
      $('dot').className = 'dot ' + (s.running ? 'on' : 'off');
      $('state').textContent = s.running ? 'game server running' : 'game server stopped';
      $('dnsDot').className = 'dot ' + (s.dns && s.dns.running ? 'on' : 'off');
      $('dnsState').textContent = !s.dns || !s.dns.enabled ? 'DNS disabled' : s.dns.running ? 'DNS ' + s.dns.mode : /in use|address already/i.test(s.dns.error || '') ? 'DNS: port 53 in use' : 'DNS not running';
      $('dnsState').title = (s.dns && s.dns.error) || '';
      $('kConn').textContent = s.activeConnections;
      $('kGames').textContent = s.games;
      $('kIp').textContent = s.lanIp;
      $('btnStart').disabled = $('btnStop').disabled = !can('Admin');
      document.querySelector('.tab[data-v="settings"]').classList.toggle('hidden', me.role === 'Viewer');
      $('adminsCard').style.display = me.role === 'Owner' ? '' : 'none';
      $('mcpCard').style.display = me.role === 'Owner' ? '' : 'none';
      if (s.cert) $('sKey').textContent = s.cert.keyPath;
    } catch {}
  }

  async function refreshSetup() {
    try {
      const s = await api('GET', '/api/setup');
      $('sIp').textContent = s.lanIp; $('sIp2').textContent = s.lanIp; $('sIp3').textContent = s.answerIp;
      $('sAnswer').textContent = s.answerIp;
      $('sPorts').textContent = (s.sslPorts || []).join(', ');
      const d = s.dns;
      $('sDns').textContent = d.running ? `running on port ${d.port}, ${d.mode} mode` : d.enabled ? `not running: ${d.error || 'unknown error'}` : 'disabled (use your own DNS)';
      $('sOverrides').replaceChildren(...(s.overrides || []).map(o => h('span', { class: 'chip mono', style: 'padding-right:10px' }, o)));
    } catch {}
  }

  // ------------------------------------------------------------ lobbies
  async function refreshLobbies() {
    // Don't rebuild the list while someone is picking a player to place.
    if (document.activeElement && document.activeElement.matches('#gameList select')) return;
    let r; try { r = await api('GET', '/api/lobbies'); } catch { return; }
    const list = $('gameList');
    if (!r.games.length) list.replaceChildren(h('div', { class: 'card empty' }, 'No games right now.'));
    else list.replaceChildren(...r.games.map(g => {
      const stateCls = g.migrating ? 'warn' : g.state === 'IN_GAME' ? 'ok' : 'dim';
      return h('div', { class: 'card' },
        h('div', { style: 'display:flex;gap:10px;align-items:center;flex-wrap:wrap' },
          h('h3', { style: 'margin:0' }, g.name || ('Game ' + g.id)),
          tag(g.migrating ? 'MIGRATING HOST' : g.state, stateCls),
          h('span', { class: 'muted' }, `#${g.id} · up ${ago(g.created)} · ${g.players.length}/${g.maxPlayers || '?'} players`),
          h('span', { style: 'margin-left:auto' },
            can('Admin') && h('button', { class: 'danger small', onclick: () => {
              if (confirm(`Close game ${g.id}? Every player in it is sent back to the menu.`))
                act(() => api('POST', `/api/games/${g.id}/close`), 'Game closed.');
            } }, 'Close game'))),
        h('div', { class: 'muted', style: 'margin:4px 0 8px' }, `Host: ${g.hostName} · host migration ${g.migratable ? 'allowed' : 'off'} · settings ${g.settings}`),
        can('Admin') && placeControl(g, r.online),
        h('table', {}, h('thead', {}, h('tr', {}, h('th', {}, 'Slot'), h('th', {}, 'Player'), h('th', {}, 'State'), h('th', {}, ''))),
          h('tbody', {}, g.players.map(p => h('tr', {},
            h('td', {}, p.slot),
            h('td', {}, p.name, ' ', p.isHost && tag('host', 'ok')),
            h('td', {}, tag(p.state, p.state === 'CONNECTED' ? 'ok' : 'dim')),
            h('td', {}, can('Admin') && h('div', { class: 'actions' },
              h('button', { class: 'small', onclick: () => {
                if (confirm(`Remove ${p.name} from this game?` + (p.isHost ? ' They are the host, so the game will move to another player.' : '')))
                  act(() => api('POST', `/api/games/${g.id}/players/${p.blazeId}/remove`), 'Player removed.');
              } }, 'Remove'),
              h('button', { class: 'small danger', onclick: () => {
                if (confirm(`Disconnect ${p.name} from the server?`)) act(() => api('POST', `/api/players/${p.blazeId}/disconnect`), 'Disconnected.');
              } }, 'Disconnect')))
          )))));
    }));

    // quick-match searches and admin placements
    const rows = [
      ...r.searches.map(m => h('tr', {}, h('td', {}, m.name), h('td', {}, tag('searching', 'warn')), h('td', {}, ago(m.started)), h('td', { class: 'mono' }, m.rules), h('td', {}))),
      ...r.placements.map(p => h('tr', {}, h('td', {}, p.name), h('td', {}, tag('placed', 'ok')), h('td', {}, `→ game #${p.gameId}`),
        h('td', { class: 'muted' }, `next quick match, by ${p.admin}, until ${time(p.until)}`),
        h('td', {}, can('Admin') && h('button', { class: 'small', onclick: () => act(() => api('DELETE', `/api/placements/${p.blazeId}`), 'Placement cancelled.') }, 'Cancel'))))];
    $('mmList').replaceChildren(
      rows.length ? h('table', {}, h('thead', {}, h('tr', {}, h('th', {}, 'Player'), h('th', {}, ''), h('th', {}, 'Waiting'), h('th', {}, 'Details'), h('th', {}, ''))), h('tbody', {}, rows))
        : h('div', { class: 'empty' }, 'Nobody is searching right now.'),
      h('div', { class: 'muted', style: 'margin-top:6px' }, r.fillFriendsLobbies
        ? 'Quick match also fills "Friends Can Join" lobbies (Settings).' : 'Quick match leaves "Friends Can Join" lobbies to crewmates (Settings).'));

    // crews
    $('crewList').replaceChildren(r.crews.length ? h('table', {},
      h('thead', {}, h('tr', {}, h('th', {}, 'Crew'), h('th', {}, 'Players'), h('th', {}, ''))),
      h('tbody', {}, r.crews.map(c => h('tr', {},
        h('td', {}, c.name),
        h('td', {}, c.members.map(m => h('span', { class: 'chip' }, m, r.online.some(o => o.name.toLowerCase() === m.toLowerCase()) && ' ●'))),
        h('td', {}, can('Admin') && h('div', { class: 'actions' },
          h('button', { class: 'small', onclick: () => { $('crewName').value = c.name; $('crewMembers').value = c.members.join(', '); $('crewMembers').focus(); } }, 'Edit'),
          h('button', { class: 'small danger', onclick: () => {
            if (confirm(`Delete crew ${c.name}?`)) act(() => api('DELETE', `/api/crews/${encodeURIComponent(c.name)}`), 'Crew deleted.');
          } }, 'Delete')))))))
      : h('div', { class: 'empty' }, 'No crews yet.'));

    const pg = $('pgList');
    if (!r.playgroups.length) pg.replaceChildren(h('div', { class: 'empty' }, 'No parties right now.'));
    else pg.replaceChildren(h('table', {},
      h('thead', {}, h('tr', {}, h('th', {}, 'Party'), h('th', {}, 'Leader'), h('th', {}, 'Members'), h('th', {}, 'Up'))),
      h('tbody', {}, r.playgroups.map(p => h('tr', {},
        h('td', {}, p.name || ('#' + p.id)), h('td', {}, p.ownerName),
        h('td', {}, p.members.map(m => m.name).join(', ')), h('td', {}, ago(p.created)))))));
  }

  // "Place a player in this game": a searching player joins now, anyone else on their next quick match.
  function placeControl(g, online) {
    const others = online.filter(o => !g.players.some(p => p.blazeId === o.blazeId));
    if (!others.length || g.players.length >= (g.maxPlayers || 4)) return null;
    const sel = h('select', {}, others.map(o => h('option', { value: o.blazeId }, o.name + (o.gameId ? ` (in game #${o.gameId})` : ''))));
    return h('div', { style: 'display:flex;gap:6px;align-items:center;margin-bottom:8px' },
      h('span', { class: 'muted' }, 'Place player:'), sel,
      h('button', { class: 'small', title: 'They join now if searching, otherwise on their next Quick Match',
        onclick: () => act(() => api('POST', `/api/games/${g.id}/place/${sel.value}`)) }, 'Place'));
  }
  $('crewForm').onsubmit = e => {
    e.preventDefault();
    const members = $('crewMembers').value.split(',').map(x => x.trim()).filter(Boolean);
    act(() => api('POST', '/api/crews', { name: $('crewName').value.trim(), members }), 'Crew saved.')
      .then(() => { $('crewName').value = ''; $('crewMembers').value = ''; });
  };

  // ------------------------------------------------------------ players
  const accessHelp = {
    Open: 'Anyone who can reach the server can play. Bans are ignored until you switch to "Open + ban list".',
    BanList: 'Anyone can play except players on the ban list.',
    AllowList: 'Only players on the allow list can play.'
  };

  async function refreshPlayers() {
    let r; try { r = await api('GET', '/api/players'); } catch { return; }
    $('accessMode').textContent = { Open: 'Open', BanList: 'Open + ban list', AllowList: 'Allow list' }[r.access.mode] || r.access.mode;
    $('accessHelp').textContent = accessHelp[r.access.mode] || '';
    const rows = $('playerRows');
    if (!r.players.length) rows.replaceChildren(h('tr', {}, h('td', { colspan: 7, class: 'empty' }, 'Nobody has logged in yet.')));
    else rows.replaceChildren(...r.players.map(p => h('tr', {},
      h('td', {}, p.name),
      h('td', {}, tag(p.online ? 'online' : 'offline', p.online ? 'ok' : 'dim')),
      h('td', { class: 'mono' }, p.psnUserId || '-'),
      h('td', { class: 'mono' }, r.hideIps ? '(hidden)' : (p.lastIp || '-')),
      h('td', {}, [p.gameId ? 'game #' + p.gameId : null, p.playgroupId ? 'party #' + p.playgroupId : null].filter(Boolean).join(' · ') || '-'),
      h('td', { class: 't' }, ago(p.lastLogin) + ' ago'),
      h('td', {}, can('Admin') && h('div', { class: 'actions' },
        p.online && h('button', { class: 'small', onclick: () => {
          if (confirm(`Disconnect ${p.name}?`)) act(() => api('POST', `/api/players/${p.blazeId}/disconnect`), 'Disconnected.');
        } }, 'Disconnect'),
        h('button', { class: 'small danger', onclick: () => {
          if (confirm(`Ban ${p.name}? They are disconnected and can't log in again.`))
            act(() => api('POST', '/api/access/banned/add', { entry: p.name, disconnectBlazeId: p.blazeId }), `${p.name} banned.`);
        } }, 'Ban'),
        h('button', { class: 'small', onclick: () => act(() => api('POST', '/api/access/allowed/add', { entry: p.name }), `${p.name} added to the allow list.`) }, 'Allow')))
    )));

    const chips = (list, name) => list.length
      ? list.map(e => h('span', { class: 'chip' }, e, can('Admin') && h('button', { title: 'remove', onclick: () => act(() => api('POST', `/api/access/${name}/remove`, { entry: e })) }, '×')))
      : [h('span', { class: 'muted' }, 'empty')];
    $('bannedList').replaceChildren(...chips(r.access.banned, 'banned'));
    $('allowedList').replaceChildren(...chips(r.access.allowed, 'allowed'));
  }
  $('banForm').onsubmit = e => { e.preventDefault(); const v = $('banEntry').value.trim(); if (v) act(() => api('POST', '/api/access/banned/add', { entry: v }), v + ' banned.'); $('banEntry').value = ''; };
  $('allowForm').onsubmit = e => { e.preventDefault(); const v = $('allowEntry').value.trim(); if (v) act(() => api('POST', '/api/access/allowed/add', { entry: v }), v + ' allowed.'); $('allowEntry').value = ''; };

  // ------------------------------------------------------------ Blaze log
  const bFeed = $('bFeed');
  const levels = { Debug: 0, Info: 1, Warning: 2, Error: 3, Critical: 3 };
  const seenPlayers = new Set();

  function bVisible(row) {
    const f = $('bFilter').value.trim().toLowerCase();
    const pl = $('bPlayer').value;
    const k = row.dataset.kind;
    if (k === 'traffic' && !$('bTraffic').checked) return false;
    if (k === 'log' && !$('bLogs').checked) return false;
    if (k === 'log' && Number(row.dataset.level) < Number($('bLevel').value)) return false;
    if (pl && row.dataset.player !== pl && !(k === 'log' && row.dataset.text.includes(pl.toLowerCase()))) return false;
    return !f || row.dataset.text.includes(f);
  }
  function bAppend(row) {
    row.style.display = bVisible(row) ? '' : 'none';
    bFeed.appendChild(row);
    while (bFeed.childElementCount > 3000) bFeed.removeChild(bFeed.firstChild);
    if ($('bAuto').checked && row.style.display !== 'none') bFeed.scrollTop = bFeed.scrollHeight;
  }
  function addTraffic(m) {
    if (m.player && !seenPlayers.has(m.player)) { seenPlayers.add(m.player); $('bPlayer').appendChild(h('option', {}, m.player)); }
    const who = m.player || m.remote || '-';
    const row = h('div', { class: 'row' },
      h('div', { class: 't' }, time(m.ts)),
      h('div', {}, tag(m.dir)),
      h('div', { class: 't' }, who + (m.component ? ' · ' + m.component : '')),
      h('div', { class: 'sum' }, m.summary),
      h('div', { class: 'detail' }, (m.hex ? 'HEX: ' + m.hex + '\n\n' : '') + (m.decoded || '(no payload)')));
    row.dataset.kind = 'traffic';
    row.dataset.player = m.player || '';
    row.dataset.text = [m.summary, m.component, m.remote, m.player, m.conn].join(' ').toLowerCase();
    row.onclick = () => row.classList.toggle('open');
    bAppend(row);
  }
  function addLog(m) {
    if ((m.message || '').startsWith('[DNS]')) return;   // those are in the DNS log tab
    const row = h('div', { class: 'row', style: 'cursor:default' },
      h('div', { class: 't' }, time(m.ts)),
      h('div', {}, tag(m.level)),
      h('div', { class: 't' }, 'server log'),
      h('div', { class: 'sum' }, m.message));
    row.dataset.kind = 'log';
    row.dataset.level = levels[m.level] ?? 1;
    row.dataset.player = '';
    row.dataset.text = (m.message || '').toLowerCase();
    bAppend(row);
  }
  const bRefilter = () => bFeed.querySelectorAll('.row').forEach(r => r.style.display = bVisible(r) ? '' : 'none');
  ['bFilter', 'bPlayer', 'bTraffic', 'bLogs', 'bLevel'].forEach(id => $(id).addEventListener('input', bRefilter));
  $('bClear').onclick = () => bFeed.replaceChildren();

  // ------------------------------------------------------------ DNS log
  const dFeed = $('dFeed');
  let dnsCount = 0;
  function dVisible(row) {
    const f = $('dFilter').value.trim().toLowerCase();
    const a = $('dAction').value;
    if (a && row.dataset.action !== a) return false;
    if ($('dHideRelay').checked && row.dataset.action === 'Relay') return false;
    return !f || row.dataset.text.includes(f);
  }
  function addDns(m) {
    dnsCount++; $('kDns').textContent = dnsCount;
    const row = h('div', { class: 'row dns' },
      h('div', { class: 't' }, time(m.ts)),
      h('div', { class: 't mono' }, m.client),
      h('div', { class: 't' }, m.type),
      h('div', { class: 'sum' }, m.name),
      h('div', {}, tag(m.action)),
      h('div', { class: 't' }, m.detail),
      h('div', { class: 't' }, m.ms + ' ms'));
    row.dataset.action = m.action;
    row.dataset.text = (m.name + ' ' + m.client + ' ' + m.detail).toLowerCase();
    row.style.display = dVisible(row) ? '' : 'none';
    dFeed.appendChild(row);
    while (dFeed.childElementCount > 3000) dFeed.removeChild(dFeed.firstChild);
    if ($('dAuto').checked && row.style.display !== 'none') dFeed.scrollTop = dFeed.scrollHeight;
  }
  const dRefilter = () => dFeed.querySelectorAll('.row').forEach(r => r.style.display = dVisible(r) ? '' : 'none');
  ['dFilter', 'dAction', 'dHideRelay'].forEach(id => $(id).addEventListener('input', dRefilter));
  $('dClear').onclick = () => dFeed.replaceChildren();

  async function refreshDns() {
    try {
      const d = await api('GET', '/api/dns');
      const c = d.counts || {};
      $('dnsSummary').textContent = !d.enabled ? 'The built-in DNS server is disabled (Settings).'
        : !d.running ? 'The DNS server is not running: ' + (d.error || 'unknown error')
        : `Port ${d.port}, ${d.mode} mode${d.configuredMode === 'Auto' ? ' (auto)' : ''}. Since start: ${c.Override || 0} overridden, ${c.Relay || 0} relayed, ${c.Refused || 0} refused, ${c.RateLimited || 0} rate-limited, ${c.Truncated || 0} sent to TCP, ${c.Failed || 0} failed.`;
    } catch {}
  }

  // ------------------------------------------------------------ live socket
  function connect() {
    const ws = new WebSocket((location.protocol === 'https:' ? 'wss' : 'ws') + '://' + location.host + '/ws');
    ws.onmessage = ev => {
      const m = JSON.parse(ev.data);
      if (m.kind === 'traffic') addTraffic(m);
      else if (m.kind === 'log') addLog(m);
      else if (m.kind === 'dns') addDns(m);
    };
    ws.onclose = () => setTimeout(async () => { await refreshStatus(); connect(); }, 2000);
  }

  // ------------------------------------------------------------ settings
  const show = (sel, on) => document.querySelectorAll(sel).forEach(e => e.style.display = on ? '' : 'none');
  $('setCertMode').oninput = () => { show('.cf', $('setCertMode').value === 'File'); show('.le', $('setCertMode').value === 'LetsEncrypt'); };

  async function loadSettings() {
    try {
      const s = settingsCache = await api('GET', '/api/settings');
      $('setAccess').value = s.playerAccess.mode;
      $('setFillFriends').checked = s.matchmaking.fillFriendsLobbies;
      const d = s.dns;
      $('setDnsOn').checked = d.enabled; $('setDnsMode').value = d.mode; $('setDnsPort').value = d.port;
      $('setDnsUp').value = d.upstreams.join(', '); $('setDnsAnswer').value = d.answerIp;
      $('setDnsOver').value = d.overrides.join('\n');
      $('setDnsRate').value = d.rateLimitPerSecond; $('setDnsBurst').value = d.rateLimitBurst; $('setDnsUdp').value = d.maxUdpResponse;
      const a = s.admin, c = a.certificate;
      $('setAllow').value = a.allowFrom; $('setHttp').value = a.httpPort; $('setHttps').value = a.httpsPort;
      $('setReqHttps').checked = a.requireHttps; $('setHideIps').checked = a.hidePlayerIps;
      $('setCertMode').value = c.mode; $('setCertPath').value = c.path; $('setCertKey').value = c.keyPath; $('setCertPass').value = c.password;
      $('setLeDomain').value = c.domain; $('setLeEmail').value = c.email; $('setLeTerms').checked = c.acceptTerms; $('setLeStaging').checked = c.useStaging;
      $('setCertMode').oninput();
      const owner = me.role === 'Owner';
      $('adminSettingsCard').querySelectorAll('input,select').forEach(e => e.disabled = !owner);
      const cs = await api('GET', '/api/certificate');
      $('certStatus').textContent = `${cs.mode}: ${cs.subject || '-'} (expires ${cs.notAfter ? new Date(cs.notAfter).toLocaleDateString() : '-'})`
        + (cs.acme ? ' · Let\'s Encrypt: ' + cs.acme : '') + (cs.lastError ? ' · error: ' + cs.lastError : '');
    } catch (e) { toast(e.message, true); }
  }

  $('saveSettings').onclick = async () => {
    if (!settingsCache) return;
    const s = JSON.parse(JSON.stringify(settingsCache));
    s.playerAccess.mode = $('setAccess').value;
    s.matchmaking.fillFriendsLobbies = $('setFillFriends').checked;
    const d = s.dns;
    d.enabled = $('setDnsOn').checked; d.mode = $('setDnsMode').value; d.port = Number($('setDnsPort').value);
    d.upstreams = $('setDnsUp').value.split(',').map(x => x.trim()).filter(Boolean);
    d.answerIp = $('setDnsAnswer').value.trim();
    d.overrides = $('setDnsOver').value.split('\n').map(x => x.trim()).filter(Boolean);
    d.rateLimitPerSecond = Number($('setDnsRate').value); d.rateLimitBurst = Number($('setDnsBurst').value); d.maxUdpResponse = Number($('setDnsUdp').value);
    if (me.role === 'Owner') {
      const a = s.admin, c = a.certificate;
      a.allowFrom = $('setAllow').value; a.httpPort = Number($('setHttp').value); a.httpsPort = Number($('setHttps').value);
      a.requireHttps = $('setReqHttps').checked; a.hidePlayerIps = $('setHideIps').checked;
      c.mode = $('setCertMode').value; c.path = $('setCertPath').value.trim(); c.keyPath = $('setCertKey').value.trim(); c.password = $('setCertPass').value;
      c.domain = $('setLeDomain').value.trim(); c.email = $('setLeEmail').value.trim(); c.acceptTerms = $('setLeTerms').checked; c.useStaging = $('setLeStaging').checked;
    }
    try {
      const r = await api('PUT', '/api/settings', s);
      $('saveNote').textContent = r.restartNeeded ? 'Saved. Restart the server for the port / Let\'s Encrypt change to take effect.' : 'Saved and applied.';
      toast('Settings saved.');
      loadSettings(); refreshSetup(); refreshDns(); refreshPlayers();
    } catch (e) { toast(e.message, true); }
  };

  // ------------------------------------------------------------ accounts
  async function loadAdmins() {
    if (me.role !== 'Owner') return;
    let list; try { list = await api('GET', '/api/admins'); } catch (e) { toast(e.message, true); return; }
    $('adminRows').replaceChildren(...list.map(a => {
      const sel = h('select', {}, ['Owner', 'Admin', 'Viewer'].map(r => h('option', { selected: r === a.role }, r)));
      sel.oninput = () => act(() => api('POST', `/api/admins/${encodeURIComponent(a.username)}/role`, { role: sel.value }), 'Role changed.').then(loadAdmins);
      const self = a.username.toLowerCase() === me.name.toLowerCase();
      return h('tr', {},
        h('td', {}, a.username, self && ' (you)'),
        h('td', {}, self ? a.role : sel),
        h('td', { class: 't' }, new Date(a.created).toLocaleDateString()),
        h('td', { class: 't' }, a.lastLogin ? new Date(a.lastLogin).toLocaleString() : 'never'),
        h('td', {}, !self && h('div', { class: 'actions' },
          h('button', { class: 'small', onclick: () => {
            const p = prompt(`New password for ${a.username} (10+ characters):`);
            if (p) act(() => api('POST', `/api/admins/${encodeURIComponent(a.username)}/password`, { password: p }), 'Password reset; their sessions were signed out.');
          } }, 'Reset password'),
          h('button', { class: 'small danger', onclick: () => {
            if (confirm(`Delete admin account ${a.username}?`)) act(() => api('DELETE', `/api/admins/${encodeURIComponent(a.username)}`), 'Account deleted.').then(loadAdmins);
          } }, 'Delete'))));
    }));
  }
  $('addAdmin').onsubmit = e => {
    e.preventDefault();
    act(() => api('POST', '/api/admins', { username: $('aaUser').value.trim(), password: $('aaPass').value, role: $('aaRole').value }), 'Account added.')
      .then(() => { $('aaUser').value = ''; $('aaPass').value = ''; loadAdmins(); });
  };
  $('pwForm').onsubmit = async e => {
    e.preventDefault();
    try {
      await api('POST', '/api/account/password', { current: $('pwCur').value, password: $('pwNew').value });
      alert('Password changed. Please sign in again.');
      location.href = '/login.html';
    } catch (err) { toast(err.message, true); }
  };

  // ------------------------------------------------------------ MCP (AI assistants)
  let mcpInfo = null;
  async function loadMcp() {
    if (me.role !== 'Owner') return;
    let m; try { m = mcpInfo = await api('GET', '/api/mcp'); } catch (e) { toast(e.message, true); return; }
    $('mcpOn').checked = m.enabled; $('mcpAllow').value = m.allowFrom;
    $('mcpUrls').textContent = m.allowFrom === 'Local' ? m.localUrl : `${m.localUrl}  or  ${m.lanUrl}`;
    $('mcpRows').replaceChildren(...(m.tokens.length ? m.tokens.map(t => h('tr', {},
      h('td', {}, t.name),
      h('td', {}, t.scope === 'Admin' ? 'Admin' : 'Read-only'),
      h('td', { class: 't' }, new Date(t.created).toLocaleDateString(), t.createdBy && ' by ' + t.createdBy),
      h('td', { class: 't' }, t.lastUsed ? new Date(t.lastUsed).toLocaleString() : 'not since the server started'),
      h('td', {}, h('button', { class: 'small danger', onclick: () => {
        if (confirm(`Revoke the MCP token "${t.name}"? Assistants using it lose access at once.`))
          act(() => api('DELETE', `/api/mcp/tokens/${encodeURIComponent(t.name)}`), 'Token revoked.').then(loadMcp);
      } }, 'Revoke')))) : [h('tr', {}, h('td', { colspan: 5, class: 'muted' }, 'No tokens yet.'))]));
  }
  $('mcpSave').onclick = () => act(() => api('POST', '/api/mcp/config', { enabled: $('mcpOn').checked, allowFrom: $('mcpAllow').value }),
    'MCP settings saved.').then(loadMcp);
  $('mcpAdd').onsubmit = async e => {
    e.preventDefault();
    try {
      const name = $('mcpName').value.trim();
      const r = await api('POST', '/api/mcp/tokens', { name, scope: $('mcpScope').value });
      const url = (mcpInfo && mcpInfo.localUrl) || (location.origin + '/mcp');
      $('mcpNewText').textContent = r.token + '\n\nClaude Code:\nclaude mcp add --transport http restlessmoon ' + url
        + ' --header "Authorization: Bearer ' + r.token + '"';
      $('mcpNew').style.display = '';
      $('mcpName').value = '';
      toast('Token made.' + ($('mcpOn').checked ? '' : ' Turn on the MCP endpoint to use it.'));
      loadMcp();
    } catch (err) { toast(err.message, true); }
  };

  // ------------------------------------------------------------ start
  function refreshAll() { refreshStatus(); refreshLobbies(); refreshPlayers(); refreshDns(); }
  refreshStatus().then(() => {
    refreshSetup(); refreshLobbies(); refreshPlayers(); refreshDns(); connect();
    // Opened straight on #accounts: the tab loaded before we knew this admin's role.
    if ($('accounts').classList.contains('active')) { loadAdmins(); loadMcp(); }
  });
  setInterval(refreshStatus, 3000);
  setInterval(() => { if ($('lobbies').classList.contains('active')) refreshLobbies(); }, 3000);
  setInterval(() => { if ($('players').classList.contains('active')) refreshPlayers(); }, 5000);
  setInterval(refreshDns, 5000);
})();
