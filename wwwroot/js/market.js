/* global AH */
/**
 * Market browser: full-house price table with client-side filters, sorting,
 * pagination and watch-star toggles.
 */
(function () {
  'use strict';

  var PAGE_SIZE = 50;

  var allRows = [];        // PriceRow[] from /api/market
  var filtered = [];       // after filters + sort
  var sortKey = 'mkt';     // default: market value, descending
  var sortDir = -1;
  var page = 0;
  var watchedIds = {};     // id -> true

  // -----------------------------------------------------------------------
  // Filters
  // -----------------------------------------------------------------------

  function currentFilters() {
    return {
      text: document.getElementById('filterText').value.trim().toLowerCase(),
      cls: document.getElementById('filterClass').value,
      q: document.getElementById('filterQuality').value,
      watched: document.getElementById('filterWatched').checked
    };
  }

  function applyFilters() {
    var f = currentFilters();
    filtered = allRows.filter(function (r) {
      if (f.text && String(r.name).toLowerCase().indexOf(f.text) === -1) return false;
      if (f.cls !== '' && String(r.cls) !== f.cls) return false;
      if (f.q !== '' && String(r.q) !== f.q) return false;
      if (f.watched && !watchedIds[r.id]) return false;
      return true;
    });
    sortRows();
    page = 0;
    render();
  }

  function sortRows() {
    var key = sortKey, dir = sortDir;
    filtered.sort(function (a, b) {
      var va = a[key], vb = b[key];
      if (key === 'name') {
        return dir * String(va).localeCompare(String(vb));
      }
      // nulls always last regardless of direction
      var an = va === null || va === undefined;
      var bn = vb === null || vb === undefined;
      if (an && bn) return 0;
      if (an) return 1;
      if (bn) return -1;
      return dir * (va - vb);
    });
  }

  function updateSortArrows() {
    document.querySelectorAll('#marketTable th.sortable').forEach(function (th) {
      var arrow = th.querySelector('.sort-arrow');
      arrow.textContent = th.getAttribute('data-sort') === sortKey
        ? (sortDir === 1 ? ' \u25b2' : ' \u25bc') : '';
    });
  }

  // -----------------------------------------------------------------------
  // Rendering
  // -----------------------------------------------------------------------

  function render() {
    var body = document.getElementById('marketBody');
    var start = page * PAGE_SIZE;
    var slice = filtered.slice(start, start + PAGE_SIZE);

    document.getElementById('filterCount').textContent =
      filtered.length.toLocaleString() + ' of ' + allRows.length.toLocaleString() + ' items';
    document.getElementById('pageInfo').textContent = filtered.length
      ? 'Showing ' + (start + 1).toLocaleString() + '\u2013' +
        Math.min(start + PAGE_SIZE, filtered.length).toLocaleString()
      : '';
    document.getElementById('pagePrev').disabled = page === 0;
    document.getElementById('pageNext').disabled = start + PAGE_SIZE >= filtered.length;

    if (!slice.length) {
      body.innerHTML = '<tr><td colspan="10" class="text-center text-muted py-4">' +
        (allRows.length ? 'No items match the current filters.' : 'No scan data for this house yet.') +
        '</td></tr>';
      updateSortArrows();
      return;
    }

    body.innerHTML = slice.map(function (r) {
      var q = AH.quality(r.q);
      var icon = r.icon
        ? '<img class="watch-icon" src="' + AH.iconUrl(r.icon) + '" alt="" loading="lazy" ' +
            'onerror="this.replaceWith(Object.assign(document.createElement(\'span\'),{className:\'watch-icon d-inline-block\'}))">'
        : '<span class="watch-icon d-inline-block"></span>';
      var watched = !!watchedIds[r.id];
      return '<tr data-id="' + r.id + '">' +
        '<td>' +
          '<button class="star-btn' + (watched ? ' watched' : '') + '" type="button" ' +
            'data-id="' + r.id + '" title="' + (watched ? 'Remove from watchlist' : 'Add to watchlist') + '">' +
            '<span class="mdi ' + (watched ? 'mdi-star' : 'mdi-star-outline') + '"></span></button>' +
        '</td>' +
        '<td class="text-nowrap">' + icon +
          '<a href="' + AH.esc(r.url) + '" target="_blank" rel="noopener" ' +
            'style="color:' + q.color + ';text-decoration:none" ' +
            'onmouseover="this.style.textDecoration=\'underline\'" ' +
            'onmouseout="this.style.textDecoration=\'none\'">' + AH.esc(r.name) + '</a>' +
        '</td>' +
        '<td class="text-nowrap text-muted small">' + AH.esc(AH.className(r.cls)) + '</td>' +
        '<td class="text-end text-nowrap">' + AH.money(r.minp) + '</td>' +
        '<td class="text-end text-nowrap">' + AH.money(r.mkt) + '</td>' +
        '<td class="text-end text-nowrap">' + AH.money(r.med) + '</td>' +
        '<td class="text-end">' + (r.qty !== null && r.qty !== undefined ? r.qty : '\u2013') + '</td>' +
        '<td class="text-end">' + (r.n !== null && r.n !== undefined ? r.n : '\u2013') + '</td>' +
        '<td class="text-end">' + AH.pctBadge(r.chg24) + '</td>' +
        '<td class="text-end">' +
          (r.soldPerDay !== null && r.soldPerDay !== undefined ? r.soldPerDay.toFixed(1) : '\u2013') + '</td>' +
      '</tr>';
    }).join('');

    updateSortArrows();
  }

  function refreshWatchedState(watchlist) {
    watchedIds = {};
    (watchlist || []).forEach(function (r) { watchedIds[r.id] = true; });
    AH.state.watchlist = watchlist || [];
  }

  // -----------------------------------------------------------------------
  // Events
  // -----------------------------------------------------------------------

  function wireFilters() {
    var classSelect = document.getElementById('filterClass');
    var options = ['<option value="">All classes</option>'];
    Object.keys(AH.classes)
      .map(Number)
      .sort(function (a, b) { return a - b; })
      .forEach(function (id) {
        options.push('<option value="' + id + '">' + AH.esc(AH.classes[id]) + '</option>');
      });
    classSelect.innerHTML = options.join('');

    var qualitySelect = document.getElementById('filterQuality');
    for (var q = 0; q <= 7; q++) {
      var opt = document.createElement('option');
      opt.value = String(q);
      opt.textContent = AH.quality(q).name;
      qualitySelect.appendChild(opt);
    }

    var debounce = null;
    document.getElementById('filterText').addEventListener('input', function () {
      clearTimeout(debounce);
      debounce = setTimeout(applyFilters, 200);
    });
    classSelect.addEventListener('change', applyFilters);
    qualitySelect.addEventListener('change', applyFilters);
    document.getElementById('filterWatched').addEventListener('change', applyFilters);
    document.getElementById('filterReset').addEventListener('click', function () {
      document.getElementById('filterText').value = '';
      classSelect.value = '';
      qualitySelect.value = '';
      document.getElementById('filterWatched').checked = false;
      applyFilters();
    });

    document.querySelectorAll('#marketTable th.sortable').forEach(function (th) {
      th.addEventListener('click', function () {
        var key = th.getAttribute('data-sort');
        if (sortKey === key) sortDir = -sortDir;
        else { sortKey = key; sortDir = key === 'name' ? 1 : -1; }
        sortRows();
        render();
      });
    });

    document.getElementById('pagePrev').addEventListener('click', function () {
      if (page > 0) { page--; render(); }
    });
    document.getElementById('pageNext').addEventListener('click', function () {
      if ((page + 1) * PAGE_SIZE < filtered.length) { page++; render(); }
    });

    document.getElementById('marketBody').addEventListener('click', async function (ev) {
      var btn = ev.target.closest('.star-btn');
      if (!btn) return;
      var id = parseInt(btn.getAttribute('data-id'), 10);
      btn.disabled = true;
      try {
        var res = watchedIds[id]
          ? await AH.api('/api/watchlist/' + id + '?house=' + AH.state.house, { method: 'DELETE' })
          : await AH.api('/api/watchlist?house=' + AH.state.house, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ id: id })
            });
        refreshWatchedState(res.watchlist);
        // Re-apply filters: an unwatched row must leave the "watched only" view.
        if (document.getElementById('filterWatched').checked) applyFilters();
        else render();
      } catch (err) {
        AH.toast('Watchlist update failed: ' + err.message, false);
        btn.disabled = false;
      }
    });
  }

  function wireSearch() {
    var input = document.getElementById('itemSearch');
    var box = document.getElementById('searchResults');
    var timer = null;

    function hide() { box.classList.add('d-none'); box.innerHTML = ''; }

    function show(items) {
      if (!items.length) { hide(); return; }
      box.innerHTML = items.map(function (it) {
        var q = AH.quality(it.q);
        return '<a class="list-group-item list-group-item-action d-flex align-items-center" ' +
          'href="#" data-id="' + it.id + '" data-name="' + AH.esc(it.name) + '">' +
          '<span class="badge badge-light ml-auto">' + AH.esc(q.name) + '</span>' +
          '<span style="color:' + q.color + '">' + AH.esc(it.name) + '</span></a>';
      }).join('');
      box.classList.remove('d-none');
    }

    input.addEventListener('input', function () {
      clearTimeout(timer);
      var q = input.value;
      timer = setTimeout(async function () {
        if (q.trim().length < 2) { hide(); return; }
        try { show(await AH.searchItems(q)); }
        catch (err) { hide(); }
      }, 300);
    });

    input.addEventListener('keydown', function (ev) {
      if (ev.key === 'Escape') hide();
    });

    box.addEventListener('click', async function (ev) {
      var link = ev.target.closest('[data-id]');
      if (!link) return;
      ev.preventDefault();
      var id = parseInt(link.getAttribute('data-id'), 10);
      var name = link.getAttribute('data-name');
      hide();
      input.value = '';
      try {
        var res = await AH.api('/api/watchlist?house=' + AH.state.house, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ id: id })
        });
        refreshWatchedState(res.watchlist);
        render();
        AH.toast('Added \u201c' + name + '\u201d to the watchlist');
      } catch (err) {
        AH.toast('Could not add item: ' + err.message, false);
      }
    });

    document.addEventListener('click', function (ev) {
      if (!ev.target.closest('.item-search')) hide();
    });
  }

  // -----------------------------------------------------------------------
  // Boot
  // -----------------------------------------------------------------------

  AH.page.onReady = async function () {
    var meta = document.getElementById('marketMeta');
    try {
      var res = await AH.api('/api/market?house=' + AH.state.house);
      allRows = res.items || [];
      refreshWatchedState(AH.state.watchlist);

      var house = null;
      AH.state.houses.forEach(function (h) { if (h.id === res.house) house = h; });
      meta.innerHTML = (house ? AH.esc(house.name) : 'House ' + res.house) +
        ' \u00b7 ' + allRows.length.toLocaleString() + ' items \u00b7 scanned ' +
        AH.timeAgo(res.ts) + ' \u00b7 <a href="https://umbralmarket.com/forever" ' +
        'target="_blank" rel="noopener">Data by Umbral Market</a>';

      wireFilters();
      wireSearch();
      applyFilters();
    } catch (err) {
      meta.textContent = 'Could not load market data: ' + err.message;
    }
  };
})();