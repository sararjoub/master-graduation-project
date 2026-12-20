(() => {
    "use strict";
    if (typeof fetch !== "function" || typeof AbortController !== "function") return;
    const form = document.querySelector("form[data-admin-live-filter]");
    const results = document.querySelector("[data-admin-live-results]");
    if (!form || !results || form.method.toLowerCase() !== "get") return;

    const status = document.createElement("p");
    status.className = "admin-live-status";
    status.setAttribute("role", "status");
    status.hidden = true;
    status.dataset.noTranslate = "";
    form.after(status);
    form.classList.add("admin-live-ready");
    let timer;
    let request;
    const text = (en, ar) => document.documentElement.lang === "ar" ? ar : en;

    function nextUrl() {
        const current = new URL(location.href);
        const url = new URL(form.action, current);
        url.search = "";
        for (const [key, value] of new FormData(form)) {
            if (typeof value === "string" && value !== "") url.searchParams.append(key, value);
        }
        for (const key of ["lang", "theme", "wave"]) {
            if (current.searchParams.has(key)) url.searchParams.set(key, current.searchParams.get(key));
        }
        return url;
    }

    function refreshPreferenceLinks(url) {
        for (const link of document.querySelectorAll(".admin-sidebar [data-admin-preference]")) {
            const key = link.dataset.adminPreference;
            const value = new URL(link.href, location.href).searchParams.get(key);
            if (!value) continue;
            const target = new URL(url);
            target.searchParams.set(key, value);
            link.href = target.href;
        }
    }

    async function update() {
        const url = nextUrl();
        if (url.origin !== location.origin) return;
        const pending = new AbortController();
        request = pending;
        status.hidden = false;
        status.textContent = text("Updating results…", "جارٍ تحديث النتائج…");
        results.setAttribute("aria-busy", "true");

        try {
            const response = await fetch(url, { signal: pending.signal, cache: "no-store" });
            if (request !== pending) return;
            if (response.status === 401 || response.status === 403) {
                location.assign(url.href);
                return;
            }
            if (!response.ok) throw new Error("Admin results unavailable");
            const returned = new DOMParser().parseFromString(await response.text(), "text/html");
            if (request !== pending) return;
            const replacement = returned.querySelector("[data-admin-live-results]");
            if (!replacement) {
                if (response.redirected) {
                    location.assign(url.href);
                    return;
                }
                throw new Error("Admin results missing");
            }

            const resolvedUrl = new URL(response.url || url.href);
            if (resolvedUrl.origin !== location.origin) throw new Error("Unexpected Admin results origin");
            results.replaceChildren(...Array.from(replacement.childNodes));
            const localizedDates = results.querySelectorAll("[data-membership-date]");
            if (localizedDates.length) {
                const dateFormat = new Intl.DateTimeFormat(document.documentElement.lang === "ar" ? "ar" : "en", {
                    timeZone: "Asia/Amman", year: "numeric", month: "short", day: "numeric",
                    hour: "2-digit", minute: "2-digit", timeZoneName: "short"
                });
                for (const date of localizedDates) {
                    const field = date.querySelector("bdi");
                    const value = new Date(date.dateTime);
                    if (field && !Number.isNaN(value.valueOf())) field.textContent = dateFormat.format(value);
                }
            }
            window.SitePrefs?.translate?.(results);
            for (const link of results.querySelectorAll("a[href]")) {
                const href = link.getAttribute("href");
                if (!href || href.startsWith("#")) continue;
                const target = new URL(href, resolvedUrl);
                if (target.origin === location.origin) link.href = window.SitePrefs?.decorate?.(target.href) ?? target.href;
            }
            history.replaceState(history.state, "", resolvedUrl.href);
            refreshPreferenceLinks(resolvedUrl);
            status.textContent = text("Results updated.", "تم تحديث النتائج.");
        } catch {
            if (request !== pending) return;
            const retry = document.createElement("a");
            retry.href = url.href;
            retry.textContent = text("Retry", "أعد المحاولة");
            status.replaceChildren(text("Could not update the results. ", "تعذّر تحديث النتائج. "), retry);
        } finally {
            if (request === pending) {
                request = null;
                results.removeAttribute("aria-busy");
            }
        }
    }

    function schedule(delay) {
        clearTimeout(timer);
        if (request) {
            const previous = request;
            request = null;
            previous.abort();
        }
        timer = setTimeout(update, delay);
    }

    form.addEventListener("input", event => {
        if (!event.isComposing && event.target.matches("input[type=search],input[type=text]")) schedule(300);
    });
    form.addEventListener("compositionend", () => schedule(300));
    form.addEventListener("change", event => {
        if (event.target.matches("select,input[type=date]")) schedule(0);
    });
    form.addEventListener("submit", event => {
        event.preventDefault();
        schedule(0);
    });
})();
