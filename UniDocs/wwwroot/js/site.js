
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
