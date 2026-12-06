document.addEventListener('click', event => {
    if (!(event.target instanceof Element)) return;
    const opener = event.target.closest('[data-dialog-open]');
    if (opener) {
        const dialog = document.getElementById(opener.dataset.dialogOpen);
        if (dialog instanceof HTMLDialogElement && !dialog.open) {
            dialog.addEventListener('close', () => opener.focus(), { once: true });
            dialog.showModal();
        }
        return;
    }

    const closer = event.target.closest('[data-dialog-close]');
    if (closer) {
        closer.closest('dialog')?.close();
        return;
    }

    const dismiss = event.target.closest('[data-dismiss-notice]');
    if (dismiss) dismiss.closest('[data-notice]')?.remove();
});

const profileTabs = document.querySelector('#profileTabs');
if (profileTabs) {
    const tabs = Array.from(profileTabs.querySelectorAll('[role=tab]'));
    const selectTab = tab => {
        for (const item of tabs) {
            const selected = item === tab;
            item.setAttribute('aria-selected', String(selected));
            item.tabIndex = selected ? 0 : -1;
            document.getElementById(item.getAttribute('aria-controls')).hidden = !selected;
        }
    };

    profileTabs.addEventListener('click', event => {
        const tab = event.target.closest('[role=tab]');
        if (tabs.includes(tab)) selectTab(tab);
    });

    profileTabs.addEventListener('keydown', event => {
        const current = tabs.indexOf(event.target);
        if (current === -1) return;

        let next;
        switch (event.key) {
            case 'ArrowRight':
                next = (current + 1) % tabs.length;
                break;
            case 'ArrowLeft':
                next = (current - 1 + tabs.length) % tabs.length;
                break;
            case 'Home':
                next = 0;
                break;
            case 'End':
                next = tabs.length - 1;
                break;
            default:
                return;
        }

        event.preventDefault();
        selectTab(tabs[next]);
        tabs[next].focus();
    });
}


window.addEventListener('pageshow', () => {
    for (const count of document.querySelectorAll('[data-download-count]')) {
        try {
            const last = sessionStorage.getItem('unidocs-download-' + count.dataset.downloadCount);
            if (last !== null && Number(last) > Number(count.textContent)) count.textContent = last;
        } catch {
            // Storage may be unavailable in browser privacy modes.
        }
    }
});

document.querySelector('#tab-saved')?.addEventListener('submit', async event => {
    const form = event.target;
    if (!form.matches('[data-remove-favorite]')) return;
    event.preventDefault();
    const button = form.querySelector('button');
    const status = document.querySelector('#savedListStatus');
    if (button.disabled) return;
    button.disabled = true;
    try {
        const response = await fetch(form.action, {
            method: 'POST', headers: { Accept: 'application/json' }, body: new FormData(form)
        });
        if (response.redirected) {
            window.location.assign(response.url);
            return;
        }
        if (!response.ok) throw new Error();
        const data = await response.json();
        if (data.saved !== false) throw new Error();
        const body = form.closest('tbody');
        const documentId = form.elements.documentId.value;
        for (const item of body.querySelectorAll('[data-remove-favorite]')) {
            if (item.elements.documentId.value === documentId) item.closest('tr').remove();
        }
        const remaining = body.rows.length;
        document.querySelector('#savedDocumentCount').textContent = '(' + remaining + ')';
        const savedTotal = document.querySelector('[data-profile-saved-total]');
        if (savedTotal) savedTotal.textContent = remaining;
        status.textContent = remaining ? data.message : "You haven't saved any favorite documents!";
    } catch {
        status.textContent = 'Could not remove this favorite. Please try again.';
    } finally {
        button.disabled = false;
    }
});
