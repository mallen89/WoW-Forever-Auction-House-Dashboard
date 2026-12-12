/* global jQuery */
/**
 * Shared dashboard code: chrome injection (sidebar/navbar/footer), API helper,
 * WoW formatting helpers and the boot sequence (bootstrap fetch, house select,
 * refresh button). Loaded before the Corona theme scripts so the injected
 * chrome is in the DOM when misc.js and friends run their ready callbacks.
 *
 * Page scripts register a hook before DOMContentLoaded:
 *   AH.page.onReady = async function () { ... };   // called once state is loaded
 */
window.AH = (function () {
  'use strict';

  // -----------------------------------------------------------------------
  // Constants
  // -----------------------------------------------------------------------

  var UMBRAL_HOME = 'https://umbralmarket.com/forever';
  var ICON_BASE = 'https://www.wow.zamimg.com/images/wow/icons/large/';
  var HOUSE_KEY = 'ah.house'; // localStorage key for the selected house id

  // Item class ids confirmed from live /items data (US PvE Horde, Dec 2026).
  // Anything else renders as "Unknown (ID)" — missing ids are not proof they
  // do not exist, so unknown ones stay visible instead of being guessed.
  var CLASSES = {
    0: 'Consumable',
    1: 'Bag',
    2: 'Weapon',
    4: 'Armor',
    5: 'Jewelry',
    6: 'Ammo',
    7: 'Trade Goods',
    9: 'Recipe',
    11: 'Quiver',
    12: 'Quest',
    13: 'Key',
    15: 'Misc'
  };

  // Quality 0-7 (Umbral API docs).
  var QUALITIES = [
    { name: 'Poor', color: '#9d9d9d' },      // 0 grey
    { name: 'Common', color: '#e9ecef' },    // 1 white
    { name: 'Uncommon', color: '#1eff00' },  // 2 green
    { name: 'Rare', color: '#0070dd' },      // 3 blue
    { name: 'Epic', color: '#a335ee' },      // 4 purple
    { name: 'Legendary', color: '#ff8000' }, // 5 orange
    { name: 'Artifact', color: '#e6cc80' },  // 6
    { name: 'Heirloom', color: '#00ccff' }   // 7
  ];

  // -----------------------------------------------------------------------
  // State
  // -----------------------------------------------------------------------

  var state = {
    config: null,     // { region, defaultHouse, pollMinutes, raidWindow, itemUrlPattern }
    houses: [],       // [{ id, name, set, faction }]
    scans: [],        // [{ house, ts, items }]
    watchlist: [],    // PriceRow[] for the selected house
    house: 0,         // id of the house currently displayed
    ready: false
  };

  // Page hook, filled in by app.js / market.js.
  var page = {};

  // -----------------------------------------------------------------------
  // Small helpers
  // -----------------------------------------------------------------------

  function esc(value) {
    return String(value === null || value === undefined ? '' : value)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  }

  async function api(path, options) {
    var response = await fetch(path, options);
    if (!response.ok) {
      var message = 'HTTP ' + response.status;
      try {
        var body = await response.json();
        if (body && body.error) message = body.error;
      } catch (e) { /* body was not json */ }
      throw new Error(message);
    }
    return response.json();
  }

  /** Copper (per unit) -> "1g 23s 45c". Null renders as an en dash. */
  function money(copper) {
    if (copper === null || copper === undefined) return '\u2013';
    var c = Math.round(Number(copper));
    if (!isFinite(c)) return '\u2013';
    var sign = c < 0 ? '-' : '';
    c = Math.abs(c);
    var g = Math.floor(c / 10000);
    var s = Math.floor((c % 10000) / 100);
    var cc = c % 100;
    var out = '';
    if (g > 0) out += g + 'g ';
    if (s > 0 || g > 0) out += s + 's ';
    out += cc + 'c';
    return sign + out;
  }

  /** Compact money for chart axis ticks. */
  function moneyAxis(copper) {
    var c = Number(copper);
    if (!isFinite(c)) return '';
    if (c >= 10000) {
      var g = c / 10000;
      return (g >= 100 ? String(Math.round(g)) : String(Math.round(g * 10) / 10)) + 'g';
    }
    if (c >= 100) return Math.round(c / 100) + 's';
    return Math.round(c) + 'c';
  }

  function iconUrl(icon) {
    return icon ? ICON_BASE + encodeURIComponent(icon) + '.jpg' : '';
  }

  function quality(q) {
    return QUALITIES[q] || { name: 'Quality ' + q, color: '#adb5bd' };
  }

  function className(cls) {
    return CLASSES[cls] || 'Unknown (' + cls + ')';
  }

  function timeAgo(ts) {
    if (!ts) return 'never';
    var diff = Date.now() / 1000 - Number(ts);
    if (diff < 60) return 'just now';
    if (diff < 3600) return Math.floor(diff / 60) + ' min ago';
    if (diff < 86400) return Math.floor(diff / 3600) + ' h ago';
    return Math.floor(diff / 86400) + ' d ago';
  }

  /** Unix seconds -> "Dec 12, 21:00" (viewer's local time). */
  function fmtTs(ts, withTime) {
    if (!ts) return '\u2013';
    var d = new Date(Number(ts) * 1000);
    var date = d.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
    if (withTime === false) return date;
    return date + ', ' + d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
  }

  /** chg24 is already a percentage (e.g. 13.9 = +13.9%). */
  function pctBadge(chg24) {
    if (chg24 === null || chg24 === undefined || !isFinite(chg24)) {
      return '<span class="badge badge-light text-muted">\u2013</span>';
    }
    var up = chg24 >= 0;
    var cls = Math.abs(chg24) < 0.05 ? 'badge-light text-muted' : (up ? 'badge-success' : 'badge-danger');
    var text = (up ? '+' : '') + (Math.abs(chg24) >= 100 ? String(Math.round(chg24)) : chg24.toFixed(1)) + '%';
    return '<span class="badge ' + cls + '">' + text + '</span>';
  }

  function toast(message, ok) {
    var host = document.getElementById('ahToastHost');
    if (!host) {
      host = document.createElement('div');
      host.id = 'ahToastHost';
      host.style.cssText = 'position:fixed;right:1rem;bottom:1rem;z-index:3000;';
      document.body.appendChild(host);
    }
    var el = document.createElement('div');
    el.className = 'toast show align-items-center text-white border-0 mb-2 bg-' + (ok === false ? 'danger' : 'success');
    el.setAttribute('role', 'alert');
    var body = document.createElement('div');
    body.className = 'toast-body';
    body.textContent = message;
    el.appendChild(body);
    host.appendChild(el);
    setTimeout(function () { el.remove(); }, 4000);
  }

  /** Umbral item search shared by both pages. Returns [] for short queries. */
  async function searchItems(query) {
    var q = (query || '').trim();
    if (q.length < 2) return [];
    return api('/api/search?q=' + encodeURIComponent(q));
  }

  // -----------------------------------------------------------------------
  // Chrome injection
  // -----------------------------------------------------------------------

  var SIDEBAR_HTML =
    '<nav class="sidebar sidebar-offcanvas" id="sidebar">' +
    '  <div class="sidebar-brand-wrapper d-none d-lg-flex align-items-center justify-content-center fixed-top">' +
    '    <a class="sidebar-brand brand-logo" href="index.html">WoW Forever <span class="text-success">AH</span></a>' +
    '    <a class="sidebar-brand brand-logo-mini" href="index.html">AH</a>' +
    '  </div>' +
    '  <ul class="nav">' +
    '    <li class="nav-item nav-category"><span class="nav-link">Auction house</span></li>' +
    '    <li class="nav-item menu-items">' +
    '      <a class="nav-link" href="index.html">' +
    '        <span class="menu-icon"><i class="mdi mdi-view-dashboard-outline"></i></span>' +
    '        <span class="menu-title">Dashboard</span>' +
    '      </a>' +
    '    </li>' +
    '    <li class="nav-item menu-items">' +
    '      <a class="nav-link" href="market.html">' +
    '        <span class="menu-icon"><i class="mdi mdi-store"></i></span>' +
    '        <span class="menu-title">Market browser</span>' +
    '      </a>' +
    '    </li>' +
    '  </ul>' +
    '</nav>';

  var NAVBAR_HTML =
    '<nav class="navbar p-0 fixed-top d-flex flex-row">' +
    '  <div class="navbar-brand-wrapper d-flex d-lg-none align-items-center justify-content-center">' +
    '    <a class="navbar-brand brand-logo-mini" href="index.html">AH</a>' +
    '  </div>' +
    '  <div class="navbar-menu-wrapper flex-grow d-flex align-items-stretch">' +
    '    <button class="navbar-toggler navbar-toggler align-self-center" type="button" data-toggle="minimize">' +
    '      <span class="mdi mdi-menu"></span>' +
    '    </button>' +
    '    <ul class="navbar-nav w-100 align-items-center">' +
    '      <li class="nav-item ms-auto d-flex align-items-center px-2 py-1">' +
    '        <span class="text-muted small me-2 text-nowrap d-none d-sm-inline">House</span>' +
    '        <select id="houseSelect" class="form-control form-control-sm" aria-label="Auction house"></select>' +
    '      </li>' +
    '      <li class="nav-item d-flex align-items-center px-2 py-1">' +
    '        <button id="refreshBtn" class="btn btn-success btn-sm text-nowrap" type="button" title="Poll Umbral Market now">' +
    '          <span class="mdi mdi-refresh" aria-hidden="true"></span> Refresh' +
    '        </button>' +
    '      </li>' +
    '      <li class="nav-item d-none d-lg-flex align-items-center px-2">' +
    '        <a class="nav-link text-small" href="' + UMBRAL_HOME + '" target="_blank" rel="noopener">Data by Umbral Market</a>' +
    '      </li>' +
    '    </ul>' +
    '  </div>' +
    '</nav>';

  var FOOTER_HTML =
    '<footer class="footer">' +
    '  <div class="d-sm-flex justify-content-center justify-content-sm-between">' +
    '    <span class="text-muted d-block text-center text-sm-left d-sm-inline-block">' +
    '      Private WoW Forever auction house dashboard &middot; hourly Blizzard scans' +
    '    </span>' +
    '    <span class="float-none float-sm-right d-block mt-1 mt-sm-0 text-center">' +
    '      Data by <a href="' + UMBRAL_HOME + '" target="_blank" rel="noopener">Umbral Market</a>' +
    '    </span>' +
    '  </div>' +
    '</footer>';

  function injectChrome() {
    var sidebar = document.querySelector('[data-chrome="sidebar"]');
    if (sidebar) sidebar.outerHTML = SIDEBAR_HTML;
    var navbar = document.querySelector('[data-chrome="navbar"]');
    if (navbar) navbar.outerHTML = NAVBAR_HTML;
    var footer = document.querySelector('[data-chrome="footer"]');
    if (footer) footer.outerHTML = FOOTER_HTML;
  }

  // -----------------------------------------------------------------------
  // Boot
  // -----------------------------------------------------------------------

  function latestScanTs() {
    // polledAt is wall-clock time of the last poll; ts is the (hourly) snapshot
    // time and may stay identical between manual refreshes.
    return state.scans.reduce(function (max, s) {
      return Math.max(max, s.polledAt || s.ts || 0);
    }, 0);
  }

  function initHouseSelect() {
    var select = document.getElementById('houseSelect');
    if (!select) return;
    select.innerHTML = state.houses.map(function (h) {
      return '<option value="' + h.id + '"' + (h.id === state.house ? ' selected' : '') + '>' +
        esc(h.name) + '</option>';
    }).join('');
    select.addEventListener('change', function () {
      localStorage.setItem(HOUSE_KEY, select.value);
      location.reload();
    });
  }

  async function waitForScan(beforeTs, timeoutMs) {
    var deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      await new Promise(function (r) { setTimeout(r, 4000); });
      try {
        var status = await api('/api/status');
        var latest = (status.scans || []).reduce(function (m, s) {
          return Math.max(m, s.polledAt || s.ts || 0);
        }, 0);
        if (latest > beforeTs) return true;
      } catch (e) { /* keep polling */ }
    }
    return false;
  }

  function wireRefresh() {
    var btn = document.getElementById('refreshBtn');
    if (!btn) return;
    btn.addEventListener('click', async function () {
      btn.disabled = true;
      var original = btn.innerHTML;
      btn.innerHTML = '<span class="mdi mdi-loading mdi-spin" aria-hidden="true"></span> Refreshing\u2026';
      try {
        var before = latestScanTs();
        await api('/api/refresh', { method: 'POST' });
        await waitForScan(before, 150000);
        location.reload();
      } catch (err) {
        toast('Refresh failed: ' + err.message, false);
        btn.disabled = false;
        btn.innerHTML = original;
      }
    });
  }

  async function boot() {
    injectChrome();
    try {
      var data = await api('/api/bootstrap');
      state.config = data.config;
      state.houses = data.houses || [];
      state.scans = data.scans || [];
      state.watchlist = data.watchlist || [];

      var saved = parseInt(localStorage.getItem(HOUSE_KEY) || '0', 10);
      var known = state.houses.some(function (h) { return h.id === saved; });
      state.house = known ? saved
        : (state.config && state.config.defaultHouse)
          || (state.houses.length ? state.houses[0].id : 0);

      // Bootstrap watchlist prices are for the server's default house;
      // refetch when the user has a different house selected.
      if (state.house !== (state.config && state.config.defaultHouse)) {
        state.watchlist = await api('/api/watchlist?house=' + state.house);
      }

      initHouseSelect();
      wireRefresh();
      state.ready = true;
      if (typeof page.onReady === 'function') await page.onReady();
    } catch (err) {
      console.error(err);
      toast('Could not load dashboard data: ' + err.message, false);
    }
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }

  return {
    state: state,
    page: page,
    classes: CLASSES,
    api: api,
    searchItems: searchItems,
    esc: esc,
    money: money,
    moneyAxis: moneyAxis,
    iconUrl: iconUrl,
    quality: quality,
    className: className,
    timeAgo: timeAgo,
    fmtTs: fmtTs,
    pctBadge: pctBadge,
    toast: toast
  };
})();