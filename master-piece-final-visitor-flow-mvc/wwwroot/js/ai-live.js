const ui = document.querySelector('[data-live-panel]');
if (ui) setupVoice(ui);

function setupVoice(panel) {
    const root = panel.closest('[data-ss-ai]');
    const dialog = panel.closest('dialog');
    const get = name => root.querySelector(`[data-live-${name}]`);
    const textMode = get('text-mode');
    const voiceMode = get('voice-mode');
    const start = get('start');
    const mute = get('mute');
    const stop = get('stop');
    const captions = get('captions');
    const transcript = get('transcript');
    const status = get('status');
    const timer = get('timer');
    const reset = root.querySelector('[data-ai-action="reset"]');
    const secret = root.querySelector('[data-ai-form] input[name="__RequestVerificationToken"]');
    const textSections = root.querySelectorAll('[data-ai-scroll], .ss-ai-bottom');
    const labels = {
        en: {
            text: 'Text chat', voice: 'Live voice', start: 'Agree and start', stop: 'End session',
            mute: 'Mute mic', unmute: 'Unmute mic', captions: 'Show live transcript',
            idle: 'Ready to start', connecting: 'Connecting…', listening: 'Listening',
            thinking: 'Thinking…', speaking: 'Speaking', muted: 'Microphone muted',
            ended: 'Session ended', timeout: 'Five-minute session ended',
            permission: 'Microphone access was denied. Check your browser permissions.',
            unsupported: 'Live voice needs microphone and audio support in an HTTPS browser.',
            connection: 'Live voice could not connect. You can try again or return to text chat.',
            busy: 'Live voice is in use. Please try again shortly.',
            quota: 'The live voice limit was reached. Text chat is still available.',
            rate: 'Please wait briefly before starting another session.',
            user: 'You', assistant: 'Assistant',
            privacy: 'Your microphone audio is streamed to Google Gemini. Free-tier audio and responses may be used by Google to improve its products and may be reviewed by people. Use this preview only if you are 18 or older and in an eligible region. Do not share passwords or private or sensitive personal information.'
        },
        ar: {
            text: 'محادثة نصية', voice: 'صوت مباشر', start: 'أوافق وأبدأ', stop: 'إنهاء الجلسة',
            mute: 'كتم الميكروفون', unmute: 'تشغيل الميكروفون', captions: 'عرض التفريغ المباشر',
            idle: 'جاهز للبدء', connecting: 'جارٍ الاتصال…', listening: 'أستمع إليك',
            thinking: 'أفكّر…', speaking: 'أتحدّث', muted: 'الميكروفون مكتوم',
            ended: 'انتهت الجلسة', timeout: 'انتهت مدة الجلسة البالغة خمس دقائق',
            permission: 'تعذّر الوصول إلى الميكروفون. تحقّق من أذونات المتصفح.',
            unsupported: 'يتطلب الصوت المباشر متصفحًا يدعم الميكروفون والصوت واتصال HTTPS.',
            connection: 'تعذّر الاتصال بالصوت المباشر. يمكنك المحاولة أو العودة إلى المحادثة النصية.',
            busy: 'الصوت المباشر قيد الاستخدام. حاول بعد قليل.',
            quota: 'بلغت الحد المتاح للصوت المباشر. يمكنك متابعة المحادثة النصية.',
            rate: 'انتظر قليلًا قبل بدء جلسة أخرى.',
            user: 'أنت', assistant: 'المساعد',
            privacy: 'يُبثّ صوت الميكروفون إلى Google Gemini. قد تستخدم Google الصوت والردود في الخطة المجانية لتحسين منتجاتها وقد يراجعها أشخاص. استخدم هذه المعاينة فقط إذا كان عمرك 18 عامًا أو أكثر وكنت في منطقة مؤهلة. تجنّب مشاركة كلمات المرور أو المعلومات الخاصة أو البيانات الشخصية الحساسة.'
        }
    };
    let session;
    let state = 'idle';
    let inVoice = false;
    const t = () => document.documentElement.lang.toLowerCase().startsWith('ar') ? labels.ar : labels.en;
    const logout = typeof BroadcastChannel === 'function' ? new BroadcastChannel('skills-swap-live-logout') : null;

    function render() {
        for (const element of root.querySelectorAll('[data-live-label]'))
            element.textContent = t()[element.dataset.liveLabel];
        status.textContent = t()[state];
        panel.dataset.state = state;
        start.hidden = !!session;
        get('privacy').hidden = !!session;
        mute.hidden = !session?.ready;
        stop.hidden = !session;
        mute.textContent = t()[session?.muted ? 'unmute' : 'mute'];
        mute.setAttribute('aria-pressed', String(!!session?.muted));
        captions.disabled = !!session;
    }

    function setState(value) {
        if (state === value) return;
        state = value;
        render();
    }

    function clearPlayback(active) {
        for (const source of active.playing) {
            source.onended = null;
            source.stop();
            source.disconnect();
        }
        active.playing.clear();
        active.playAt = 0;
    }

    function finish(value = 'ended') {
        const active = session;
        session = undefined;
        if (active) {
            active.abort.abort();
            clearInterval(active.tick);
            clearTimeout(active.connectTimeout);
            active.stream?.getTracks().forEach(track => track.stop());
            active.capture?.disconnect();
            clearPlayback(active);
            active.context?.close().catch(() => {});
            if (active.socket?.readyState < WebSocket.CLOSING) active.socket.close();
            transcript.replaceChildren();
        }
        state = value;
        render();
    }

    function switchMode(showVoice) {
        if (showVoice === inVoice) return;
        inVoice = showVoice;
        if (!showVoice) finish('idle');
        panel.hidden = !showVoice;
        reset.hidden = showVoice;
        for (const section of textSections) section.hidden = showVoice;
        textMode.setAttribute('aria-pressed', String(!showVoice));
        voiceMode.setAttribute('aria-pressed', String(showVoice));
        (showVoice ? start : textMode).focus();
    }

    function play(active, pcm) {
        if (pcm.byteLength === 0 || pcm.byteLength % 2 !== 0) return;
        const ctx = active.context;
        // Bound playback latency if the browser stalls or the provider sends audio in bursts.
        if (active.playAt - ctx.currentTime > 15) {
            finish('connection');
            return;
        }

        const data = new DataView(pcm);
        const audio = ctx.createBuffer(1, pcm.byteLength / 2, 24000);
        const samples = audio.getChannelData(0);
        for (let index = 0; index < samples.length; index++)
            samples[index] = data.getInt16(index * 2, true) / 32768;

        const source = ctx.createBufferSource();
        source.buffer = audio;
        source.connect(ctx.destination);
        active.playAt = Math.max(ctx.currentTime + 0.015, active.playAt);
        source.start(active.playAt);
        active.playAt += audio.duration;
        active.playing.add(source);
        source.onended = () => {
            source.disconnect();
            active.playing.delete(source);
            if (session === active && active.playing.size === 0)
                setState(active.muted ? 'muted' : 'listening');
        };
        setState(active.muted ? 'muted' : 'speaking');
    }

    function receive(active, event) {
        if (session !== active) return;
        if (event.data instanceof ArrayBuffer) {
            play(active, event.data);
            return;
        }

        const message = JSON.parse(event.data);
        switch (message.type) {
            case 'ready':
                active.ready = true;
                clearTimeout(active.connectTimeout);
                active.started = performance.now();
                active.tick = setInterval(() => {
                    const seconds = Math.floor((performance.now() - active.started) / 1000);
                    timer.textContent = `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
                }, 250);
                setState('listening');
                break;
            case 'interrupted':
                clearPlayback(active);
                setState(active.muted ? 'muted' : 'listening');
                break;
            case 'caption':
                if (active.captions) appendCaption(active, message);
                break;
            case 'turnComplete':
                active.lastCaption = undefined;
                if (!active.playing.size) setState(active.muted ? 'muted' : 'listening');
                break;
        }
    }

    function appendCaption(active, message) {
        const { speaker, text } = message;
        if (!['user', 'assistant'].includes(speaker)) return;
        if (active.lastCaption?.speaker !== speaker || active.lastCaption.body.length + text.length > 2000) {
            const line = document.createElement('p');
            line.dir = 'auto';
            const label = document.createElement('strong');
            label.textContent = `${t()[speaker]} `;
            const body = document.createTextNode('');
            line.append(label, body);
            transcript.append(line);
            while (transcript.childElementCount > 32) transcript.firstElementChild.remove();
            active.lastCaption = { speaker, body };
        }
        active.lastCaption.body.appendData(text);
        transcript.scrollTop = transcript.scrollHeight;
    }

    function sendMic(active, { pcm, level }) {
        if (session !== active || !active.ready || active.muted ||
            active.socket.readyState !== WebSocket.OPEN) return;
        if (active.socket.bufferedAmount > 32000) {
            finish('connection');
            return;
        }
        active.socket.send(pcm);

        // This level only drives the UI. Gemini detects speech and handles turns.
        if (level > .025) {
            active.lastSpeech = performance.now();
            if (!active.playing.size) setState('listening');
        } else if (active.lastSpeech && performance.now() - active.lastSpeech > 550 && !active.playing.size) {
            active.lastSpeech = undefined;
            setState('thinking');
        }
    }

    async function begin() {
        if (session) return;
        if (!navigator.mediaDevices?.getUserMedia || !window.AudioContext || !window.AudioWorkletNode) {
            setState('unsupported');
            return;
        }
        const active = { abort: new AbortController(), playing: new Set(), playAt: 0, captions: captions.checked };
        session = active;
        timer.textContent = '0:00';
        transcript.hidden = !active.captions;
        setState('connecting');
        try {
            active.context = new AudioContext();
            await active.context.resume();
            if (session !== active) return;
            const stream = await navigator.mediaDevices.getUserMedia({
                audio: { echoCancellation: true, noiseSuppression: true, channelCount: 1 }
            });
            if (session !== active) {
                stream.getTracks().forEach(track => track.stop());
                return;
            }
            active.stream = stream;
            for (const track of stream.getAudioTracks())
                track.addEventListener('ended', () => { if (session === active) finish('permission'); });

            await active.context.audioWorklet.addModule(panel.dataset.workletUrl);
            if (session !== active) return;
            active.capture = new AudioWorkletNode(active.context, 'skills-swap-pcm', { numberOfOutputs: 0 });
            active.capture.port.onmessage = event => sendMic(active, event.data);
            active.context.createMediaStreamSource(stream).connect(active.capture);

            const form = new URLSearchParams({ [secret.name]: secret.value, captions: String(active.captions), consent: 'true' });
            active.connectTimeout = setTimeout(() => { if (session === active) finish('connection'); }, 15000);
            const response = await fetch('/ai-chatbot/live/ticket', { method: 'POST', body: form, signal: active.abort.signal });
            if (session !== active) return;
            if (!response.ok) {
                finish(response.status === 429 ? 'rate' : 'connection');
                return;
            }
            const { ticket } = await response.json();
            if (session !== active) return;
            const endpoint = new URL('/ai-chatbot/live/socket', location.origin);
            endpoint.protocol = 'wss:';
            active.socket = new WebSocket(endpoint, ['skillswap.live', ticket]);
            active.socket.binaryType = 'arraybuffer';
            active.socket.onmessage = event => receive(active, event);
            active.socket.onclose = event => {
                if (session === active) finish(['busy', 'quota', 'rate', 'timeout', 'ended'].includes(event.reason)
                    ? event.reason : 'connection');
            };
        } catch (error) {
            if (session === active) finish(['NotAllowedError', 'NotFoundError', 'NotReadableError'].includes(error.name)
                ? 'permission' : 'connection');
        }
    }

    textMode.addEventListener('click', () => switchMode(false));
    voiceMode.addEventListener('click', () => switchMode(true));
    start.addEventListener('click', begin);
    stop.addEventListener('click', () => { finish(); start.focus(); });
    mute.addEventListener('click', () => {
        if (!session?.ready) return;
        session.muted = !session.muted;
        for (const track of session.stream.getAudioTracks()) track.enabled = !session.muted;
        if (session.muted && session.socket.readyState === WebSocket.OPEN) session.socket.send('mute');
        setState(session.muted ? 'muted' : session.playing.size ? 'speaking' : 'listening');
    });
    dialog.addEventListener('close', () => { if (!dialog.open) finish(); });
    window.addEventListener('pagehide', () => finish());
    logout?.addEventListener('message', () => finish());
    document.addEventListener('submit', event => {
        if (event.target instanceof HTMLFormElement && new URL(event.target.action).pathname.toLowerCase() === '/account/logout') {
            logout?.postMessage('logout');
            finish();
        }
    }, true);
    new MutationObserver(render).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
    render();
}
