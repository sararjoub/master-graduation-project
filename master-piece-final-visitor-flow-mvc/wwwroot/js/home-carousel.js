document.addEventListener('DOMContentLoaded', async () => {
    const section = document.getElementById('categorie');
    if (!section) return;

    const template = section.querySelector('#home-category-card');
    const carousel = section.querySelector('.category-carousel');
    const track = carousel.querySelector('.category-grid');
    const notice = section.querySelector('.category-load-status');
    const fallback = section.querySelector('.category-catalogue-fallback');
    notice.hidden = false;
    const images = new Map([
        ['languages-education', 'education.jpg'],
        ['technology', 'technology.jpg'],
        ['design-creative', 'handmade.jpg'],
        ['media-lifestyle', 'entertainment.jpg'],
        ['business', 'business.jpg'],
        ['health-wellness', 'health-fitness.jpg']
    ]);

    try {
        const catalogueUrl = new URL(section.dataset.catalogueUrl, location.href);
        const response = await fetch(catalogueUrl, { headers: { Accept: 'text/html' } });
        if (!response.ok) throw new Error('Catalogue unavailable');
        const catalogue = document.createElement('template');
        catalogue.innerHTML = await response.text();
        const entries = catalogue.content.querySelector('#categoriesGrid');
        if (!entries) throw new Error('Catalogue missing');

        const featuredOrder = new Map([
            ['technology', 0],
            ['languages-education', 1],
            ['design-creative', 2]
        ]);
        const rank = entry => featuredOrder.get(entry.dataset.name) ?? featuredOrder.size;
        const orderedEntries = [...entries.querySelectorAll('a[data-name][href]')]
            .sort((first, second) => rank(first) - rank(second));

        const cards = document.createDocumentFragment();
        for (const entry of orderedEntries) {
            const slug = entry.dataset.name;
            const name = entry.querySelector('.catalogue-name-en')?.textContent.trim();
            const arabic = entry.querySelector('.catalogue-name-ar')?.textContent.trim() || name;
            const url = new URL(entry.getAttribute('href'), catalogueUrl);
            if (!name || url.origin !== location.origin || url.searchParams.get('slug') !== slug) continue;

            const card = template.content.firstElementChild.cloneNode(true);
            const title = card.querySelector('h3');
            const action = card.querySelector('.category-action-label');
            const number = cards.childElementCount + 1;
            title.id = 'home-category-name-' + number;
            action.id = 'home-category-action-' + number;
            title.querySelector('.catalogue-name-en').textContent = name;
            title.querySelector('.catalogue-name-ar').textContent = arabic;
            card.setAttribute('aria-labelledby', action.id + ' ' + title.id);
            card.href = window.SitePrefs?.decorate(url.href) ?? url.href;

            const media = card.querySelector('.category-media');
            const image = media.querySelector('img');
            const imageFallback = media.querySelector('.category-image-fallback');
            imageFallback.textContent = entry.querySelector('.category-icon')?.textContent.trim() || '◇';
            const source = images.get(slug);
            if (source) {
                media.dataset.image = slug;
                image.addEventListener('error', () => {
                    image.hidden = true;
                    imageFallback.hidden = false;
                }, { once: true });
                image.src = new URL(source, new URL(section.dataset.categoryImages, location.href)).href;
                image.hidden = false;
                imageFallback.hidden = true;
            }
            cards.append(card);
        }

        if (!cards.childElementCount) {
            notice.textContent = 'No categories are available right now.';
            fallback.hidden = false;
            return;
        }

        track.append(cards);
        window.SitePrefs?.translate?.(track);
        carousel.hidden = false;
        notice.hidden = true;
        setupCategoryCarousel(carousel, track);
    } catch {
        notice.textContent = 'Categories could not load here.';
        fallback.hidden = false;
    }
});

