

document.addEventListener('DOMContentLoaded', () => {

    // 1. Progress Bar Animation (عند التحميل)
    let progressFill = document.getElementById('progressFill');

    if (progressFill) {
        // تأخير بسيط لبدء الأنيميشن
        setTimeout(() => {
            progressFill.style.width = '35%';
        }, 300);
    }

    // 2. أزرار "Continue Learning"
    let continueButtons = document.querySelectorAll('.continue-btn');

    continueButtons.forEach(btn => {
        btn.addEventListener('click', (e) => {
            e.stopPropagation();
            let skill = btn.dataset.skill;
            showNotification(`Continuing ${skill.replace(/-/g, ' ')}...`, 'info');

            setTimeout(() => {
                window.SitePrefs.navigate(`/Skills/SkillDetails?skill=${skill}`);
            }, 800);
        });
    });

    // 3. زر "Change Goal"
    let changeGoalBtn = document.getElementById('changeGoalBtn');

    if (changeGoalBtn) {
        changeGoalBtn.addEventListener('click', () => {
            if (confirm('Changing your goal will reset your progress. Are you sure?')) {
                showNotification('Opening goal selection...', 'info');
                setTimeout(() => {
                    window.SitePrefs.navigate('/Career/CareerPathSetup');
                }, 800);
            }
        });
    }

    // 4. النقر على Milestone مكتمل
    let completedMilestones = document.querySelectorAll('.milestone.completed');

    completedMilestones.forEach(milestone => {
        milestone.style.cursor = 'pointer';
        milestone.addEventListener('click', (e) => {
            if (e.target.closest('.continue-btn')) return;
            
            let title = milestone.querySelector('h3')?.textContent || '';
            showNotification(`Viewing "${title}" details...`, 'info');
        });
    });

    // 5. النقر على Milestone مقفل
    let lockedMilestones = document.querySelectorAll('.milestone.locked');

    lockedMilestones.forEach(milestone => {
        milestone.addEventListener('click', () => {
            let title = milestone.querySelector('h3')?.textContent || '';
            showNotification(`🔒 "${title}" is locked. Complete previous milestones first.`, 'info');
        });
    });

    // 6. Count-up للـ Progress Stats

    let statValues = document.querySelectorAll('.progress-stat-value');

    let animateCountUp = (element, target) => {
        let duration = 1000;
        let startTime = performance.now();

        let animate = (currentTime) => {
            let elapsed = currentTime - startTime;
            let progress = Math.min(elapsed / duration, 1);
            let eased = 1 - (1 - progress) * (1 - progress);
            let current = Math.floor(target * eased);
            
            element.textContent = current;

            if (progress < 1) {
                requestAnimationFrame(animate);
            } else {
                element.textContent = target;
            }
        };

        requestAnimationFrame(animate);
    };

    let statsObserver = new IntersectionObserver((entries) => {
        entries.forEach(entry => {
            if (entry.isIntersecting) {
                let el = entry.target;
                if (!el.dataset.animated) {
                    el.dataset.animated = 'true';
                    let target = parseInt(el.textContent) || 0;
                    el.textContent = '0';
                    animateCountUp(el, target);
                }
                statsObserver.unobserve(el);
            }
        });
    }, { threshold: 0.3 });

    statValues.forEach(el => statsObserver.observe(el));

    
    function showNotification(message, type = 'info') {
        let oldNotification = document.querySelector('.notification');
        if (oldNotification) oldNotification.remove();

        let notification = document.createElement('div');
        notification.className = `notification notification-${type}`;
        notification.innerHTML = `
            <span class="notification-icon">
                ${type === 'success' ? '✓' : type === 'error' ? '✕' : 'ℹ'}
            </span>
            <span class="notification-message">${message}</span>
        `;

        document.body.appendChild(notification);
        setTimeout(() => notification.classList.add('show'), 10);
        setTimeout(() => {
            notification.classList.remove('show');
            setTimeout(() => notification.remove(), 300);
        }, 2200);
    }
        
    // 7. منطق نافذة البحث عن شريك (Find Partner Modal)
    
    let partnerModal = document.getElementById('partnerModal');
    let closePartnerModal = document.getElementById('closePartnerModal');
    let modalSkillTitle = document.getElementById('modalSkillTitle');
    let findPartnerBtns = document.querySelectorAll('.find-partner-btn');
    let partnerTabs = document.querySelectorAll('.partner-tab');
    let regularList = document.getElementById('regular-partners-list');
    let expertList = document.getElementById('expert-partners-list');

    // فتح النافذة عند الضغط على زر Find a Partner
    findPartnerBtns.forEach(btn => {
        btn.addEventListener('click', (e) => {
            e.preventDefault();
            let skillName = btn.dataset.skill;
            if (modalSkillTitle) modalSkillTitle.textContent = skillName;
            
            // إعادة تعيين التبويبات للحالة الافتراضية (Regular)
            partnerTabs.forEach(t => t.classList.remove('active'));
            partnerTabs[0].classList.add('active');
            regularList.classList.remove('hidden');
            expertList.classList.add('hidden');

            partnerModal.classList.remove('hidden');
            document.body.style.overflow = 'hidden';
        });
    });

    // إغلاق النافذة
    if (closePartnerModal) {
        closePartnerModal.addEventListener('click', () => {
            partnerModal.classList.add('hidden');
            document.body.style.overflow = '';
        });
    }

    if (partnerModal) {
        partnerModal.addEventListener('click', (e) => {
            if (e.target === partnerModal) {
                partnerModal.classList.add('hidden');
                document.body.style.overflow = '';
            }
        });
    }

    // التبديل بين تبويبات (Regular / Experts)
    partnerTabs.forEach(tab => {
        tab.addEventListener('click', () => {
            partnerTabs.forEach(t => t.classList.remove('active'));
            tab.classList.add('active');

            if (tab.dataset.tab === 'regular') {
                regularList.classList.remove('hidden');
                expertList.classList.add('hidden');
            } else {
                regularList.classList.add('hidden');
                expertList.classList.remove('hidden');
            }
        });
    });

    // نافذة الترقية للـ Pro
    window.showProUpgrade = () => {
        window.SitePrefs.navigate("/ExpertBookings/Choose"); return;
        if (confirm('This is a Plus expert. You need to subscribe to Plus to book a live session.\n\nGo to Pricing page?')) {
            window.SitePrefs.navigate('/Membership/Pricing');
        }
    };

});