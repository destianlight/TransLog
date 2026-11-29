// The note form (Part 9a), for drivers and the office (Pages/Shared/_NoteForm.cshtml). Nothing is required: the
// category's plan only guides ("Photo 1 of 3: …") and every step can be skipped. Photos are shrunk like slips (longest
// side 1600 px, JPEG 0.8, plus a 320 px preview). The note being written is kept as a draft on the device, so it
// survives the phone closing the browser while its camera is open. Drivers: the note goes into the phone's waiting
// list (page-note-queue.js) and My notes opens. Office: it is sent at once and the note opens.
(function () {
    'use strict';

    var MAX_EDGE = 1600, QUALITY = 0.8, THUMB_EDGE = 320, THUMB_QUALITY = 0.7;

    function $(id) { return document.getElementById(id); }
    var form = $('noteForm');
    if (!form) return;
    var mode = form.getAttribute('data-mode'), driver = mode === 'driver';
    var sendUrl = form.getAttribute('data-send-url'), doneUrl = form.getAttribute('data-done-url');
    var sprite = form.getAttribute('data-sprite'), maxPhotos = parseInt(form.getAttribute('data-max-photos'), 10) || 10;
    var category = $('noteCategory'), stepsBox = $('noteSteps'), extras = $('noteExtras'), text = $('noteText');
    var vehicle = $('noteVehicle'), driverBox = $('noteDriver'), capture = $('noteCapture'), where = $('noteWhere');
    var camera = $('noteCamera'), gallery = $('noteGallery'), sendBtn = $('noteSend'), error = $('noteError');
    var count = $('noteCount'), draftBox = $('noteDraft');
    var plans = [];
    try { plans = JSON.parse($('notePlans').textContent || '[]'); } catch (e) { plans = []; }

    // photos: [{ id, stepId (or null), photo (Blob), thumb (Blob), url }]
    var state = { key: TLNotes.newKey(), createdAt: Date.now(), photos: [] };
    var target = null, loc = null, sending = false, nextId = 1;

    function icon(name) { return '<svg class="bi" aria-hidden="true"><use href="' + sprite + '#' + name + '"></use></svg>'; }
    function esc(s) { var d = document.createElement('div'); d.textContent = s == null ? '' : String(s); return d.innerHTML; }
    function plan() {
        var id = parseInt(category.value, 10);
        for (var i = 0; i < plans.length; i++) if (plans[i].id === id) return plans[i];
        return null;
    }
    function photoFor(stepId) {
        for (var i = 0; i < state.photos.length; i++) if (state.photos[i].stepId === stepId) return state.photos[i];
        return null;
    }
    function urlOf(p) { if (!p.url) p.url = URL.createObjectURL(p.thumb || p.photo); return p.url; }

    // ---------- Drawing ----------
    function render() {
        var p = plan(), html = '';
        // Photos taken for steps of another category become extra photos.
        var stepIds = p ? p.steps.map(function (s) { return s.id; }) : [];
        state.photos.forEach(function (ph) { if (ph.stepId && stepIds.indexOf(ph.stepId) < 0) ph.stepId = null; });

        if (p && p.steps.length) {
            html += '<div class="small text-body-secondary">Photos for this category. Take them in order, or skip any.</div>';
            p.steps.forEach(function (s, i) {
                var ph = photoFor(s.id);
                html += '<div class="border rounded-3 p-2 d-flex gap-2 align-items-start" data-step="' + s.id + '">' +
                    (ph ? '<img src="' + urlOf(ph) + '" alt="" class="tl-note-thumb rounded" />' : '<div class="tl-note-thumb tl-note-empty rounded">' + icon('camera') + '</div>') +
                    '<div class="flex-grow-1 min-w-0"><div class="fw-semibold">' + esc('Photo ' + (i + 1) + ' of ' + p.steps.length + ': ' + s.name) + '</div>' +
                    (s.instruction ? '<div class="small text-body-secondary">' + esc(s.instruction) + '</div>' : '') +
                    '<div class="d-flex flex-wrap gap-2 mt-2">' +
                    '<button type="button" class="btn btn-sm btn-outline-secondary" data-take="' + s.id + '">' + icon('camera') + (ph ? ' Take again' : ' Take photo') + '</button>' +
                    '<button type="button" class="btn btn-sm btn-outline-secondary" data-pick="' + s.id + '">' + icon('images') + ' Gallery</button>' +
                    (ph ? '<button type="button" class="btn btn-sm btn-outline-danger" data-drop="' + ph.id + '" aria-label="Remove photo">' + icon('trash') + '</button>' : '') +
                    '</div></div></div>';
            });
        }
        stepsBox.innerHTML = html;

        var ex = '';
        state.photos.forEach(function (ph) {
            if (ph.stepId) return;
            ex += '<div class="position-relative"><img src="' + urlOf(ph) + '" alt="" class="tl-note-thumb rounded" />' +
                '<button type="button" class="btn btn-sm btn-danger position-absolute top-0 end-0 p-0 px-1" data-drop="' + ph.id + '" aria-label="Remove photo">' + icon('x-lg') + '</button></div>';
        });
        extras.innerHTML = ex;
        var n = state.photos.length;
        count.textContent = n === 0 ? '' : (n === 1 ? '1 photo' : n + ' photos') + (n >= maxPhotos ? ' (the most for one note)' : '');
        form.querySelectorAll('[data-take="extra"],[data-pick="extra"]').forEach(function (b) { b.disabled = n >= maxPhotos; });
    }

    // ---------- Photos ----------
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
    function addFile(file, stepId) {
        if (!file || !/^image\//.test(file.type)) return Promise.resolve();
        return decode(file).then(function (bmp) {
            return Promise.all([toBlob(scaled(bmp, MAX_EDGE), QUALITY), toBlob(scaled(bmp, THUMB_EDGE), THUMB_QUALITY)]).then(function (b) {
                if (bmp.close) bmp.close();
                if (!b[0]) return;
                if (stepId) {
                    var old = photoFor(stepId);
                    if (old) state.photos = state.photos.filter(function (x) { return x !== old; });
                } else if (state.photos.length >= maxPhotos) {
                    return;
                }
                state.photos.push({ id: nextId++, stepId: stepId || null, photo: b[0], thumb: b[1] });
            });
        }, function () {
            showError('This photo cannot be opened. Take it again or choose another one.');
        });
    }

    function pickInto(input, stepId) {
        target = stepId;
        input.value = '';
        input.click();
    }
    function onPicked(input) {
        var list = Array.prototype.slice.call(input.files || []);
        var stepId = target, chain = Promise.resolve();
        list.forEach(function (f, i) {
            // In a step only the first photo goes into the step; more go to the extras.
            chain = chain.then(function () { return addFile(f, i === 0 ? stepId : null); });
        });
        chain.then(function () { render(); save(); });
    }
    camera.addEventListener('change', function () { onPicked(camera); });
    gallery.addEventListener('change', function () { onPicked(gallery); });

    form.addEventListener('click', function (e) {
        var b = e.target.closest('button');
        if (!b || sending) return;
        if (b.hasAttribute('data-take')) { var t = b.getAttribute('data-take'); pickInto(camera, t === 'extra' ? null : parseInt(t, 10)); }
        else if (b.hasAttribute('data-pick')) { var g = b.getAttribute('data-pick'); pickInto(gallery, g === 'extra' ? null : parseInt(g, 10)); }
        else if (b.hasAttribute('data-drop')) {
            var id = parseInt(b.getAttribute('data-drop'), 10);
            state.photos = state.photos.filter(function (p) { if (p.id === id && p.url) URL.revokeObjectURL(p.url); return p.id !== id; });
            render(); save();
        }
    });
    category.addEventListener('change', function () { render(); save(); });
    text.addEventListener('input', function () { save(); });
    if (vehicle) vehicle.addEventListener('change', save);
    if (driverBox) driverBox.addEventListener('change', save);

    // ---------- Draft ----------
    var saveTimer = null;
    function snapshot() {
        return {
            key: state.key,
            createdAt: state.createdAt,
            categoryId: category.value ? parseInt(category.value, 10) : null,
            text: text.value,
            vehicleId: vehicle && vehicle.value ? parseInt(vehicle.value, 10) : null,
            driverId: driverBox && driverBox.value ? parseInt(driverBox.value, 10) : null,
            captureId: capture ? parseInt(capture.value, 10) : null,
            photos: state.photos.map(function (p) { return { stepId: p.stepId, photo: p.photo, thumb: p.thumb }; })
        };
    }
    function save() {
        clearTimeout(saveTimer);
        saveTimer = setTimeout(function () { TLNotes.saveDraft(mode, snapshot()); }, 300);
    }
    function restore(d) {
        state.key = d.key || state.key;
        state.createdAt = d.createdAt || state.createdAt;
        if (d.categoryId != null) category.value = String(d.categoryId);
        text.value = d.text || '';
        if (vehicle && d.vehicleId != null) vehicle.value = String(d.vehicleId);
        if (driverBox && d.driverId != null) driverBox.value = String(d.driverId);
        state.photos = (d.photos || []).map(function (p) { return { id: nextId++, stepId: p.stepId, photo: p.photo, thumb: p.thumb }; });
        draftBox.hidden = false;
    }
    $('noteFresh').addEventListener('click', function () {
        TLNotes.clearDraft(mode).then(function () { location.reload(); });
    });

    // ---------- Location (drivers) ----------
    if (driver && where) {
        if (navigator.geolocation) {
            try {
                navigator.geolocation.watchPosition(function (pos) {
                    loc = { lat: pos.coords.latitude, lng: pos.coords.longitude, acc: pos.coords.accuracy, at: pos.timestamp || Date.now() };
                    where.textContent = 'Your location is added (±' + Math.round(loc.acc) + ' m).';
                }, function () {
                    where.textContent = 'No location: the note is sent without it.';
                }, { enableHighAccuracy: true, maximumAge: 60000, timeout: 30000 });
            } catch (e) { where.textContent = 'No location: the note is sent without it.'; }
        } else {
            where.textContent = 'No location: the note is sent without it.';
        }
    }

    // ---------- Send ----------
    function showError(message) { error.textContent = message; error.hidden = !message; }

    sendBtn.addEventListener('click', function () {
        if (sending) return;
        var item = snapshot();
        if (!item.text.trim() && item.photos.length === 0) { showError('Write something or add a photo.'); return; }
        showError('');
        item.text = item.text.trim();
        // Photos for steps first, in the plan's order; the server keeps that order too.
        if (loc && driver) { item.lat = loc.lat; item.lng = loc.lng; item.acc = loc.acc; item.locAt = loc.at; }
        sending = true;
        sendBtn.disabled = true;

        if (driver) {
            TLNotes.add(item)
                .then(function () { return TLNotes.clearDraft(mode); })
                .then(function () { return TLNotes.sendAll(); })
                .then(function () { location.href = doneUrl; }, function () { location.href = doneUrl; });
            return;
        }
        sendBtn.textContent = 'Sending…';
        TLNotes.post(sendUrl, item, function (p) { sendBtn.textContent = 'Sending… ' + p + '%'; })
            .then(function (answer) {
                return TLNotes.clearDraft(mode).then(function () { location.href = doneUrl + answer.id; });
            }, function (e) {
                sending = false;
                sendBtn.disabled = false;
                sendBtn.textContent = 'Send note';
                showError(e.message);
            });
    });

    // ---------- Start ----------
    TLNotes.loadDraft(mode).then(function (d) {
        if (d && ((d.text && d.text.trim()) || (d.photos && d.photos.length) || d.categoryId)) restore(d);
        render();
    }, function () { render(); });
})();
