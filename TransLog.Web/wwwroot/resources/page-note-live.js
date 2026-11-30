// Part 9b: a note page whose photos are still being checked by the AI loads again by itself when a check finishes
// (live message "notecheck" {id} from /hubs/captures). Only on pages with data-note-live (photos still waiting).
// Part 9b2: the office page of a driver's note also follows it (data-note-follow): a Yes / No or a retake by the driver
// sends the same message. Part 9c: waits while a voice note plays; Part 9d: and while a video plays.
(function () {
    'use strict';
    var box = document.querySelector('[data-note-live],[data-note-follow]');
    if (!box || !window.signalR) return;
    var id = parseInt(box.getAttribute('data-note-live') || box.getAttribute('data-note-follow'), 10), timer = null;
    var c = new signalR.HubConnectionBuilder().withUrl('/hubs/captures').withAutomaticReconnect().build();
    c.on('notecheck', function (m) {
        if (!m || m.id !== id) return;
        clearTimeout(timer);
        // Several photos often finish within a second or two: load once.
        timer = setTimeout(reload, 1500);
    });
    // Part 9c/9d: never cut off a voice note or a video being played; load when it stops.
    var pending = false;
    function playing() {
        return Array.prototype.some.call(document.querySelectorAll('audio,video'), function (a) { return !a.paused && !a.ended; });
    }
    function reload() { if (playing()) pending = true; else location.reload(); }
    ['pause', 'ended'].forEach(function (name) {
        document.addEventListener(name, function () { if (pending && !playing()) location.reload(); }, true);
    });
    c.start().catch(function () { });
})();
