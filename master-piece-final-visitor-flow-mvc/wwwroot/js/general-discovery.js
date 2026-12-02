(() => {
    const form = document.querySelector('[data-live-discovery]');
    if (!form) return;

    const results = document.querySelector('[data-discovery-results]');
    const status = document.querySelector('[data-discovery-status]');
    const skill = form.elements.skillId;
    let pending;
    let timer;

    function filterUrl() {
        const url = new URL(form.action);
        for (const [key, value] of new FormData(form)) {
            if (value) url.searchParams.set(key, value);
        }
        return url;
    }

    async function load(url) {
        const request = new AbortController();
        pending = request;
        status.hidden = true;
        results.setAttribute('aria-busy', 'true');

        try {
            const response = await fetch(url, { signal: request.signal });
            if (response.redirected) {
                window.location.assign(response.url);
                return;
            }
            if (!response.ok) throw new Error('Search failed');

            const page = new DOMParser().parseFromString(await response.text(), 'text/html');
            if (request.signal.aborted) return;
            const updated = page.querySelector('[data-discovery-results]');
            const updatedSkill = page.querySelector('#partner-skill');
            if (!updated || !updatedSkill) throw new Error('Search results unavailable');
            skill.replaceChildren(...updatedSkill.children);
            skill.value = updatedSkill.value;
            results.replaceChildren(...updated.children);
            history.replaceState(null, '', url);
            status.textContent = 'Search results updated.';
            status.hidden = false;
            status.classList.add('visually-hidden');
        } catch (error) {
            if (request.signal.aborted) return;
            status.textContent = 'Could not update results. Try again.';
            status.hidden = false;
            status.classList.remove('visually-hidden');
        } finally {
            if (pending === request) results.removeAttribute('aria-busy');
        }
    }

    function schedule(delay) {
        clearTimeout(timer);
        pending?.abort();
        timer = setTimeout(() => load(filterUrl()), delay);
    }

    form.elements.search.addEventListener('input', () => schedule(280));
    form.addEventListener('change', event => {
        if (!event.target.matches('select')) return;
        if (event.target === form.elements.categoryId) skill.value = '';
        schedule(0);
    });
    form.addEventListener('submit', event => {
        event.preventDefault();
        schedule(0);
    });
})();
