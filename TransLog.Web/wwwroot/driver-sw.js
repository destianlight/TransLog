// TransLog driver app service worker (Part 9h). It caches NOTHING, so a deploy never leaves an old page behind.
// It is registered by page-driver-app.js for the /driver/ pages. It makes the phone treat the site as an installable app,
// and Part 12 (offline) builds on it. Keep this file at the site root (not in resources) and never fingerprint it.

self.addEventListener('install', function () {
    self.skipWaiting();
});

self.addEventListener('activate', function (event) {
    event.waitUntil(self.clients.claim());
});

// A fetch handler that does nothing: every request goes to the network as usual.
self.addEventListener('fetch', function () { });
