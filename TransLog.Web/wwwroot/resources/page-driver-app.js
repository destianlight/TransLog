// Part 9h: the driver app. Loaded on the driver pages and the driver login.
// 1. registers the service worker (it caches nothing), 2. shows the Install button when the phone offers it,
// 3. offers "New version, reload" when the site was deployed while the app stayed open.
(function () {
    'use strict';

    // 1. Service worker. The app works without it, so a failure is ignored.
    if ('serviceWorker' in navigator) {
        window.addEventListener('load', function () {
            navigator.serviceWorker.register('/driver-sw.js', { scope: '/driver/' }).catch(function () { });
        });
    }

    // 2. Install button: a box with id "tlInstall" (hidden) and a button "tlInstallBtn" on the driver home page.
    var offer = null;
    var box = document.getElementById('tlInstall');
    var button = document.getElementById('tlInstallBtn');
    var installed = (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches) || window.navigator.standalone === true;

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        offer = e;
        if (box && !installed) box.hidden = false;
    });
    window.addEventListener('appinstalled', function () {
        offer = null;
        if (box) box.hidden = true;
    });
    if (button) {
        button.addEventListener('click', function () {
            if (!offer) return;
            offer.prompt();
            offer.userChoice.then(function () {
                offer = null;
                if (box) box.hidden = true;
            });
        });
    }

    // 3. New version. The page carries the version it was made by (meta tl-version); /app-version says what the site is
    // now. A different answer shows a small bar with Reload (never reloads by itself: a half-done note stays safe).
    var meta = document.querySelector('meta[name="tl-version"]');
    if (!meta || !window.fetch) return;
    var mine = meta.getAttribute('content');
    var shown = false;
    var lastCheck = 0;

    function bar() {
        if (shown) return;
        shown = true;
        var el = document.createElement('div');
        el.className = 'position-fixed bottom-0 start-0 end-0 p-3';
        el.style.zIndex = '1080';
        el.setAttribute('role', 'status');
        var inner = document.createElement('div');
        inner.className = 'alert alert-info d-flex align-items-center justify-content-between gap-3 shadow mb-0';
        var text = document.createElement('span');
        text.textContent = 'New version ready.';
        var reload = document.createElement('button');
        reload.type = 'button';
        reload.className = 'btn btn-tl btn-sm';
        reload.textContent = 'Reload';
        reload.addEventListener('click', function () { window.location.reload(); });
        inner.appendChild(text);
        inner.appendChild(reload);
        el.appendChild(inner);
        document.body.appendChild(el);
    }

    function check() {
        if (shown || document.visibilityState !== 'visible' || Date.now() - lastCheck < 60000) return;
        lastCheck = Date.now();
        fetch('/app-version', { cache: 'no-store', credentials: 'omit' })
            .then(function (r) { return r.ok ? r.text() : null; })
            .then(function (v) { if (v && v.trim() !== mine) bar(); })
            .catch(function () { /* offline: try again later */ });
    }

    document.addEventListener('visibilitychange', check);
    window.addEventListener('online', check);
    window.setInterval(check, 5 * 60 * 1000);
})();
