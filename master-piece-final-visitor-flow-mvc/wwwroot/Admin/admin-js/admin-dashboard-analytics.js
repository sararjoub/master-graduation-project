
if (!window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
    for (const counter of document.querySelectorAll('[data-analytics-number]')) {
        const target = Number(counter.dataset.analyticsNumber);
        if (target <= 0) continue;
        const finalText = counter.textContent;
        const digits = Number(counter.dataset.decimals);
        const format = new Intl.NumberFormat(document.documentElement.lang, {
            minimumFractionDigits: digits, maximumFractionDigits: digits
        });
        const start = performance.now();
        const step = now => {
            const progress = Math.min(1, (now - start) / 510);
            const eased = 1 - (1 - progress) ** 3;
            counter.textContent = progress === 1 ? finalText : format.format(eased * target);
            if (progress < 1) requestAnimationFrame(step);
        };
        requestAnimationFrame(step);
    }
}
