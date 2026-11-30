// The note form (Part 9a), for drivers and the office (Pages/Shared/_NoteForm.cshtml). Nothing is required: the
// category's plan only guides ("Photo 1 of 3: …") and every step can be skipped. Photos are shrunk like slips (longest
// side 1600 px, JPEG 0.8, plus a 320 px preview). The note being written is kept as a draft on the device, so it
// survives the phone closing the browser while its camera is open. Drivers: the note goes into the phone's waiting
// list (page-note-queue.js) and My notes opens. Office: it is sent at once and the note opens.
// Part 9c: voice notes (up to 3, 2 minutes each): tap Record, tap Stop (it stops by itself at 2:00), listen, remove.
// Recorded with the browser's MediaRecorder (Opus in WebM on Android, AAC in MP4 on an iPhone) at 32 kbit/s, so 2
// minutes is about 0.5 MB. A phone that cannot record just says so; the note is sent without a voice note.
// Part 9d: one video (up to 30 seconds, with sound). Record a video opens the camera in the page (back camera, about
// 720p); tap Start, tap Stop (it stops by itself at 0:30, and when the phone locks). Recorded at about 1 Mbit/s, so 30
// seconds is about 4 MB; a still picture is taken from the camera for lists and the player. A video bigger than the
// server takes is not kept ("Record a shorter one"). Only one recording at a time: voice or video.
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
    var maxVoices = parseInt(form.getAttribute('data-max-voices'), 10) || 3, maxSecs = parseInt(form.getAttribute('data-max-seconds'), 10) || 120;
    var recBtn = $('noteRecord'), recTime = $('noteRecTime'), voicesBox = $('noteVoices'), voiceHint = $('noteVoiceHint');
    var hintText = voiceHint ? voiceHint.textContent : '';
    var maxVideos = parseInt(form.getAttribute('data-max-videos'), 10) || 1, maxFilmSecs = parseInt(form.getAttribute('data-max-video-seconds'), 10) || 30;
    var maxFilmBytes = parseInt(form.getAttribute('data-max-video-bytes'), 10) || 8388608;
    var filmBtn = $('noteFilm'), filmCancel = $('noteFilmCancel'), filmTime = $('noteFilmTime'), videosBox = $('noteVideos');
    var camBox = $('noteCam'), camView = $('noteCamView'), videoHint = $('noteVideoHint');
    var videoHintText = videoHint ? videoHint.textContent : '';
    var plans = [];
    try { plans = JSON.parse($('notePlans').textContent || '[]'); } catch (e) { plans = []; }

    // photos: [{ id, stepId (or null), photo (Blob), thumb (Blob), url }]
    // voices: [{ id, audio (Blob), type, secs, url }]
    // videos: [{ id, video (Blob), type, secs, thumb (Blob or null), url, thumbUrl }]
    var state = { key: TLNotes.newKey(), createdAt: Date.now(), photos: [], voices: [], videos: [] };
    var target = null, loc = null, sending = false, nextId = 1, rec = null, cam = null;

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

    // ---------- Voice notes (Part 9c) ----------
    function clock(secs) { var m = Math.floor(secs / 60), r = secs % 60; return m + ':' + (r < 10 ? '0' : '') + r; }
    function voiceUrl(v) { if (!v.url) v.url = URL.createObjectURL(v.audio); return v.url; }
    function voiceMessage(message) {
        if (!voiceHint) return;
        voiceHint.textContent = message || hintText;
        voiceHint.classList.toggle('text-danger', !!message);
        voiceHint.classList.toggle('text-body-secondary', !message);
    }
    function renderVoices() {
        var html = '';
        state.voices.forEach(function (v, i) {
            html += '<div class="border rounded-3 p-2" data-voice="' + v.id + '">' +
                '<div class="d-flex align-items-center gap-2 mb-1"><span class="small fw-semibold me-auto">' + icon('mic-fill') + ' ' +
                esc('Voice note ' + (i + 1) + ' · ' + clock(v.secs)) + '</span>' +
                '<button type="button" class="btn btn-sm btn-outline-danger" data-drop-voice="' + v.id + '" aria-label="Remove voice note">' + icon('trash') + '</button></div>' +
                '<audio controls preload="metadata" class="w-100" src="' + voiceUrl(v) + '"></audio></div>';
        });
        voicesBox.innerHTML = html;
        voiceButton();
    }
    function voiceButton() {
        if (rec) return;
        recBtn.disabled = state.voices.length >= maxVoices || sending || !!cam;
        recBtn.innerHTML = icon('mic-fill') + (state.voices.length >= maxVoices ? ' ' + maxVoices + ' voice notes (the most)' : ' Record a voice note');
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
        recTime.textContent = '● ' + clock(secs) + ' / ' + clock(maxSecs);
        if (Date.now() - rec.start >= maxSecs * 1000) stopRecording();
    }
    function startRecording() {
        voiceMessage('');
        if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || !window.MediaRecorder) {
            voiceMessage('This browser cannot record a voice note. Write the note instead.');
            return;
        }
        if (state.voices.length >= maxVoices || cam) return;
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
                recBtn.disabled = false;
                voiceMessage('This phone cannot record here. Write the note instead.');
                return;
            }
            var cur = { recorder: recorder, stream: stream, chunks: [], start: Date.now(), timer: null };
            rec = cur;
            recorder.ondataavailable = function (e) { if (e.data && e.data.size) cur.chunks.push(e.data); };
            recorder.onstop = function () { finishRecording(cur); };
            recorder.start(1000);
            cur.timer = setInterval(showTime, 250);
            recBtn.disabled = false;
            recBtn.classList.remove('btn-outline-secondary');
            recBtn.classList.add('btn-danger');
            recBtn.innerHTML = icon('stop-fill') + ' Stop';
            recTime.hidden = false;
            updateSend();
            filmButton();
            showTime();
        }, function (err) {
            recBtn.disabled = false;
            voiceMessage(err && (err.name === 'NotAllowedError' || err.name === 'SecurityError')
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
        filmButton();
        if (audio.size > 0 && state.voices.length < maxVoices) state.voices.push({ id: nextId++, audio: audio, type: type, secs: secs });
        else if (audio.size === 0) voiceMessage('Nothing was recorded. Try again.');
        renderVoices();
        save();
    }
    recBtn.addEventListener('click', function () {
        if (sending) return;
        if (rec) stopRecording(); else startRecording();
    });
    // The phone locks or the driver opens another app: keep what was said so far.
    document.addEventListener('visibilitychange', function () { if (document.hidden) stopRecording(); });
    voicesBox.addEventListener('click', function (e) {
        var b = e.target.closest('[data-drop-voice]');
        if (!b || sending) return;
        var id = parseInt(b.getAttribute('data-drop-voice'), 10);
        state.voices = state.voices.filter(function (v) { if (v.id === id && v.url) URL.revokeObjectURL(v.url); return v.id !== id; });
        renderVoices();
        save();
    });

    // ---------- Video (Part 9d) ----------
    function videoUrl(v) { if (!v.url) v.url = URL.createObjectURL(v.video); return v.url; }
    function stillUrl(v) { if (!v.thumbUrl && v.thumb) v.thumbUrl = URL.createObjectURL(v.thumb); return v.thumbUrl; }
    function megabytes(bytes) { return (bytes / 1048576).toFixed(1); }
    function videoMessage(message, isError) {
        if (!videoHint) return;
        videoHint.textContent = message || videoHintText;
        videoHint.classList.toggle('text-danger', !!(message && isError));
        videoHint.classList.toggle('text-body-secondary', !(message && isError));
    }
    function renderVideos() {
        var html = '';
        state.videos.forEach(function (v, i) {
            var still = stillUrl(v);
            html += '<div class="border rounded-3 p-2" data-video="' + v.id + '">' +
                '<div class="d-flex align-items-center gap-2 mb-1"><span class="small fw-semibold me-auto">' + icon('camera-video-fill') + ' ' +
                esc((state.videos.length > 1 ? 'Video ' + (i + 1) : 'Video') + ' · ' + clock(v.secs) + ' · ' + megabytes(v.video.size) + ' MB') + '</span>' +
                '<button type="button" class="btn btn-sm btn-outline-danger" data-drop-video="' + v.id + '" aria-label="Remove video">' + icon('trash') + '</button></div>' +
                '<video controls playsinline preload="metadata" class="w-100 rounded bg-black tl-note-video" src="' + videoUrl(v) + '"' +
                (still ? ' poster="' + still + '"' : '') + '></video></div>';
        });
        videosBox.innerHTML = html;
        filmButton();
    }
    function filmButton() {
        if (cam) return;
        var full = state.videos.length >= maxVideos;
        filmBtn.disabled = full || sending || !!rec;
        filmBtn.innerHTML = icon('camera-video-fill') + (full ? (maxVideos === 1 ? ' 1 video (the most)' : ' ' + maxVideos + ' videos (the most)') : ' Record a video');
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
        filmBtn.classList.remove('btn-outline-secondary');
        filmBtn.classList.add('btn-danger');
        filmBtn.innerHTML = recording ? icon('stop-fill') + ' Stop' : icon('camera-video-fill') + ' Start';
        filmCancel.hidden = recording;
        filmTime.hidden = !recording;
    }
    function closeCamera(cur) {
        if (cur) stopStream(cur.stream);
        try { camView.pause(); } catch (e) { }
        camView.srcObject = null;
        camBox.hidden = true;
        filmCancel.hidden = true;
        filmTime.hidden = true;
        filmBtn.classList.remove('btn-danger');
        filmBtn.classList.add('btn-outline-secondary');
        if (cam === cur) cam = null;
        updateSend();
        filmButton();
        voiceButton();
    }
    function openCamera() {
        videoMessage('');
        if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || !window.MediaRecorder) {
            videoMessage('This browser cannot record a video. Take photos instead.', true);
            return;
        }
        if (state.videos.length >= maxVideos || rec || cam) return;
        filmBtn.disabled = true;
        var picture = { facingMode: { ideal: 'environment' }, width: { ideal: 1280 }, height: { ideal: 720 }, frameRate: { ideal: 24, max: 30 } };
        var noSound = false;
        navigator.mediaDevices.getUserMedia({ video: picture, audio: { echoCancellation: true, noiseSuppression: true } }).catch(function () {
            // No microphone (or it is not allowed): a video without sound is still a video.
            return navigator.mediaDevices.getUserMedia({ video: picture }).then(function (stream) { noSound = true; return stream; });
        }).then(function (stream) {
            if (sending || rec || state.videos.length >= maxVideos) { stopStream(stream); filmButton(); return; }
            cam = { stream: stream, recorder: null, chunks: [], start: 0, timer: null, thumb: null };
            camView.srcObject = stream;
            var playing = camView.play();
            if (playing && playing.catch) playing.catch(function () { });
            camBox.hidden = false;
            filmBtn.disabled = false;
            cameraLook(false);
            updateSend();
            voiceButton();
            videoMessage(noSound ? 'No microphone: the video is recorded without sound. Point the camera, then tap Start.' : 'Point the camera, then tap Start.');
        }, function (err) {
            filmBtn.disabled = false;
            filmButton();
            videoMessage(err && (err.name === 'NotAllowedError' || err.name === 'SecurityError')
                ? 'The camera is not allowed. Allow the camera and microphone for this site in the browser settings, then try again.'
                : 'The camera cannot be used now. Try again, or take photos instead.', true);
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
        var type = videoType(), recorder = null, opts = { videoBitsPerSecond: 1000000, audioBitsPerSecond: 64000 };
        if (type) opts.mimeType = type;
        try {
            recorder = new MediaRecorder(cur.stream, opts);
        } catch (e) {
            try { recorder = new MediaRecorder(cur.stream); } catch (e2) { recorder = null; }
        }
        if (!recorder) {
            closeCamera(cur);
            videoMessage('This phone cannot record a video here. Take photos instead.', true);
            return;
        }
        cur.recorder = recorder;
        cur.start = Date.now();
        recorder.ondataavailable = function (e) { if (e.data && e.data.size) cur.chunks.push(e.data); };
        recorder.onstop = function () { finishFilming(cur); };
        recorder.start(1000);
        cur.timer = setInterval(showFilmTime, 250);
        cameraLook(true);
        videoMessage('');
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
            closeCamera(cur);
            if (video.size === 0) videoMessage('Nothing was recorded. Try again.', true);
            else if (video.size > maxFilmBytes) videoMessage('This video is too big to send (' + megabytes(video.size) + ' MB). Record a shorter one.', true);
            else if (state.videos.length < maxVideos) state.videos.push({ id: nextId++, video: video, type: type, secs: secs, thumb: thumb || null });
            renderVideos();
            save();
        });
    }
    filmBtn.addEventListener('click', function () {
        if (sending) return;
        if (!cam) openCamera();
        else if (!cam.recorder) startFilming();
        else stopFilming();
    });
    filmCancel.addEventListener('click', function () {
        if (cam && !cam.recorder) { closeCamera(cam); videoMessage(''); }
    });
    // The phone locks or the driver opens another app: keep what was filmed so far; an open camera just closes.
    document.addEventListener('visibilitychange', function () {
        if (!document.hidden || !cam) return;
        if (cam.recorder) stopFilming(); else closeCamera(cam);
    });
    videosBox.addEventListener('click', function (e) {
        var b = e.target.closest('[data-drop-video]');
        if (!b || sending) return;
        var id = parseInt(b.getAttribute('data-drop-video'), 10);
        state.videos = state.videos.filter(function (v) {
            if (v.id === id) { if (v.url) URL.revokeObjectURL(v.url); if (v.thumbUrl) URL.revokeObjectURL(v.thumbUrl); }
            return v.id !== id;
        });
        renderVideos();
        save();
    });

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
            photos: state.photos.map(function (p) { return { stepId: p.stepId, photo: p.photo, thumb: p.thumb }; }),
            voices: state.voices.map(function (v) { return { audio: v.audio, type: v.type, secs: v.secs }; }),
            videos: state.videos.map(function (v) { return { video: v.video, type: v.type, secs: v.secs, thumb: v.thumb }; })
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
            .map(function (v) { return { id: nextId++, audio: v.audio, type: v.type, secs: v.secs || 1 }; });
        state.videos = (d.videos || []).filter(function (v) { return v && v.video; }).slice(0, maxVideos)
            .map(function (v) { return { id: nextId++, video: v.video, type: v.type, secs: v.secs || 1, thumb: v.thumb || null }; });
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
        if (sending || rec || cam) return;
        var item = snapshot();
        if (!item.text.trim() && item.photos.length === 0 && item.voices.length === 0 && item.videos.length === 0) {
            showError('Write something or add a photo, a voice note or a video.');
            return;
        }
        showError('');
        item.text = item.text.trim();
        // Photos for steps first, in the plan's order; the server keeps that order too.
        if (loc && driver) { item.lat = loc.lat; item.lng = loc.lng; item.acc = loc.acc; item.locAt = loc.at; }
        sending = true;
        sendBtn.disabled = true;
        recBtn.disabled = true;
        filmBtn.disabled = true;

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
                renderVoices();
                renderVideos();
                showError(e.message);
            });
    });

    // ---------- Start ----------
    TLNotes.loadDraft(mode).then(function (d) {
        if (d && ((d.text && d.text.trim()) || (d.photos && d.photos.length) || (d.voices && d.voices.length) || (d.videos && d.videos.length) || d.categoryId)) restore(d);
        render();
        renderVoices();
        renderVideos();
    }, function () { render(); renderVoices(); renderVideos(); });
})();
