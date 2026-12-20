/* Hero playback controls */
document.addEventListener('DOMContentLoaded', () => {
    const hero = document.getElementById('home');
    if (!hero) return;

    const fitHeroToViewport = () => {
        const top = Math.max(0, Math.floor(hero.getBoundingClientRect().top + window.scrollY));
        hero.style.setProperty('--hero-top', top + 'px');
    };
    fitHeroToViewport();
    window.addEventListener('resize', fitHeroToViewport);
    const navbar = document.querySelector('.navbar');
    if (navbar && typeof ResizeObserver === 'function') {
        new ResizeObserver(fitHeroToViewport).observe(navbar);
    }


    const video = hero?.querySelector('.hero-bg-video');
    const controls = hero?.querySelector('.hero-video-controls');
    if (!video || !controls) return;

    const playButton = controls.querySelector('[data-hero-play]');
    const soundButton = controls.querySelector('[data-hero-sound]');
    const motion = window.matchMedia('(prefers-reduced-motion: reduce)');
    const root = document.documentElement;

    const updateControls = () => {
        const arabic = root.lang.toLowerCase().startsWith('ar');
        playButton.textContent = video.paused ? (arabic ? 'تشغيل' : 'Play') : (arabic ? 'إيقاف مؤقت' : 'Pause');
        soundButton.textContent = video.muted ? (arabic ? 'تشغيل الصوت' : 'Unmute') : (arabic ? 'كتم الصوت' : 'Mute');
    };
    const showNativeControls = () => {
        video.controls = true;
        controls.hidden = true;
    };

    video.muted = true;
    video.controls = false;
    controls.hidden = false;
    playButton.addEventListener('click', () => {
        if (video.paused) video.play().catch(showNativeControls);
        else video.pause();
    });
    soundButton.addEventListener('click', () => { video.muted = !video.muted; });
    for (const event of ['play', 'pause', 'volumechange']) video.addEventListener(event, updateControls);
    motion.addEventListener('change', event => {
        if (event.matches) video.pause();
    });
    new MutationObserver(updateControls).observe(root, { attributes: true, attributeFilter: ['lang'] });
    updateControls();
    if (!motion.matches) video.play().catch(updateControls);
});

/* 2. SCROLL REVEAL ANIMATIONS  */
document.addEventListener('DOMContentLoaded', () => {
    let observerOptions = {
        root: null,
        rootMargin: '0px',
        threshold: 0.1
    };

    let observer = new IntersectionObserver((entries) => {
        entries.forEach(entry => {
            if (entry.isIntersecting) {
                entry.target.classList.add('visible');
                observer.unobserve(entry.target);
            }
        });
    }, observerOptions);

    let revealElements = document.querySelectorAll('.reveal');
    revealElements.forEach(el => observer.observe(el));
});


/* 3. MAIN CATEGORY MODAL LOGIC  */
document.addEventListener('DOMContentLoaded', () => {
    let categoryModal = document.getElementById('categoryModal');
    let closeCategoryModal = document.getElementById('closeCategoryModal');
    let modalCategoryTitle = document.getElementById('modalCategoryTitle');
    let modalCategoryIcon = document.getElementById('modalCategoryIcon');
    
    // دالة لفتح النافذة
    function openCategoryModal(categoryKey, categoryName, icon) {
        if (!categoryModal) return;

        if (modalCategoryTitle) modalCategoryTitle.textContent = categoryName;
        if (modalCategoryIcon) modalCategoryIcon.textContent = icon;

        let allGrids = document.querySelectorAll('.sub-category-grid');
        allGrids.forEach(grid => grid.classList.add('hidden'));

        let targetGrid = document.getElementById(`sub-${categoryKey}`);
        if (targetGrid) {
            targetGrid.classList.remove('hidden');
        }

        categoryModal.classList.remove('hidden');
        document.body.style.overflow = 'hidden';
    }

    // دالة لإغلاق النافذة
    function closeModalFn() {
        if (!categoryModal) return;
        categoryModal.classList.add('hidden');
        document.body.style.overflow = '';
    }

    // ربط بطاقات الفئات الرئيسية
    let categoryCards = document.querySelectorAll('.categories .category-card');
    
    categoryCards.forEach(card => {
        card.addEventListener('click', (e) => {
            e.preventDefault();
            
            let categoryName = card.querySelector('h3').textContent;
            let icon = card.querySelector('.cat-icon').textContent;
            let categoryKey = card.dataset.category || window.SitePrefs.sourceText(card.querySelector('h3')).toLowerCase().split(' ')[0]; 

            openCategoryModal(categoryKey, window.SitePrefs.prefs.lang === 'ar' ? 'مهارات '+categoryName : categoryName+' Skills', icon);
        });
    });

    // إغلاق النافذة
    if (closeCategoryModal) closeCategoryModal.addEventListener('click', closeModalFn);

    if (categoryModal) {
        categoryModal.addEventListener('click', (e) => {
            if (e.target === categoryModal) closeModalFn();
        });
    }

    document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && categoryModal && !categoryModal.classList.contains('hidden')) {
            closeModalFn();
        }
    });
  
});

