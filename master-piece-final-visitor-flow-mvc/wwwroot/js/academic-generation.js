(() => {
    const form = document.querySelector('#academic-setup, [data-academic-generate]');
    if (!form) return;
    const category = form.elements.CategoryId;
    const subcategory = form.elements.SubCategoryId;
    const loading = document.querySelector('#academic-wait');
    const submit = form.querySelector('[type="submit"]');
    const enabled = !submit.disabled;
    function filter() {
        for (const option of subcategory.options) {
            option.hidden = !!option.value && option.dataset.category !== category.value;
            option.disabled = option.hidden;
        }
        if (subcategory.selectedOptions[0]?.disabled) subcategory.value = '';
    }
    if (category && subcategory) {
        category.addEventListener('change', filter);
        filter();
        const shortcuts = form.querySelector('.academic-shortcuts');
        const hours = form.elements.WeeklyHours;
        shortcuts.hidden = false;
        function showSelectedHours() {
            for (const button of shortcuts.querySelectorAll('button'))
                button.setAttribute('aria-pressed', String(button.dataset.hours === hours.value));
        }
        shortcuts.addEventListener('click', event => {
            const button = event.target.closest('[data-hours]');
            if (!button) return;
            hours.value = button.dataset.hours;
            showSelectedHours();
        });
        hours.addEventListener('input', showSelectedHours);
        showSelectedHours();
    }
    form.addEventListener('submit', event => {
        if (!enabled || !loading.hidden) { event.preventDefault(); return; }
        form.elements.lang.value = document.documentElement.lang;
        form.elements.theme.value = document.documentElement.dataset.theme || '';
        form.elements.wave.value = document.documentElement.dataset.wave || '';
        loading.hidden = false;
        form.setAttribute('aria-busy', 'true');
        submit.disabled = true;
    });
    window.addEventListener('pageshow', () => {
        loading.hidden = true;
        form.removeAttribute('aria-busy');
        submit.disabled = !enabled;
    });
})();
