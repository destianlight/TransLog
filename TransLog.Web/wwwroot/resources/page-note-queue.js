// Notes waiting to send (Part 9a). Like the slip queue (page-capture-queue.js): every note a driver makes is saved on the
// phone (IndexedDB) first and sent when there is signal: when it is added, when the signal comes back, every 30 seconds
// while notes wait, and whenever the Driver home or My notes opens. Each note carries a key made on the phone, so a
// note sent twice is stored once. Also keeps the draft of the note being written (photos included), so a note survives
// the phone closing the browser while its camera is open.
//
// Pages listen for the "tlnotes" event (detail: { count, items }). Part 9c: voice notes travel with the note;
// Part 9d: so does the video (with its still picture). Part 9e: the step a voice note or video was recorded in, and
// the answers to location, text and Yes/No steps.
(function () {
    'use strict';

    var DB_NAME = 'translog-notes', QUEUE = 'queue', DRAFT = 'draft', SEND_URL = '/driver/notes/new?handler=Send';
    var dbPromise = null, sending = false;

    function openDb() {
        if (!dbPromise) {
            dbPromise = new Promise(function (resolve, reject) {
                var req = indexedDB.open(DB_NAME, 1);
                req.onupgradeneeded = function () {
                    req.result.createObjectStore(QUEUE, { keyPath: 'key' });
                    req.result.createObjectStore(DRAFT, { keyPath: 'id' });
                };
                req.onsuccess = function () { resolve(req.result); };
                req.onerror = function () { reject(req.error); };
            });
        }
        return dbPromise;
    }

    function tx(storeName, mode, work) {
        return openDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var t = db.transaction(storeName, mode), store = t.objectStore(storeName), result;
                var r = work(store);
                if (r) r.onsuccess = function () { result = r.result; };
                t.oncomplete = function () { resolve(result); };
                t.onerror = function () { reject(t.error); };
                t.onabort = function () { reject(t.error); };
            });
        });
    }

    function all() {
        return tx(QUEUE, 'readonly', function (s) { return s.getAll(); }).then(function (items) {
            return (items || []).sort(function (a, b) { return a.createdAt - b.createdAt; });
        });
    }
    function put(item) { return tx(QUEUE, 'readwrite', function (s) { return s.put(item); }); }
    function remove(key) { return tx(QUEUE, 'readwrite', function (s) { return s.delete(key); }).then(notify); }

    function notify() {
        return all().then(function (items) {
            window.dispatchEvent(new CustomEvent('tlnotes', { detail: { count: items.length, items: items } }));
            return items.length;
        }).catch(function () { return 0; });
    }

    function token() {
        var input = document.querySelector('input[name="__RequestVerificationToken"]');
        return input ? input.value : '';
    }

    function failure(message, permanent) {
        var e = new Error(message);
        e.permanent = permanent;
        return e;
    }

    // The form fields NoteUpload.ReadAsync reads. Numbers with ".".
    function formData(item) {
        var fd = new FormData();
        fd.append('clientKey', item.key);
        fd.append('createdAt', String(item.createdAt));
        if (item.categoryId) fd.append('categoryId', String(item.categoryId));
        if (item.text) fd.append('text', item.text);
        if (item.vehicleId) fd.append('vehicleId', String(item.vehicleId));
        if (item.driverId) fd.append('driverId', String(item.driverId));
        if (item.captureId) fd.append('captureId', String(item.captureId));
        if (item.lat != null) {
            fd.append('lat', String(item.lat));
            fd.append('lng', String(item.lng));
            fd.append('acc', String(Math.round(item.acc || 0)));
            fd.append('locAt', String(item.locAt || 0));
        }
        (item.photos || []).forEach(function (p, i) {
            fd.append('photo_' + i, p.photo, 'photo.jpg');
            if (p.thumb) fd.append('thumb_' + i, p.thumb, 'thumb.jpg');
            if (p.stepId) fd.append('step_' + i, String(p.stepId));
        });
        // Part 9c: voice notes with their length in seconds (the server reads the file type from the recording).
        (item.voices || []).forEach(function (v, i) {
            var t = v.type || (v.audio && v.audio.type) || '';
            var ext = t.indexOf('mp4') >= 0 ? 'm4a' : (t.indexOf('ogg') >= 0 ? 'ogg' : 'webm');
            fd.append('voice_' + i, v.audio, 'voice.' + ext);
            fd.append('voiceSecs_' + i, String(Math.round(v.secs || 0)));
            if (v.stepId) fd.append('voiceStep_' + i, String(v.stepId));
        });
        // Part 9d: the video, its length and its still picture (the server reads the file type from the recording).
        (item.videos || []).forEach(function (v, i) {
            var t = v.type || (v.video && v.video.type) || '';
            fd.append('video_' + i, v.video, t.indexOf('mp4') >= 0 ? 'video.mp4' : 'video.webm');
            fd.append('videoSecs_' + i, String(Math.round(v.secs || 0)));
            if (v.thumb) fd.append('videoThumb_' + i, v.thumb, 'video-thumb.jpg');
            if (v.stepId) fd.append('videoStep_' + i, String(v.stepId));
        });
        // Part 9e: answers (NoteAnswerUpload). Numbers with ".".
        (item.answers || []).forEach(function (a, i) {
            fd.append('ans_' + i, String(a.stepId));
            if (a.text != null) fd.append('ansText_' + i, a.text);
            else if (a.yes === true || a.yes === false) fd.append('ansYes_' + i, a.yes ? 'true' : 'false');
            else if (a.lat != null) {
                fd.append('ansLat_' + i, String(a.lat));
                fd.append('ansLng_' + i, String(a.lng));
                fd.append('ansAcc_' + i, String(Math.round(a.acc || 0)));
                fd.append('ansAt_' + i, String(a.at || 0));
            }
        });
        return fd;
    }

    // Posts one note. Resolves with the answer; rejects with .permanent = true when the server refused the note itself.
    // onProgress(percent, bytesSent, bytesInAll). Part 9f: no fixed time limit (a 5-minute video on weak signal takes a
    // while); the send is given up when nothing moves for a minute while sending, or two minutes after the last byte.
    function post(url, item, onProgress) {
        return new Promise(function (resolve, reject) {
            var x = new XMLHttpRequest(), last = Date.now(), uploaded = false, watch = null, over = false;
            function done() { over = true; if (watch) clearInterval(watch); }
            x.open('POST', url);
            x.setRequestHeader('RequestVerificationToken', token());
            x.upload.onprogress = function (e) {
                last = Date.now();
                if (onProgress && e.lengthComputable) onProgress(Math.round(e.loaded * 100 / e.total), e.loaded, e.total);
            };
            x.upload.onload = function () { uploaded = true; last = Date.now(); };
            watch = setInterval(function () {
                if (over) return;
                if (Date.now() - last > (uploaded ? 120000 : 60000)) x.abort();
            }, 5000);
            x.onabort = function () { done(); reject(failure('No signal. The note will send later.', false)); };
            x.onload = function () {
                done();
                var type = x.getResponseHeader('content-type') || '', json = null;
                if (type.indexOf('json') >= 0) { try { json = JSON.parse(x.responseText); } catch (e) { json = null; } }
                if (x.status === 200 && json && json.ok) resolve(json);
                else if (x.status === 400 && json && json.error) reject(failure(json.error, true));
                else if ((x.responseURL || '').indexOf('/login') >= 0) reject(failure('Log in again to send your notes.', false));
                else if (x.status === 413) reject(failure('This note is too big to send. Remove it and send it again with a shorter video.', true));
                else reject(failure('The server did not take the note (' + x.status + '). It will try again.', false));
            };
            x.onerror = function () { done(); reject(failure('No signal. The note will send later.', false)); };
            x.send(formData(item));
        });
    }

    // Sends every waiting note, oldest first; stops at the first one that cannot go now (no signal).
    // Hooks (all optional): onStart(item), onProgress(item, percent, sent, total), onSent(item, answer),
    // onFailed(item, why), onWait(item, why), onDone(howManySent). Part 9f: a page can set standing hooks with
    // TLNotes.watch(hooks); they are used when sendAll is called without its own (signal back, every 30 seconds).
    var standing = null;
    function sendAll(hooks) {
        hooks = hooks || standing || {};
        if (sending) return notify();
        if (!navigator.onLine) {
            return all().then(function (items) {
                var first = items.filter(function (i) { return !i.failed; })[0];
                if (first && hooks.onWait) hooks.onWait(first, 'No signal. It sends by itself when the signal is back.');
            }).catch(function () { }).then(notify);
        }
        sending = true;
        var sent = 0;
        return all().then(function (items) {
            var chain = Promise.resolve(), stop = false;
            items.forEach(function (item) {
                chain = chain.then(function () {
                    if (stop || item.failed) return;
                    if (hooks.onStart) hooks.onStart(item);
                    return post(SEND_URL, item, hooks.onProgress && function (p, a, b) { hooks.onProgress(item, p, a, b); })
                        .then(function (answer) {
                            sent++;
                            if (hooks.onSent) hooks.onSent(item, answer);
                            return remove(item.key);
                        }, function (e) {
                            if (e.permanent) {
                                item.failed = e.message;
                                return put(item).then(function () { if (hooks.onFailed) hooks.onFailed(item, e.message); });
                            }
                            stop = true;
                            if (hooks.onWait) hooks.onWait(item, e.message);
                        });
                });
            });
            return chain;
        }).catch(function () { /* storage not available */ }).then(function () {
            sending = false;
            if (hooks.onDone) hooks.onDone(sent);
            return notify();
        });
    }
    function watch(hooks) { standing = hooks || null; }

    function add(item) { return put(item).then(notify); }

    function saveDraft(mode, draft) {
        draft.id = mode;
        return tx(DRAFT, 'readwrite', function (s) { return s.put(draft); }).catch(function () { });
    }
    function loadDraft(mode) { return tx(DRAFT, 'readonly', function (s) { return s.get(mode); }).catch(function () { return null; }); }
    function clearDraft(mode) { return tx(DRAFT, 'readwrite', function (s) { return s.delete(mode); }).catch(function () { }); }

    function newKey() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, function (c) {
            var r = Math.random() * 16 | 0;
            return (c === 'x' ? r : (r & 0x3 | 0x8)).toString(16);
        });
    }

    window.TLNotes = {
        add: add, all: all, remove: remove, sendAll: sendAll, watch: watch, count: notify, newKey: newKey, post: post,
        saveDraft: saveDraft, loadDraft: loadDraft, clearDraft: clearDraft
    };

    window.addEventListener('online', function () { sendAll(); });
    setInterval(function () {
        all().then(function (items) { if (items.some(function (i) { return !i.failed; })) sendAll(); }).catch(function () { });
    }, 30000);
})();
