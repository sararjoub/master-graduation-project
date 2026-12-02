for (const form of document.querySelectorAll('[data-manage-skills]')) {
    const category = form.querySelector('[data-category]');
    const subcategory = form.querySelector('[data-subcategory]');
    const skill = form.querySelector('[name=SkillId]');
    for (const parent of form.querySelectorAll('[data-parent]')) parent.hidden = false;
    for (const item of skill.options) if (item.dataset.name) item.textContent = item.dataset.name;
    const filter = (select, field, value) => {
        for (const option of select.options) {
            option.hidden = option.disabled = !!option.value && (!value || option.dataset[field] !== value);
        }
        if (select.selectedOptions[0]?.disabled) select.value = '';
    };
    const update = () => {
        filter(subcategory, 'category', category.value);
        filter(skill, 'subcategory', subcategory.value);
    };
    category.addEventListener('change', update);
    subcategory.addEventListener('change', update);
    update();
}
