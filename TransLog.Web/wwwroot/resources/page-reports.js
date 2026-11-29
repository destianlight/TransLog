// Parts 8a and 8b: charts of the reports. Needs lib-chart.min.js.
// Part 8a (company Fuel report and the driver's My fuel) reads <script type="application/json" id="fuelChartData">:
//   { by: "vehicle" | "driver", bars: [{ name, kpl, rpk }], detail: { name, points: [{ label, kpl, odd }] } | null }
// Part 8b (Fuel spending and Expenses) reads <script type="application/json" id="spendChartData">:
//   { kind: "fuel" | "expense", categories: [{ name, amount }], months: { labels: ["2026-09", ...], series: [{ name, values: [...] }] } }
(function () {
    'use strict';

    if (typeof Chart === 'undefined') return;

    function read(id) {
        var holder = document.getElementById(id);
        if (!holder) return null;
        try { return JSON.parse(holder.textContent || '{}'); } catch (e) { return null; }
    }

    var css = getComputedStyle(document.documentElement);
    var textColor = (css.getPropertyValue('--bs-body-color') || '').trim() || '#6c757d';
    var gridColor = (css.getPropertyValue('--bs-border-color') || '').trim() || 'rgba(128,128,128,.3)';
    var orange = '#F97316';
    var amber = '#EAB308';

    Chart.defaults.color = textColor;
    Chart.defaults.borderColor = gridColor;
    Chart.defaults.font.family = 'inherit';

    function canvas(id) { return document.getElementById(id); }

    // ---- Part 8a: fuel report ----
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

    function fuelReport(data) {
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
    }

    // ---- Part 8b: spending ----
    var palette = ['#F97316', '#3B82F6', '#22C55E', '#EAB308', '#A855F7', '#14B8A6', '#EF4444', '#94A3B8'];

    // South African money text: "R12 345.60".
    function rand(n) {
        var s = Number(n).toFixed(2);
        var parts = s.split('.');
        parts[0] = parts[0].replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
        return 'R' + parts.join('.');
    }

    function spending(data) {
        var cats = data.categories || [];
        var names = cats.map(function (c) { return c.name; });
        // Each category keeps one colour in both charts.
        function colour(name) {
            var i = names.indexOf(name);
            return palette[(i < 0 ? names.length : i) % palette.length];
        }

        var pie = canvas('chartCategory');
        if (pie && cats.length) {
            new Chart(pie, {
                type: 'doughnut',
                data: {
                    labels: names,
                    datasets: [{ data: cats.map(function (c) { return c.amount; }), backgroundColor: names.map(colour), borderWidth: 0 }]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    plugins: {
                        legend: { position: 'bottom' },
                        tooltip: { callbacks: { label: function (c) { return ' ' + c.label + ': ' + rand(c.parsed); } } }
                    }
                }
            });
        }

        var months = data.months || { labels: [], series: [] };
        var stack = canvas('chartMonths');
        if (stack && months.series && months.series.length) {
            new Chart(stack, {
                type: 'bar',
                data: {
                    labels: months.labels,
                    datasets: months.series.map(function (s) {
                        return { label: s.name, data: s.values, backgroundColor: colour(s.name), borderRadius: 2, stack: 'spend' };
                    })
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    plugins: {
                        legend: { position: 'bottom' },
                        tooltip: { callbacks: { label: function (c) { return ' ' + c.dataset.label + ': ' + rand(c.parsed.y); } } }
                    },
                    scales: {
                        x: { stacked: true },
                        y: { stacked: true, beginAtZero: true, ticks: { callback: function (v) { return rand(v); } } }
                    }
                }
            });
        }
    }

    var fuelData = read('fuelChartData');
    if (fuelData) fuelReport(fuelData);

    var spendData = read('spendChartData');
    if (spendData) spending(spendData);
})();
