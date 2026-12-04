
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
        const row = form.closest('tr');
        const body = row.parentElement;
        row.remove();
        status.textContent = body.rows.length ? data.message : "You haven't saved any favorite documents!";
    } catch {
        status.textContent = 'Could not remove this favorite. Please try again.';
    } finally {
        button.disabled = false;
    }
});
