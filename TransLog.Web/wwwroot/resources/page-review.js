// Part 6a: the office review page. Listens on /hubs/captures; when this slip changes (a driver correction, a read
// that finished, someone else approving it) the page loads again, unless you have typed something: then a line says
// so with a link. While a form is being sent, messages are ignored (the next page shows the result).
(function () {
    'use strict';
    var box = document.querySelector('[data-review]');
    if (!box || !window.signalR) return;
    var id = Number(box.getAttribute('data-review'));
    var typed = false, leaving = false;

    document.addEventListener('input', function () { typed = true; });
    document.addEventListener('change', function () { typed = true; });
    document.addEventListener('submit', function (e) { if (!e.defaultPrevented) leaving = true; });

    var conn = new signalR.HubConnectionBuilder()
        .withUrl('/hubs/captures')
        .withAutomaticReconnect()
        .configureLogging(signalR.LogLevel.None)
        .build();

    conn.on('capture', function (m) {
        if (!m || Number(m.id) !== id || leaving) return;
        if (m.reading) return; // the read has only started; the next message comes when it is done
        if (!typed) { location.reload(); return; }
        var line = document.getElementById('reviewChanged');
        if (line) line.hidden = false;
    });
    conn.onclose(function () { setTimeout(start, 30000); });

    function start() {
        if (conn.state !== signalR.HubConnectionState.Disconnected) return;
        conn.start().catch(function () { setTimeout(start, 15000); });
    }
    start();
})();
