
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
