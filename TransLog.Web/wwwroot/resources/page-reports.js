// Part 8a: charts of the fuel reports (company Fuel report and the driver's My fuel). Needs lib-chart.min.js.
// The data comes from <script type="application/json" id="fuelChartData">:
//   { by: "vehicle" | "driver", bars: [{ name, kpl, rpk }], detail: { name, points: [{ label, kpl, odd }] } | null }
(function () {
    'use strict';

    var holder = document.getElementById('fuelChartData');
    if (!holder || typeof Chart === 'undefined') return;

    var data;
    try { data = JSON.parse(holder.textContent || '{}'); } catch (e) { return; }

    var css = getComputedStyle(document.documentElement);
    var textColor = (css.getPropertyValue('--bs-body-color') || '').trim() || '#6c757d';
    var gridColor = (css.getPropertyValue('--bs-border-color') || '').trim() || 'rgba(128,128,128,.3)';
    var orange = '#F97316';
    var amber = '#EAB308';

    Chart.defaults.color = textColor;
    Chart.defaults.borderColor = gridColor;
    Chart.defaults.font.family = 'inherit';

    function canvas(id) { return document.getElementById(id); }

    function bars(id, label, values, names, decimals) {
        var el = canvas(id);
        if (!el) return;
        new Chart(el, {
            type: 'bar',
            data: { labels: names, datasets: [{ label: label, data: values, backgroundColor: orange, borderRadius: 4 }] },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                plugins: {
                    legend: { display: false },
                    tooltip: { callbacks: { label: function (c) { return ' ' + Number(c.parsed.y).toFixed(decimals); } } }
                },
                scales: { y: { beginAtZero: true } }
            }
        });
    }

    var list = data.bars || [];
    var names = list.map(function (b) { return b.name; });
    bars('chartKpl', 'Km per litre', list.map(function (b) { return b.kpl; }), names, 2);
    bars('chartRpk', 'Rand per km', list.map(function (b) { return b.rpk; }), names, 2);

    var detail = data.detail;
    var line = canvas('chartDetail');
    if (line && detail && detail.points && detail.points.length) {
        var pts = detail.points;
        new Chart(line, {
            type: 'line',
            data: {
                labels: pts.map(function (p) { return p.label; }),
                datasets: [{
                    label: 'Km per litre',
                    data: pts.map(function (p) { return p.kpl; }),
                    borderColor: orange,
                    backgroundColor: orange,
                    tension: 0.2,
                    pointRadius: pts.map(function (p) { return p.odd ? 6 : 3; }),
                    pointBackgroundColor: pts.map(function (p) { return p.odd ? amber : orange; })
                }]
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                plugins: {
                    legend: { display: false },
                    tooltip: { callbacks: { label: function (c) { return ' ' + Number(c.parsed.y).toFixed(2) + ' km per litre' + (pts[c.dataIndex].odd ? ' (odd)' : ''); } } }
                },
                scales: { y: { beginAtZero: false } }
            }
        });
    }
})();
