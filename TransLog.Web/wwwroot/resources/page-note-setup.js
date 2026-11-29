// Part 9b: Test a photo on Note categories. Pick a photo (camera or gallery); it is shrunk like a note photo (longest
// side 1600 px, JPEG 0.8) and sent to ?handler=Test with the step's name and insight as typed (or, for a free photo,
// only the category). The answer (a piece of HTML) is shown under the button. Nothing is stored.
(function () {
    'use strict';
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
        var b = e.target.closest('[data-test-step],[data-test-free]');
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
        if (b.hasAttribute('data-test-step')) {
            data.append('categoryId', b.getAttribute('data-category-id'));
            data.append('stepId', b.getAttribute('data-test-step'));
            var name = holder.querySelector('[name="name"]'), insight = holder.querySelector('[name="insight"]');
            data.append('name', name ? name.value : '');
            data.append('insight', insight ? insight.value : '');
        } else {
            data.append('categoryId', b.getAttribute('data-test-free'));
        }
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
