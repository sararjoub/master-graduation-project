/* Runs before paint. Preferences live in the URL only, never browser storage. */
(function () {
    'use strict';
    const root = new URL('../', document.currentScript.src);
    const initial = new URLSearchParams(location.search);
    const prefs = {
        lang: initial.get('lang') === 'ar' ? 'ar' : 'en',
        theme: initial.get('theme') === 'dark' ? 'dark' : 'light',
        wave: initial.get('wave') !== 'off'
    };
    const html = document.documentElement;
    html.lang = prefs.lang;
    html.dir = prefs.lang === 'ar' ? 'rtl' : 'ltr';
    html.dataset.theme = prefs.theme;
    html.dataset.wave = prefs.wave ? 'on' : 'off';

    const sameSite = url => url.origin === root.origin && url.pathname.startsWith(root.pathname);
    const localPath = url => url.pathname.slice(root.pathname.length).replace(/\/$/, '');
    const isPage = url => sameSite(url) && (/\.html$/i.test(localPath(url)) ||
        /^(?:Admin\/)?[a-z][a-z0-9]*\/[a-z][a-z0-9]*(?:\/\d+)?$/i.test(localPath(url)));
    const isAdminPage = url => /^Admin\//i.test(localPath(url));
    const isAccountEntry = url => /^(?:Account\/(?:Login|Signup)|(?:login|signup)\.html)$/i.test(localPath(url));
    const excludesGoal = url => /^(?:Home\/Index|Account\/(?:Login|Signup|VerifyEmail|Welcome)|(?:home|login|signup|verify-email|welcome)\.html)$/i.test(localPath(url));

    function decorate(value) {
        const url = new URL(value, location.href);
        if (!isPage(url) && !(sameSite(url) && url.pathname === location.pathname)) return url.href;
        const current = new URLSearchParams(location.search);
        if (!isAdminPage(url)) {
            if (!excludesGoal(url) && current.has('goal') && !url.searchParams.has('goal')) {
                for (const key of ['goal', 'level', 'time', 'known', 'completed']) {
                    if (current.has(key)) url.searchParams.set(key, current.get(key));
                }
            }
            if (isAccountEntry(url)) url.searchParams.set('mode', 'guest');
            else if (!url.searchParams.has('mode') && current.get('mode') === 'member') {
                url.searchParams.set('mode', 'member');
            }
        }
        url.searchParams.set('lang', prefs.lang);
        url.searchParams.set('theme', prefs.theme);
        url.searchParams.set('wave', prefs.wave ? 'on' : 'off');
        return url.href;
    }

    window.SitePrefs = {
        prefs, root, isPage, isAdminPage, isAccountEntry, decorate,
        sourceText(element) { return element?.textContent || ''; },
        navigate(value) { location.assign(decorate(value)); }
    };
})();
