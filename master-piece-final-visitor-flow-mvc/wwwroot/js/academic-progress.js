for (const form of document.querySelectorAll('.timeline-assessment')) {
    const confirmation = form.querySelector('input[type="checkbox"]');
    const submit = form.querySelector('button[type="submit"]');
    const update = () => { submit.disabled = !confirmation.checked; };
    confirmation.addEventListener('change', update);
    window.addEventListener('pageshow', update);
    update();
}
