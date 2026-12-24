

document.addEventListener('DOMContentLoaded', () => {
    // 1. Count-up Animation للأرقام
   
    let statValues = document.querySelectorAll('.stat-value');

    let animateCountUp = (element) => {
        let target = parseInt(element.dataset.count) || 0;
        let duration = 1200;
        let startTime = performance.now();

        let animate = (currentTime) => {
            let elapsed = currentTime - startTime;
            let progress = Math.min(elapsed / duration, 1);
            // Easing function (easeOutQuad)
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

    // تشغيل Count-up عند ظهور الإحصائيات
    let statsObserver = new IntersectionObserver((entries) => {
        entries.forEach(entry => {
            if (entry.isIntersecting) {
                let value = entry.target;
                if (!value.dataset.animated) {
                    value.dataset.animated = 'true';
                    animateCountUp(value);
                }
                statsObserver.unobserve(value);
            }
        });
    }, { threshold: 0.3 });

    statValues.forEach(value => statsObserver.observe(value));

   
    // 2. زر "Find New Partners"
   
    let findPartnersBtn = document.getElementById('findPartnersBtn');

    if (findPartnersBtn) {
        findPartnersBtn.addEventListener('click', () => {
            showNotification('Opening partner search...', 'info');
            setTimeout(() => {
                window.SitePrefs.navigate('/Skills/SkillPartners');
            }, 700);
        });
    }

    
    // 3. أزرار "View Profile" للموصى بهم
   
    let viewPartnerBtns = document.querySelectorAll('.view-partner-btn');

    viewPartnerBtns.forEach(btn => {
        btn.addEventListener('click', (e) => {
            e.stopPropagation();
            let partner = btn.dataset.partner;
            showNotification(`Loading ${partner.replace(/-/g, ' ')}...`, 'info');

            setTimeout(() => {
                window.SitePrefs.navigate(`/Skills/PartnerProfile?partner=${partner}`);
            }, 700);
        });
    });

   
    // 4. النقر على Recommended Card
  
    let recommendedCards = document.querySelectorAll('.recommended-card');

    recommendedCards.forEach(card => {
        card.style.cursor = 'pointer';
        card.addEventListener('click', (e) => {
            if (e.target.classList.contains('view-partner-btn')) return;
            let btn = card.querySelector('.view-partner-btn');
            if (btn) btn.click();
        });
    });

   
    // 5. النقر على طلب (Request Item)
   
    let requestItems = document.querySelectorAll('.request-item');

    requestItems.forEach(item => {
        item.style.cursor = 'pointer';
        item.addEventListener('click', () => {
            showNotification('Opening request details...', 'info');
            setTimeout(() => {
                window.SitePrefs.navigate('/PeerRequests/List');
            }, 700);
        });
    });


  
   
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
        }, 1800);
    }

});