function appendStudyInline(parent, text) {
    const marks = /`([^`\r\n]+)`|\*\*([^*\r\n]+)\*\*/g;
    let offset = 0;
    for (const match of text.matchAll(marks)) {
        parent.append(text.slice(offset, match.index));
        const element = document.createElement(match[1] === undefined ? 'strong' : 'code');
        element.textContent = match[1] ?? match[2];
        parent.append(element);
        offset = match.index + match[0].length;
    }
    parent.append(text.slice(offset));
}

function renderStudyAnswer(result, answer) {
    const fragment = document.createDocumentFragment();
    let list = null;
    let paragraph = null;
    for (const original of answer.split(/\r?\n/)) {
        const line = original.trim();
        if (!line) {
            list = paragraph = null;
            continue;
        }

        const bullet = line.match(/^(?:[-*+]|(\d{1,4})[.)])\s+(.+)$/);
        if (bullet) {
            paragraph = null;
            const type = bullet[1] === undefined ? 'UL' : 'OL';
            if (list?.tagName !== type) {
                list = document.createElement(type);
                if (type === 'OL') list.start = Number(bullet[1]);
                fragment.append(list);
            }
            const item = document.createElement('li');
            appendStudyInline(item, bullet[2]);
            list.append(item);
            continue;
        }

        if (list && /^\s{2,}/.test(original)) {
            list.lastElementChild.append(' ');
            appendStudyInline(list.lastElementChild, line);
            continue;
        }

        list = null;
        const heading = line.match(/^#{1,6}\s+(.+)$/);
        if (heading) {
            const title = document.createElement('h3');
            appendStudyInline(title, heading[1]);
            fragment.append(title);
            paragraph = null;
            continue;
        }

        if (paragraph) {
            paragraph.append(' ');
        } else {
            paragraph = document.createElement('p');
            fragment.append(paragraph);
        }
        appendStudyInline(paragraph, line);
    }
    result.replaceChildren(fragment);
}

function renderStudySource(passage) {
    const item = document.createElement('li');
    const label = document.createElement('strong');
    label.textContent = passage.source;
    item.append(label);

    if (passage.needsVerification) {
        const notice = document.createElement('span');
        notice.className = 'd-block text-muted small';
        notice.textContent = 'OCR may be inaccurate. Check the original.';
        item.append(notice);
    }

    const excerpt = document.createElement('p');
    excerpt.className = 'study-source-excerpt mb-1';
    if (passage.text.length > 420) {
        excerpt.textContent = passage.text.slice(0, 420).trimEnd() + '…';
        const full = document.createElement('details');
        const title = document.createElement('summary');
        title.textContent = 'Show full excerpt';
        const text = document.createElement('p');
        text.className = 'study-source-excerpt mb-0';
        text.textContent = passage.text;
        full.append(title, text);
        item.append(excerpt, full);
        full.addEventListener('toggle', () => { excerpt.hidden = full.open; });
    } else {
        excerpt.textContent = passage.text;
        item.append(excerpt);
    }

    if (passage.previewUrl) {
        const preview = document.createElement('details');
        const title = document.createElement('summary');
        title.textContent = 'View source image';
        const status = document.createElement('span');
        status.setAttribute('role', 'status');
        status.className = 'small text-muted';
        const image = document.createElement('img');
        image.alt = 'Original PDF excerpt · ' + passage.source;
        image.className = 'study-source-image';
        image.hidden = true;
        const openImage = document.createElement('a');
        openImage.href = passage.previewUrl;
        openImage.target = '_blank';
        openImage.rel = 'noopener';
        openImage.title = 'Open source image at full size';
        openImage.append(image);
        image.addEventListener('load', () => { status.textContent = ''; image.hidden = false; });
        image.addEventListener('error', () => {
            image.removeAttribute('src');
            image.hidden = true;
            status.textContent = 'Image unavailable. Close and reopen to retry.';
        });
        preview.append(title, status, openImage);
        preview.addEventListener('toggle', () => {
            if (!preview.open || image.hasAttribute('src')) return;
            status.textContent = 'Loading source image…';
            image.src = passage.previewUrl;
        });
        item.append(preview);
    }

    return item;
}

function pauseStudyButton(button, seconds) {
    const label = button.textContent;
    const until = Date.now() + seconds * 1000;
    const refresh = () => {
        const remaining = Math.ceil((until - Date.now()) / 1000);
        if (remaining <= 0) {
            button.textContent = label;
            button.disabled = false;
            return;
        }
        button.textContent = remaining >= 60
            ? `Try again in ${Math.ceil(remaining / 60)} min`
            : `Try again in ${remaining}s`;
        setTimeout(refresh, 1000);
    };
    refresh();
}

document.querySelector('#studyForm')?.addEventListener('submit', async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const button = form.querySelector('button');
    if (button.disabled) return;
    const result = document.querySelector('#studyResult');
    const sources = document.querySelector('#studySources');
    const sourceLabel = sources.querySelector('summary');
    const list = sources.querySelector('ol');
    button.disabled = true;
    result.textContent = 'Reading the document…';
    sources.open = false;
    sources.hidden = true;
    list.replaceChildren();
    let retryAfter = 0;
    try {
        const response = await fetch(form.action, { method: 'POST', body: new FormData(form) });
        if (response.status === 429 || response.status === 503)
            retryAfter = Number(response.headers.get('Retry-After')) || 0;
        const isJson = response.headers.get('content-type')?.includes('application/json');
        const data = isJson ? await response.json() : null;
        const answer = data?.summary ?? (response.status === 429
            ? 'The reader is busy. Please try again shortly.' : 'Unable to read the document. Please try again.');
        if (response.ok) renderStudyAnswer(result, answer);
        else result.textContent = answer;

        for (const passage of data?.sources ?? []) list.append(renderStudySource(passage));
        const sourceCount = list.children.length;
        sourceLabel.textContent = `Source passages (${sourceCount})`;
        sources.hidden = sourceCount === 0;
    } catch {
        result.textContent = 'Connection interrupted. Please try again.';
    } finally {
        if (Number.isFinite(retryAfter) && retryAfter > 0) pauseStudyButton(button, retryAfter);
        else button.disabled = false;
    }
});
