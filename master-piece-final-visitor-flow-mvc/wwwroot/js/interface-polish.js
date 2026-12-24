/* Decorative background, shared actions, accessible monochrome navigation icons. */
document.addEventListener('DOMContentLoaded',function(){
 'use strict';const prefs=window.SitePrefs;
 document.querySelectorAll('.soft-motion-section').forEach(section=>{const layer=document.createElement('div');layer.className='ambient-decoration';layer.setAttribute('aria-hidden','true');layer.setAttribute('data-no-translate','');layer.innerHTML='<svg viewBox="0 0 1600 600" preserveAspectRatio="none" fill="none"><g stroke="currentColor" stroke-width="1"><path d="M-80 90C230 210 450-110 850 70S1320 190 1700 20"/><path d="M-80 112C240 240 450-90 850 92S1320 215 1700 44"/><path d="M-100 540C350 350 590 710 1120 510S1450 430 1700 500"/></g><circle cx="220" cy="140" r="3"/><circle cx="1430" cy="112" r="3"/><circle cx="1250" cy="520" r="2.5"/></svg>';section.prepend(layer);});
 const paths={chat:'<path d="M21 11.5a8.5 8.5 0 0 1-8.5 8.5H4l-2 2V11.5a9.5 9.5 0 0 1 19 0Z"/><path d="M7 11h10M7 15h6"/>'};
 document.querySelectorAll('#messagesBtn').forEach(button=>{[...button.childNodes].filter(n=>n.nodeType===3).forEach(n=>n.remove());const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');svg.innerHTML=paths.chat;button.prepend(svg);button.addEventListener('click',e=>{e.preventDefault();e.stopImmediatePropagation();prefs.navigate('/LearningChat/Index');},true);});
 document.querySelectorAll('button[class*="btn"],a[class*="btn"],.block-edit-btn,.navbar-login,.navbar-signup,button[type="submit"]').forEach(button=>{if(button.closest('.site-preferences')||button.matches('.navbar-icon-btn,.chat-icon-btn,.chat-input-icon,.password-toggle,.admin-mobile-menu,.dropdown-logout'))return;if(!button.classList.contains('btn'))button.classList.add('site-action-button');});
 // Native details provides keyboard and screen-reader support without custom accordion state.
 document.querySelectorAll('.faq-list details').forEach(item=>item.addEventListener('toggle',()=>{if(item.open)item.parentElement.querySelectorAll('details').forEach(other=>{if(other!==item)other.open=false;});}));
 // Confirm, then submit the server-side Identity logout form.
 document.querySelectorAll('#logoutBtn,#adminLogout,.admin-dropdown-logout').forEach(button => {
  button.addEventListener('click', event => {
   const form = button.form || document.getElementById('siteLogoutForm');
   const dialog = document.createElement('dialog');
   if (!form || typeof dialog.showModal !== 'function') return;
   event.preventDefault();
   event.stopImmediatePropagation();
   const text = value => prefs?.text?.(value) ?? value;
   dialog.className = 'site-logout-dialog';
   const title = document.createElement('h2');
   title.id = 'site-logout-title';
   title.textContent = text('Log out of your account?');
   dialog.setAttribute('aria-labelledby', title.id);
   const actions = document.createElement('div');
   actions.className = 'form-actions';
   const cancel = document.createElement('button');
   const confirm = document.createElement('button');
   cancel.type = confirm.type = 'button';
   cancel.className = 'btn btn-outline';
   confirm.className = 'btn btn-primary';
   cancel.textContent = text('Cancel');
   confirm.textContent = text('Log out');
   cancel.addEventListener('click', () => dialog.close());
   confirm.addEventListener('click', () => {
    confirm.disabled = true;
    form.requestSubmit();
   });
   actions.append(cancel, confirm);
   dialog.append(title, actions);
   document.body.append(dialog);
   dialog.addEventListener('close', () => { dialog.remove(); button.focus(); }, { once: true });
   dialog.showModal();
   cancel.focus();
  }, true);
 });
});
