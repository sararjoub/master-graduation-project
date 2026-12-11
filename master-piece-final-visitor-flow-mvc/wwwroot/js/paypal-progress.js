document.querySelectorAll('[data-paypal-flow]').forEach(flow => {
    const forms = flow.querySelectorAll('form[data-paypal-busy]');
    const buttons = flow.querySelectorAll('form[data-paypal-busy] button[type="submit"]');
    const live = flow.querySelector('[data-paypal-feedback]');
    let submitting = false;

    forms.forEach(form => form.addEventListener('submit', event => {
        if (event.defaultPrevented) return;
        if (submitting) {
            event.preventDefault();
            return;
        }

        submitting = true;
        form.setAttribute('aria-busy', 'true');
        buttons.forEach(button => button.disabled = true);
        live.hidden = false;
        live.querySelector('span:last-child').textContent = form.dataset.paypalBusy;
    }));

    window.addEventListener('pageshow', () => {
        submitting = false;
        forms.forEach(form => form.removeAttribute('aria-busy'));
        buttons.forEach(button => button.disabled = false);
        live.hidden = true;
    });
});

