// Part 6a: the office review page. Listens on /hubs/captures; when this slip changes (a driver correction, a read
// that finished, someone else approving it) the page loads again, unless you have typed something: then a line says
// so with a link. While a form is being sent, messages are ignored (the next page shows the result).
// Part 6b: turn the photo (↺ ↻ show it turned; "Save turned photo" draws the full photo turned on a canvas, posts it
// with a small preview to ?handler=Turn and loads the page again). 6b fix 1: the "Read it again?" modal shows on load.
(function () {
    'use strict';
    var ask = document.getElementById('askReadAgain');
    if (ask && window.bootstrap) bootstrap.Modal.getOrCreateInstance(ask).show();
    var box = document.querySelector('[data-review]');
    if (!box || !window.signalR) return;
    var id = Number(box.getAttribute('data-review'));
    var typed = false, leaving = false;

    document.addEventListener('input', function () { typed = true; });
    document.addEventListener('change', function () { typed = true; });
    document.addEventListener('submit', function (e) { if (!e.defaultPrevented) leaving = true; });

    // ---- Part 6b: turn ----
    var turnForm = document.querySelector('[data-turn-form]');
    var photo = document.querySelector('.tl-review-photo');
    var turn = 0;

    function turned(src, deg, maxSide, quality) {
        return new Promise(function (resolve, reject) {
            var im = new Image();
            im.onload = function () {
                var scale = Math.min(1, maxSide / Math.max(im.naturalWidth, im.naturalHeight));
                var w = Math.round(im.naturalWidth * scale), h = Math.round(im.naturalHeight * scale);
                var side = deg % 180 !== 0;
                var c = document.createElement('canvas');
                c.width = side ? h : w;
                c.height = side ? w : h;
                var g = c.getContext('2d');
                g.translate(c.width / 2, c.height / 2);
                g.rotate(deg * Math.PI / 180);
                g.drawImage(im, -w / 2, -h / 2, w, h);
                c.toBlob(function (b) { if (b) resolve(b); else reject(new Error('no picture')); }, 'image/jpeg', quality);
            };
            im.onerror = function () { reject(new Error('The photo could not be opened.')); };
            im.src = src;
        });
    }

    if (turnForm && photo) {
        var send = turnForm.querySelector('[data-turn-send]');
        var error = turnForm.querySelector('[data-turn-error]');
        var src = turnForm.getAttribute('data-photo');
        var preview = null;
        // 6b fix 1: the turned picture is drawn on a canvas and shown as a new picture, so the page lays it out
        // properly (a CSS turn overlapped the header and the buttons).
        function show() {
            if (preview) { URL.revokeObjectURL(preview); preview = null; }
            if (!turn) { photo.src = src; return; }
            turned(src, turn, 1200, 0.8).then(function (b) {
                preview = URL.createObjectURL(b);
                photo.src = preview;
            }).catch(function () { /* keep the photo as it is */ });
        }
        turnForm.querySelectorAll('[data-turn]').forEach(function (b) {
            b.addEventListener('click', function () {
                turn = (turn + Number(b.getAttribute('data-turn'))) % 360;
                turnForm.querySelector('[name=turn]').value = String(turn);
                send.hidden = turn === 0;
                error.hidden = true;
                show();
            });
        });
        // On the document, after site.js. Saves the turned photo only; the page then asks to read it again when
        // the AI's read looks weak (6b fix 1).
        document.addEventListener('submit', function (e) {
            if (e.target !== turnForm || e.defaultPrevented) return;
            e.preventDefault();
            if (!turn) return;
            leaving = true;
            send.disabled = true;
            send.textContent = 'Saving…';
            Promise.all([turned(src, turn, 6000, 0.9), turned(src, turn, 320, 0.7)])
                .then(function (blobs) {
                    var data = new FormData(turnForm);
                    data.append('photo', blobs[0], 'photo.jpg');
                    data.append('thumb', blobs[1], 'thumb.jpg');
                    return fetch(turnForm.action, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } });
                })
                .then(function (r) { return r.json().catch(function () { return { ok: false, error: 'The photo was not saved (' + r.status + ').' }; }); })
                .then(function (answer) {
                    if (!answer.ok) throw new Error(answer.error || 'The photo was not saved.');
                    location.reload();
                })
                .catch(function (err) {
                    leaving = false;
                    send.disabled = false;
                    send.textContent = 'Save turned photo';
                    error.textContent = err.message;
                    error.hidden = false;
                });
        });
    }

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
