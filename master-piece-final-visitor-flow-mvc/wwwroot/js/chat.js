(() => {
    const chat = document.querySelector('#learningChat[data-request]');
    if (!chat) return;
    let dateFormat, sizeFormat;
    function formatDate(time) {
        const date = new Date(time.dateTime);
        if (time.dateTime && !Number.isNaN(date.valueOf())) time.textContent = dateFormat.format(date);
    }
    function formatSize(node) {
        const bytes = Number(node.dataset.pdfSize);
        node.textContent = sizeFormat.format(bytes >= 1048576 ? bytes / 1048576 : bytes / 1024) +
            (document.documentElement.lang === 'ar' ? (bytes >= 1048576 ? ' ميبيبايت' : ' كيبيبايت') :
                (bytes >= 1048576 ? ' MiB' : ' KiB'));
    }
    function localizeDetails() {
        const locale = document.documentElement.lang === 'ar' ? 'ar-JO-u-nu-arab' : 'en';
        dateFormat = new Intl.DateTimeFormat(locale, {
            timeZone: "Asia/Amman",
            dateStyle: 'medium', timeStyle: 'short'
        });
        sizeFormat = new Intl.NumberFormat(locale, { maximumFractionDigits: 1 });
        document.querySelectorAll('[data-chat-time]').forEach(formatDate);
        chat.querySelectorAll('[data-pdf-size]').forEach(formatSize);
    }
    localizeDetails();
    new MutationObserver(localizeDetails).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
    if (!chat.dataset.request) return;
    const id = chat.dataset.request;
    const endpoint = '/chat/' + id + '/messages';
    const list = document.querySelector('#chatMessages');
    const status = document.querySelector('#chatStatus');
    const form = document.querySelector('#chatCompose');
    const input = document.querySelector('#messageInput');
    const attachment = document.querySelector('#chatPdf');
    const submit = form.querySelector('[type="submit"]');
    const selection = document.querySelector('#chatPdfSelection');
    const filename = document.querySelector('#chatPdfName');
    const remove = document.querySelector('#chatPdfRemove');
    const error = document.querySelector('#chatComposeError');
    const pdfCard = document.querySelector('#chatPdfCard');
    const older = document.querySelector('#chatOlder');
    const token = form.elements.__RequestVerificationToken.value;
    const selected = document.querySelector('[data-conversation="' + id + '"]');
    const rendered = new Set();
    const waitingRead = new Set();
    let latest, earliest, timer;
    let delay = 5000;
    let fetching = false;
    let sending = false;
    let canSend = !input.disabled;


    function post(url, values) {
        values.set('__RequestVerificationToken', token);
        return fetch(url, { method: 'POST', body: values });
    }
    function show(message) { status.textContent = message; }
    function showError(message) {
        error.textContent = message;
        error.hidden = !message;
    }
    function updateSelection() {
        const file = attachment.files[0];
        filename.textContent = file?.name || '';
        selection.hidden = !file;
    }
    attachment?.addEventListener('change', () => {
        updateSelection();
        showError('');
    });
    remove?.addEventListener('click', () => {
        attachment.value = '';
        updateSelection();
        showError('');
        attachment.focus();
    });
    function updateComposer() {
        input.disabled = !canSend;
        submit.disabled = sending || !canSend;
        if (attachment) attachment.disabled = sending || !canSend;
        if (remove) remove.disabled = sending;
    }
    function render(rows, before) {
        const fragment = document.createDocumentFragment();
        for (const row of rows) {
            if (row.unread) waitingRead.add(row.id);
            if (rendered.has(row.id)) continue;
            rendered.add(row.id);
            const message = document.createElement('div');
            message.className = 'message ' + (row.mine ? 'sent' : 'received');
            const content = document.createElement('div');
            content.className = 'message-content';
            const bubble = document.createElement('div');
            bubble.className = 'message-bubble';
            if (row.body) {
                const caption = document.createElement('bdi');
                caption.dataset.userContent = '';
                caption.textContent = row.body;
                bubble.append(caption);
            } else if (!row.pdf) {
                bubble.textContent = 'Attachment unavailable';
            }
            if (row.pdf) {
                const card = pdfCard.content.cloneNode(true);
                card.querySelector('[data-pdf-filename]').textContent = row.pdf.name;
                const size = card.querySelector('[data-pdf-size]');
                size.dataset.pdfSize = row.pdf.bytes;
                formatSize(size);
                const link = card.querySelector('[data-pdf-download]');
                link.href = row.pdf.downloadUrl;
                link.setAttribute('download', '');
                bubble.append(card.querySelector('.chat-pdf-card'));
            }
            const time = document.createElement('time');
            time.className = 'message-time';
            time.dateTime = row.utc;
            time.dataset.chatTime = '';
            time.dataset.noTranslate = '';
            formatDate(time);
            content.append(bubble, time);
            message.append(content);
            fragment.append(message);
        }
        if (before) {
            const height = list.scrollHeight;
            list.prepend(fragment);
            list.scrollTop += list.scrollHeight - height;
        } else {
            const atBottom = list.scrollHeight - list.clientHeight - list.scrollTop < 50;
            list.append(fragment);
            if (atBottom) list.scrollTop = list.scrollHeight;
        }
    }
    async function markDisplayed() {
        if (document.hidden || waitingRead.size === 0) return;
        const ids = [...waitingRead].slice(0, 40);
        const response = await post('/chat/' + id + '/read',
            new URLSearchParams(ids.map(value => ['ids', value])));
        if (response.status !== 204) return;
        ids.forEach(value => waitingRead.delete(value));
        const badge = selected.querySelector('.unread-badge');
        const count = Math.max(0, Number(badge.textContent) - ids.length);
        badge.textContent = count;
        badge.hidden = count === 0;
        document.dispatchEvent(new Event('learning-chat-read'));
    }
    function schedule() {
        clearTimeout(timer);
        if (!document.hidden) timer = setTimeout(poll, delay);
    }
    async function poll(previous = false) {
        if (fetching || document.hidden) return;
        fetching = true;
        older.disabled = true;
        try {
            const query = previous ? '?before=' + earliest : latest ? '?after=' + latest : '';
            const response = await fetch(endpoint + query, { headers: { Accept: 'application/json' } });
            if (!response.ok || !response.headers.get('content-type')?.includes('application/json')) throw new Error();
            const data = await response.json();
            const rows = data.messages;
            const firstPage = !latest;
            render(rows, previous);
            if (rows.length) {
                if (firstPage || previous) earliest = rows[0].id;
                if (!previous) {
                    latest = rows.at(-1).id;
                    const last = rows.at(-1);
                    const preview = document.createElement(last.body ? 'bdi' : 'span');
                    if (last.body) preview.dataset.userContent = '';
                    preview.textContent = last.body || (last.pdf ? 'PDF attachment' : 'Attachment unavailable');
                    selected.querySelector('.conversation-preview').replaceChildren(preview);
                    const time = selected.querySelector('.conversation-time');
                    time.dateTime = last.utc;
                    time.hidden = false;
                    formatDate(time);
                }
            }
            if (firstPage || previous) older.hidden = !data.more;
            canSend = data.canSend;
            updateComposer();
            show(data.archived ? 'Archived conversation · Read only' :
                !canSend ? 'Messaging is currently unavailable for this relationship.' :
                rendered.size === 0 ? 'No messages yet. Send the first message.' : '');
            await markDisplayed();
            delay = !previous && !firstPage && data.more ? 100 : 5000;
        } catch {
            show('Could not update messages. The conversation will retry automatically.');
            delay = Math.min(30000, Math.max(delay, 5000) * 2);
        } finally {
            fetching = false;
            older.disabled = false;
            schedule();
        }
    }
    form.addEventListener('submit', async event => {
        event.preventDefault();
        const file = attachment?.files[0];
        if (sending || !canSend || (!input.value.trim() && !file)) return;
        sending = true;
        showError('');
        updateComposer();
        const body = input.value;
        try {
            const fields = file ? new FormData() : new URLSearchParams();
            fields.set('body', body);
            if (file) fields.set('attachment', file);
            const response = await post(endpoint, fields);
            if (file && [400, 403, 409, 413, 429, 503].includes(response.status)) {
                const type = response.headers.get('content-type') || '';
                showError(type.startsWith('text/plain') ? await response.text() : 'The PDF could not be accepted.');
                return;
            }
            if (!response.ok || !response.headers.get('content-type')?.includes('application/json')) throw new Error();
            if (input.value === body) input.value = '';
            if (file) {
                attachment.value = '';
                updateSelection();
            }
        } catch {
            showError('Sending could not be confirmed. Check the conversation before retrying.');
        } finally {
            sending = false;
            updateComposer();
            poll();
        }
    });
    older.addEventListener('click', () => poll(true));
    document.addEventListener('visibilitychange', () => document.hidden ? schedule() : poll());
    poll();
})();
