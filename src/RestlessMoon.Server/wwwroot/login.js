// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

(() => {
  const $ = id => document.getElementById(id);

  async function post(url, body) {
    const r = await fetch(url, {
      method: 'POST', credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-RM': '1' },
      body: JSON.stringify(body)
    });
    let j = {}; try { j = await r.json(); } catch {}
    return { ok: r.ok, ...j };
  }

  async function init() {
    const r = await fetch('/api/auth/state', { credentials: 'same-origin' });
    const s = await r.json();
    if (s.user) { location.href = '/'; return; }
    $(s.needsSetup ? 'setup' : 'login').style.display = 'block';
    (s.needsSetup ? $('sc') : $('lu')).focus();
  }

  $('login').onsubmit = async e => {
    e.preventDefault();
    $('lerr').textContent = '';
    const r = await post('/api/auth/login', { username: $('lu').value, password: $('lp').value });
    if (r.ok) location.href = '/';
    else { $('lerr').textContent = r.error || 'Sign-in failed.'; $('lp').value = ''; }
  };

  $('setup').onsubmit = async e => {
    e.preventDefault();
    $('serr').textContent = '';
    if ($('sp').value !== $('sp2').value) { $('serr').textContent = "The passwords don't match."; return; }
    const r = await post('/api/auth/setup', { code: $('sc').value, username: $('su').value, password: $('sp').value });
    if (r.ok) location.href = '/';
    else $('serr').textContent = r.error || 'Setup failed.';
  };

  init();
})();
