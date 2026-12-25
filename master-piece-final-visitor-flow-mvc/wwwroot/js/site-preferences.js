(function(){'use strict';
 if(window.__skillsSwapSitePreferencesReady)return;
 window.__skillsSwapSitePreferencesReady=true;
 const api=window.SitePrefs,prefs=api.prefs;
 const normal=s=>s.replace(/\s+/g,' ').trim();const dictionary={...window.SiteArabic,...window.AdminArabic};const lowerTranslations=new Map(Object.entries(dictionary).map(([key,value])=>[key.toLowerCase(),value]));const texts=new WeakMap(),attrs=new WeakMap();let busy=false;let dialog;
 const keep=/^[\s\d\W]*$|^[\w.+-]+@[\w.-]+\.[A-Za-z]+$|^(?:https?:\/\/|www\.)|^[A-Z]{1,3}$|^(?:JavaScript|React(?:\.js)?|Python|HTML(?:5)?|CSS(?:3)?|Node\.js|Figma|GitHub|LinkedIn|Facebook|Instagram|Zoom|SQL|MongoDB|Flutter|Django|PHP|C#|API|CSV|SMTP|OAuth|Skills|Swap|Skills Swap|Free|Plus|USD|UTC|Asia\/Amman|Europe\/London|America\/New_York|Asia\/Dubai)$/;
 function lookup(value){const key=normal(value),dict=dictionary;if(Object.prototype.hasOwnProperty.call(dict,key))return (value.match(/^\s*/)?.[0]||'')+dict[key]+(value.match(/\s*$/)?.[0]||'');
 const insensitive=lowerTranslations.get(key.toLowerCase());if(insensitive)return (value.match(/^\s*/)?.[0]||'')+insensitive+(value.match(/\s*$/)?.[0]||'');
 const titled=key.match(/^(.*?)(?: - | · )Skills Swap(?: Admin)?$/);if(titled)return lookup(titled[1])+' · Skills Swap';
 let m;if(m=key.match(/^(\d+)\. (.+)$/))return m[1]+'. '+lookup(m[2]);if(m=key.match(/^Showing (\d+)[–-](\d+) of (\d+) users$/))return `عرض ${m[1]}–${m[2]} من ${m[3]} مستخدمين`;if(m=key.match(/^(\d+) of (\d+) users$/))return `${m[1]} من ${m[2]} مستخدمين`;if(m=key.match(/^(\d+) swaps$/))return `${m[1]} اتفاقات`;if(m=key.match(/^(\d+:\d+) (AM|PM)$/))return m[1]+' '+(m[2]==='AM'?'ص':'م');if(m=key.match(/^Oct (\d+), (\d+)$/))return `${m[1]} أكتوبر ${m[2]}`;if(m=key.match(/^Preview: (Review|Warning|Suspended|Dismissed)\. Reason: ([\s\S]*?)\. No private conversation or meeting was accessed; no automatic report threshold is applied\.$/))return 'معاينة: '+lookup(m[1])+'. السبب: '+m[2]+'. لم تُفتح محادثة أو تفاصيل لقاء، ولم يُطبق حدّ تلقائي للبلاغات.';if(m=key.match(/^Suggested pace: (one|two|three) focused practice sessions? per week\. ([\s\S]+)$/))return 'وتيرة مقترحة: '+({one:'جلسة واحدة',two:'جلستان',three:'3 جلسات'}[m[1]])+' أسبوعيًا. '+(m[2].startsWith('Begin')?'ابدأ بالأساسيات واتفق على هدف صغير لكل جلسة.':'ابدأ بالمهارة غير المألوفة واتفق على مستواك مع الشريك.');if(m=key.match(/^Showing (\d+)[–-](\d+) of (\d+) demo skills$/))return `عرض ${m[1]}–${m[2]} من ${m[3]} مهارات توضيحية`;if(m=key.match(/^Page (\d+) of (\d+)$/))return `الصفحة ${m[1]} من ${m[2]}`;if(m=key.match(/^(\d+) (?:demo )?subcategories$/))return `${m[1]} تصنيفات فرعية`;if(m=key.match(/^(\d+) users$/))return `${m[1]} مستخدمين`;if(m=key.match(/^(Select|Edit|Delete|View) (.+)$/))return ({Select:'تحديد',Edit:'تعديل',Delete:'حذف',View:'عرض'}[m[1]])+' '+lookup(m[2]);
 if(m=key.match(/^\$?(\d+) \/ (month|year) \(proposed\)$/))return `${m[1]} دولارًا / ${m[2]==='month'?'شهر':'سنة'} (مقترح)`;
 if(m=key.match(/^Step (\d+)$/i))return `الخطوة ${m[1]}`;if(m=key.match(/^STEP (\d+)$/))return `الخطوة ${m[1]}`;
 if(key==='02 / YOUR SUGGESTED NEXT STEPS')return '02 / الخطوات المقترحة لك';
 if(m=key.match(/^You accepted (.+)'s request\./))return `قبلت طلب ${m[1]}. يمكنكما بدء التواصل.`;
 if(keep.test(key))return value;return value;}
 function translate(root=document.body){if(busy||!root)return;busy=true;try{
  for(const option of root.querySelectorAll?.("option[data-catalogue-en]") || []){
   const name=prefs.lang==="ar" && option.dataset.catalogueAr ? option.dataset.catalogueAr : option.dataset.catalogueEn;
   if(option.textContent!==name) option.textContent=name;
  }
  const walker=document.createTreeWalker(root,NodeFilter.SHOW_TEXT);let n;while(n=walker.nextNode()){
   if(!n.parentElement||n.parentElement.closest('script,style,textarea,[data-user-content],[data-no-translate]'))continue;
   let entry=texts.get(n);if(!entry||n.nodeValue!==entry.last){entry={source:n.nodeValue,last:n.nodeValue};texts.set(n,entry);}
   const replacement=prefs.lang==='ar'?lookup(entry.source):entry.source;
   if(n.nodeValue!==replacement)n.nodeValue=replacement;entry.last=n.nodeValue;
  }
  const elements=[...(root.nodeType===1?[root]:[]),...root.querySelectorAll('[placeholder],[title],[aria-label],input[type="submit"]')];
  elements.forEach(el=>['placeholder','title','aria-label',...(el.matches?.('input[type="submit"]')?['value']:[])].forEach(key=>{if(el.closest?.('[data-no-translate]')||!el.hasAttribute?.(key))return;let data=attrs.get(el);if(!data){data={};attrs.set(el,data);}let entry=data[key],current=el.getAttribute(key);if(!entry||current!==entry.last)entry=data[key]={source:current,last:current};const replacement=prefs.lang==='ar'?lookup(entry.source):entry.source;if(current!==replacement)el.setAttribute(key,replacement);entry.last=replacement;}));
 }finally{busy=false;}}
 function allLinks(){document.querySelectorAll('a[href]').forEach(a=>{const raw=a.getAttribute('href');if(a.hasAttribute('data-admin-preference')||!raw||raw.startsWith('#')||a.download||/^(mailto:|tel:|javascript:|data:)/.test(raw))return;const u=new URL(raw,location.href);if(api.isPage(u))a.href=api.decorate(u.href);});}
 function text(en,ar){return prefs.lang==='ar'?ar:en;}
 function languageIcon(){
  const icon=document.createElement('span');
  icon.className='site-language-icon';
  icon.setAttribute('aria-hidden','true');
  return icon;
 }
 function controls(){
  for(const link of document.querySelectorAll('[data-footer-contact]')){
   const label=text('Contact Us','تواصل معنا');
   if(link.textContent!==label)link.textContent=label;
  }
  document.querySelectorAll('[data-site-settings]').forEach(b=>{b.title=text('Display & language','المظهر واللغة');b.setAttribute('aria-label',b.title);});document.querySelectorAll('[data-site-theme]').forEach(b=>{b.textContent=prefs.theme==='dark'?'☀':'☾';b.setAttribute('aria-label',text('Switch color theme','تبديل المظهر'));});
  document.querySelectorAll('[data-site-language]').forEach(b=>{b.title=text('Switch to Arabic','التبديل إلى الإنجليزية');b.setAttribute('aria-label',b.title);});
  document.querySelectorAll('[data-wave-toggle]').forEach(b=>{b.textContent=prefs.wave?'Ⅱ':'▶';b.title=prefs.wave?text('Pause footer wave','إيقاف حركة موجة التذييل'):text('Play footer wave','تشغيل حركة موجة التذييل');b.setAttribute('aria-label',b.title);b.setAttribute('aria-pressed',String(prefs.wave));});}
 const titleSource=document.title;
 const titleArabic=document.querySelector('title')?.dataset.titleAr;
 function set(next){Object.assign(prefs,next);document.documentElement.lang=prefs.lang;document.documentElement.dir=prefs.lang==='ar'?'rtl':'ltr';document.documentElement.dataset.theme=prefs.theme;document.documentElement.dataset.wave=prefs.wave?'on':'off';try{history.replaceState(null,'',api.decorate(location.href));}catch{}translate();allLinks();controls();document.title=prefs.lang==='ar'?(titleArabic||lookup(titleSource)):titleSource;if(dialog?.open)renderDialog();}
 function button(action,label,symbol){const b=document.createElement('button');b.type='button';b.dataset[action]='';b.className='site-pref-button';b.textContent=symbol;b.setAttribute('aria-label',label);b.title=label;return b;}
 function renderDialog(){dialog.replaceChildren();dialog.dir=prefs.lang==='ar'?'rtl':'ltr';const head=document.createElement('div');head.className='site-pref-dialog-head';const h=document.createElement('h2');h.id='site-pref-title';h.textContent=text('Display preferences','تفضيلات العرض');const close=button('siteClose',text('Close','إغلاق'),'×');head.append(h,close);dialog.append(head);
  [['Language','اللغة','lang',[['en','English'],['ar','العربية']]],['Appearance','المظهر','theme',[['light',text('Light','فاتح')],['dark',text('Dark','داكن')]]]].forEach(([en,ar,key,options])=>{const group=document.createElement('fieldset'),legend=document.createElement('legend');legend.textContent=text(en,ar);if(key==='lang')legend.prepend(languageIcon());group.append(legend);options.forEach(([value,label])=>{const l=document.createElement('label'),input=document.createElement('input');input.type='radio';input.name='site-'+key;input.value=value;input.checked=prefs[key]===value;input.addEventListener('change',()=>set({[key]:value}));l.append(input,document.createTextNode(label));group.append(l);});dialog.append(group);});
  const wave=document.createElement('label');wave.className='site-pref-wave-choice';const input=document.createElement('input');input.type='checkbox';input.checked=prefs.wave;input.addEventListener('change',()=>set({wave:input.checked}));wave.append(input,document.createTextNode(text('Animate footer waves','تحريك موجة التذييل')));dialog.append(wave);const p=document.createElement('p');p.textContent=text('Display choices travel with internal links. No preferences are saved in browser storage.','تنتقل خيارات العرض مع الروابط الداخلية، ولا تُحفظ في تخزين المتصفح.');dialog.append(p);close.addEventListener('click',()=>dialog.close());}
 function openSettings(){if(!dialog){dialog=document.createElement('dialog');dialog.className='site-pref-dialog';dialog.setAttribute('aria-labelledby','site-pref-title');dialog.dataset.noTranslate='';document.body.append(dialog);}renderDialog();dialog.showModal();}
 function setup(){
  const toolbar=document.createElement('div');toolbar.className='site-preferences';toolbar.dataset.noTranslate='';
  const languageButton=button('siteLanguage','Switch language','');
  languageButton.append(languageIcon());
  toolbar.append(button('siteTheme','Switch color theme','☾'),languageButton,button('siteSettings','Display & language','⚙'));
  const sidebar=document.querySelector('.admin-sidebar');if(sidebar){toolbar.classList.add('site-preferences-admin');const target=sidebar.querySelector('.admin-sidebar-footer');(target||sidebar).prepend(toolbar);}else{const target=document.querySelector('.navbar-actions')||document.querySelector('.nav-buttons')||document.querySelector('.navbar-auth,.navbar-buttons')||document.querySelector('.navbar-container,.nav-container,.setup-header');if(target)target.append(toolbar);else{toolbar.classList.add('site-preferences-floating');document.body.prepend(toolbar);}}
  document.querySelectorAll('footer').forEach(footer=>{footer.classList.add('site-wave-footer');const wave=document.createElement('div');wave.className='site-footer-wave';wave.setAttribute('aria-hidden','true');wave.innerHTML='<svg viewBox="0 0 2880 60" preserveAspectRatio="none"><path d="M0 35 Q180 0 360 30 T720 30 T1080 30 T1440 35 Q1620 0 1800 30 T2160 30 T2520 30 T2880 35 V60 H0Z"/></svg>';const toggle=button('waveToggle','Pause footer wave','Ⅱ');toggle.classList.add('site-wave-toggle');toggle.dataset.noTranslate='';footer.append(wave,toggle);});
  document.addEventListener('click',e=>{const b=e.target.closest('button');if(!b)return;if(b.hasAttribute('data-site-theme'))set({theme:prefs.theme==='dark'?'light':'dark'});if(b.hasAttribute('data-site-language'))set({lang:prefs.lang==='ar'?'en':'ar'});if(b.hasAttribute('data-site-settings'))openSettings();if(b.hasAttribute('data-wave-toggle'))set({wave:!prefs.wave});});
  api.sourceText=element=>{if(!element)return '';const walker=document.createTreeWalker(element,NodeFilter.SHOW_TEXT);let node,all='';while(node=walker.nextNode())all+=(texts.get(node)?.source??node.nodeValue);return all;};api.translate=translate;api.text=value=>prefs.lang==='ar'?lookup(String(value)):String(value);api.matches=(value,query)=>normal(String(value)+' '+lookup(String(value))).toLowerCase().includes(normal(String(query)).toLowerCase());api.set=set;api.openSettings=openSettings;api.untranslated=()=>{const result=new Set();const w=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);let n;while(n=w.nextNode()){if(!n.parentElement||n.parentElement.closest('script,style,textarea,[data-user-content],[data-no-translate]'))continue;const key=normal(n.nodeValue);if(/[A-Za-z]/.test(key)&&!keep.test(key)&&!/[\u0600-\u06ff]/.test(key))result.add(key);}return [...result];};document.querySelectorAll('.message-bubble,.request-message,.review-comment,.user-details-bio').forEach(el=>el.dataset.userContent='');
  translate();allLinks();controls();
  document.title=prefs.lang==='ar'?(titleArabic||lookup(titleSource)):titleSource;
  const originalAlert=window.alert.bind(window),originalConfirm=window.confirm.bind(window);window.alert=value=>originalAlert(api.text(value));window.confirm=value=>originalConfirm(api.text(value));
  document.addEventListener('input',event=>event.target.setCustomValidity?.(''));document.addEventListener('change',event=>event.target.setCustomValidity?.(''));document.addEventListener('invalid',event=>{if(prefs.lang!=='ar')return;const el=event.target;if(el.validity.valueMissing)el.setCustomValidity('يرجى إكمال هذا الحقل.');else if(el.validity.typeMismatch)el.setCustomValidity('يرجى إدخال قيمة صحيحة لهذا الحقل.');else if(el.validity.tooShort)el.setCustomValidity('النص أقصر من الحد المطلوب.');},true);
  const observer=new MutationObserver(records=>{if(busy)return;let needs=false;for(const change of records){const element=change.target.nodeType===1?change.target:change.target.parentElement;if(element?.closest?.('[data-no-translate]'))continue;if(change.type==='characterData'){const entry=texts.get(change.target);if(entry&&change.target.nodeValue===entry.last)continue;}if(change.type==='attributes'){const entry=attrs.get(change.target)?.[change.attributeName];if(entry&&change.target.getAttribute(change.attributeName)===entry.last)continue;}needs=true;break;}if(needs){translate();allLinks();controls();}});observer.observe(document.body,{subtree:true,childList:true,characterData:true,attributes:true,attributeFilter:['placeholder','title','aria-label']});
 }
 if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',setup);else setup();
})();
