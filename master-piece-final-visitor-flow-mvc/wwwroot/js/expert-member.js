(() => {
    const form = document.querySelector('[data-expert-form]');
    if (!form) return;
    form.querySelector(".validation-summary-errors")?.focus();
    for (const counter of form.querySelectorAll('output[for]')) {
        const field = document.getElementById(counter.getAttribute('for'));
        const update = () => { counter.textContent = `${field.value.length} / ${field.maxLength} characters`; };
        field.addEventListener('input', update);
        update();
    }
    const skill = form.querySelector('#expert-skill');
    const category = form.querySelector('#expert-category');
    const subcategory = form.querySelector('#expert-subcategory');
    const submit = form.querySelector('[data-expert-submit]');
    const summary = form.querySelector('[data-skill-summary]');
    const cv = form.querySelector('#expert-cv');
    const evidence = form.querySelector('#expert-evidence');
    const fileSummary = form.querySelector('[data-file-summary]');
    const sizeLabel = bytes => bytes < 1024 ? `${bytes} B` :
        bytes < 1048576 ? `${(bytes / 1024).toFixed(1)} KiB` : `${(bytes / 1048576).toFixed(2)} MiB`;
    const existing = [...form.querySelectorAll('[data-existing-skill]')];
    let busy = false;

    function refresh() {
        const selected = skill?.selectedOptions[0];
        if (skill) summary.textContent = selected?.dataset.name || 'Choose a teaching skill';
        for (const notice of existing) notice.hidden = notice.dataset.existingSkill !== skill?.value;
        const files = [...cv.files, ...evidence.files];
        const total = files.reduce((sum, file) => sum + file.size, 0);
        const errors = [];
        if (files.some(file => !/\.pdf$/i.test(file.name) || file.size === 0 || file.size > 5242880))
            errors.push('Select non-empty PDF files no larger than 5 MiB.');
        if (evidence.files.length > 3 || total > 20971520)
            errors.push('Choose up to three evidence PDFs and stay within 20 MiB total.');
        fileSummary.textContent = [`${files.length} selected · ${sizeLabel(total)} total`, ...errors].join(' ');
        submit.disabled = busy || submit.dataset.ready !== 'yes' ||
            (skill && (!skill.value || !!selected?.dataset.existing)) || errors.length > 0;
    }

    function filter(select, predicate) {
        for (const option of select.options) {
            option.hidden = !!option.value && !predicate(option);
            option.disabled = option.hidden;
        }
        if (select.selectedOptions[0]?.hidden) select.value = '';
    }

    if (skill) {
        for (const element of form.querySelectorAll('[data-expert-parent]')) element.hidden = false;
        for (const option of skill.options)
            if (option.dataset.name) option.textContent = option.dataset.name;
        category.value = skill.selectedOptions[0]?.dataset.category || '';
        subcategory.value = skill.selectedOptions[0]?.dataset.subcategory || '';
        const filterSkills = () => {
            filter(subcategory, option => !!category.value && option.dataset.category === category.value);
            filter(skill, option => !!subcategory.value && option.dataset.subcategory === subcategory.value);
            refresh();
        };
        category.addEventListener('change', () => { subcategory.value = ''; skill.value = ''; filterSkills(); });
        subcategory.addEventListener('change', () => { skill.value = ''; filterSkills(); });
        skill.addEventListener('change', refresh);
        filterSkills();
    }

    function renderFiles(input) {
        const container = form.querySelector(`[data-file-list="${input.id}"]`);
        container.replaceChildren();
        if (!input.files.length) return;
        const list = document.createElement('ul');
        for (const [index, file] of [...input.files].entries()) {
            const item = document.createElement('li');
            item.textContent = `${file.name} · ${sizeLabel(file.size)}`;
            const remove = document.createElement('button');
            remove.type = 'button';
            remove.className = 'btn btn-outline expert-file-remove';
            remove.textContent = 'Remove';
            remove.setAttribute('aria-label', `Remove ${file.name}`);
            remove.addEventListener('click', () => {
                if (typeof DataTransfer === 'function') {
                    const files = new DataTransfer();
                    [...input.files].forEach((selected, i) => { if (i !== index) files.items.add(selected); });
                    input.files = files.files;
                } else input.value = '';
                renderFiles(input);
                refresh();
                input.focus();
            });
            item.append(remove);
            list.append(item);
        }
        container.append(list);
    }

    for (const input of [cv, evidence]) input.addEventListener('change', () => { renderFiles(input); refresh(); });
    form.addEventListener('submit', event => {
        if (submit.disabled) { event.preventDefault(); return; }
        busy = true;
        submit.textContent = 'Submitting…';
        refresh();
    });
    window.addEventListener('pageshow', () => { busy = false; submit.textContent = 'Submit for review'; refresh(); });
    refresh();
})();
