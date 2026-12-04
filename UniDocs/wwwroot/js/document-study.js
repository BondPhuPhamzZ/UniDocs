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
    try {
        const response = await fetch(form.action, { method: 'POST', body: new FormData(form) });
        const isJson = response.headers.get('content-type')?.includes('application/json');
        const data = isJson ? await response.json() : null;
        const answer = data?.summary ?? (response.status === 429
            ? 'The reader is busy. Please try again shortly.' : 'Unable to read the document. Please try again.');
        if (response.ok) renderStudyAnswer(result, answer);
        else result.textContent = answer;

        for (const passage of data?.sources ?? []) {
            const item = document.createElement('li');
            const label = document.createElement('strong');
            label.textContent = passage.source;
            const excerpt = document.createElement('p');
            excerpt.textContent = passage.text;
            item.append(label, excerpt);
            list.append(item);
        }
        const sourceCount = list.children.length;
        sourceLabel.textContent = `Source passages (${sourceCount})`;
        sources.hidden = sourceCount === 0;
    } catch {
        result.textContent = 'Connection interrupted. Please try again.';
    } finally {
        button.disabled = false;
    }
});
