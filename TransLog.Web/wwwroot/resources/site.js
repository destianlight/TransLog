// Site-wide scripts. Keep this small; page-specific scripts go in each page's Scripts section.

// Close the mobile menu after tapping a link that jumps within the page.
document.querySelectorAll('#mainNav a[href^="/#"]').forEach(function (link) {
    link.addEventListener('click', function () {
        var menu = document.getElementById('mainNav');
        if (menu.classList.contains('show')) {
            bootstrap.Collapse.getOrCreateInstance(menu).hide();
        }
    });
});

// Login details box (_LoginDetails): Copy puts the text on the clipboard; Share opens the phone's
// share sheet (WhatsApp, SMS, email) where the browser supports it.
document.querySelectorAll('[data-share]').forEach(function (box) {
    var text = box.querySelector('[data-share-text]');
    var copy = box.querySelector('[data-share-copy]');
    var send = box.querySelector('[data-share-send]');
    var done = box.querySelector('[data-share-done]');

    function copied() { done.classList.remove('d-none'); }
    function fallback() {
        text.select();
        try { if (document.execCommand('copy')) copied(); } catch (e) { /* the user can still select and copy */ }
    }

    copy.addEventListener('click', function () {
        if (navigator.clipboard && window.isSecureContext) {
            navigator.clipboard.writeText(text.value).then(copied, fallback);
        } else {
            fallback();
        }
    });

    if (navigator.share) {
        send.classList.remove('d-none');
        send.addEventListener('click', function () {
            navigator.share({ text: text.value }).catch(function () { /* cancelled */ });
        });
    }
});

// Confirm before sending (5d fix 2): a form with data-confirm="question" asks in a Bootstrap modal instead of the
// browser's own confirm box. Optional data-confirm-title and data-confirm-ok (the button text). Listens on the
// document, so rows added later by the live lists (page-capture-live.js) work too. Text is set with textContent.
(function () {
    var modal = null, pending = null;

    function box() {
        var el = document.getElementById('tlConfirm');
        if (el) return el;
        el = document.createElement('div');
        el.className = 'modal fade';
        el.id = 'tlConfirm';
        el.tabIndex = -1;
        el.setAttribute('aria-hidden', 'true');
        el.setAttribute('aria-labelledby', 'tlConfirmTitle');
        el.innerHTML =
            '<div class="modal-dialog modal-dialog-centered"><div class="modal-content">' +
            '<div class="modal-header"><h2 class="modal-title h5" id="tlConfirmTitle"></h2>' +
            '<button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="Close"></button></div>' +
            '<div class="modal-body"><p class="mb-0" data-confirm-text></p></div>' +
            '<div class="modal-footer"><button type="button" class="btn btn-outline-secondary" data-bs-dismiss="modal">Cancel</button>' +
            '<button type="button" class="btn btn-danger" data-confirm-yes></button></div>' +
            '</div></div>';
        document.body.appendChild(el);
        el.querySelector('[data-confirm-yes]').addEventListener('click', function () {
            var form = pending;
            pending = null;
            modal.hide();
            if (!form) return;
            form.dataset.confirmed = 'true';
            if (form.requestSubmit) form.requestSubmit(); else form.submit();
        });
        el.addEventListener('hidden.bs.modal', function () { pending = null; });
        modal = bootstrap.Modal.getOrCreateInstance(el);
        return el;
    }

    document.addEventListener('submit', function (e) {
        var form = e.target;
        if (!(form instanceof HTMLFormElement) || !form.hasAttribute('data-confirm')) return;
        if (form.dataset.confirmed === 'true') {
            delete form.dataset.confirmed;
            return;
        }
        e.preventDefault();
        var el = box();
        el.querySelector('#tlConfirmTitle').textContent = form.getAttribute('data-confirm-title') || 'Please confirm';
        el.querySelector('[data-confirm-text]').textContent = form.getAttribute('data-confirm');
        el.querySelector('[data-confirm-yes]').textContent = form.getAttribute('data-confirm-ok') || 'OK';
        pending = form;
        modal.show();
    });
})();
