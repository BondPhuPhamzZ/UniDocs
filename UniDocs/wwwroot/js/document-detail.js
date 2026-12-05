document.querySelector('#downloadForm')?.addEventListener('submit', async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const button = form.querySelector('button');
    if (button.disabled) return;
    button.disabled = true;
    const status = document.querySelector('#downloadStatus');
    status.textContent = 'Preparing your download…';
    try {
        const response = await fetch(form.action, {
            method: 'POST', headers: { Accept: 'application/octet-stream' }, body: new FormData(form)
        });
        if (response.redirected) {
            window.location.assign(response.url);
            return;
        }
        if (response.status === 409) {
            status.textContent = 'You have no downloads left.';
            const modal = document.querySelector('#outOfCreditsModal');
            modal.addEventListener('hidden.bs.modal', () => button.focus(), { once: true });
            bootstrap.Modal.getOrCreateInstance(modal).show();
            return;
        }

        const count = response.headers.get('X-Document-Download-Count');
        const credits = response.headers.get('X-Document-Credits');
        if (!response.ok || count === null || credits === null) throw new Error();
        document.querySelector('#downloadCredits').textContent = credits;
        const headerCredits = document.querySelector('[data-header-credit-balance]');
        if (headerCredits) headerCredits.textContent = credits;
        const id = form.dataset.documentId;
        for (const element of document.querySelectorAll('[data-download-count]')) {
            if (element.dataset.downloadCount === id) element.textContent = count;
        }
        try { sessionStorage.setItem('unidocs-download-' + id, count); }
        catch { /* The visible count has already been updated. */ }

        const url = URL.createObjectURL(await response.blob());
        const link = document.createElement('a');
        link.href = url;
        link.download = form.dataset.filename;
        document.body.append(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
        status.textContent = 'Download started.';
    } catch {
        status.textContent = 'The download could not be completed. Check your connection.';
    } finally {
        button.disabled = false;
    }
});

document.querySelector('#reportDocumentForm')?.addEventListener('submit', async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const button = form.querySelector('button');
    const status = document.querySelector('#reportStatus');
    if (button.disabled) return;
    button.disabled = true;
    let submitted = false;
    try {
        const response = await fetch(form.action, {
            method: 'POST', headers: { Accept: 'application/json' }, body: new FormData(form)
        });
        if (response.redirected) {
            window.location.assign(response.url);
            return;
        }
        const data = await response.json();
        status.textContent = data.message;
        submitted = response.ok || response.status === 409;
        if (data.redirectUrl) window.location.assign(data.redirectUrl);
    } catch {
        status.textContent = 'Could not submit your report. Please try again.';
    } finally {
        button.disabled = submitted;
    }
});

document.querySelector('#favoriteForm').addEventListener('submit', async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const button = form.querySelector('button');
    if (button.disabled) return;
    button.disabled = true;
    const status = document.querySelector('#favoriteStatus');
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
        form.elements.saved.value = String(!data.saved);
        button.setAttribute('aria-pressed', String(data.saved));
        button.querySelector('[data-favorite-icon]').textContent = data.saved ? 'bookmark_added' : 'bookmark';
        status.textContent = data.message;
    } catch {
        status.textContent = 'Could not confirm your favorites. Please try again.';
    } finally {
        button.disabled = false;
    }
});
