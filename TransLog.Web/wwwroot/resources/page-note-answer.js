// Part 9b2: on the driver's own note page. "This looks like <step>. Is it?" Yes / No is sent without a page load
// (X-Requested-With: fetch, JSON answer); any other answer falls back to a normal post. "Take it again?" opens the
// camera or the gallery, shrinks the photo like note photos (longest side 1600 px, JPEG 0.8, plus a 320 px preview)
// and sends it straight to this note (no waiting list on the phone). Without signal it says so and keeps the photo
// for "Try again". After a retake the page loads again and shows "The AI is checking the photos".
(function () {
    'use strict';

    var MAX_EDGE = 1600, QUALITY = 0.8, THUMB_EDGE = 320, THUMB_QUALITY = 0.7;
    var tokenInput = document.querySelector('input[name=__RequestVerificationToken]');
    var token = tokenInput ? tokenInput.value : '';

    // ---------- Yes / No ----------
    document.addEventListener('click', function (e) {
        var b = e.target.closest('[data-note-answer] button[data-answer]');
        if (!b || !window.fetch) return;
        e.preventDefault();
        var form = b.closest('form'), photoId = form.getAttribute('data-note-answer'), yes = b.getAttribute('data-answer');
        var buttons = form.querySelectorAll('button');
        buttons.forEach(function (x) { x.disabled = true; });
        var data = new FormData(form);
        data.set('yes', yes);
        fetch(form.action, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } })
            .then(function (r) { return r.ok ? r.json() : null; })
            .then(function (a) {
                if (!a) throw new Error('not ok');
                answered(photoId, yes === 'true', a);
            })
            .catch(function () {
                buttons.forEach(function (x) { x.disabled = false; });
                var hidden = document.createElement('input');
                hidden.type = 'hidden'; hidden.name = 'yes'; hidden.value = yes;
                form.appendChild(hidden);
                form.submit();
            });
    });

    function note(box, attr, text) {
        var d = document.createElement('div');
        d.className = 'small text-body-secondary mt-1';
        d.setAttribute(attr, '');
        d.textContent = text;
        box.appendChild(d);
    }

    function answered(photoId, yes, a) {
        var box = document.querySelector('[data-photo-box="' + photoId + '"]');
        if (!box) return;
        var ask = box.querySelector('[data-note-ask]'), retake = box.querySelector('[data-note-retake]');
        if (!a.ok) {
            if (ask) ask.textContent = a.error || 'This photo has no question any more.';
            return;
        }
        if (ask) ask.remove();
        if (yes) {
            var label = box.querySelector('[data-photo-label]');
            if (label && a.step) label.textContent = a.step;
            note(box, 'data-driver-yes', 'You chose this photo for this step.');
            if (retake) { if (a.retake) { box.appendChild(retake); retake.hidden = false; } else retake.remove(); }
        } else {
            var check = box.querySelector('[data-note-check]');
            if (check) check.remove();
            if (retake) retake.remove();
            note(box, 'data-driver-no', 'Kept as an extra photo.');
        }
    }

    // ---------- Take it again ----------
    var holder = document.getElementById('noteRetake');
    if (!holder) return;
    var url = holder.getAttribute('data-url');
    var camera = document.getElementById('retakeCamera'), gallery = document.getElementById('retakeGallery');
    var current = null, busy = false;
    var kept = {}; // photoId -> { photo, thumb } waiting for Try again

    document.addEventListener('click', function (e) {
        var b = e.target.closest('[data-note-retake] button');
        if (!b || busy) return;
        var box = b.closest('[data-note-retake]');
        current = box.getAttribute('data-note-retake');
        if (b.hasAttribute('data-retake-again')) { if (kept[current]) send(current, kept[current]); return; }
        var input = b.hasAttribute('data-retake-take') ? camera : gallery;
        input.value = '';
        input.click();
    });

    function toBlob(c, q) { return new Promise(function (r) { c.toBlob(r, 'image/jpeg', q); }); }
    function scaled(bmp, edge) {
        var scale = Math.min(1, edge / Math.max(bmp.width, bmp.height));
        var c = document.createElement('canvas');
        c.width = Math.round(bmp.width * scale);
        c.height = Math.round(bmp.height * scale);
        var g = c.getContext('2d');
        g.imageSmoothingQuality = 'high';
        g.drawImage(bmp, 0, 0, c.width, c.height);
        return c;
    }
    function decode(file) {
        return createImageBitmap(file, { imageOrientation: 'from-image' }).catch(function () { return createImageBitmap(file); });
    }

    function status(photoId, text, again) {
        var box = document.querySelector('[data-note-retake="' + photoId + '"]');
        if (!box) return;
        var s = box.querySelector('[data-retake-status]'), t = box.querySelector('[data-retake-again]');
        s.textContent = text || '';
        s.hidden = !text;
        t.hidden = !again;
        box.querySelectorAll('button').forEach(function (x) { x.disabled = busy; });
    }

    function picked(input) {
        var file = input.files && input.files[0], photoId = current;
        if (!file || !photoId || !/^image\//.test(file.type)) return;
        busy = true;
        status(photoId, 'Getting the photo ready…', false);
        decode(file).then(function (bmp) {
            return Promise.all([toBlob(scaled(bmp, MAX_EDGE), QUALITY), toBlob(scaled(bmp, THUMB_EDGE), THUMB_QUALITY)]).then(function (b) {
                if (bmp.close) bmp.close();
                if (!b[0]) throw new Error('no blob');
                kept[photoId] = { photo: b[0], thumb: b[1] };
                send(photoId, kept[photoId]);
            });
        }).catch(function () {
            busy = false;
            status(photoId, 'This photo cannot be opened. Take it again or choose another one.', false);
        });
    }
    camera.addEventListener('change', function () { picked(camera); });
    gallery.addEventListener('change', function () { picked(gallery); });

    function send(photoId, p) {
        busy = true;
        status(photoId, 'Sending…', false);
        var fd = new FormData();
        fd.append('__RequestVerificationToken', token);
        fd.append('photoId', photoId);
        fd.append('photo', p.photo, 'photo.jpg');
        if (p.thumb) fd.append('thumb', p.thumb, 'thumb.jpg');
        fetch(url, { method: 'POST', body: fd, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch', 'RequestVerificationToken': token } })
            .then(function (r) {
                return r.json().catch(function () { return {}; }).then(function (a) { return { ok: r.ok, a: a }; });
            })
            .then(function (x) {
                if (x.ok && x.a.ok) {
                    delete kept[photoId];
                    status(photoId, 'Sent. The AI checks it now.', false);
                    location.reload();
                    return;
                }
                busy = false;
                delete kept[photoId];
                status(photoId, (x.a && x.a.error) || 'The photo could not be sent.', false);
            }, function () {
                busy = false;
                status(photoId, 'No signal. Try again.', true);
            });
    }
})();
