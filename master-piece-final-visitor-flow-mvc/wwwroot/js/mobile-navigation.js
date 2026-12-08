(() => {
    const breakpoint = window.matchMedia('(max-width: 768px)');
    const menus = [...document.querySelectorAll('.navbar .navbar-container > .navbar-links, header.navbar .nav-container > nav')];
    const updateLanguage = [];
    for (const [index, links] of menus.entries()) {
        links.id ||= 'mobile-site-links-' + (index + 1);
        const toggle = document.createElement('button');
        toggle.type = 'button';
        toggle.className = 'mobile-nav-toggle';
        toggle.setAttribute('aria-controls', links.id);
        toggle.innerHTML = '<span aria-hidden="true">☰</span>';
        links.before(toggle);
        const label = () => toggle.setAttribute('aria-label',
            document.documentElement.lang === 'ar' ? 'القائمة الرئيسية' : 'Main navigation');
        updateLanguage.push(label);
        label();
        function set(open, restoreFocus = false) {
            links.classList.toggle('mobile-nav-open', open);
            toggle.setAttribute('aria-expanded', String(open));
            if (restoreFocus) toggle.focus();
        }
        set(false);
        toggle.addEventListener('click', () => set(toggle.getAttribute('aria-expanded') !== 'true'));
        links.addEventListener('click', event => { if (event.target.closest('a')) set(false); });
        const container = links.parentElement;
        container.addEventListener('keydown', event => {
            if (event.key !== 'Escape' || toggle.getAttribute('aria-expanded') !== 'true') return;
            event.preventDefault();
            set(false, true);
        });
        container.addEventListener('focusout', event => {
            if (!container.contains(event.relatedTarget)) set(false);
        });
        document.addEventListener('pointerdown', event => {
            if (!container.contains(event.target)) set(false);
        });
        breakpoint.addEventListener('change', () => set(false));
    }
    if (updateLanguage.length) new MutationObserver(() => updateLanguage.forEach(update => update()))
        .observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
})();

