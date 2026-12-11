document.querySelectorAll('[data-passkey-options]').forEach(form => {
    const button = form.querySelector('button');
    const status = form.querySelector('[role="status"]');
    const enroll = form.hasAttribute('data-passkey-enroll');
    const parse = enroll ? 'parseCreationOptionsFromJSON' : 'parseRequestOptionsFromJSON';

    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (!window.isSecureContext || typeof window.PublicKeyCredential?.[parse] !== 'function') {
            status.textContent = form.dataset.unsupported;
            return;
        }

        button.disabled = true;
        status.textContent = '';
        try {
            const fields = new FormData(form);
            const token = fields.get('__RequestVerificationToken');
            const options = await fetch(form.dataset.passkeyOptions, { method: 'POST', body: fields });
            fields.delete('password');
            if (enroll) form.elements.password.value = '';
            if (!options.ok || options.redirected) throw new Error();
            const publicKey = PublicKeyCredential[parse](await options.json());
            const key = enroll ? await navigator.credentials.create({ publicKey }) :
                await navigator.credentials.get({ publicKey });

            if (!key) {
                status.textContent = form.dataset.cancelled;
                return;
            }

            const proof = new FormData();
            proof.set('__RequestVerificationToken', token);
            proof.set('credential', JSON.stringify(key));
            if (!enroll) proof.set('returnUrl', fields.get('returnUrl') ?? '');
            const result = await fetch(form.action, { method: 'POST', body: proof });
            if (!result.ok) throw new Error();
            if (enroll && result.status === 204) window.location.reload();
            else if (!enroll && result.redirected) window.location.assign(result.url);
            else throw new Error();
        } catch (error) {
            status.textContent = ['NotAllowedError', 'AbortError'].includes(error.name) ?
                form.dataset.cancelled : form.dataset.failed;
        } finally {
            if (enroll) form.elements.password.value = '';
            button.disabled = false;
        }
    });
});
