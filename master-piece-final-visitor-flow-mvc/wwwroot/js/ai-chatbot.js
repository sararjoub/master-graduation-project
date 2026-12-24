const root = document.querySelector('[data-ss-ai]');
if (root && !root.dataset.ready && typeof HTMLDialogElement.prototype.showModal === 'function') initialize(root);

function initialize(root) {
    root.dataset.ready = 'true';
    const find = selector => root.querySelector(selector);
    const dialog = find('dialog');
    const launcher = find('[data-ai-action="open"]');
    const input = find('[data-ai-input]');
    const form = find('[data-ai-form]');
    const send = find('[data-ai-send]');
    const welcome = find('[data-ai-welcome]');
    const suggestions = find('[data-ai-suggestions]');
    const hint = find('[data-ai-hint]');
    const compact = window.matchMedia('(max-width: 600px)');
    const hintKey = 'ss-ai-hint-seen';
    let hintTimer;
    const log = find('[data-ai-log]');
    const typing = find('[data-ai-typing]');
    const scroll = find('[data-ai-scroll]');
    const choices = [...root.querySelectorAll('[data-ai-question]')];
    const messages = [];
    const history = [];
    let pending;
    let context = null;
    let lastLanguage;
    let selected;
    let draft = '';
    const strings = {
        en: {
            title: 'Skills Swap AI Assistant', subtitle: 'Your intelligent learning companion',
            open: 'Open Skills Swap AI Assistant', reset: 'New conversation', minimize: 'Minimize chat',
            close: 'Close chat', send: 'Send message', inputLabel: 'Message for Skills Swap AI Assistant',
            placeholder: 'Ask me anything about Skills Swap…', welcome: 'Hello, learner!',
            intro: 'Explore Skills Swap, find people to learn with, and choose your next skill.',
            hintTitle: 'Need a little help?', hintText: 'Ask Skills Swap AI', dismissHint: 'Dismiss assistant hint',
            suggestions: 'How can I help you today?', preview: 'Messages are sent to Google Gemini. Do not enter personal information or passwords.',
            assistant: 'Skills Swap AI', user: 'You', loading: 'Checking your question…',
            notices: {
                quota: 'Gemini has reached its free quota. Showing verified information.',
                configuration: 'Gemini is unavailable. Showing verified information.',
                timeout: 'Gemini took too long. Showing verified information.',
                unavailable: 'Gemini is temporarily unavailable. Showing verified information.',
                'data-unavailable': 'Live catalogue or account information is temporarily unavailable.'
            },
            work: 'How does Skills Swap work?', skill: 'Help me find a skill to learn.',
            expert: 'How can I find a verified expert?', plus: 'What are the Plus membership benefits?',
            errors: {
                invalid: 'Enter a shorter question and try again.',
                restricted: 'The assistant is unavailable for this account.',
                sensitive: 'Remove any email address, password, or other sensitive information and try again.',
                configuration: 'The assistant is unavailable. Its Gemini configuration or free-tier access needs to be checked.',
                rate: 'Too many messages. Wait a minute and try again.',
                quota: 'The free AI quota has been reached. Please try again later.',
                timeout: 'The assistant took too long to respond. Please try again.',
                offline: 'Could not connect. Check your internet connection and try again.',
                unavailable: 'The assistant is temporarily unavailable. Please try again later.'
            },
            links: {
                home: 'Home', about: 'About', catalogue: 'Browse skills', register: 'Create an account',
                login: 'Sign in', help: 'Help', plans: 'Compare memberships', contact: 'Contact Us',
                forgot: 'Reset password', verify: 'Verify email', setup: 'Complete profile', dashboard: 'My dashboard',
                profile: 'My profile', 'my-skills': 'My skills', partners: 'Find partners and experts',
                requests: 'My requests', sessions: 'My sessions', chat: 'My chats', subscription: 'My subscription',
                path: 'Generate an Academic Path', timeline: 'My Academic Path', history: 'Saved paths',
                'apply-expert': 'Apply for verification', 'expert-applications': 'My expert applications',
                workspace: 'Expert workspace'
            },
            cards: {
                free: 'Free', plus: 'Plus', Beginner: 'Beginner', Intermediate: 'Intermediate', Advanced: 'Advanced',
                basic: 'Basic · Free', basicBenefits: 'Free skills and peer learning', plusTitle: 'Plus · Current offer',
                monthly: 'Monthly', yearly: 'Yearly',
                credits: (credits, minutes) => `${credits} expert credits per month · ${minutes} minutes per session`
            }
        },
        ar: {
            title: 'مساعد Skills Swap الذكي', subtitle: 'رفيقك الذكي في التعلّم',
            open: 'افتح مساعد Skills Swap الذكي', reset: 'محادثة جديدة', minimize: 'تصغير المحادثة',
            close: 'إغلاق المحادثة', send: 'إرسال الرسالة', inputLabel: 'رسالة إلى مساعد Skills Swap',
            placeholder: 'اسألني عن Skills Swap…', welcome: 'أهلًا بك!',
            intro: 'تعرّف على Skills Swap، واعثر على أشخاص تتعلّم معهم، واختر مهارتك التالية.',
            hintTitle: 'بحاجة إلى بعض المساعدة؟', hintText: 'اسأل مساعد Skills Swap', dismissHint: 'إخفاء تلميح المساعد',
            suggestions: 'كيف أساعدك اليوم؟', preview: 'تُرسل الرسائل إلى Google Gemini. لا تدخل معلومات شخصية أو كلمات مرور.',
            assistant: 'مساعد Skills Swap', user: 'أنت', loading: 'جاري التحقق من سؤالك…',
            notices: {
                quota: 'تم الوصول إلى حصة Gemini المجانية. نعرض لك المعلومات التي أمكن التحقق منها.',
                configuration: 'Gemini غير متاح. نعرض لك المعلومات التي أمكن التحقق منها.',
                timeout: 'تأخر رد Gemini. نعرض لك المعلومات التي أمكن التحقق منها.',
                unavailable: 'Gemini غير متاح مؤقتًا. نعرض لك المعلومات التي أمكن التحقق منها.',
                'data-unavailable': 'تعذّر جلب أحدث بيانات الدليل أو الحساب مؤقتًا.'
            },
            work: 'كيف تعمل Skills Swap؟', skill: 'ساعدني في اختيار مهارة أتعلّمها.',
            expert: 'كيف أجد خبيرًا معتمدًا؟', plus: 'ما مزايا عضوية Plus؟',
            errors: {
                invalid: 'اكتب سؤالًا أقصر وحاول مرة أخرى.',
                restricted: 'المساعد غير متاح لهذا الحساب.',
                sensitive: 'احذف البريد الإلكتروني أو كلمة المرور أو أي معلومات حساسة وحاول مرة أخرى.',
                configuration: 'المساعد غير متاح حاليًا. يلزم التحقق من إعداد Gemini أو إتاحة الخطة المجانية.',
                rate: 'تم إرسال رسائل كثيرة. انتظر دقيقة ثم حاول مرة أخرى.',
                quota: 'تم الوصول إلى الحصة المجانية للمساعد. حاول مرة أخرى لاحقًا.',
                timeout: 'استغرق الرد وقتًا أطول من المتوقع. حاول مرة أخرى.',
                offline: 'تعذّر الاتصال. تحقّق من اتصال الإنترنت وحاول مرة أخرى.',
                unavailable: 'المساعد غير متاح مؤقتًا. حاول مرة أخرى لاحقًا.'
            },
            links: {
                home: 'الرئيسية', about: 'من نحن', catalogue: 'تصفّح المهارات', register: 'أنشئ حسابًا',
                login: 'سجّل الدخول', help: 'المساعدة', plans: 'قارن العضويات', contact: 'تواصل معنا',
                forgot: 'استعادة كلمة المرور', verify: 'تأكيد البريد', setup: 'أكمل ملفك الشخصي',
                dashboard: 'لوحة التحكم', profile: 'ملفي الشخصي', 'my-skills': 'مهاراتي',
                partners: 'اعثر على شركاء وخبراء', requests: 'طلباتي', sessions: 'جلساتي', chat: 'محادثاتي',
                subscription: 'اشتراكي', path: 'أنشئ مسارًا أكاديميًا', timeline: 'مساري الأكاديمي', history: 'المسارات المحفوظة',
                'apply-expert': 'قدّم طلب اعتماد خبير', 'expert-applications': 'طلبات اعتماد الخبير',
                workspace: 'مساحة عمل الخبير'
            },
            cards: {
                free: 'مجانية', plus: 'Plus', Beginner: 'مبتدئ', Intermediate: 'متوسط', Advanced: 'متقدّم',
                basic: 'Basic · مجانًا', basicBenefits: 'المهارات المجانية والتعلّم مع الشركاء', plusTitle: 'Plus · العرض الحالي',
                monthly: 'شهريًا', yearly: 'سنويًا',
                credits: (credits, minutes) => `${credits} رصيد جلسات خبراء شهريًا · ${minutes} دقيقة للجلسة`
            }
        }
    };

    const language = () => document.documentElement.lang.toLowerCase().startsWith('ar') ? 'ar' : 'en';
    const current = () => strings[language()];
    function messageLanguage(text, fallback) {
        const letters = Array.from(text).filter(character => /\p{L}/u.test(character));
        const arabic = letters.filter(character => /[\u0600-\u08ff\ufb50-\ufeff]/u.test(character)).length;
        const latin = (text.match(/[a-z]/gi) || []).length;
        return arabic >= 2 && (/[\u0600-\u08ff\ufb50-\ufeff]/u.test(letters[0]) || arabic * 2 >= latin)
            ? 'ar' : latin >= 2 ? 'en' : arabic > 0 ? 'ar' : fallback;
    }
    function safeSlug(slug) {
        return typeof slug === 'string' && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug);
    }
    const routes = {
        home: '/Home/Index', about: '/Home/About', catalogue: '/Skills/Categories', register: '/Account/Signup',
        login: '/Account/Login', help: '/Home/Help', plans: '/Membership/Pricing', contact: '/Contact/Index', forgot: '/Account/ForgotPassword',
        verify: '/Account/VerifyEmail', setup: '/Account/ProfileSetup', dashboard: '/Account/Dashboard', profile: '/Account/Profile',
        'my-skills': '/ManageSkills/Index', partners: '/Skills/SkillPartners', requests: '/PeerRequests/List', sessions: '/Sessions/Sessions',
        chat: '/LearningChat/Index', subscription: '/Membership/Subscription', path: '/Career/CareerPathSetup', timeline: '/Career/CareerPath',
        history: '/Career/Saved', 'apply-expert': '/ExpertApplications/Apply', 'expert-applications': '/ExpertApplications/Index',
        workspace: '/Sessions/ExpertWorkspace'
    };

    function element(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text) node.textContent = text;
        return node;
    }

    function bubble(message) {
        const locale = message.language || language();
        const copy = strings[locale];
        const assistant = message.type === 'assistant';
        const row = element('div', assistant ? 'ss-ai-row ss-ai-row-assistant' : 'ss-ai-row ss-ai-row-user');
        if (assistant) {
            const avatar = find('.ss-ai-avatar').cloneNode(true);
            row.append(avatar);
        }

        const card = element('div', 'ss-ai-bubble');
        card.lang = locale;
        card.dir = locale === 'ar' ? 'rtl' : 'ltr';
        card.append(element('span', assistant ? 'ss-ai-speaker' : 'ss-ai-sr-only', assistant ? copy.assistant : copy.user));
        const paragraph = element('p', null, message.error ? (copy.errors[message.error] || copy.errors.unavailable) : message.text);
        paragraph.dir = locale === 'ar' ? 'rtl' : 'ltr';
        card.append(paragraph);
        if (message.notice && Object.hasOwn(copy.notices, message.notice))
            card.append(element('small', 'ss-ai-notice', copy.notices[message.notice]));
        if (message.categories?.length) {
            const list = element('ol', 'ss-ai-category-results');
            for (const group of message.categories) {
                if (!safeSlug(group?.slug) || typeof group.name !== 'string') continue;
                const item = element('li');
                const link = element('a', 'ss-ai-result-title', group.name);
                const route = group.subcategory === true ? '/Skills/SubCategory' : '/Skills/CategoryOverview';
                link.href = route + '?' + new URLSearchParams({ slug: group.slug });
                item.append(link);
                list.append(item);
            }
            if (list.childElementCount) card.append(list);
        }
        for (const skill of message.skills || []) {
            if (!safeSlug(skill?.slug) ||
                typeof skill.name !== 'string') continue;
            const item = element('div', 'ss-ai-result');
            const title = element('a', 'ss-ai-result-title', skill.name);
            title.dir = 'auto';
            title.href = '/Skills/SkillDetails?' + new URLSearchParams({ slug: skill.slug });
            item.append(title);
            const details = [skill.category, copy.cards[skill.level], skill.requiresPlus ? copy.cards.plus : copy.cards.free]
                .filter(Boolean).join(' · ');
            item.append(element('small', 'ss-ai-result-meta', details));
            if (skill.description) {
                const description = element('p', null, skill.description);
                description.dir = 'auto';
                item.append(description);
            }
            card.append(item);
        }
        if (message.plan) card.append(planComparison(message.plan, copy.cards, locale));
        for (const key of message.links || []) {
            if (!Object.hasOwn(routes, key)) continue;
            const link = element('a', 'ss-ai-answer-link', copy.links[key]);
            link.href = routes[key];
            card.append(link);
        }
        row.append(card);
        return row;
    }

    function planComparison(plan, copy, locale) {
        const compare = element('div', 'ss-ai-plan-comparison');
        const basic = element('div', 'ss-ai-result');
        basic.append(element('strong', null, copy.basic), element('small', 'ss-ai-result-meta', copy.basicBenefits));
        const plus = element('div', 'ss-ai-result');
        const currency = new Intl.NumberFormat(locale, { style: 'currency', currency: plan.currency });
        const number = new Intl.NumberFormat(locale);
        plus.append(element('strong', null, copy.plusTitle));
        for (const [amount, term] of [[plan.monthly, copy.monthly], [plan.yearly, copy.yearly]]) {
            plus.append(element('small', 'ss-ai-result-meta', `${currency.format(amount)} · ${term}`));
        }
        plus.append(element('small', 'ss-ai-result-meta',
            copy.credits(number.format(plan.monthlyCredits), number.format(plan.sessionMinutes))));
        compare.append(basic, plus);
        return compare;
    }

    function localize() {
        const copy = current();
        for (const node of root.querySelectorAll('[data-ai-text]')) node.textContent = copy[node.dataset.aiText];
        for (const node of root.querySelectorAll('[data-ai-label]')) {
            const label = copy[node.dataset.aiLabel];
            node.setAttribute('aria-label', label);
            if (node.tagName === 'BUTTON') node.title = label;
        }
        input.placeholder = copy[input.dataset.aiPlaceholder];
        log.replaceChildren(...messages.map(bubble));
        scrollLatest();
    }

    function scrollLatest() {
        if (dialog.open) scroll.scrollTop = scroll.scrollHeight;
    }

    function composerState() {
        send.disabled = !input.value.trim() || pending !== undefined;
    }

    function fitViewport() {
        const viewport = window.visualViewport;
        if (!viewport || !dialog.open) return;
        root.style.setProperty('--ss-ai-viewport', Math.floor(viewport.height) + 'px');
        const covered = Math.max(0, window.innerHeight - viewport.height - viewport.offsetTop);
        root.style.setProperty('--ss-ai-keyboard', Math.round(covered) + 'px');
    }

    function addMessage(message) {
        messages.push(message);
        if (messages.length > 40) {
            messages.shift();
            log.firstElementChild?.remove();
        }
        log.append(bubble(message));
        scrollLatest();
    }

    async function submit(text, key) {
        if (pending || (!text && !key)) return;
        const question = key ? current()[key] : text;
        const requestedLanguage = messageLanguage(question, lastLanguage || language());
        lastLanguage = requestedLanguage;
        selected = key;
        for (const button of choices) button.setAttribute('aria-pressed', String(button.dataset.aiQuestion === selected));
        welcome.hidden = true;
        suggestions.hidden = true;
        if (key) input.focus({ preventScroll: true });
        addMessage({ type: 'user', text: question, language: requestedLanguage });
        input.value = '';
        draft = '';
        typing.hidden = false;
        typing.lang = requestedLanguage;
        typing.dir = requestedLanguage === 'ar' ? 'rtl' : 'ltr';
        typing.setAttribute('aria-hidden', 'false');
        typing.setAttribute('role', 'status');
        typing.setAttribute('aria-label', strings[requestedLanguage].loading);
        typing.title = strings[requestedLanguage].loading;
        const request = new AbortController();
        pending = request;
        composerState();
        scrollLatest();

        try {
            const response = await fetch(form.action, {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    'Content-Type': 'application/json',
                    'RequestVerificationToken': form.elements.__RequestVerificationToken.value
                },
                body: JSON.stringify({ message: question, language: requestedLanguage, history, context }),
                signal: request.signal
            });
            const result = await response.json().catch(() => null);
            if (pending !== request) return;
            const replyLanguage = result?.language === 'ar' || result?.language === 'en' ? result.language : requestedLanguage;
            if (!response.ok || typeof result?.text !== 'string') {
                addMessage({ type: 'assistant', language: replyLanguage,
                    error: result?.error || (response.status === 429 ? 'rate' : 'unavailable') });
                return;
            }

            const links = Array.isArray(result.links) ? result.links.slice(0, 2) : [];
            const skills = Array.isArray(result.skills) ? result.skills.slice(0, 8) : [];
            const categories = Array.isArray(result.categories) ? result.categories.slice(0, 8) : [];
            const plan = result.plan?.currency === 'USD' &&
                [result.plan.monthly, result.plan.yearly, result.plan.monthlyCredits, result.plan.sessionMinutes]
                    .every(value => Number.isFinite(value) && value >= 0) ? result.plan : null;
            addMessage({ type: 'assistant', language: replyLanguage, text: result.text,
                notice: result.notice, links, skills, categories, plan });
            if (result.localOnly) return;
            if (result.context && typeof result.context === 'object') context = result.context;
            const skillContext = skills.map(skill => skill.name).filter(name => typeof name === 'string').join(', ');
            const replyContext = skillContext ? `${result.text}\n${skillContext}`.slice(0, 2400) : result.text;
            history.push({ role: 'user', text: question }, { role: 'assistant', text: replyContext });
            if (history.length > 6) history.splice(0, 2);
        } catch {
            if (pending === request && !request.signal.aborted)
                addMessage({ type: 'assistant', error: 'offline', language: requestedLanguage });
        } finally {
            if (pending === request) {
                pending = undefined;
                typing.hidden = true;
                composerState();
            }
        }
    }
    function dismissHint() {
        window.clearTimeout(hintTimer);
        hint.hidden = true;
        try { sessionStorage.setItem(hintKey, 'true'); } catch { /* Private storage may be unavailable. */ }
    }

    function openDialog() {
        if (compact.matches) {
            dialog.setAttribute('aria-modal', 'true');
            dialog.showModal();
        } else {
            dialog.removeAttribute('aria-modal');
            dialog.show();
        }
    }

    compact.addEventListener('change', () => {
        if (!dialog.open) return;
        const focused = dialog.contains(document.activeElement) ? document.activeElement : null;
        dialog.close();
        openDialog();
        focused?.focus({ preventScroll: true });
        fitViewport();
    });

    dialog.addEventListener('keydown', event => {
        if (event.key === 'Escape' && !compact.matches && !event.defaultPrevented) {
            event.preventDefault();
            dialog.close();
        }
    });

    find('[data-ai-action="dismiss-hint"]').addEventListener('click', () => {
        dismissHint();
        launcher.focus({ preventScroll: true });
    });

    launcher.addEventListener('click', () => {
        dismissHint();
        openDialog();
        launcher.setAttribute('aria-expanded', 'true');
        input.value = draft;
        fitViewport();
        scrollLatest();
        dialog.querySelector('[data-ai-action="close"]').focus({ preventScroll: true });
    });
    dialog.addEventListener('close', () => {
        if (dialog.open) return;
        draft = input.value;
        launcher.setAttribute('aria-expanded', 'false');
        launcher.focus({ preventScroll: true });
    });
    find('[data-ai-action="close"]').addEventListener('click', () => dialog.close());
    find('[data-ai-action="minimize"]').addEventListener('click', () => dialog.close());
    find('[data-ai-action="reset"]').addEventListener('click', () => {
        pending?.abort();
        history.length = 0;
        context = null;
        lastLanguage = undefined;
        pending = undefined;
        selected = undefined;
        messages.length = 0;
        log.replaceChildren();
        typing.hidden = true;
        welcome.hidden = false;
        suggestions.hidden = false;
        for (const button of choices) button.setAttribute('aria-pressed', 'false');
        input.value = '';
        draft = '';
        composerState();
        scroll.scrollTop = 0;
        choices[0].focus({ preventScroll: true });
    });
    for (const button of choices) button.addEventListener('click', () => submit('', button.dataset.aiQuestion));
    input.addEventListener('input', composerState);
    input.addEventListener('keydown', event => {
        if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return;
        event.preventDefault();
        if (!send.disabled) form.requestSubmit();
    });
    form.addEventListener('submit', event => {
        event.preventDefault();
        submit(input.value.trim());
    });

    window.visualViewport?.addEventListener('resize', fitViewport);
    window.visualViewport?.addEventListener('scroll', fitViewport);
    new MutationObserver(localize).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
    localize();
    launcher.hidden = false;
    trackLauncherEyes(launcher, dialog);
    try {
        if (!sessionStorage.getItem(hintKey)) {
            hintTimer = window.setTimeout(() => {
                if (dialog.open || document.querySelector('dialog[open]')) return;
                hint.hidden = false;
                sessionStorage.setItem(hintKey, 'true');
                hintTimer = window.setTimeout(dismissHint, 9000);
            }, 1200);
        }
    } catch { /* Skip the nudge when repeat suppression is unavailable. */ }
}


