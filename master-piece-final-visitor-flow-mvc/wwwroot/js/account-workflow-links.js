document.addEventListener('DOMContentLoaded',function(){
 'use strict';
 const menu=document.getElementById('userDropdown');if(!menu)return;
 [['/Membership/Subscription','My Subscription'],['/Sessions/Sessions','My Sessions']].forEach(([href,label])=>{if(Array.from(menu.querySelectorAll('a[href]')).some(link=>link.pathname===new URL(href, location.href).pathname))return;const a=document.createElement('a');a.className='dropdown-item';a.href=href;a.textContent=label;menu.append(a);});
});
