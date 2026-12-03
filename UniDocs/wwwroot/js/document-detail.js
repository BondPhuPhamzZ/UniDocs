document.querySelector('#previewPdf')?.addEventListener('click', event => {
    const button = event.currentTarget;
    const frame = document.createElement('iframe');
    frame.title = 'PDF preview';
    frame.width = '100%';
    frame.height = '900';
    frame.className = 'border-0 d-block';
    frame.src = button.dataset.url;
    button.parentElement.replaceWith(frame);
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
        button.querySelector('i').className = data.saved ? 'bi bi-heart-fill' : 'bi bi-heart';
        status.textContent = data.message;
    } catch {
        status.textContent = 'Could not confirm your favorites. Please try again.';
    } finally {
        button.disabled = false;
    }
});
