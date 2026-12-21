(() => {
    const readinessUrl = document.querySelector('[data-session-review-readiness]')?.dataset.sessionReviewReadiness;
    if (!readinessUrl) return;

    async function checkReadiness() {
        if (!document.hidden) {
            try {
                const response = await fetch(readinessUrl, { cache: 'no-store' });
                if (response.redirected || response.status === 401 || response.status === 403 || response.status === 404) return;
                if (response.status === 200) {
                    window.location.reload();
                    return;
                }
            } catch {
                // Leave the waiting status visible and retry after a transient connection failure.
            }
        }
        window.setTimeout(checkReadiness, 5000);
    }

    window.setTimeout(checkReadiness, 3000);
})();