function trackLauncherEyes(launcher, dialog) {
    const motion = window.matchMedia('(prefers-reduced-motion: no-preference) and (any-pointer: fine)');
    let frame = 0;
    function reset() {
        cancelAnimationFrame(frame);
        frame = 0;
        launcher.style.removeProperty('--ss-ai-eye-x');
        launcher.style.removeProperty('--ss-ai-eye-y');
    }
    function move(event) {
        if (event.pointerType !== 'mouse' || dialog.open || frame) return;
        frame = requestAnimationFrame(() => {
            frame = 0;
            if (dialog.open) return;
            const rect = launcher.getBoundingClientRect();
            const x = event.clientX - rect.left - rect.width / 2;
            const y = event.clientY - rect.top - rect.height * .49;
            const scale = 4 / Math.max(Math.hypot(x, y), 40);
            launcher.style.setProperty('--ss-ai-eye-x', (x * scale).toFixed(2) + 'px');
            launcher.style.setProperty('--ss-ai-eye-y', (y * scale).toFixed(2) + 'px');
        });
    }
    function configure() {
        document.removeEventListener('pointermove', move);
        reset();
        if (motion.matches) document.addEventListener('pointermove', move, { passive: true });
    }
    motion.addEventListener('change', configure);
    launcher.addEventListener('click', reset);
    document.documentElement.addEventListener('pointerleave', reset);
    window.addEventListener('blur', reset);
    configure();
}