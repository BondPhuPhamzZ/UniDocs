document.querySelector('#studyForm')?.addEventListener('submit', async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const button = form.querySelector('button');
    if (button.disabled) return;
    const result = document.querySelector('#studyResult');
    const sources = document.querySelector('#studySources');
    const list = sources.querySelector('ol');
    button.disabled = true;
    result.textContent = 'Reading the document…';
    sources.hidden = true;
    list.replaceChildren();
    try {
        const response = await fetch(form.action, { method: 'POST', body: new FormData(form) });
        const isJson = response.headers.get('content-type')?.includes('application/json');
        const data = isJson ? await response.json() : null;
        result.innerText = data?.summary ?? (response.status === 429
            ? 'The reader is busy. Please try again shortly.' : 'Unable to read the document. Please try again.');
        for (const passage of data?.sources ?? []) {
            const item = document.createElement('li');
            item.textContent = passage.source + ' — ' + passage.text;
            list.append(item);
        }
        sources.hidden = !list.children.length;
    } catch {
        result.textContent = 'Connection interrupted. Please try again.';
    } finally {
        button.disabled = false;
    }
});
