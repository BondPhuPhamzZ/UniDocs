function showDocumentCover(image) {
    if (image.naturalWidth > 0) image.classList.add('loaded');
}

document.addEventListener('load', event => {
    if (event.target instanceof HTMLImageElement && event.target.classList.contains('document-card-image')) {
        showDocumentCover(event.target);
    }
}, true);

document.querySelectorAll('.document-card-image').forEach(showDocumentCover);
