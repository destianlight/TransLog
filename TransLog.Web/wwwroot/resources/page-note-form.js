// The note form (Part 9a), for drivers and the office (Pages/Shared/_NoteForm.cshtml). Photos are shrunk like slips
// (longest side 1600 px, JPEG 0.8, plus a 320 px preview). The note being written is kept as a draft on the device, so
// it survives the phone closing the browser while its camera is open. Drivers: the note goes into the phone's waiting
// list (page-note-queue.js) and My notes opens. Office: it is sent at once and the note opens.
// Part 9c: voice notes (up to 3, 2 minutes each): tap Record, tap Stop (it stops by itself at 2:00), listen, remove.
// Recorded with the browser's MediaRecorder (Opus in WebM on Android, AAC in MP4 on an iPhone) at 32 kbit/s, so 2
// minutes is about 0.5 MB. A phone that cannot record just says so; the note is sent without a voice note.
// Part 9d: one video (Part 9f: up to 5 minutes, with sound), about 360p at about 0.4 Mbit/s (5 minutes is about 17 MB); a still
// picture is taken from the camera for lists and the player. A video bigger than the server takes is not kept.
// Only one recording at a time: voice or video.
// Part 9e: the category's steps are a workflow. Each step asks for one thing: a photo, a voice note, a video, the
// location (the phone's position when the driver taps Add my location), a short text or Yes / No. Required steps are
// marked; a driver who sends without one is asked "Send anyway?" and the note is sent (the office sees it flagged).
// The office sees the same steps as a guide and is never asked. Extras (photos, voice notes, the video) can still be
// added; voice notes and the video in steps count towards the same limits (3 voice notes, 1 video).
(function () {
    'use strict';

    var MAX_EDGE = 1600, QUALITY = 0.8, THUMB_EDGE = 320, THUMB_QUALITY = 0.7;
    var KIND = { photo: 0, voice: 1, video: 2, location: 3, text: 4, yesno: 5 };

    function $(id) { return document.getElementById(id); }
    var form = $('noteForm');
    if (!form) return;
    var mode = form.getAttribute('data-mode'), driver = mode === 'driver';
    var sendUrl = form.getAttribute('data-send-url'), doneUrl = form.getAttribute('data-done-url');
    var sprite = form.getAttribute('data-sprite'), maxPhotos = parseInt(form.getAttribute('data-max-photos'), 10) || 10;
    var category = $('noteCategory'), stepsBox = $('noteSteps'), stepsLeft = $('noteStepsLeft'), extras = $('noteExtras'), text = $('noteText');
    var vehicle = $('noteVehicle'), driverBox = $('noteDriver'), capture = $('noteCapture'), where = $('noteWhere');
    var camera = $('noteCamera'), gallery = $('noteGallery'), sendBtn = $('noteSend'), error = $('noteError');
    var count = $('noteCount'), draftBox = $('noteDraft');
    var maxVoices = parseInt(form.getAttribute('data-max-voices'), 10) || 3, maxSecs = parseInt(form.getAttribute('data-max-seconds'), 10) || 120;
    var recBtn = $('noteRecord'), recTime = $('noteRecTime'), voicesBox = $('noteVoices'), voiceHint = $('noteVoiceHint');
    var hintText = voiceHint ? voiceHint.textContent : '';
    var maxVideos = parseInt(form.getAttribute('data-max-videos'), 10) || 1, maxFilmSecs = parseInt(form.getAttribute('data-max-video-seconds'), 10) || 30;
    var maxFilmBytes = parseInt(form.getAttribute('data-max-video-bytes'), 10) || 8388608;
    var filmBtn = $('noteFilm'), filmCancel = $('noteFilmCancel'), filmTime = $('noteFilmTime'), videosBox = $('noteVideos');
    var camBox = $('noteCam'), camView = $('noteCamView'), camGo = $('noteCamGo'), camTitle = $('noteCamTitle'), videoHint = $('noteVideoHint');
    var videoHintText = videoHint ? videoHint.textContent : '';
    var plans = [];
    try { plans = JSON.parse($('notePlans').textContent || '[]'); } catch (e) { plans = []; }

    // photos: [{ id, stepId (or null), photo (Blob), thumb (Blob), url }]
    // voices: [{ id, stepId (or null), audio (Blob), type, secs, url }]
    // videos: [{ id, stepId (or null), video (Blob), type, secs, thumb (Blob or null), url, thumbUrl }]
    // answers: { stepId: { text } | { yes } | { lat, lng, acc, at } } (Part 9e: location, text and Yes/No steps)
    var state = { key: TLNotes.newKey(), createdAt: Date.now(), photos: [], voices: [], videos: [], answers: {} };
    var target = null, loc = null, sending = false, nextId = 1, rec = null, cam = null;
    var stepMessages = {}, locating = {};

    function icon(name) { return '<svg class="bi" aria-hidden="true"><use href="' + sprite + '#' + name + '"></use></svg>'; }
    // Safe in text and in attribute values (quotes too).
    function esc(s) { var d = document.createElement('div'); d.textContent = s == null ? '' : String(s); return d.innerHTML.replace(/"/g, '&quot;'); }
    function clock(secs) { var m = Math.floor(secs / 60), r = secs % 60; return m + ':' + (r < 10 ? '0' : '') + r; }
    function plan() {
        var id = parseInt(category.value, 10);
        for (var i = 0; i < plans.length; i++) if (plans[i].id === id) return plans[i];
        return null;
    }
    function steps() { var p = plan(); return p ? p.steps : []; }
    function stepById(id) {
        var list = steps();
        for (var i = 0; i < list.length; i++) if (list[i].id === id) return list[i];
        return null;
    }
    function find(list, stepId) {
        for (var i = 0; i < list.length; i++) if (list[i].stepId === stepId) return list[i];
        return null;
    }
    function photoFor(stepId) { return find(state.photos, stepId); }
    function urlOf(p) { if (!p.url) p.url = URL.createObjectURL(p.thumb || p.photo); return p.url; }

    // ---------- Steps (Part 9e) ----------
    function answered(a, kind) {
        if (!a) return false;
        if (kind === KIND.text) return !!(a.text && a.text.trim());
        if (kind === KIND.yesno) return a.yes === true || a.yes === false;
        if (kind === KIND.location) return a.lat != null && a.lng != null;
        return false;
    }
    function done(s) {
        if (s.kind === KIND.voice) return !!find(state.voices, s.id);
        if (s.kind === KIND.video) return !!find(state.videos, s.id);
        if (s.kind === KIND.photo) return !!photoFor(s.id);
        return answered(state.answers[s.id], s.kind);
    }
    function missing() { return steps().filter(function (s) { return s.required && !done(s); }); }

    // What was taken in steps of another category becomes an extra (answers are dropped).
    function tidy() {
        var ids = steps().map(function (s) { return s.id; });
        [state.photos, state.voices, state.videos].forEach(function (list) {
            list.forEach(function (x) { if (x.stepId && ids.indexOf(x.stepId) < 0) x.stepId = null; });
        });
        Object.keys(state.answers).forEach(function (k) { if (ids.indexOf(parseInt(k, 10)) < 0) delete state.answers[k]; });
    }

    function stepBody(s) {
        var html = '', a = state.answers[s.id] || {};
        if (s.kind === KIND.photo) {
            var ph = photoFor(s.id);
            html += '<div class="d-flex gap-2 align-items-start">' +
                (ph ? '<img src="' + urlOf(ph) + '" alt="" class="tl-note-thumb rounded" />' : '<div class="tl-note-thumb tl-note-empty rounded">' + icon('camera') + '</div>') +
                '<div class="d-flex flex-wrap gap-2">' +
                '<button type="button" class="btn btn-sm btn-outline-secondary" data-take="' + s.id + '">' + icon('camera') + (ph ? ' Take again' : ' Take photo') + '</button>' +
                '<button type="button" class="btn btn-sm btn-outline-secondary" data-pick="' + s.id + '">' + icon('images') + ' Gallery</button>' +
                (ph ? '<button type="button" class="btn btn-sm btn-outline-danger" data-drop="' + ph.id + '" aria-label="Remove photo">' + icon('trash') + '</button>' : '') +
                '</div></div>';
        } else if (s.kind === KIND.voice) {
            var v = find(state.voices, s.id);
            if (v) {
                html += '<div class="d-flex align-items-center gap-2"><audio controls preload="metadata" class="flex-grow-1" src="' + voiceUrl(v) + '"></audio>' +
                    '<span class="small">' + esc(clock(v.secs)) + '</span>' +
                    '<button type="button" class="btn btn-sm btn-outline-danger" data-drop-voice="' + v.id + '" aria-label="Remove voice note">' + icon('trash') + '</button></div>';
            } else if (rec && rec.stepId === s.id) {
                html += '<button type="button" class="btn btn-sm btn-danger" data-step-rec="' + s.id + '">' + icon('stop-fill') + ' Stop</button>';
            } else {
                var full = state.voices.length >= maxVoices;
                html += '<button type="button" class="btn btn-sm btn-outline-secondary" data-step-rec="' + s.id + '"' + (full || cam || rec || sending ? ' disabled' : '') + '>' +
                    icon('mic-fill') + ' Record</button>' +
                    (full ? '<div class="small text-body-secondary mt-1">Remove an extra voice note first (' + maxVoices + ' at most).</div>' : '');
            }
        } else if (s.kind === KIND.video) {
            var f = find(state.videos, s.id);
            if (f) {
                var still = stillUrl(f);
                html += '<video controls playsinline preload="metadata" class="w-100 rounded bg-black tl-note-video" src="' + videoUrl(f) + '"' + (still ? ' poster="' + still + '"' : '') + '></video>' +
                    '<div class="d-flex align-items-center gap-2 mt-1"><span class="small me-auto">' + esc(clock(f.secs) + ' · ' + megabytes(f.video.size) + ' MB') + '</span>' +
                    '<button type="button" class="btn btn-sm btn-outline-danger" data-drop-video="' + f.id + '" aria-label="Remove video">' + icon('trash') + '</button></div>';
            } else {
                var fullV = state.videos.length >= maxVideos;
                html += '<button type="button" class="btn btn-sm btn-outline-secondary" data-step-film="' + s.id + '"' + (fullV || cam || rec || sending ? ' disabled' : '') + '>' +
                    icon('camera-video-fill') + ' Record a video</button>' +
                    (fullV ? '<div class="small text-body-secondary mt-1">Remove the extra video first (' + maxVideos + ' per note).</div>' : '');
            }
        } else if (s.kind === KIND.location) {
            if (answered(a, KIND.location)) {
                html += '<div class="d-flex flex-wrap align-items-center gap-2"><span class="small text-success">' + icon('geo-alt-fill') + ' ' +
                    esc('Location added (±' + Math.round(a.acc || 0) + ' m)') + '</span>' +
                    '<button type="button" class="btn btn-sm btn-outline-secondary" data-step-loc="' + s.id + '">' + icon('arrow-repeat') + ' Again</button>' +
                    '<button type="button" class="btn btn-sm btn-outline-danger" data-drop-answer="' + s.id + '" aria-label="Remove location">' + icon('trash') + '</button></div>';
            } else {
                html += '<button type="button" class="btn btn-sm btn-outline-secondary" data-step-loc="' + s.id + '"' + (locating[s.id] ? ' disabled' : '') + '>' +
                    icon('geo-alt-fill') + (locating[s.id] ? ' Finding your location…' : ' Add my location') + '</button>';
            }
        } else if (s.kind === KIND.text) {
            html += '<input type="text" class="form-control form-control-sm" maxlength="300" data-step-text="' + s.id + '" value="' + esc(a.text || '') + '" aria-label="' + esc(s.name) + '" />';
        } else if (s.kind === KIND.yesno) {
            html += '<div class="btn-group btn-group-sm" role="group" aria-label="' + esc(s.name) + '">' +
                '<button type="button" class="btn ' + (a.yes === true ? 'btn-success' : 'btn-outline-secondary') + '" data-step-yes="' + s.id + '" data-value="true">' + icon('check-lg') + ' Yes</button>' +
                '<button type="button" class="btn ' + (a.yes === false ? 'btn-secondary' : 'btn-outline-secondary') + '" data-step-yes="' + s.id + '" data-value="false">' + icon('x-lg') + ' No</button>' +
                '</div>';
        }
        if (stepMessages[s.id]) html += '<div class="small text-danger mt-1">' + esc(stepMessages[s.id]) + '</div>';
        return html;
    }

    // ---------- Drawing ----------
    function render() {
        tidy();
        var list = steps(), html = '';
        if (list.length) {
            html += '<div class="small text-body-secondary">Steps for this category. Do them in order; any not marked Required can be skipped.</div>';
            list.forEach(function (s, i) {
                var ok = done(s);
                html += '<div class="border rounded-3 p-2' + (ok ? ' tl-note-step-done' : '') + '" data-step="' + s.id + '" data-step-kind="' + s.kind + '">' +
                    '<div class="d-flex flex-wrap align-items-center gap-1 mb-1"><span class="fw-semibold">' + esc('Step ' + (i + 1) + ' of ' + list.length + ': ' + s.name) + '</span>' +
                    (s.required ? '<span class="badge text-bg-warning" data-required>Required</span>' : '') +
                    (ok ? '<span class="text-success ms-auto" data-step-ok>' + icon('check-lg') + '</span>' : '') + '</div>' +
                    (s.instruction ? '<div class="small text-body-secondary mb-2">' + esc(s.instruction) + '</div>' : '') +
                    stepBody(s) + '</div>';
            });
        }
        stepsBox.innerHTML = html;
        showLeft();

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
    // "Required, not done yet: Seal number" under the steps (updated without drawing them again, so typing keeps its place).
    function showLeft() {
        if (!stepsLeft) return;
        var left = missing();
        stepsLeft.hidden = left.length === 0;
        stepsLeft.className = 'small mt-2 text-danger';
        stepsLeft.textContent = left.length ? 'Required, not done yet: ' + left.map(function (s) { return s.name; }).join(', ') : '';
        stepsBox.querySelectorAll('[data-step]').forEach(function (box) {
            var s = stepById(parseInt(box.getAttribute('data-step'), 10));
            if (s) box.classList.toggle('tl-note-step-done', done(s));
        });
    }
    function drawAll() { render(); renderVoices(); renderVideos(); }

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
        else if (b.hasAttribute('data-drop-voice')) dropVoice(parseInt(b.getAttribute('data-drop-voice'), 10));
        else if (b.hasAttribute('data-drop-video')) dropVideo(parseInt(b.getAttribute('data-drop-video'), 10));
        else if (b.hasAttribute('data-step-rec')) {
            var rs = parseInt(b.getAttribute('data-step-rec'), 10);
            if (rec && rec.stepId === rs) stopRecording(); else if (!rec) startRecording(rs);
        }
        else if (b.hasAttribute('data-step-film')) openCamera(parseInt(b.getAttribute('data-step-film'), 10));
        else if (b.hasAttribute('data-step-loc')) locate(parseInt(b.getAttribute('data-step-loc'), 10));
        else if (b.hasAttribute('data-step-yes')) {
            var ys = parseInt(b.getAttribute('data-step-yes'), 10);
            state.answers[ys] = { yes: b.getAttribute('data-value') === 'true' };
            render(); save();
        }
        else if (b.hasAttribute('data-drop-answer')) {
            delete state.answers[parseInt(b.getAttribute('data-drop-answer'), 10)];
            render(); save();
        }
    });
    // Text steps: kept as typed, without drawing the steps again.
    stepsBox.addEventListener('input', function (e) {
        var input = e.target.closest('[data-step-text]');
        if (!input) return;
        var id = parseInt(input.getAttribute('data-step-text'), 10);
        if (input.value) state.answers[id] = { text: input.value }; else delete state.answers[id];
        showLeft();
        save();
    });
    category.addEventListener('change', function () { drawAll(); save(); });
    text.addEventListener('input', function () { save(); });
    if (vehicle) vehicle.addEventListener('change', save);
    if (driverBox) driverBox.addEventListener('change', save);

    // ---------- Location steps (Part 9e) ----------
    function locate(stepId) {
        if (locating[stepId]) return;
        delete stepMessages[stepId];
        if (!navigator.geolocation) { stepMessages[stepId] = 'This phone cannot give its location here.'; render(); return; }
        locating[stepId] = true;
        render();
        navigator.geolocation.getCurrentPosition(function (pos) {
            delete locating[stepId];
            state.answers[stepId] = { lat: pos.coords.latitude, lng: pos.coords.longitude, acc: pos.coords.accuracy, at: pos.timestamp || Date.now() };
            render(); save();
        }, function (err) {
            delete locating[stepId];
            stepMessages[stepId] = err && err.code === 1
                ? 'The location is not allowed. Allow it for this site in the browser settings, then try again.'
                : 'The location could not be found. Go outside or wait a moment, then try again.';
            render();
        }, { enableHighAccuracy: true, maximumAge: 30000, timeout: 30000 });
    }

    // ---------- Voice notes (Part 9c; Part 9e: also in a voice step) ----------
    function voiceUrl(v) { if (!v.url) v.url = URL.createObjectURL(v.audio); return v.url; }
    function voiceMessage(message) {
        if (!voiceHint) return;
        voiceHint.textContent = message || hintText;
        voiceHint.classList.toggle('text-danger', !!message);
        voiceHint.classList.toggle('text-body-secondary', !message);
    }
    function renderVoices() {
        var html = '', n = 0;
        state.voices.forEach(function (v) {
            if (v.stepId) return;
            n++;
            html += '<div class="border rounded-3 p-2" data-voice="' + v.id + '">' +
                '<div class="d-flex align-items-center gap-2 mb-1"><span class="small fw-semibold me-auto">' + icon('mic-fill') + ' ' +
                esc('Voice note ' + n + ' · ' + clock(v.secs)) + '</span>' +
                '<button type="button" class="btn btn-sm btn-outline-danger" data-drop-voice="' + v.id + '" aria-label="Remove voice note">' + icon('trash') + '</button></div>' +
                '<audio controls preload="metadata" class="w-100" src="' + voiceUrl(v) + '"></audio></div>';
        });
        voicesBox.innerHTML = html;
        voiceButton();
    }
    function voiceButton() {
        if (rec && !rec.stepId) return;
        recBtn.disabled = state.voices.length >= maxVoices || sending || !!cam || !!rec;
        recBtn.innerHTML = icon('mic-fill') + (state.voices.length >= maxVoices ? ' ' + maxVoices + ' voice notes (the most)' : ' Record a voice note');
    }
    function dropVoice(id) {
        state.voices = state.voices.filter(function (v) { if (v.id === id && v.url) URL.revokeObjectURL(v.url); return v.id !== id; });
        drawAll();
        save();
    }
    // Send waits while a voice note or a video is being recorded.
    function updateSend() { sendBtn.disabled = sending || !!rec || !!cam; }
    function mimeType() {
        var types = ['audio/webm;codecs=opus', 'audio/ogg;codecs=opus', 'audio/mp4', 'audio/webm'];
        if (!MediaRecorder.isTypeSupported) return '';
        for (var i = 0; i < types.length; i++) if (MediaRecorder.isTypeSupported(types[i])) return types[i];
        return '';
    }
    function stopStream(stream) { try { stream.getTracks().forEach(function (t) { t.stop(); }); } catch (e) { } }
    function showTime() {
        if (!rec) return;
        var secs = Math.min(maxSecs, Math.floor((Date.now() - rec.start) / 1000));
        var label = '● ' + clock(secs) + ' / ' + clock(maxSecs);
        if (rec.stepId) {
            var b = stepsBox.querySelector('[data-step-rec="' + rec.stepId + '"]');
            if (b) b.innerHTML = icon('stop-fill') + ' Stop ' + esc(label);
        } else {
            recTime.textContent = label;
        }
        if (Date.now() - rec.start >= maxSecs * 1000) stopRecording();
    }
    function recordMessage(stepId, message) {
        if (stepId) { stepMessages[stepId] = message; render(); } else voiceMessage(message);
    }
    function startRecording(stepId) {
        stepId = stepId || null;
        voiceMessage('');
        if (stepId) delete stepMessages[stepId];
        if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || !window.MediaRecorder) {
            recordMessage(stepId, 'This browser cannot record a voice note. Write the note instead.');
            return;
        }
        if (state.voices.length >= maxVoices || cam || rec) return;
        recBtn.disabled = true;
        navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } }).then(function (stream) {
            var type = mimeType(), recorder = null;
            try {
                recorder = new MediaRecorder(stream, type ? { mimeType: type, audioBitsPerSecond: 32000 } : { audioBitsPerSecond: 32000 });
            } catch (e) {
                try { recorder = new MediaRecorder(stream); } catch (e2) { recorder = null; }
            }
            if (!recorder) {
                stopStream(stream);
                voiceButton();
                recordMessage(stepId, 'This phone cannot record here. Write the note instead.');
                return;
            }
            var cur = { recorder: recorder, stream: stream, chunks: [], start: Date.now(), timer: null, stepId: stepId };
            rec = cur;
            cur.bytes = 0;
        recorder.ondataavailable = function (e) {
            if (!e.data || !e.data.size) return;
            cur.chunks.push(e.data);
            cur.bytes += e.data.size;
            // Part 9f: a phone that ignores the bit rate fills the limit early: stop with room to spare, keep the video.
            if (cur.bytes >= maxFilmBytes - 1048576 && !cur.stopping) { cur.full = true; stopFilming(); }
        };
            recorder.onstop = function () { finishRecording(cur); };
            recorder.start(1000);
            cur.timer = setInterval(showTime, 250);
            if (stepId) {
                recBtn.disabled = true;
                render();
            } else {
                recBtn.disabled = false;
                recBtn.classList.remove('btn-outline-secondary');
                recBtn.classList.add('btn-danger');
                recBtn.innerHTML = icon('stop-fill') + ' Stop';
                recTime.hidden = false;
                render();
            }
            updateSend();
            filmButton();
            showTime();
        }, function (err) {
            voiceButton();
            recordMessage(stepId, err && (err.name === 'NotAllowedError' || err.name === 'SecurityError')
                ? 'The microphone is not allowed. Allow it for this site in the browser settings, then try again.'
                : 'The microphone cannot be used now. Try again, or write the note instead.');
        });
    }
    function stopRecording() {
        if (!rec || rec.stopping) return;
        rec.stopping = true;
        clearInterval(rec.timer);
        try { rec.recorder.stop(); } catch (e) { finishRecording(rec); }
    }
    function finishRecording(cur) {
        if (cur.done) return;
        cur.done = true;
        clearInterval(cur.timer);
        stopStream(cur.stream);
        var secs = Math.max(1, Math.min(maxSecs, Math.round((Date.now() - cur.start) / 1000)));
        var type = cur.recorder.mimeType || (cur.chunks[0] && cur.chunks[0].type) || 'audio/webm';
        var audio = new Blob(cur.chunks, { type: type });
        rec = null;
        recBtn.classList.remove('btn-danger');
        recBtn.classList.add('btn-outline-secondary');
        recTime.hidden = true;
        updateSend();
        if (audio.size > 0 && state.voices.length < maxVoices) {
            if (cur.stepId && !stepById(cur.stepId)) cur.stepId = null;
            if (cur.stepId && find(state.voices, cur.stepId)) cur.stepId = null;
            state.voices.push({ id: nextId++, stepId: cur.stepId, audio: audio, type: type, secs: secs });
        } else if (audio.size === 0) recordMessage(cur.stepId, 'Nothing was recorded. Try again.');
        drawAll();
        save();
    }
    recBtn.addEventListener('click', function () {
        if (sending) return;
        if (rec && !rec.stepId) stopRecording(); else if (!rec) startRecording(null);
    });
    // The phone locks or the driver opens another app: keep what was said so far.
    document.addEventListener('visibilitychange', function () { if (document.hidden) stopRecording(); });

    // ---------- Video (Part 9d; Part 9e: also in a video step, the camera full screen) ----------
    function videoUrl(v) { if (!v.url) v.url = URL.createObjectURL(v.video); return v.url; }
    function stillUrl(v) { if (!v.thumbUrl && v.thumb) v.thumbUrl = URL.createObjectURL(v.thumb); return v.thumbUrl; }
    function megabytes(bytes) { return (bytes / 1048576).toFixed(1); }
    function videoMessage(message, isError) {
        if (!videoHint) return;
        videoHint.textContent = message || videoHintText;
        videoHint.classList.toggle('text-danger', !!(message && isError));
        videoHint.classList.toggle('text-body-secondary', !(message && isError));
    }
    function filmMessage(stepId, message) {
        if (stepId) { stepMessages[stepId] = message; render(); } else videoMessage(message, true);
    }
    function renderVideos() {
        var html = '', n = 0, free = state.videos.filter(function (v) { return !v.stepId; });
        free.forEach(function (v) {
            n++;
            var still = stillUrl(v);
            html += '<div class="border rounded-3 p-2" data-video="' + v.id + '">' +
                '<div class="d-flex align-items-center gap-2 mb-1"><span class="small fw-semibold me-auto">' + icon('camera-video-fill') + ' ' +
                esc((free.length > 1 ? 'Video ' + n : 'Video') + ' · ' + clock(v.secs) + ' · ' + megabytes(v.video.size) + ' MB') + '</span>' +
                '<button type="button" class="btn btn-sm btn-outline-danger" data-drop-video="' + v.id + '" aria-label="Remove video">' + icon('trash') + '</button></div>' +
                '<video controls playsinline preload="metadata" class="w-100 rounded bg-black tl-note-video" src="' + videoUrl(v) + '"' +
                (still ? ' poster="' + still + '"' : '') + '></video></div>';
        });
        videosBox.innerHTML = html;
        filmButton();
    }
    function filmButton() {
        var full = state.videos.length >= maxVideos;
        filmBtn.disabled = full || sending || !!rec || !!cam;
        filmBtn.innerHTML = icon('camera-video-fill') + (full ? (maxVideos === 1 ? ' 1 video (the most)' : ' ' + maxVideos + ' videos (the most)') : ' Record a video');
    }
    function dropVideo(id) {
        state.videos = state.videos.filter(function (v) {
            if (v.id === id) { if (v.url) URL.revokeObjectURL(v.url); if (v.thumbUrl) URL.revokeObjectURL(v.thumbUrl); }
            return v.id !== id;
        });
        drawAll();
        save();
    }
    function videoType() {
        // VP8 is the lightest for a phone to record; an iPhone records MP4.
        var types = ['video/webm;codecs=vp8,opus', 'video/webm;codecs=vp9,opus', 'video/webm', 'video/mp4;codecs=avc1,mp4a', 'video/mp4'];
        if (!MediaRecorder.isTypeSupported) return '';
        for (var i = 0; i < types.length; i++) if (MediaRecorder.isTypeSupported(types[i])) return types[i];
        return '';
    }
    // A still picture from the camera (longest side 320 px), for lists and as the player's picture. Never fails: null.
    function grabStill() {
        try {
            var w = camView.videoWidth, h = camView.videoHeight;
            if (!w || !h) return Promise.resolve(null);
            var scale = Math.min(1, THUMB_EDGE / Math.max(w, h));
            var c = document.createElement('canvas');
            c.width = Math.round(w * scale);
            c.height = Math.round(h * scale);
            c.getContext('2d').drawImage(camView, 0, 0, c.width, c.height);
            return toBlob(c, THUMB_QUALITY).then(function (b) { return b || null; }, function () { return null; });
        } catch (e) { return Promise.resolve(null); }
    }
    function cameraLook(recording) {
        camGo.innerHTML = recording ? icon('stop-fill') + ' Stop' : icon('camera-video-fill') + ' Start';
        filmCancel.hidden = recording;
        filmTime.hidden = !recording;
    }
    function closeCamera(cur) {
        if (cur) stopStream(cur.stream);
        try { camView.pause(); } catch (e) { }
        camView.srcObject = null;
        camBox.hidden = true;
        filmTime.hidden = true;
        if (cam === cur) cam = null;
        updateSend();
        drawAll();
    }
    function openCamera(stepId) {
        stepId = stepId || null;
        videoMessage('');
        if (stepId) delete stepMessages[stepId];
        if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || !window.MediaRecorder) {
            filmMessage(stepId, 'This browser cannot record a video. Take photos instead.');
            return;
        }
        if (state.videos.length >= maxVideos || rec || cam) return;
        filmBtn.disabled = true;
        var picture = { facingMode: { ideal: 'environment' }, width: { ideal: 640 }, height: { ideal: 360 }, frameRate: { ideal: 24, max: 30 } };
        var noSound = false;
        navigator.mediaDevices.getUserMedia({ video: picture, audio: { echoCancellation: true, noiseSuppression: true } }).catch(function () {
            // No microphone (or it is not allowed): a video without sound is still a video.
            return navigator.mediaDevices.getUserMedia({ video: picture }).then(function (stream) { noSound = true; return stream; });
        }).then(function (stream) {
            if (sending || rec || cam || state.videos.length >= maxVideos) { stopStream(stream); filmButton(); return; }
            var step = stepId ? stepById(stepId) : null;
            cam = { stream: stream, recorder: null, chunks: [], start: 0, timer: null, thumb: null, stepId: step ? step.id : null };
            camView.srcObject = stream;
            var playing = camView.play();
            if (playing && playing.catch) playing.catch(function () { });
            camTitle.textContent = (step ? step.name + ': ' : '') + (noSound ? 'no microphone, the video has no sound. ' : '') +
                'Point the camera, then tap Start. Up to ' + (maxFilmSecs >= 120 ? Math.round(maxFilmSecs / 60) + ' minutes.' : maxFilmSecs + ' seconds.');
            cameraLook(false);
            camBox.hidden = false;
            updateSend();
            drawAll();
        }, function (err) {
            filmButton();
            filmMessage(stepId, err && (err.name === 'NotAllowedError' || err.name === 'SecurityError')
                ? 'The camera is not allowed. Allow the camera and microphone for this site in the browser settings, then try again.'
                : 'The camera cannot be used now. Try again, or take photos instead.');
        });
    }
    function showFilmTime() {
        if (!cam || !cam.recorder) return;
        var secs = Math.min(maxFilmSecs, Math.floor((Date.now() - cam.start) / 1000));
        filmTime.textContent = '● ' + clock(secs) + ' / ' + clock(maxFilmSecs);
        if (Date.now() - cam.start >= maxFilmSecs * 1000) stopFilming();
    }
    function startFilming() {
        var cur = cam;
        if (!cur || cur.recorder) return;
        var type = videoType(), recorder = null, opts = { videoBitsPerSecond: 400000, audioBitsPerSecond: 64000 };
        if (type) opts.mimeType = type;
        try {
            recorder = new MediaRecorder(cur.stream, opts);
        } catch (e) {
            try { recorder = new MediaRecorder(cur.stream); } catch (e2) { recorder = null; }
        }
        if (!recorder) {
            var sid = cur.stepId;
            closeCamera(cur);
            filmMessage(sid, 'This phone cannot record a video here. Take photos instead.');
            return;
        }
        cur.recorder = recorder;
        cur.start = Date.now();
        cur.bytes = 0;
        recorder.ondataavailable = function (e) {
            if (!e.data || !e.data.size) return;
            cur.chunks.push(e.data);
            cur.bytes += e.data.size;
            // Part 9f: a phone that ignores the bit rate fills the limit early: stop with room to spare, keep the video.
            if (cur.bytes >= maxFilmBytes - 1048576 && !cur.stopping) { cur.full = true; stopFilming(); }
        };
        recorder.onstop = function () { finishFilming(cur); };
        recorder.start(1000);
        cur.timer = setInterval(showFilmTime, 250);
        cameraLook(true);
        showFilmTime();
        // The still picture: a moment after the start, when the camera has settled.
        setTimeout(function () {
            if (cam === cur && !cur.done && !cur.thumb) grabStill().then(function (b) { if (b && !cur.thumb) cur.thumb = b; });
        }, 800);
    }
    function stopFilming() {
        if (!cam || !cam.recorder || cam.stopping) return;
        cam.stopping = true;
        clearInterval(cam.timer);
        try { cam.recorder.stop(); } catch (e) { finishFilming(cam); }
    }
    function finishFilming(cur) {
        if (cur.done) return;
        cur.done = true;
        clearInterval(cur.timer);
        var secs = Math.max(1, Math.min(maxFilmSecs, Math.round((Date.now() - cur.start) / 1000)));
        var type = cur.recorder.mimeType || (cur.chunks[0] && cur.chunks[0].type) || 'video/webm';
        var video = new Blob(cur.chunks, { type: type });
        (cur.thumb ? Promise.resolve(cur.thumb) : grabStill()).then(function (thumb) {
            var stepId = cur.stepId && stepById(cur.stepId) && !find(state.videos, cur.stepId) ? cur.stepId : null;
            if (video.size === 0) filmMessage(cur.stepId, 'Nothing was recorded. Try again.');
            else if (video.size > maxFilmBytes) filmMessage(cur.stepId, 'This video is too big to send (' + megabytes(video.size) + ' MB). Record a shorter one.');
            else if (state.videos.length < maxVideos) {
                state.videos.push({ id: nextId++, stepId: stepId, video: video, type: type, secs: secs, thumb: thumb || null });
                if (cur.full) filmMessage(cur.stepId, 'The video stopped at ' + clock(secs) + ': it reached the most this phone can send (' + megabytes(video.size) + ' MB).');
            }
            closeCamera(cur);
            save();
        });
    }
    filmBtn.addEventListener('click', function () { if (!sending && !cam) openCamera(null); });
    camGo.addEventListener('click', function () {
        if (!cam) return;
        if (!cam.recorder) startFilming(); else stopFilming();
    });
    filmCancel.addEventListener('click', function () {
        if (cam && !cam.recorder) closeCamera(cam);
    });
    // The phone locks or the driver opens another app: keep what was filmed so far; an open camera just closes.
    document.addEventListener('visibilitychange', function () {
        if (!document.hidden || !cam) return;
        if (cam.recorder) stopFilming(); else closeCamera(cam);
    });

    // ---------- Draft ----------
    var saveTimer = null;
    function answerList() {
        var list = [];
        steps().forEach(function (s) {
            var a = state.answers[s.id];
            if (!answered(a, s.kind)) return;
            if (s.kind === KIND.text) list.push({ stepId: s.id, text: a.text.trim() });
            else if (s.kind === KIND.yesno) list.push({ stepId: s.id, yes: a.yes });
            else list.push({ stepId: s.id, lat: a.lat, lng: a.lng, acc: a.acc, at: a.at });
        });
        return list;
    }
    function snapshot() {
        return {
            key: state.key,
            createdAt: state.createdAt,
            categoryId: category.value ? parseInt(category.value, 10) : null,
            text: text.value,
            vehicleId: vehicle && vehicle.value ? parseInt(vehicle.value, 10) : null,
            driverId: driverBox && driverBox.value ? parseInt(driverBox.value, 10) : null,
            captureId: capture ? parseInt(capture.value, 10) : null,
            photos: state.photos.map(function (p) { return { stepId: p.stepId, photo: p.photo, thumb: p.thumb }; }),
            voices: state.voices.map(function (v) { return { stepId: v.stepId, audio: v.audio, type: v.type, secs: v.secs }; }),
            videos: state.videos.map(function (v) { return { stepId: v.stepId, video: v.video, type: v.type, secs: v.secs, thumb: v.thumb }; }),
            answers: answerList()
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
        state.voices = (d.voices || []).filter(function (v) { return v && v.audio; }).slice(0, maxVoices)
            .map(function (v) { return { id: nextId++, stepId: v.stepId || null, audio: v.audio, type: v.type, secs: v.secs || 1 }; });
        state.videos = (d.videos || []).filter(function (v) { return v && v.video; }).slice(0, maxVideos)
            .map(function (v) { return { id: nextId++, stepId: v.stepId || null, video: v.video, type: v.type, secs: v.secs || 1, thumb: v.thumb || null }; });
        state.answers = {};
        (d.answers || []).forEach(function (a) {
            if (!a || !a.stepId) return;
            if (a.text != null) state.answers[a.stepId] = { text: a.text };
            else if (a.yes === true || a.yes === false) state.answers[a.stepId] = { yes: a.yes };
            else if (a.lat != null) state.answers[a.stepId] = { lat: a.lat, lng: a.lng, acc: a.acc, at: a.at };
        });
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

    // Part 9e: a driver is asked before sending without required steps; the note is still sent (flagged). The office is never asked.
    function askMissing(left) {
        var names = left.map(function (s) { return s.name; }).join(', ');
        var message = (left.length === 1 ? '1 required step is not done: ' : left.length + ' required steps are not done: ') + names +
            '. The note is sent and the office sees what is missing.';
        var box = $('noteMissing');
        if (!box || !window.bootstrap || !bootstrap.Modal) return Promise.resolve(window.confirm(message + ' Send anyway?'));
        $('noteMissingText').textContent = message;
        return new Promise(function (resolve) {
            var modal = bootstrap.Modal.getOrCreateInstance(box), yes = false;
            var go = $('noteMissingSend');
            function onYes() { yes = true; modal.hide(); }
            function onHidden() {
                go.removeEventListener('click', onYes);
                box.removeEventListener('hidden.bs.modal', onHidden);
                resolve(yes);
            }
            go.addEventListener('click', onYes);
            box.addEventListener('hidden.bs.modal', onHidden);
            modal.show();
        });
    }

    sendBtn.addEventListener('click', function () {
        if (sending || rec || cam) return;
        var item = snapshot();
        if (!item.text.trim() && item.photos.length === 0 && item.voices.length === 0 && item.videos.length === 0 && item.answers.length === 0) {
            showError('Write something or add a photo, a voice note or a video.');
            return;
        }
        showError('');
        var left = driver ? missing() : [];
        (left.length ? askMissing(left) : Promise.resolve(true)).then(function (go) { if (go) send(item); });
    });

    function send(item) {
        if (sending) return;
        item.text = item.text.trim();
        // Photos for steps first, in the plan's order; the server keeps that order too.
        if (loc && driver) { item.lat = loc.lat; item.lng = loc.lng; item.acc = loc.acc; item.locAt = loc.at; }
        sending = true;
        sendBtn.disabled = true;
        recBtn.disabled = true;
        filmBtn.disabled = true;

        // Part 9f: the note is kept on the phone and My notes sends it at once, with a progress bar there.
        if (driver) {
            sendBtn.textContent = 'Saving on the phone…';
            TLNotes.add(item)
                .then(function () { return TLNotes.clearDraft(mode); })
                .then(function () { location.href = doneUrl; }, function () { location.href = doneUrl; });
            return;
        }
        sendBtn.textContent = 'Sending…';
        TLNotes.post(sendUrl, item, function (p, a, b) { sendBtn.textContent = 'Sending… ' + p + '%' + (b ? ' · ' + megabytes(a) + ' of ' + megabytes(b) + ' MB' : ''); })
            .then(function (answer) {
                return TLNotes.clearDraft(mode).then(function () { location.href = doneUrl + answer.id; });
            }, function (e) {
                sending = false;
                sendBtn.disabled = false;
                sendBtn.textContent = 'Send note';
                drawAll();
                showError(e.message);
            });
    }

    // ---------- Start ----------
    TLNotes.loadDraft(mode).then(function (d) {
        if (d && ((d.text && d.text.trim()) || (d.photos && d.photos.length) || (d.voices && d.voices.length) || (d.videos && d.videos.length) ||
            (d.answers && d.answers.length) || d.categoryId)) restore(d);
        drawAll();
    }, function () { drawAll(); });
})();
