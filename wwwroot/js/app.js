/* global AH, Chart */
/**
 * Dashboard page: stat cards, watchlist table, item search, price history
 * chart with raid-window shading and premium summary.
 */
(function () {
  'use strict';

  // -----------------------------------------------------------------------
  // Page state
  // -----------------------------------------------------------------------

  var chart = null;          // Chart.js instance
  var chartPeriod = '24h';   // current period button
  var chartItemId = 0;       // item currently charted
  var chartData = null;      // last HistoryResponse (for raid toggle re-render)
  var raidOn = true;

  // -----------------------------------------------------------------------
  // Stat cards
  // -----------------------------------------------------------------------

  function renderStats() {
    var st = AH.state;
    document.getElementById('statWatchCount').textContent = st.watchlist.length;

    var scan = null;
    for (var i = 0; i < st.scans.length; i++) {
      if (st.scans[i].house === st.house) { scan = st.scans[i]; break; }
    }
    var houseName = '';
    for (var j = 0; j < st.houses.length; j++) {
      if (st.houses[j].id === st.house) { houseName = st.houses[j].name; break; }
    }
    document.getElementById('statListings').textContent = scan ? scan.items.toLocaleString() : '\u2013';
    document.getElementById('statHouseName').textContent = houseName ? ' \u00b7 ' + houseName : '';

    var el = document.getElementById('statLastScan');
    if (scan && scan.ts) {
      el.textContent = AH.timeAgo(scan.ts);
      el.title = AH.fmtTs(scan.ts);
    } else {
      el.textContent = 'never';
      el.title = '';
    }

    document.getElementById('statPoll').textContent =
      (st.config && st.config.pollMinutes ? st.config.pollMinutes : 60) + ' min';
  }

  // -----------------------------------------------------------------------
  // Watchlist table
  // -----------------------------------------------------------------------

  function renderWatchlist() {
    var body = document.getElementById('watchlistBody');
    var rows = AH.state.watchlist;

    if (!rows.length) {
      body.innerHTML = '<tr><td colspan="9" class="text-center text-muted py-4">' +
        'No items tracked yet. Search above to add your first one.</td></tr>';
      return;
    }

    body.innerHTML = rows.map(function (r) {
      var q = AH.quality(r.q);
      var icon = r.icon
        ? '<img class="watch-icon" src="' + AH.iconUrl(r.icon) + '" alt="" loading="lazy" ' +
            'onerror="this.replaceWith(Object.assign(document.createElement(\'span\'),{className:\'watch-icon d-inline-block\'}))">'
        : '<span class="watch-icon d-inline-block"></span>';
      return '<tr data-id="' + r.id + '">' +
        '<td class="text-nowrap">' + icon +
          '<a href="' + AH.esc(r.url) + '" target="_blank" rel="noopener" ' +
            'style="color:' + q.color + ';text-decoration:none" ' +
            'onmouseover="this.style.textDecoration=\'underline\'" ' +
            'onmouseout="this.style.textDecoration=\'none\'">' + AH.esc(r.name) + '</a>' +
        '</td>' +
        '<td class="text-end text-nowrap">' + AH.money(r.minp) + '</td>' +
        '<td class="text-end text-nowrap">' + AH.money(r.mkt) + '</td>' +
        '<td class="text-end text-nowrap">' + AH.money(r.med) + '</td>' +
        '<td class="text-end">' + (r.qty !== null && r.qty !== undefined ? r.qty : '\u2013') + '</td>' +
        '<td class="text-end">' + (r.n !== null && r.n !== undefined ? r.n : '\u2013') + '</td>' +
        '<td class="text-end">' + AH.pctBadge(r.chg24) + '</td>' +
        '<td class="text-end">' +
          (r.soldPerDay !== null && r.soldPerDay !== undefined ? r.soldPerDay.toFixed(1) : '\u2013') + '</td>' +
        '<td class="text-end">' +
          '<button class="btn btn-sm btn-outline-danger watch-remove" type="button" ' +
            'data-id="' + r.id + '" title="Remove from watchlist">' +
            '<span class="mdi mdi-close"></span></button>' +
        '</td>' +
      '</tr>';
    }).join('');
  }

  function wireWatchlist() {
    document.getElementById('watchlistBody').addEventListener('click', async function (ev) {
      var btn = ev.target.closest('.watch-remove');
      if (!btn) return;
      var id = btn.getAttribute('data-id');
      btn.disabled = true;
      try {
        var res = await AH.api('/api/watchlist/' + encodeURIComponent(id) +
          '?house=' + AH.state.house, { method: 'DELETE' });
        AH.state.watchlist = res.watchlist || [];
        renderWatchlist();
        rebuildChartSelect();
      } catch (err) {
        AH.toast('Could not remove item: ' + err.message, false);
        btn.disabled = false;
      }
    });
  }

  // -----------------------------------------------------------------------
  // Item search (add to watchlist)
  // -----------------------------------------------------------------------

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
      hide();
      input.value = '';
      try {
        var res = await AH.api('/api/watchlist?house=' + AH.state.house, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ id: id })
        });
        AH.state.watchlist = res.watchlist || [];
        renderWatchlist();
        rebuildChartSelect(link.getAttribute('data-name'));
        AH.toast('Added \u201c' + link.getAttribute('data-name') + '\u201d to the watchlist');
      } catch (err) {
        AH.toast('Could not add item: ' + err.message, false);
      }
    });

    document.addEventListener('click', function (ev) {
      if (!ev.target.closest('.item-search')) hide();
    });
  }

  // -----------------------------------------------------------------------
  // Price history chart
  // -----------------------------------------------------------------------

  function rebuildChartSelect(preferName) {
    var select = document.getElementById('chartItem');
    var rows = AH.state.watchlist;
    var prev = chartItemId;

    select.innerHTML = rows.map(function (r) {
      return '<option value="' + r.id + '">' + AH.esc(r.name) + '</option>';
    }).join('');

    if (!rows.length) {
      chartItemId = 0;
      select.disabled = true;
      document.getElementById('chartMeta').textContent = 'Add items to the watchlist to see price history.';
      if (chart) { chart.destroy(); chart = null; }
      chartData = null;
      document.getElementById('raidSummary').textContent = '';
      return;
    }
    select.disabled = false;

    var keep = prev;
    if (!rows.some(function (r) { return r.id === prev; })) {
      var preferred = preferName
        ? rows.find(function (r) { return r.name === preferName; })
        : null;
      keep = preferred ? preferred.id : rows[0].id;
    }
    select.value = String(keep || rows[0].id);
    chartItemId = parseInt(select.value, 10);
    loadChart();
  }

  function wireChartControls() {
    document.getElementById('chartItem').addEventListener('change', function () {
      chartItemId = parseInt(this.value, 10);
      loadChart();
    });

    document.getElementById('periodGroup').addEventListener('click', function (ev) {
      var btn = ev.target.closest('[data-period]');
      if (!btn) return;
      chartPeriod = btn.getAttribute('data-period');
      this.querySelectorAll('[data-period]').forEach(function (b) {
        b.classList.toggle('active', b === btn);
      });
      loadChart();
    });
    // Initial active button.
    var initial = document.querySelector('#periodGroup [data-period="24h"]');
    if (initial) initial.classList.add('active');

    document.getElementById('raidToggle').addEventListener('change', function () {
      raidOn = this.checked;
      if (chartData) renderChart(chartData);
    });
  }

  async function loadChart() {
    if (!chartItemId) return;
    var meta = document.getElementById('chartMeta');
    meta.textContent = 'Loading\u2026';
    try {
      var res = await AH.api('/api/history/' + chartItemId +
        '?house=' + AH.state.house + '&period=' + chartPeriod);
      if (chartItemId === res.id) {   // ignore races from fast switching
        chartData = res;
        renderChart(res);
      }
    } catch (err) {
      meta.textContent = 'History unavailable: ' + err.message;
    }
  }

  function raidWindow() {
    var rw = (AH.state.config && AH.state.config.raidWindow) || { startHour: 18, endHour: 23 };
    return rw;
  }

  function renderChart(res) {
    var points = res.points || [];
    var ctx = document.getElementById('priceChart').getContext('2d');

    document.getElementById('chartMeta').textContent =
      res.name + ' \u00b7 house ' + res.house + ' \u00b7 ' + points.length +
      ' ' + (res.res === '1h' ? 'hourly' : 'daily') + ' points' +
      (points.length ? ' \u00b7 ' + AH.fmtTs(points[0].ts) + ' \u2192 ' + AH.fmtTs(points[points.length - 1].ts) : '');

    var labels = points.map(function (p) {
      return AH.fmtTs(p.ts, res.res === '1h');
    });
    var tsList = points.map(function (p) { return p.ts; });

    var datasets = [
      {
        label: 'Min buyout',
        data: points.map(function (p) { return p.minp; }),
        borderColor: '#4cc5fc',
        backgroundColor: '#4cc5fc',
        borderWidth: 1.5,
        fill: false,
        pointRadius: 0,
        pointHitRadius: 8
      },
      {
        label: 'Median',
        data: points.map(function (p) { return p.med; }),
        borderColor: '#f7c948',
        backgroundColor: '#f7c948',
        borderWidth: 1.5,
        borderDash: [5, 4],
        fill: false,
        pointRadius: 0,
        pointHitRadius: 8
      },
      {
        label: 'Market value',
        data: points.map(function (p) { return p.mkt; }),
        borderColor: '#04c35c',
        backgroundColor: '#04c35c',
        borderWidth: 2.5,
        fill: false,
        pointRadius: 0,
        pointHitRadius: 8
      }
    ];

    if (chart) { chart.destroy(); chart = null; }

    // Raid-window shading plugin: fills vertical bands behind the datasets for
    // labels whose LOCAL hour falls inside the configured raid window.
    var raidPlugin = {
      beforeDatasetsDraw: function (c) {
        if (!raidOn || !tsList.length) return;
        var x = c.scales['x-axis-0'] || c.scales.x;
        if (!x) return;
        var area = c.chartArea;
        var rw = raidWindow();
        var start = rw.startHour, end = rw.endHour;
        var areaCtx = c.chart.ctx;
        areaCtx.save();
        areaCtx.fillStyle = 'rgba(4, 195, 92, 0.08)';
        var bandStart = null;
        for (var i = 0; i < tsList.length; i++) {
          var hour = new Date(tsList[i] * 1000).getHours();
          var inWindow = end > start ? (hour >= start && hour < end)
                                     : (hour >= start || hour < end); // wrap-around
          if (inWindow && bandStart === null) bandStart = i;
          if ((!inWindow || i === tsList.length - 1) && bandStart !== null) {
            var bandEnd = inWindow ? i + 1 : i;
            var step = tsList.length > 1
              ? (x.getPixelForValue(1) - x.getPixelForValue(0)) : 0;
            var x0 = x.getPixelForValue(bandStart) - step / 2;
            var x1 = x.getPixelForValue(bandEnd - 1) + step / 2;
            x0 = Math.max(x0, area.left);
            x1 = Math.min(x1, area.right);
            if (x1 > x0) areaCtx.fillRect(x0, area.top, x1 - x0, area.bottom - area.top);
            bandStart = null;
          }
        }
        areaCtx.restore();
      }
    };

    chart = new Chart(ctx, {
      type: 'line',
      data: { labels: labels, datasets: datasets },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        animation: false,
        legend: {
          labels: { fontColor: '#ced4da', boxWidth: 18 }
        },
        tooltips: {
          mode: 'index',
          intersect: false,
          callbacks: {
            label: function (tooltipItem, data) {
              var ds = data.datasets[tooltipItem.datasetIndex];
              return ds.label + ': ' + AH.money(ds.data[tooltipItem.index]);
            }
          }
        },
        hover: { mode: 'index', intersect: false },
        scales: {
          xAxes: [{
            id: 'x-axis-0',
            type: 'category',
            gridLines: { color: 'rgba(255,255,255,0.05)', drawBorder: false },
            ticks: {
              fontColor: '#868e96',
              maxTicksLimit: 12,
              autoSkip: true
            }
          }],
          yAxes: [{
            gridLines: { color: 'rgba(255,255,255,0.07)', drawBorder: false },
            ticks: {
              fontColor: '#868e96',
              callback: function (value) { return AH.moneyAxis(value); }
            }
          }]
        }
      },
      plugins: [raidPlugin]
    });

    renderRaidSummary(res);
  }

  function renderRaidSummary(res) {
    var el = document.getElementById('raidSummary');
    var points = res.points || [];
    if (!points.length) { el.textContent = ''; return; }

    // Daily snapshots all fall at the same hour of day, so an in/out-of-window
    // comparison on them is degenerate — say so instead of reporting a fake delta.
    if (res.res !== '1h') {
      el.textContent = 'Raid-window premium needs hourly data: daily snapshots all fall at the same hour of day.';
      return;
    }

    var rw = raidWindow();
    var start = rw.startHour, end = rw.endHour;
    var inSum = 0, inCount = 0, outSum = 0, outCount = 0;
    points.forEach(function (p) {
      if (!p.mkt) return;
      var hour = new Date(p.ts * 1000).getHours();
      var inWindow = end > start ? (hour >= start && hour < end)
                                 : (hour >= start || hour < end);
      if (inWindow) { inSum += p.mkt; inCount++; } else { outSum += p.mkt; outCount++; }
    });

    var windowLabel = String(start).padStart(2, '0') + ':00\u2013' + String(end).padStart(2, '0') + ':00 local';
    if (!inCount || !outCount) {
      el.textContent = 'Raid window ' + windowLabel + ': not enough data on both sides to compare.';
      return;
    }
    var inAvg = inSum / inCount, outAvg = outSum / outCount;
    var diff = outAvg > 0 ? (inAvg / outAvg - 1) * 100 : 0;
    var word = diff >= 0 ? 'above' : 'below';
    el.textContent = 'Raid window ' + windowLabel + ': market value averages ' +
      AH.money(inAvg) + ' vs ' + AH.money(outAvg) + ' outside it (' +
      Math.abs(diff).toFixed(1) + '% ' + word + ').';
  }

  // -----------------------------------------------------------------------
  // Boot
  // -----------------------------------------------------------------------

  AH.page.onReady = function () {
    renderStats();
    renderWatchlist();
    wireWatchlist();
    wireSearch();
    wireChartControls();
    rebuildChartSelect();
  };
})();