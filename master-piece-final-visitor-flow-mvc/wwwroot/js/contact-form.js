const contactForm = document.querySelector('[data-contact-form]');
if (contactForm) {
    const message = contactForm.querySelector('textarea');
    const counter = contactForm.querySelector('[data-contact-count]');
    const send = contactForm.querySelector('[data-contact-send]');
    const sending = contactForm.querySelector('[data-contact-sending]');

    function updateCounter() {
        counter.textContent = `${message.value.length} / ${message.maxLength}`;
    }

    function localizeControls() {
        const ar = document.documentElement.lang === 'ar';
        for (const field of contactForm.querySelectorAll('[data-placeholder-en]'))
            field.placeholder = ar ? field.dataset.placeholderAr : field.dataset.placeholderEn;
        for (const option of contactForm.querySelectorAll('[data-option-en]'))
            option.textContent = ar ? option.dataset.optionAr : option.dataset.optionEn;
    }

    message.addEventListener('input', updateCounter);
    new MutationObserver(localizeControls).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
    contactForm.addEventListener('submit', event => {
        if (send.disabled) {
            event.preventDefault();
            return;
        }
        const action = new URL(contactForm.action);
        action.searchParams.set('lang', document.documentElement.lang === 'ar' ? 'ar' : 'en');
        action.searchParams.set('theme', document.documentElement.dataset.theme ?? 'light');
        action.searchParams.set('wave', document.documentElement.dataset.wave ?? 'on');
        contactForm.action = action.href;
        send.disabled = true;
        sending.hidden = false;
    });
    window.addEventListener('pageshow', () => {
        send.disabled = false;
        sending.hidden = true;
    });
    document.querySelector('[data-contact-feedback]:not(.validation-summary-valid)')?.focus();
    localizeControls();
    updateCounter();
}