function setupCategoryCarousel(carousel, track) {
    const cards = [...track.querySelectorAll('.category-card')];
    const controls = carousel.querySelector('.category-carousel-controls');
    const previous = controls.querySelector('[data-carousel-prev]');
    const next = controls.querySelector('[data-carousel-next]');
    const dots = controls.querySelector('.category-carousel-dots');
    const status = controls.querySelector('.category-carousel-position');
    const reduced = matchMedia('(prefers-reduced-motion: reduce)');
    let visible = 1;
    let pageStarts = [];
    let drag = null;
    let suppressClick = false;
    let frame = 0;
    let index = 0;

    const rtl = () => getComputedStyle(track).direction === 'rtl';

    function distanceTo(card) {
        const rect = card.getBoundingClientRect();
        const bounds = track.getBoundingClientRect();
        const padding = parseFloat(getComputedStyle(track).scrollPaddingInlineStart) || 0;
        return rtl() ? rect.right - bounds.right + padding : rect.left - bounds.left - padding;
    }

    function firstVisible() {
        const maxStart = Math.max(0, cards.length - visible);
        let best = 0;
        let distance = Infinity;
        for (let i = 0; i <= maxStart; i++) {
            const delta = Math.abs(distanceTo(cards[i]));
            if (delta < distance) {
                best = i;
                distance = delta;
            }
        }
        return best;
    }

    function pageFor(first) {
        return pageStarts.reduce((best, start, page) =>
            Math.abs(start - first) < Math.abs(pageStarts[best] - first) ? page : best, 0);
    }

    function update() {
        index = firstVisible();
        previous.disabled = index === 0;
        next.disabled = index >= pageStarts.at(-1);
        previous.firstElementChild.textContent = rtl() ? '→' : '←';
        next.firstElementChild.textContent = rtl() ? '←' : '→';
        status.textContent = (index + 1) + '–' + Math.min(cards.length, index + visible) + ' / ' + cards.length;
        const active = pageFor(index);
        [...dots.children].forEach((dot, i) => {
            dot.setAttribute('aria-current', String(i === active));
            const label = document.documentElement.lang === 'ar'
                ? 'صفحة التصنيفات ' + (i + 1) + ' من ' + pageStarts.length
                : 'Category page ' + (i + 1) + ' of ' + pageStarts.length;
            if (dot.getAttribute('aria-label') !== label) dot.setAttribute('aria-label', label);
        });
    }

    function move(target, immediate = false) {
        const card = cards[Math.max(0, Math.min(cards.length - visible, target))];
        if (card) track.scrollBy({
            left: distanceTo(card),
            behavior: immediate || reduced.matches ? 'instant' : 'smooth'
        });
        update();
    }

    function resize() {
        const perView = Math.min(cards.length, Number(getComputedStyle(carousel).getPropertyValue('--visible')) || 3);
        if (visible !== perView || !pageStarts.length) {
            visible = perView;
            const pages = Math.ceil(cards.length / visible);
            pageStarts = Array.from({ length: pages }, (_, i) => Math.min(cards.length - visible, i * visible));
            dots.replaceChildren();
            for (const target of pageStarts) {
                const button = document.createElement('button');
                button.type = 'button';
                button.setAttribute('aria-controls', track.id);
                button.addEventListener('click', () => move(target));
                dots.append(button);
            }
            controls.hidden = pages <= 1;
        }
        move(index, true);
    }

    previous.addEventListener('click', () => move(pageStarts.findLast(start => start < index) ?? 0));
    next.addEventListener('click', () => move(pageStarts.find(start => start > index) ?? pageStarts.at(-1)));
    track.addEventListener('scroll', () => {
        if (!frame) frame = requestAnimationFrame(() => { frame = 0; update(); });
    }, { passive: true });
    track.addEventListener('keydown', event => {
        const focused = cards.indexOf(document.activeElement);
        const start = focused >= 0 ? focused : index;
        let target;
        if (event.key === 'ArrowRight') target = start + (rtl() ? -1 : 1);
        else if (event.key === 'ArrowLeft') target = start + (rtl() ? 1 : -1);
        else if (event.key === 'Home') target = 0;
        else if (event.key === 'End') target = cards.length - 1;
        else return;
        event.preventDefault();
        target = Math.max(0, Math.min(cards.length - 1, target));
        if (focused >= 0) cards[target].focus();
        else move(target);
    });
    for (const card of cards) {
        card.addEventListener('focus', () =>
            card.scrollIntoView({ inline: 'nearest', block: 'nearest', behavior: reduced.matches ? 'instant' : 'smooth' }));
    }

    track.addEventListener('pointerdown', event => {
        if (event.pointerType !== 'mouse' || event.button !== 0) return;
        drag = { x: event.clientX, scroll: track.scrollLeft, id: event.pointerId, moved: false };
        suppressClick = false;
    });
    track.addEventListener('pointermove', event => {
        if (!drag) return;
        const delta = event.clientX - drag.x;
        if (!drag.moved && Math.abs(delta) > 7) {
            drag.moved = true;
            track.classList.add('is-dragging');
            track.setPointerCapture(drag.id);
        }
        if (drag.moved) {
            event.preventDefault();
            track.scrollLeft = drag.scroll - delta;
        }
    });
    function finishDrag() {
        if (!drag) return;
        const { moved, id } = drag;
        drag = null;
        track.classList.remove('is-dragging');
        if (track.hasPointerCapture(id)) track.releasePointerCapture(id);
        if (!moved) return;
        suppressClick = true;
        move(firstVisible());
        setTimeout(() => { suppressClick = false; }, 250);
    }
    track.addEventListener('pointerup', finishDrag);
    track.addEventListener('pointercancel', finishDrag);
    track.addEventListener('pointerleave', () => { if (drag && !drag.moved) finishDrag(); });
    track.addEventListener('click', event => {
        if (suppressClick) {
            event.preventDefault();
            event.stopImmediatePropagation();
        }
    }, true);
    track.addEventListener('dragstart', event => event.preventDefault());

    new ResizeObserver(resize).observe(track);
    new MutationObserver(() => move(index, true)).observe(document.documentElement, {
        attributes: true, attributeFilter: ['dir']
    });
    resize();
}
