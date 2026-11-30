// Part 9b: Test a photo on Note categories. Pick a photo (camera or gallery); it is shrunk like a note photo (longest
// side 1600 px, JPEG 0.8) and sent to ?handler=Test with the step's name and insight as typed. The answer (a piece of
// HTML) is shown under the button. Nothing is stored.
// Part 9e: the AI insight is only for photo steps: it hides when another kind is chosen (Save keeps it only for photos).
// No more "Test a free photo".
// Part 9f: forms with data-setup-ajax (save a category, save, add, move or remove a step) are sent without a page
// load. The server answers the category again as HTML (header X-Done: what was done), which replaces the old box in
// place, keeping the steps that were open; or {ok: false, error}, shown under the form so nothing typed is lost.
// Any other answer falls back to a normal post. Copy and Add category still load the page (it jumps to the category).
(function () {
    'use strict';
    function token() {
        var input = document.querySelector('input[name="__RequestVerificationToken"]');
        return input ? input.value : '';
    }
    function say(box, text, bad) {
        if (!box) return;
        box.className = 'small mt-2 ' + (bad ? 'text-danger' : 'text-success');
        box.textContent = text;
        if (!bad) setTimeout(function () { if (box.textContent === text) box.textContent = ''; }, 2500);
    }
    document.addEventListener('submit', function (e) {
        var form = e.target;
        if (e.defaultPrevented || !(form instanceof HTMLFormElement) || !form.hasAttribute('data-setup-ajax') || !window.fetch) return;
        var button = e.submitter || null;
        if (button && button.hasAttribute('data-no-ajax')) return;
        e.preventDefault();
        var card = form.closest('[data-category]');
        var url = (button && button.getAttribute('formaction')) ? button.formAction : form.action;
        var data = new FormData(form);
        if (!data.has('__RequestVerificationToken')) data.append('__RequestVerificationToken', token());
        var stepBox = form.closest('[data-step]'), stepId = stepBox ? stepBox.getAttribute('data-step') : null;
        var adding = !!form.closest('[data-add-step]'), removing = url.indexOf('RemoveStep') >= 0;
        var open = [];
        card.querySelectorAll('details[data-step]').forEach(function (d) { if (d.open) open.push(d.getAttribute('data-step')); });
        var buttons = form.querySelectorAll('button');
        buttons.forEach(function (b) { b.disabled = true; });
        say(form.querySelector('[data-setup-msg]'), 'Saving…', false);
        fetch(url, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } })
            .then(function (r) {
                var type = r.headers.get('content-type') || '';
                if (!r.ok) throw new Error('status');
                if (type.indexOf('json') >= 0) return r.json().then(function (j) { return { json: j }; });
                return r.text().then(function (html) { return { html: html, done: r.headers.get('X-Done') || 'Saved.' }; });
            })
            .then(function (answer) {
                if (answer.json) {
                    buttons.forEach(function (b) { b.disabled = false; });
                    say(form.querySelector('[data-setup-msg]'), (answer.json && answer.json.error) || 'Not saved. Try again.', true);
                    return;
                }
                var holder = document.createElement('div');
                holder.innerHTML = answer.html.trim();
                var fresh = holder.querySelector('[data-category]');
                if (!fresh) throw new Error('no card');
                fresh.open = true;
                open.forEach(function (id) {
                    if (removing && id === stepId) return;
                    var d = fresh.querySelector('details[data-step="' + id + '"]');
                    if (d) d.open = true;
                });
                card.replaceWith(fresh);
                var target = null;
                if (stepId && !removing) {
                    var mine = fresh.querySelector('details[data-step="' + stepId + '"]');
                    if (mine) { mine.open = true; target = mine.querySelector('[data-setup-msg]'); }
                }
                if (!target && adding) {
                    var steps = fresh.querySelectorAll('details[data-step]');
                    var last = steps.length ? steps[steps.length - 1] : null;
                    if (last) last.classList.add('tl-setup-new');
                }
                say(target || fresh.querySelector('[data-category-msg]'), '✓ ' + answer.done, false);
            })
            .catch(function () {
                buttons.forEach(function (b) { b.disabled = false; });
                form.removeAttribute('data-setup-ajax');
                if (button && form.requestSubmit) form.requestSubmit(button); else form.submit();
            });
    });
})();

(function () {
    'use strict';
    document.addEventListener('change', function (e) {
        var sel = e.target.closest && e.target.closest('[data-kind-select]');
        if (!sel) return;
        var form = sel.closest('form'), box = form && form.querySelector('[data-photo-only]');
        if (box) box.hidden = sel.value !== '0';
    });

    var file = document.getElementById('noteTestFile');
    if (!file) return;
    var MAX_EDGE = 1600, QUALITY = 0.8, current = null;

    function token() {
        var input = document.querySelector('input[name="__RequestVerificationToken"]');
        return input ? input.value : '';
    }
    function shrink(f) {
        return createImageBitmap(f, { imageOrientation: 'from-image' }).catch(function () { return createImageBitmap(f); }).then(function (bmp) {
            var scale = Math.min(1, MAX_EDGE / Math.max(bmp.width, bmp.height));
            var c = document.createElement('canvas');
            c.width = Math.round(bmp.width * scale);
            c.height = Math.round(bmp.height * scale);
            c.getContext('2d').drawImage(bmp, 0, 0, c.width, c.height);
            if (bmp.close) bmp.close();
            return new Promise(function (r) { c.toBlob(r, 'image/jpeg', QUALITY); });
        });
    }
    function show(box, html) { box.innerHTML = html; box.hidden = false; }

    document.addEventListener('click', function (e) {
        var b = e.target.closest('[data-test-step]');
        if (!b) return;
        e.preventDefault();
        current = b;
        file.value = '';
        file.click();
    });

    file.addEventListener('change', function () {
        var b = current, f = file.files && file.files[0];
        if (!b || !f) return;
        var holder = b.closest('form') || b.parentElement;
        var box = holder.querySelector('[data-test-result]');
        var data = new FormData();
        data.append('categoryId', b.getAttribute('data-category-id'));
        data.append('stepId', b.getAttribute('data-test-step'));
        var name = holder.querySelector('[name="name"]'), insight = holder.querySelector('[name="insight"]');
        data.append('name', name ? name.value : '');
        data.append('insight', insight ? insight.value : '');
        b.disabled = true;
        show(box, '<div class="small text-body-secondary">Asking the AI…</div>');
        shrink(f).then(function (blob) {
            if (!blob) throw new Error('This photo cannot be opened.');
            data.append('photo', blob, 'test.jpg');
            return fetch('?handler=Test', { method: 'POST', body: data, headers: { 'RequestVerificationToken': token() }, credentials: 'same-origin' });
        }).then(function (r) {
            if (!r.ok) throw new Error('The test could not be sent (' + r.status + ').');
            return r.text();
        }).then(function (html) { show(box, html); }, function (err) {
            var d = document.createElement('div');
            d.className = 'small text-danger';
            d.textContent = err.message || 'The test could not be sent.';
            box.innerHTML = '';
            box.appendChild(d);
            box.hidden = false;
        }).then(function () { b.disabled = false; });
    });
})();
