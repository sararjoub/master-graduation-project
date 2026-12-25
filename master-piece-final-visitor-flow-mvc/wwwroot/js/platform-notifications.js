(() => {
    "use strict";
    const widget = document.querySelector("[data-platform-notifications]");
    if (!widget) return;
    const toggle = widget.querySelector("[data-notification-toggle]");
    const panel = widget.querySelector(".platform-notifications__panel");
    const badge = widget.querySelector("[data-notification-badge]");
    const status = widget.querySelector("[data-notification-status]");
    const list = widget.querySelector("[data-notification-list]");
    const filters = [...widget.querySelectorAll("[data-notification-filter]")];
    const all = widget.querySelector("[data-notification-read-all]");
    const csrf = widget.querySelector("[data-notification-token] input[name='__RequestVerificationToken']");
    if (!csrf) return;

    const labels = widget.dataset;
    const paths = {
        users: "M16 20v-2a4 4 0 0 0-4-4H7a4 4 0 0 0-4 4v2m19 0v-2a4 4 0 0 0-3-4M12 6a3.5 3.5 0 1 1-7 0 3.5 3.5 0 0 1 7 0m5-3a3.5 3.5 0 0 1 0 7",
        calendar: "M5 5h14a2 2 0 0 1 2 2v13H3V7a2 2 0 0 1 2-2m2-2v4m10-4v4M3 10h18m-12 5 2 2 4-4",
        video: "M14 9l6-3v12l-6-3M4 6h10v12H4z",
        star: "m12 3 2.8 5.7 6.2.9-4.5 4.4 1 6.2-5.5-2.9-5.5 2.9 1-6.2L3 9.6l6.2-.9z",
        badge: "m12 2 2.4 2 3.2.1 1 3 2.5 2-1 3 1 3-2.5 2-1 3-3.2.1-2.4 2-2.4-2-3.2-.1-1-3L3 15l1-3-1-3 2.4-2 1-3 3.2-.1zM8 12l2.5 2.5 5-5",
        card: "M3 6h18v12H3zm0 4h18m-14 4h4",
        inbox: "M4 5h16l2 11v4H2v-4zm-2 11h6l2 2h4l2-2h6",
        bell: "M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9m-8 12a2 2 0 0 0 4 0"
    };
    const relative = new Intl.RelativeTimeFormat(labels.lang, { numeric: "auto" });
    const absolute = new Intl.DateTimeFormat(labels.lang, { month: "short", day: "numeric", timeZone: "Asia/Amman" });
    let unread = false;
    let expired = false;
    let reply;
    let visibleSignature;
    let writing = false;

    function url(action, query = {}) {
        const params = new URLSearchParams({ lang: labels.lang, theme: labels.theme, wave: labels.wave, ...query });
        return widget.dataset.root + "/" + action + "?" + params;
    }

    function element(tag, classes, content) {
        const node = document.createElement(tag);
        if (classes) node.className = classes;
        if (content) node.textContent = content;
        return node;
    }

    function token(form, name, value) {
        const input = document.createElement("input");
        input.type = "hidden";
        input.name = name;
        input.value = value;
        form.append(input);
    }

    function icon(name) {
        const tile = element("span", "platform-notifications__icon");
        const namespace = "http://www.w3.org/2000/svg";
        const svg = document.createElementNS(namespace, "svg");
        svg.setAttribute("viewBox", "0 0 24 24");
        svg.setAttribute("aria-hidden", "true");
        const path = document.createElementNS(namespace, "path");
        path.setAttribute("d", Object.hasOwn(paths, name) ? paths[name] : paths.bell);
        svg.append(path);
        tile.append(svg);
        return tile;
    }

    function setCount(count) {
        badge.hidden = count === 0;
        badge.textContent = count > 99 ? "99+" : count.toLocaleString(labels.lang);
        toggle.setAttribute("aria-label", count ? labels.unreadLabel + " (" + count.toLocaleString(labels.lang) + ")" : labels.label);
        all.disabled = count === 0 || writing;
    }

    function timeLabel(value) {
        const time = new Date(value);
        const delta = Math.max(0, (Date.now() - time.getTime()) / 1000);
        if (delta >= 7 * 86400) return absolute.format(time);
        if (delta >= 86400) return relative.format(-Math.floor(delta / 86400), "day");
        if (delta >= 3600) return relative.format(-Math.floor(delta / 3600), "hour");
        if (delta < 60) return labels.lang === "ar" ? "الآن" : "Just now";
        return relative.format(-Math.floor(delta / 60), "minute");
    }

    function item(entry) {
        const row = element("li", "platform-notifications__item" + (entry.unread ? " is-unread" : ""));
        const form = element("form", "platform-notifications__open-form");
        form.method = "post";
        form.action = url("Open");
        token(form, csrf.name, csrf.value);
        token(form, "id", entry.id);
        const open = element("button", "platform-notifications__entry");
        open.type = "submit";
        open.dataset.notificationFocus = "open-" + entry.id;
        const copy = element("span", "platform-notifications__copy");
        const time = element("time", "", timeLabel(entry.createdAtUtc));
        time.dateTime = entry.createdAtUtc;
        copy.append(element("strong", "", entry.title), element("span", "", entry.description), time);
        open.append(icon(entry.icon), copy);
        form.append(open);
        row.append(form);
        if (entry.unread) {
            copy.append(element("span", "platform-notifications__sr", labels.new));
            const mark = element("button", "platform-notifications__text-button", labels.mark);
            mark.type = "button";
            mark.dataset.notificationFocus = "read-" + entry.id;
            mark.addEventListener("click", () => write("Read", entry.id, mark));
            row.append(mark);
        }
        return row;
    }

    function render(entries) {
        const signature = JSON.stringify(entries);
        if (visibleSignature !== signature) {
            const previous = list.contains(document.activeElement) ? document.activeElement.dataset.notificationFocus : null;
            list.replaceChildren(...entries.map(item));
            if (previous) {
                const replacement = [...list.querySelectorAll("[data-notification-focus]")]
                    .find(node => node.dataset.notificationFocus === previous) ??
                    [...list.querySelectorAll("[data-notification-focus]")]
                        .find(node => node.dataset.notificationFocus === previous.replace("read-", "open-"));
                (replacement ?? filters.find(filter => filter.getAttribute("aria-pressed") === "true")).focus();
            }
            visibleSignature = signature;
        } else {
            list.querySelectorAll("time").forEach(time => { time.textContent = timeLabel(time.dateTime); });
        }
        status.textContent = entries.length ? "" : labels.empty;
    }

    function readExpired() {
        expired = true;
        setCount(0);
        visibleSignature = undefined;
        list.replaceChildren();
        status.textContent = labels.expired;
    }

    async function refresh({ force = false } = {}) {
        if (document.hidden || writing || (reply && !force)) return;
        if (expired && !force) return;
        reply?.abort();
        const request = new AbortController();
        reply = request;
        try {
            const countOnly = panel.hidden;
            const response = await fetch(url("Feed", { unread, countOnly }), {
                credentials: "same-origin", redirect: "manual", cache: "no-store", signal: request.signal,
                headers: { "Accept": "application/json" }
            });
            if (request.signal.aborted) return;
            if (response.type === "opaqueredirect" || response.status === 401 || response.status === 403) return readExpired();
            if (!response.ok) throw new Error("feed");
            const data = await response.json();
            if (request.signal.aborted) return;
            expired = false;
            setCount(data.count);
            if (!countOnly && !panel.hidden) render(data.entries);
        } catch (error) {
            if (error.name !== "AbortError" && !panel.hidden) status.textContent = labels.error;
        } finally {
            if (reply === request) reply = undefined;
        }
    }

    async function write(action, id, button) {
        if (writing) return;
        reply?.abort();
        writing = true;
        button.disabled = true;
        try {
            const form = new URLSearchParams({ [csrf.name]: csrf.value, inline: "true" });
            if (id) form.set("id", id);
            const response = await fetch(url(action), {
                method: "POST", credentials: "same-origin", redirect: "manual", body: form
            });
            if (response.type === "opaqueredirect" || response.status === 401 || response.status === 403) return readExpired();
            if (!response.ok) throw new Error("write");
            channel?.postMessage("refresh");
            writing = false;
            await refresh({ force: true });
        } catch {
            status.textContent = labels.error;
        } finally {
            button.disabled = button === all ? badge.hidden : false;
            writing = false;
        }
    }

    function close(restoreFocus = false) {
        panel.hidden = true;
        toggle.setAttribute("aria-expanded", "false");
        if (restoreFocus) toggle.focus();
    }

    toggle.addEventListener("click", () => {
        if (!panel.hidden) return close(true);
        panel.hidden = false;
        toggle.setAttribute("aria-expanded", "true");
        status.textContent = labels.loading;
        filters.find(filter => filter.getAttribute("aria-pressed") === "true").focus();
        refresh({ force: true });
    });
    widget.addEventListener("keydown", event => {
        if (event.key !== "Escape" || panel.hidden) return;
        event.preventDefault();
        event.stopPropagation();
        close(true);
    });
    document.addEventListener("pointerdown", event => {
        if (!panel.hidden && !widget.contains(event.target)) close();
    });
    filters.forEach(filter => filter.addEventListener("click", () => {
        unread = filter.dataset.notificationFilter === "unread";
        filters.forEach(button => button.setAttribute("aria-pressed", String(button === filter)));
        list.replaceChildren();
        visibleSignature = undefined;
        status.textContent = labels.loading;
        refresh({ force: true });
    }));
    all.addEventListener("click", () => write("ReadAll", null, all));
    const channel = "BroadcastChannel" in window ? new BroadcastChannel("skillsswap-platform-notifications") : null;
    if (channel) channel.onmessage = () => refresh({ force: true });
    window.addEventListener("focus", () => refresh({ force: true }));
    document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh({ force: true }); });
    window.addEventListener("online", () => refresh({ force: true }));
    setInterval(refresh, 15000);
    refresh();
})();

