"use strict";
const ui={
 customer:{name:"مشتری",title:"باشگاه و هدیه‌های شما",description:"پیشرفت باشگاه، دعوت دوستان، ماندهٔ هدیه و تنظیمات اعلان را یک‌جا ببینید.",modules:[
  {tag:"باشگاه",title:"باشگاه سراسری",text:"برای دیدن پیشرفت حساب و هدف هر شعبه، وارد شوید.",items:["هدف دورهٔ نمونهٔ باشگاه","جزئیات امتیاز و هدیه"]},
  {tag:"اعتبار",title:"هدیه‌های فعال و منقضی",text:"اعتبار هدیه از ماندهٔ پول پرداختی جداست.",items:["مانده، تاریخ دریافت و انقضا","تاریخچهٔ جداگانهٔ مصرف هدیه"]},
  {tag:"دعوت و ترجیحات",title:"دعوت، تولد و علاقه‌مندی",text:"لینک و QR دعوت، محدودهٔ ذخیره‌شده و انتخاب مستقل کانال‌ها.",items:["هدیهٔ تولد: پیش‌فرض خاموش","رضایت پیامک، ایمیل و اعلان داخلی"],action:"تنظیمات بعد از اتصال پنل فعال می‌شود"}
 ]},
 owner:{name:"کافه‌دار",title:"مدیریت رشد شعبه",description:"باشگاه، خدمت، رسانه و کمپین‌ها را برای هر شعبه جدا ببینید.",modules:[
  {tag:"شعبه",title:"شعب و جمع عملکرد",text:"ترکیب نتایج فقط از شعب مجاز مالک.",items:["انتخاب شعبه","بازدید و فروش دوره‌ای"]},
  {tag:"باشگاه و خدمت",title:"امتیاز، اعتبار و ظرفیت",text:"قوانین باشگاه و خدمت اختیاری فقط برای همان شعبه.",items:["مهلت آماده‌سازی","قیمت و رضایت صریح مشتری","گالری، ویدئو و پانوراما"]},
  {tag:"کمپین",title:"جشنواره و تبلیغ",text:"هزینه‌ها و بودجه از نتیجهٔ طبیعی جدا نمایش داده می‌شوند.",items:["تأیید عضویت مالک","نشان «تبلیغ»","گزارش نمایش، کلیک و فروش"],action:"تنظیمات فقط در پنل متصل"}
 ]},
 marketer:{name:"بازاریاب",title:"جذب و سهم بازاریاب",description:"معرفی شعبه، معرفی مشتری و وضعیت پاداش را جدا دنبال کنید.",modules:[
  {tag:"جذب",title:"شعبه و مشتری معرفی‌شده",text:"رابط مستقل برای مسیرهایی که به بازاریاب واگذار شده‌اند.",items:["کانال کد، لینک یا QR","اولین خرید واجد شرایط"]},
  {tag:"محاسبه",title:"پاداش ثابت و سهم مستمر",metric:"۰ تومان",text:"عنوان‌ها نوع‌های مختلف سهم را نشان می‌دهند.",items:["زمان باقی‌ماندهٔ دوره","نرخ و سهم تأییدشدهٔ سایت"]},
  {tag:"وضعیت",title:"ثبت تا پرداخت",text:"تاریخ و وضعیت هر پاداش جداگانه نمایش داده می‌شود.",items:["در انتظار بررسی","تأییدشده","ارسال یا پرداخت قطعی"],action:"دادهٔ واقعی به این پیش‌نمایش وصل نیست"}
 ]},
 manager:{name:"مدیر",title:"عملیات و گزارش چندشهری",description:"شهر، محله، کمپین، گزارش و نسخهٔ قالب را با دسترسی محدود دنبال کنید.",modules:[
  {tag:"مدیریت",title:"شهر، نقش و تنظیمات",text:"محله‌ها و مجوزها بر اساس حوزهٔ مدیر.",items:["شهر، محله و محدوده","تعرفه، بودجه و پیش‌نمایش مالی","قالب اعلان و نرخ محلی"]},
  {tag:"کنترل کیفیت",title:"انتشار و پرونده‌های باز",text:"پیش‌نمایش، بازگشت قالب و رسیدگی دستی به گزارش مشکوک.",items:["انتشار فقط پس از تأیید","متن خصوصی برای نقش مجاز","هیچ انسداد خودکاری در پیش‌نمایش نیست"]},
  {tag:"گزارش و پشتیبان",title:"گزارش قابل دانلود و وضعیت بازیابی",text:"مقایسه بر اساس تاریخ و شهر، بدون دادهٔ خارج از حوزه.",items:["اکسل و PDF فارسی","زمان‌بندی و آخرین اجرای موفق","پشتیبانی‌نشده‌ها غیرفعال می‌مانند"],action:"گزارش نمونه هنوز به این صفحه وصل نیست"}
 ]}
};
const panel=document.getElementById("role-workspace");
const status=document.getElementById("workspace-status");
const tabs=Array.from(document.querySelectorAll('[role="tab"]'));
const text=(tag,value,className)=>{const e=document.createElement(tag);e.textContent=value||"";if(className)e.className=className;return e;};
function select(role,focusTab=false){
 const model=ui[role];if(!model)return;
 for(const tab of tabs){const on=tab.dataset.role===role;tab.setAttribute("aria-selected",String(on));tab.tabIndex=on?0:-1;if(on&&focusTab)tab.focus();}
 panel.setAttribute("aria-labelledby","role-"+role);
 const hero=text("div","","role-hero");
 hero.append(text("span","پیش‌نمایش "+model.name,"index"),text("h2",model.title),text("p",model.description));
 const cards=text("div","","grid");
 for(const data of model.modules){
  const card=text("article","","module");card.append(text("span",data.tag,"module-tag"),text("h3",data.title));
  if(data.metric)card.append(text("strong",data.metric,"metric"));
  if(data.text)card.append(text("p",data.text));
  if(data.items){const list=text("ul");for(const item of data.items)list.append(text("li",item));card.append(list);}
  if(data.action){const action=text("button",data.action);action.disabled=true;action.type="button";card.append(action);}
  cards.append(card);
 }
 panel.replaceChildren(hero,cards);
 activeRequest++;connectControls(role,cards);
 status.textContent="پیش‌نمایش پنل "+model.name+" نمایش داده شد.";
}
for(const [i,tab] of tabs.entries()){
 tab.addEventListener("click",()=>select(tab.dataset.role));
 tab.addEventListener("keydown",event=>{
  const newIndex=event.key==="ArrowLeft"?(i+1)%tabs.length:event.key==="ArrowRight"?(i+tabs.length-1)%tabs.length:
    event.key==="Home"?0:event.key==="End"?tabs.length-1:-1;
  if(newIndex>=0){event.preventDefault();select(tabs[newIndex].dataset.role,true);}
 });
}

let activeRequest=0;
const numbers=new Intl.NumberFormat("fa-IR");
const dateFormat=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{dateStyle:"medium",timeZone:"Asia/Tehran"});
const customerApi="/api/discovery/preview";
const staffApi="/api/discovery/ops";
const label={1:"سراسری",2:"شعبه",3:"تولد",4:"دعوت",5:"سهم بازاریاب"};
const channel={1:"پیامک",2:"ایمیل",3:"صندوق داخلی",4:"مرورگر"};
const movement={1:"مصرف",2:"انقضا",3:"بازگشت",4:"ابطال"};
const num=v=>numbers.format(v??0);
const amount=v=>num(v)+" ریال";
const date=v=>v?dateFormat.format(new Date(v)):"ندارد";
function row(card,k,v){
 const item=text("div","","data-row");
 item.append(text("span",k),text("strong",v));
 card.append(item);
}
function box(root,title,items,render,fallback="موردی برای نمایش نیست."){
 const card=text("section","","module connected-card");
 card.append(text("h3",title));
 if(items?.length){for(const x of items)render(card,x);}
 else card.append(text("p",fallback));
 root.append(card);
}
async function api(path,body,signal){
 const res=await fetch(path,{credentials:"same-origin",cache:"no-store",signal,
   ...(body?{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify(body)}:{})});
 if(!res.ok){const err=new Error("preview");err.status=res.status;try{err.reason=(await res.json()).reason;}catch{}throw err;}
 return res.json();
}
function renderConnected(root,role,data){
 if(role==="customer"){
  box(root,"باشگاه سراسری و شعبه",data.clubs,(c,d)=>row(c,d.code+" · "+label[d.kind],num(d.points)+" امتیاز"),"هنوز امتیازی ثبت نشده است.");
  box(root,"شرایط جاری باشگاه سراسری",data.globalRules,(c,d)=>{
   const award=d.fixedAwardRial!=null?amount(d.fixedAwardRial):d.awardBasisPoints!=null?num(d.awardBasisPoints/100)+"٪":"اعلام نشده";
   row(c,"حداقل مبلغ خرید واجد شرایط · پاداش "+award,amount(d.minimumOrderRial));
  },"قانون فعالی برای نمایش وجود ندارد.");
  box(root,"پیشرفت اهداف باشگاه شعبه",data.branchGoals,(c,d)=>{
   const visits=d.kind===1, spend=d.kind===2;
   if(visits||spend){
    const value=visits?d.visits:d.netRial, target=visits?d.visitTarget:d.spendRial;
    const label=visits?"مراجعهٔ نهایی‌شده":"خرید خالص نهایی‌شده";
    const fmt=visits?num:amount;
    row(c,d.branch+" · "+label,fmt(value)+" از "+fmt(target));
    if(target>0){const bar=text("progress");bar.max=target;bar.value=Math.max(0,Math.min(value,target));bar.setAttribute("aria-label",d.branch+"، "+label);c.append(bar);}
   }else if(d.kind===3){
    row(c,d.branch+" · بازگشت پس از "+num(d.idleDays)+" روز",d.previousUtc?"آخرین مراجعه: "+date(d.previousUtc):"هنوز مراجعه‌ای ثبت نشده");
   }
   row(c,"پایان دوره",date(d.untilUtc));
  },"هدف فعالی برای این شعبه‌ها وجود ندارد.");
  box(root,"ماندهٔ هدیه و تاریخ انقضا",data.gifts,(c,d)=>row(c,label[d.kind]+" · "+date(d.expiresUtc),d.expired?"منقضی":amount(d.availableRial)));
  box(root,"تاریخچهٔ اعتبار هدیه",data.history,(c,d)=>row(c,(movement[d.kind]||"تغییر")+" · "+date(d.recordedUtc),amount(d.amountRial)));
  box(root,"کدهای فعال دعوت",data.referralCodes,(c,d)=>row(c,d.code,date(d.expiresUtc)),data.features.refer?"کد فعالی ندارید.":"قابلیت دعوت خاموش است.");
  box(root,"رضایت اعلان‌ها و تولد",data.consent,(c,d)=>row(c,channel[d.channel],d.active?"رضایت ثبت شده":"لغو شده"),data.features.notices?"رضایتی ثبت نشده.":"اعلان‌ها خاموش‌اند.");
  root.append(noticeControls(data));
  if(data.features.notices)root.append(preferenceControls());
  root.append(inviteControls(data));
  root.append(birthdayControls(data.features.birthday));
  if(data.features.support)root.append(chatControls(role,data.tickets));
  box(root,"پرونده‌های پشتیبانی",data.tickets,(c,d)=>row(c,d.subject,d.closedUtc?"بسته":"باز"));
  box(root,"شعبه‌های علاقه‌مندی",data.favorites,(card,d)=>{
   row(card,d.name,"ذخیره‌شده");
   const remove=text("button","حذف از علاقه‌مندی");
   remove.type="button";
   remove.addEventListener("click",async()=>{
    remove.disabled=true;
    try{await api(customerApi+"/favorite",{branchId:d.id,add:false});remove.textContent="حذف شد";}
    catch{remove.textContent="دوباره تلاش کنید";remove.disabled=false;}
   });
   card.append(remove);
  });
 } else if(role==="marketer"){
  box(root,"دوره‌های معرفی شعبه",data.periods,(c,d)=>row(c,date(d.effectiveUntilUtc)+" · "+(d.active?num(Math.max(0,Math.ceil((new Date(d.effectiveUntilUtc)-Date.now())/86400000)))+" روز مانده":"خارج از دوره"),amount(d.firstSaleAwardRial)+" · "+num(d.commissionShareBasisPoints/100)+"٪"),data.active?"دوره‌ای برای این حساب ثبت نشده.":"پاداش بازاریابی خاموش است.");
  box(root,"شعبه‌های معرفی‌شده",data.acquired,(c,d)=>row(c,d.name,d.businessReview===1?"تأیید شده":"در انتظار تأیید"));
  box(root,"معرفی مشتری بر اساس کانال",data.referrals,(c,d)=>row(c,({1:"کد",2:"لینک",3:"QR"})[d.channel],num(d.invited)+" معرفی · "+num(d.qualified)+" خرید واجد شرایط"));
  box(root,"سوابق پاداش",data.grants,(c,d)=>row(c,(({1:"اولین فروش شعبه",2:"سهم مستمر",3:"جذب مشتری"})[d.awardKind]||"پاداش")+" · "+date(d.recordedUtc),amount(d.grantedRial)));
  root.append(marketerPayoutControls(false));
  const payout=data.payoutOverview;
  const title=payout?.state==="RecordedUnverified"?"پاداش ثبت شده؛ واریز بانکی تأیید نشده است.":
    payout?.state==="Disabled"?"پیگیری پاداش بازاریابی خاموش است.":"برای این حساب هنوز پاداشی ثبت نشده است.";
  box(root,"وضعیت تسویهٔ بازاریاب",[title],(c,d)=>{
   c.append(text("p",d));
   for(const e of payout?.amounts??[]){
    const kind=({1:"پاداش اولین فروش",2:"سهم مستمر",3:"پاداش جذب مشتری"})[e.kind]??"پاداش";
    row(c,kind+" · "+num(e.count)+" ثبت",amount(e.recordedRial));
   }
   c.append(text("p","مبلغ ثبت‌شده، واریزی بانکی نیست. اتصال به بانک در این پیش‌نمایش غیرفعال است."));
  });
 } else {
  if(role==="owner"&&data.totals){
   const t=data.totals;
   box(root,"جمع شعبه‌های مجاز در شهر گزارش",[t],(card,total)=>{
    row(card,"شعبه‌ها",num(total.branches));
    row(card,"تعداد رزروها",num(total.bookings));
    row(card,"بستانکار ثبت‌شدهٔ شعبه‌ها",amount(BigInt(total.creditRial)));
    row(card,"بدهکار ثبت‌شدهٔ شعبه‌ها",amount(BigInt(total.debitRial)));
    if(total.listedBranches<total.branches)card.append(text("p","جمع شامل همهٔ شعبه‌های مجاز این شهر است؛ جزئیات "+num(total.listedBranches)+" شعبه در فهرست آمده است."));
    card.append(text("p","ارقام ثبت‌شده در دفتر مالی‌اند، نه واریزی بانکی."));
   });
  }
  box(root,"گزارش شعبه‌های مجاز",data.report,(c,d)=>row(c,d.name+" · "+num(d.bookings)+" رزرو",amount(d.branchCreditRial)), "برای این حساب و این دوره شعبهٔ گزارش‌پذیر نیست.");
  box(root,"خدمات اختیاری",data.services,(c,d)=>row(c,d.name,d.enabled?"فعال":"خاموش"),data.servicesOn?"خدمتی ثبت نشده.":"خدمات اختیاری خاموش‌اند.");
  if(role==="owner")root.append(ownerControls(data.report));
  if(role==="manager")root.append(cmsControls());
  if(role==="manager")root.append(regionControls());
  if(role==="manager")root.append(promoControls());
  if(role==="manager")root.append(tariffControls());
  if(role==="manager")root.append(mediaControls(role));
  if(role==="manager")root.append(riskControls());
  if(role==="manager")root.append(roleAndCommissionControls());
  if(role==="manager")root.append(backupControls());
  if(role==="manager")root.append(integrationControls());
  if(role==="manager"||role==="owner")root.append(compareControls());
  if(role==="manager")root.append(chatControls(role));
  if(role==="manager")root.append(reportScheduleControls());
  if(role==="manager")root.append(marketerPayoutControls(true));
 }
}
function connectControls(role,previewCards){
 const root=text("section","","preview-connect");
 const buttons=text("div","","connect-actions");
 const feed=text("div","","grid connected-grid");
 const announce=text("p","اتصال به پیش‌نمایش جداگانه و داده‌های کاملاً ساختگی.","data-status");announce.setAttribute("role","status");
 const refresh=text("button","دریافت دادهٔ آزمایشی");refresh.type="button";
 const next=text("button","ورود آزمایشی به پنل "+ui[role].name);next.type="button";
 buttons.append(refresh,next);
 if(role==="owner"){
  const altOwner=text("button","ورود با کافه‌دار آزمایشی دوم");altOwner.type="button";
  altOwner.addEventListener("click",()=>perform(true,2));buttons.append(altOwner);
 }
 if(role==="customer"){
  const alt=text("button","ورود با مشتری آزمایشی دوم");alt.type="button";
  alt.addEventListener("click",()=>perform(true,2));buttons.append(alt);
 }
 root.append(buttons,announce,feed);
 panel.append(root);
 if(role==="customer")venueControls(panel);
 const fetchPath=role==="customer"?customerApi:staffApi;
 const controls=Array.from(buttons.querySelectorAll("button"));
 async function perform(signIn=false,account=1){
  const n=++activeRequest;
  const controller=new AbortController();
  const timer=setTimeout(()=>controller.abort(),12000);
  for(const b of controls)b.disabled=true;
  feed.replaceChildren();
  announce.textContent="در حال خواندن دادهٔ آزمایشی…";
  try{
   if(signIn){
    if(role==="customer"){
     const c=await api(customerApi+"/challenge",{account},controller.signal);
     if(n!==activeRequest||!root.isConnected)return;
     await api(customerApi+"/signin",{account,challenge:c.challenge,code:c.sampleCode},controller.signal);
    }else await api(staffApi+"/signin",{role,alias:role==="owner"?account:1},controller.signal);
   }
   if(n!==activeRequest||!root.isConnected)return;
   const data=await api(fetchPath+"/growth-v2",null,controller.signal);
   if(n!==activeRequest||!root.isConnected)return;
   if(role!=="customer"&&data.role?.toLowerCase()!==role){
     announce.textContent="ابتدا با همین نقش وارد شوید.";return;
   }
   renderConnected(feed,role,data);
   if(role==="owner"||role==="manager")feed.prepend(reportControls(root,feed,announce,role));
   if(role==="customer")previewCards.remove();
   announce.textContent="دادهٔ آزمایشی حساب مجاز بارگذاری شد.";
  }catch(error){
   if(n!==activeRequest||!root.isConnected)return;
   announce.textContent=error.status===401?"ابتدا با حساب آزمایشی همین پنل وارد شوید.":
     error.status===404?"این پیش‌نمایش مستقل در اجرای فعلی فعال نیست.":
     error.status===429?"تعداد تلاش‌ها زیاد است. دوباره کمی بعد تلاش کنید.":
     "داده‌ها دریافت نشد. دوباره تلاش کنید.";
  }finally{clearTimeout(timer);if(n===activeRequest&&root.isConnected)for(const b of controls)b.disabled=false;}
 }
 refresh.addEventListener("click",()=>perform());
 next.addEventListener("click",()=>perform(true));
}


function reportControls(root,feed,announce,role){
 const box=text("div","","report-controls");
 const fields=[];
 for(const caption of ["از تاریخ","تا تاریخ (شامل)"]){
  const label=text("label",caption);
  const input=text("input");input.type="date";input.setAttribute("aria-label",caption);
  label.append(input);box.append(label);fields.push(input);
 }
 const btn=text("button","نمایش گزارش");btn.type="button";box.append(btn);
 const downloads=text("span","","report-files");
 const attach=(query="")=>{
  downloads.replaceChildren();
  for(const [format,title] of [["xlsx","دریافت اکسل"],["pdf","دریافت پی‌دی‌اف"]]){
   const link=text("a",title);
   link.href=staffApi+"/growth-v2/download/"+format+query;link.download="";downloads.append(link);
  }
 };
 attach(); box.append(downloads);
 btn.addEventListener("click",async()=>{
  if(!fields[0].value||!fields[1].value||fields[0].value>fields[1].value){
   announce.textContent="ابتدا تاریخ شروع و پایان معتبر انتخاب کنید.";return;
  }
  const start=new Date(fields[0].value+"T00:00:00+03:30");
  const end=new Date(new Date(fields[1].value+"T00:00:00+03:30").getTime()+86400000);
  const query="?"+new URLSearchParams({from:start.toISOString(),until:end.toISOString()});
  const n=++activeRequest;
  btn.disabled=true;announce.textContent="در حال خواندن گزارش بازهٔ انتخابی…";
  try{
   const data=await api(staffApi+"/growth-v2"+query);
   if(n!==activeRequest||!feed.isConnected)return;
   if(data.role?.toLowerCase()!==role){announce.textContent="ابتدا با همین نقش وارد شوید.";return;}
   feed.replaceChildren();
   renderConnected(feed,role,data);
   if(data.report?.length)attach(query);else downloads.replaceChildren();
   feed.prepend(box);
   announce.textContent="گزارش همین بازه و فقط شعبه‌های مجاز نمایش داده شد.";
  }catch(error){if(n===activeRequest&&feed.isConnected)announce.textContent=error.status===400?"بازه باید حداکثر یک سال باشد.":"گزارش دریافت نشد.";}
  finally{btn.disabled=false;}
 });
 return box;
}
const venueBrandLabel={nowruz:"حال‌وهوای نوروز",yalda:"حال‌وهوای یلدا"};
function venueBanner(brand){
 const ribbon=text("div","","venue-brand-ribbon");
 if(brand.motion==="fade")ribbon.classList.add("venue-brand-move");
 if(brand.logo==="cup"){
  const img=text("img");img.src="/cafe-icon.svg";img.alt="نشان فنجان کافه‌یاب";img.width=36;img.height=36;ribbon.append(img);
 }else if(brand.logo==="letter"){
  const mark=text("span","ک","venue-brand-letter");mark.setAttribute("aria-label","نشان نوشتاری کافه‌یاب");ribbon.append(mark);
 }
 if(venueBrandLabel[brand.season]){
  const season=text("span",venueBrandLabel[brand.season],"venue-brand-season");
  season.classList.add(brand.season==="nowruz"?"venue-spring":"venue-winter");ribbon.append(season);
 }
 return ribbon;
}
async function publicVenueMap(shell,branch,percent){
 if(!Number.isFinite(branch.latitude)||!Number.isFinite(branch.longitude))return;
 const view=text("figure","","venue-brand-map");shell.append(view);
 try{
  const data=await api("/maps/bushehr-streets.json");
  if(!view.isConnected)return;
  const [south,west,north,east]=data.bounds;
  if(!(north>south&&east>west)||branch.latitude<south||branch.latitude>north||branch.longitude<west||branch.longitude>east){view.remove();return;}
  const ns="http://www.w3.org/2000/svg";
  const mark=(tag,attrs)=>{const n=document.createElementNS(ns,tag);for(const [k,v] of Object.entries(attrs))n.setAttribute(k,String(v));return n;};
  const x=b=>(b-west)/(east-west)*640,y=a=>(north-a)/(north-south)*360;
  const svg=mark("svg",{viewBox:"0 0 640 360",role:"img","aria-label":"موقعیت شعبه روی نقشهٔ محلی بوشهر"});
  const roads=data.major.slice(0,480).map(way=>way.map((i,n)=>{
   const [a,b]=data.nodes[i];return (n?"L":"M")+x(b/1e6).toFixed(1)+" "+y(a/1e6).toFixed(1);
  }).join("")).join("");
  svg.append(mark("path",{d:roads,fill:"none",stroke:"#315c51","stroke-width":1.1,opacity:percent/100}));
  svg.append(mark("circle",{cx:x(branch.longitude),cy:y(branch.latitude),r:8,fill:"#be5423",stroke:"white","stroke-width":2}));
  const cap=text("figcaption","موقعیت شعبه · نقشهٔ محلی بوشهر");
  const link=text("a"," · مشارکت‌کنندگان نقشهٔ باز");link.href="https://www.openstreetmap.org/copyright";cap.append(link);
  view.append(svg,cap);
 }catch{if(view.isConnected)view.remove();}
}

function venueControls(root){
 const area=text("section","","preview-connect");
 const tools=text("div","","connect-actions");
 const search=text("button","نمایش شعبه‌های آزمایشی");search.type="button";
 const choices=text("select");choices.hidden=true;choices.setAttribute("aria-label","انتخاب شعبه");
 const note=text("p","پیشنهادها از دادهٔ ساختگی خوانده می‌شوند.","data-status");note.setAttribute("role","status");
 const cards=text("div","","grid connected-grid");
 tools.append(search,choices);
 area.append(tools,note,cards);root.append(area);
 async function show(){
  cards.replaceChildren();cards.removeAttribute("style");cards.classList.remove("venue-presentation");if(!choices.value)return;
  try{
   const data=await api(customerApi+"/growth-v2/venue/"+encodeURIComponent(choices.value));
   if(!area.isConnected)return;
   const shell=text("section","","module");
   shell.append(text("h3",data.branch.name),text("p",data.branch.address));
   if(data.profile?.publicDescription)shell.append(text("p",data.profile.publicDescription));
   if(data.stars?.count>0)shell.append(text("p",num(data.stars.average)+" از ۵ · "+num(data.stars.count)+" امتیاز"));
   const favorite=text("button","ذخیره در علاقه‌مندی");
   favorite.type="button";
   favorite.addEventListener("click",async()=>{
    favorite.disabled=true;
    try{await api(customerApi+"/favorite",{branchId:data.branch.id,add:true});favorite.textContent="ذخیره شد";}
    catch(error){favorite.textContent=error.status===401?"ابتدا وارد حساب آزمایشی شوید":"دوباره تلاش کنید";favorite.disabled=false;}
   });
   shell.append(favorite);
   if(data.sponsored===true){
    const sponsored=text("section","","module");
    sponsored.append(text("h3","تبلیغ"),text("p",data.branch.name+" · معرفی حمایت‌شده؛ جدا از پیشنهادهای عادی."));
    cards.append(sponsored);
   }
   cards.append(shell);
   const publicTheme=data.presentation?.theme;
   if(publicTheme){
    cards.classList.add("venue-presentation");
    // Saved legacy font values are retained; all customer-facing text uses the common Persian face.
    for(const [key,value] of [["--venue-tone",publicTheme.text],["--venue-paper",publicTheme.background],
     ["--venue-accent",publicTheme.primary],["--venue-radius",publicTheme.radius+"px"]]){
     cards.style.setProperty(key,value);
    }
   }
   const publicBrand=data.presentation?.brand;
   if(publicBrand){
    const ribbon=venueBanner(publicBrand);if(ribbon.children.length)shell.prepend(ribbon);
    publicVenueMap(shell,data.branch,publicBrand.mapOpacity);
   }
   const shown=new Map();
   box(cards,"خبرها و اطلاعیه‌ها",data.stories??[],(c,d)=>row(c,d.title,d.body||""));shown.set("news",cards.lastElementChild);
   if(data.help?.configuredSupportPhone)box(cards,"پشتیبانی تلفنی",[data.help.configuredSupportPhone],(c,d)=>{
    const phone=text("bdi",d);phone.dir="ltr";c.append(phone);
   });
   box(cards,"پرسش‌های متداول",data.help?.faq??[],(c,d)=>row(c,d.question,d.answer));shown.set("faq",cards.lastElementChild);
   if(data.calendar){
    const cal=data.calendar, labels={ClosedByException:"تعطیلی اعلام‌شدهٔ شعبه",ClosedBySchedule:"خارج از ساعت کاری",OpenBySchedule:"طبق برنامهٔ شعبه باز است",Unknown:"ساعت کاری مشخص نیست"};
    const days=["یکشنبه","دوشنبه","سه‌شنبه","چهارشنبه","پنجشنبه","جمعه","شنبه"];
    const format=new Intl.DateTimeFormat("fa-IR",{timeZone:data.timezone,dateStyle:"medium",timeStyle:"short"});
    const calendar=text("section","","module");
    calendar.append(text("h3","ساعات کاری و تعطیلی"),text("p",labels[cal.status]??labels.Unknown));
    for(const entry of cal.weekly??[]){
     const hours=entry.opensAt.slice(0,5)+" تا "+entry.closesAt.slice(0,5)+(entry.closesAt<=entry.opensAt?" (روز بعد)":"");
     row(calendar,days[entry.weekday]??"",hours);
    }
    for(const entry of cal.closures??[])row(calendar,"تعطیلی شعبه",format.format(new Date(entry.startsUtc))+" تا "+format.format(new Date(entry.endsUtc)));
    if(cal.truncated)calendar.append(text("p","همهٔ بازه‌ها در این پیش‌نمایش نمایش داده نمی‌شوند."));
    cards.append(calendar);
    shown.set("hours",calendar);
   }
   const layout=data.presentation?.sections;
   if(layout?.length){
    const shortcuts=text("nav","","venue-section-links");shortcuts.setAttribute("aria-label","پیوندهای بخش‌های شعبه");
    for(const controls of layout){
     const card=shown.get(controls.key);
     if(!card)continue;
     card.id="growth-venue-"+controls.key;card.tabIndex=-1;
     cards.append(card);
     if(controls.linkLabel){
      const link=text("a",controls.linkLabel);link.href="#"+card.id;shortcuts.append(link);
     }
    }
    if(shortcuts.children.length)shell.append(shortcuts);
   }
   cards.append(quoteControls(data));
   box(cards,"تخفیف‌های جاری و آینده",data.offers,(c,d)=>row(c,(d.active?"جاری":data.calendar?.status==="ClosedByException"?"شعبه اکنون تعطیل است":"آینده")+" · "+d.startsAtLocal.slice(0,5)+" تا "+d.endsAtLocal.slice(0,5),num(d.discountBasisPoints/100)+"٪"));
   box(cards,"امکانات شعبه",data.facilities,(c,d)=>row(c,d.name,d.publicDetails||""));
   box(cards,"رسانه‌های تأییدشده",data.media,(c,d)=>{
    row(c,d.alternativeText||"رسانهٔ آزمایشی",({1:"عکس",2:"ویدئو",3:"پانوراما"})[d.kind]||"رسانه");
    if(data.imageIds?.includes(d.id)){
      const picture=text("img");picture.alt=d.alternativeText||"تصویر آزمایشی شعبه";picture.loading="lazy";
      picture.src=customerApi+"/growth-v2/venue/"+encodeURIComponent(data.branch.id)+"/media/"+encodeURIComponent(d.id);
      picture.className="venue-preview-image";
      if(d.kind===3){
       const viewer=text("div","","venue-panorama");viewer.tabIndex=0;
       viewer.setAttribute("role","region");viewer.setAttribute("aria-label","عکس پانوراما؛ برای دیدن همهٔ تصویر به چپ و راست بروید");
       viewer.append(picture);c.append(viewer);
      }else c.append(picture);
    }
    if(data.videoIds?.includes(d.id)){
      const video=text("video","","venue-preview-image");
      video.controls=true;video.preload="none";video.playsInline=true;
      video.setAttribute("aria-label",d.alternativeText||"ویدئوی آزمایشی بدون صدا");
      video.src=customerApi+"/growth-v2/venue/"+encodeURIComponent(data.branch.id)+"/media/"+encodeURIComponent(d.id);
      c.append(video);
    }
   });
   box(cards,"خدمات اختیاری",data.services,(c,d)=>row(c,d.name+" · نیازمند تأیید شما",amount(d.priceRial)),"خدمت اختیاری فعالی وجود ندارد.");
   note.textContent="فقط شعبه و پیشنهادهای تأییدشده نمایش داده می‌شوند.";
  }catch(error){note.textContent=error.status===404?"نمایش شعبه در این اجرا فعال نیست.":"جزئیات شعبه دریافت نشد.";}
 }
 choices.addEventListener("change",show);
 search.addEventListener("click",async()=>{
  search.disabled=true;
  choices.hidden=true;choices.replaceChildren();cards.replaceChildren();
  try{
   const cities=await api("/api/v1/cities");
   const next=await Promise.all((cities.items??[]).slice(0,3).map(c=>api("/api/v1/cafes?cityId="+encodeURIComponent(c.id)+"&limit=15")));
   const cafes=new Map(next.flatMap(x=>x.items??[]).map(x=>[x.branchId,x.branchName]));
   for(const [id,title] of cafes){const o=text("option",title);o.value=id;choices.append(o);}
   if(!choices.options.length){note.textContent="شعبهٔ آزمایشی قابل نمایش نیست.";return;}
   choices.hidden=false;await show();
  }catch{note.textContent="پیش‌نمایش شعبه‌ها در این اجرا در دسترس نیست.";}
  finally{search.disabled=false;}
 });
}


function noticeControls(data){
 const c=text("section","","module");
 c.append(text("h3","تنظیم مستقل رضایت اعلان‌ها"));
 c.append(text("p",data.features.notices?"فقط روی همین حساب آزمایشی ذخیره می‌شود؛ هیچ پیامی ارسال نمی‌شود.":"اعلان‌ها در این پیش‌نمایش غیرفعال‌اند."));
 for(const key of [1,2,3,4]){
   const setting=text("div","","data-row");
   const label=text("label",channel[key]);
   const check=text("input");check.type="checkbox";
   check.checked=!!data.consent?.find(x=>x.channel===key)?.active;
   check.disabled=!data.features.notices;
   label.append(check);setting.append(label);
   const report=text("span");report.setAttribute("role","status");setting.append(report);c.append(setting);
   check.addEventListener("change",async()=>{
    const choice=check.checked;check.disabled=true;report.textContent="در حال ثبت…";
    try{
     const answer=await api(customerApi+"/growth-v2/notice",{channel:key,allow:choice,confirmed:choice});
     check.checked=answer.active;report.textContent=answer.active?"رضایت ثبت شد":"رضایت لغو شد";if(key===3)c.dispatchEvent(new Event("growth-inbox-consent"));
    }catch{check.checked=!choice;report.textContent="ثبت نشد؛ دوباره تلاش کنید.";}
    finally{check.disabled=false;}
   });
 }
 const promo=text("div","","data-row");
 const promoLabel=text("label","اعلان تبلیغاتی صندوق داخلی");
 const promoChoice=text("input");promoChoice.type="checkbox";promoChoice.disabled=true;
 const promoStatus=text("span");promoStatus.setAttribute("role","status");
 promoLabel.append(promoChoice);promo.append(promoLabel,promoStatus);c.append(promo);
 const topic="branch-advertising-v2";
 const requestPromo=(allow)=>api(customerApi+"/growth-v2/notice",{channel:3,topic,allow,confirmed:allow===true});
 let promoRun=0,promoBusy=false,promoAllowed=false;
 const loadPromo=async()=>{
  if(!data.features.notices||promoBusy)return;
  const run=++promoRun;promoChoice.disabled=true;
  try{
   const r=await requestPromo(null);if(run!==promoRun)return;
   promoAllowed=!!r.channelAllowed;promoChoice.checked=!!r.active;
   promoChoice.disabled=!promoAllowed;
   promoStatus.textContent=promoAllowed?"برای اعلان‌های عادی تغییری ایجاد نمی‌شود.":"برای فعال‌کردن تبلیغات، رضایت صندوق داخلی لازم است.";
  }catch{if(run===promoRun){promoChoice.disabled=true;promoStatus.textContent="وضعیت تبلیغات در دسترس نیست.";}}
 };
 c.addEventListener("growth-inbox-consent",loadPromo);
 promoChoice.addEventListener("change",async()=>{
  const desired=promoChoice.checked;++promoRun;promoBusy=true;promoChoice.disabled=true;
  try{
   const r=await requestPromo(desired);promoChoice.checked=!!r.active;promoAllowed=!!r.channelAllowed;
   promoStatus.textContent=desired?"رضایت تبلیغاتی ثبت شد.":"اعلان تبلیغاتی لغو شد؛ اعلان‌های عادی تغییر نکردند.";
  }catch{promoChoice.checked=!desired;promoStatus.textContent="تغییر رضایت تبلیغاتی ثبت نشد.";}
  finally{promoBusy=false;promoChoice.disabled=!promoAllowed;}
 });
 void loadPromo();
 return c;
}


function inviteControls(data){
 const c=text("section","","module");
 c.append(text("h3","دعوت آزمایشی دوستان"));
 if(!data.features.refer){c.append(text("p","دعوت آزمایشی فعلاً غیرفعال است."));return c;}
 const note=text("p","کد و QR فقط در این پیش‌نمایش، بدون پرداخت یا پاداش واقعی، استفاده می‌شوند.");
 const invite=text("button","ساخت کد و QR دعوت");invite.type="button";
 const output=text("div","","invite-output");
 const label=text("label","کد یا متن QR دعوت");
 const field=text("input");field.type="text";field.dir="ltr";field.maxLength=70;label.append(field);
 const accept=text("button","ثبت آزمایشی دعوت");accept.type="button";
 const announce=text("p");announce.setAttribute("role","status");
 const fragment=location.hash.match(/^#invite-(link|qr)=([a-f0-9]{40})$/i);
 if(fragment){
  field.value=fragment[2];
  label.firstChild.textContent=fragment[1]==="qr"?"رمز QR دعوت":"رمز لینک دعوت";
 }
 c.append(note,invite,output,label,accept,announce);
 invite.addEventListener("click",async()=>{
  invite.disabled=true;output.replaceChildren();
  try{
   const a=await api(customerApi+"/growth-v2/invite",{action:"issue"});
   const qr=text("img");qr.alt="کد QR دعوت آزمایشی";qr.width=136;qr.height=136;qr.src="data:image/png;base64,"+a.qrPng;
   const link=text("a","پیوند دعوت آزمایشی");link.href=a.link;
   output.append(text("p","کد "+a.code+" · انقضا "+date(a.expires)),qr,link);
   announce.textContent="کد آزمایشی ساخته شد.";
  }catch(error){announce.textContent=error.status===429?"سه کد فعال دارید.":"کد ساخته نشد.";}
  finally{invite.disabled=false;}
 });
 accept.addEventListener("click",async()=>{
  const value=field.value.trim();
  if(!value){announce.textContent="ابتدا کد دعوت یا متن QR را وارد کنید.";return;}
  accept.disabled=true;
  const action=/^K2Q-/i.test(value)?"qr":fragment&&fragment[2]===value?fragment[1]:"code";
  try{
   await api(customerApi+"/growth-v2/invite",{action,value});
   announce.textContent="دعوت ثبت شد. هیچ پرداخت یا پاداشی انجام نشد.";
  }catch(error){announce.textContent=error.status===409?"برای این حساب دعوت دیگری ثبت شده یا قابلیت خاموش است.":"کد معتبر نیست یا برای حساب خودتان است.";}
  finally{accept.disabled=false;}
 });
 return c;
}


function cmsControls(){
 const area=text("section","","module");
 const controls=text("div","","connect-actions");
 const load=text("button","باز کردن ویرایش قالب و محتوا");load.type="button";
 const status=text("p","فقط مدیر دارای مجوز انتشار محتوای آزمایشی می‌تواند نسخه‌ها را ویرایش کند.");status.setAttribute("role","status");
 const edit=text("div","");
 controls.append(load);area.append(text("h3","پیش‌نویس و نسخه‌های قبلی"),controls,status,edit);
 async function pull(action,kind,data={}){
  return api(staffApi+"/growth-v2/content",{action,kind,...data});
 }
 load.addEventListener("click",async()=>{
  load.disabled=true;edit.replaceChildren();
  try{
   const first=await pull("list","theme");
   renderEditor("theme",first.versions);
  }catch(error){status.textContent=error.status===403?"این نقش مجوز انتشار قالب یا محتوا ندارد.":"ویرایشگر در این اجرا در دسترس نیست.";}
  finally{load.disabled=false;}
 });
 function renderEditor(kind,versions){
  edit.replaceChildren();
  const select=text("select");select.setAttribute("aria-label","نوع محتوا");
  for(const [id,title] of [["theme","قالب آزمایشی"],["page","عنوان و توضیح صفحه"],["banner","بنر"],["article","مقاله"],["faq","پرسش متداول"],["supportPhone","تلفن عمومی پشتیبانی"],["layout","ترتیب و پیوندهای شعبه"],["brand","نشان، مناسبت و نقشه"],["noticeInbox","قالب اعلان داخلی"],["noticeSms","قالب پیامک آزمایشی"]]){
   const choice=text("option",title);choice.value=id;choice.selected=id===kind;select.append(choice);
  }
  edit.append(select);
  select.addEventListener("change",async()=>{
   try{const x=await pull("list",select.value);renderEditor(select.value,x.versions);}
   catch{status.textContent="فهرست نسخه‌ها دریافت نشد.";}
  });
  const defaults=kind==="noticeInbox"||kind==="noticeSms"?{title:"یادآوری جلسه",body:"سانس شما در {{branch}} در {{date}} ثبت شد."}:kind==="brand"?{logo:"letter",season:"none",motion:"off",mapOpacity:75}:kind==="layout"?{newsOrder:1,newsLink:"خبرها",hoursOrder:2,hoursLink:"ساعات کار",faqOrder:3,faqLink:"پرسش‌های متداول"}:kind==="theme"?{primary:"#006552",background:"#fbf9f3",text:"#142c26",radius:16,font:"Vazirmatn"}:kind==="page"?{title:"باشگاه کافه‌یاب",description:"پیشنهادهای محلی بوشهر"}:kind==="supportPhone"?{title:"پشتیبانی تلفنی",body:""}:{title:"عنوان",body:"متن آزمایشی"};
  let draft=defaults;
  try{const a=versions.find(x=>x.published)??versions[0];if(a){draft=JSON.parse(a.payloadJson);if(kind==="layout"||kind==="brand")draft=JSON.parse(draft.body);}}catch{}
  const fields={};
  const titles={primary:"رنگ اصلی",background:"زمینه",text:"رنگ متن",radius:"گردی گوشه",font:"فونت",title:"عنوان",description:"توضیح",body:"متن",newsOrder:"جایگاه خبرها",hoursOrder:"جایگاه ساعت کاری",faqOrder:"جایگاه پرسش‌های متداول",newsLink:"عنوان پیوند خبرها",hoursLink:"عنوان پیوند ساعت کاری",faqLink:"عنوان پیوند پرسش‌های متداول",logo:"نشان شعبه",season:"تم مناسبتی",motion:"پویانمایی نما",mapOpacity:"وضوح زمینهٔ نقشه (درصد)"};
  const form=text("div","","edit-grid");
  for(const field of Object.keys(defaults)){
   const label=kind==="supportPhone"&&field==="body"?"شمارهٔ عمومی با کد کشور":titles[field];
   const wrap=text("label",label);
   const preset={logo:[["none","بدون نشان"],["letter","نشان نوشتاری"],["cup","نشان فنجان"]],
    season:[["none","بدون مناسبت"],["nowruz","نوروز"],["yalda","یلدا"]],
    motion:[["off","خاموش"],["fade","نمایان‌شدن ملایم"]],font:[["Vazirmatn","وزیرمتن"],["System","پیش‌فرض برنامه"]]}[field];
   const input=text(preset?"select":"input");input.setAttribute("aria-label",label);
   if(preset){
    for(const [key,name] of preset){const item=text("option",name);item.value=key;input.append(item);}
   }
   else input.type=kind==="theme"&&["primary","background","text"].includes(field)?"color":field==="radius"||field==="mapOpacity"||field.endsWith("Order")?"number":"text";
   if(field==="mapOpacity"){input.min=40;input.max=100;input.step=1;}
   if(field==="radius"){input.min=0;input.max=32;}
   if(field.endsWith("Order")){input.min=1;input.max=3;input.step=1;}
   if(field.endsWith("Link"))input.maxLength=48;
   if(field==="title")input.maxLength=130;
   if(field==="description")input.maxLength=400; if(field==="body")input.maxLength=kind==="noticeSms"?120:kind==="noticeInbox"?500:4000;
   if(kind==="supportPhone"&&field==="body"){input.type="tel";input.maxLength=16;input.dir="ltr";}
   input.value=draft[field]??defaults[field];fields[field]=input;
   wrap.append(input);form.append(wrap);
  }
  const sample=text("div","","cms-sample");
  const content=()=>Object.fromEntries(Object.entries(fields).map(([k,v])=>[k,k==="radius"||k==="mapOpacity"||k.endsWith("Order")?Number(v.value):v.value]));
  const repaint=()=>{
   const value=content();
   sample.replaceChildren(text("strong",kind==="theme"?"پیش‌نمایش خوانایی و رنگ":value.title),text("p",kind==="theme"?"این پیش‌نمایش هیچ تغییری در صفحهٔ فعلی کاربران نمی‌دهد.":(value.description??value.body)));
   if(kind==="noticeInbox"||kind==="noticeSms"){
    const examples={branch:"کافه موج",date:"فردا، ساعت ۱۷",amount:"۱۵۰٬۰۰۰ ریال"};
    sample.replaceChildren(text("strong",value.title),text("p",value.body.replace(/\{\{(branch|date|amount)\}\}/g,(_,key)=>examples[key])),
      text("small","متغیرهای مجاز: {{branch}}، {{date}}، {{amount}}. این نمونه به کسی فرستاده نمی‌شود."));
   }
   if(kind==="brand"){
    const demo=venueBanner(value);
    const map=text("div","","venue-map-sample");map.style.opacity=String(Math.max(40,Math.min(100,value.mapOpacity))/100);
    map.append(text("span","نمونهٔ زمینهٔ نقشه"));
    sample.replaceChildren(demo,map,text("p","وضوح نقشه: "+num(value.mapOpacity)+"٪"));
   }
   if(kind==="layout"){
    sample.replaceChildren(text("strong","ترتیب در صفحهٔ شعبه"),...["news","hours","faq"]
      .sort((a,b)=>value[a+"Order"]-value[b+"Order"]).map(k=>text("p",num(value[k+"Order"])+" · "+titles[k+"Order"].replace("جایگاه ","")+" · "+(value[k+"Link"]||"بدون پیوند"))));
   }
   if(kind==="theme"){
    sample.style.fontFamily="var(--kafe-font-ui)";
    sample.style.backgroundColor=value.background;sample.style.color=value.text;
    sample.style.borderColor=value.primary;sample.style.borderRadius=Math.min(32,Math.max(0,value.radius||0))+"px";
   }
  };
  Object.values(fields).forEach(f=>f.addEventListener("input",repaint));
  repaint();edit.append(form,sample);
  const save=text("button","ذخیرهٔ پیش‌نویس");save.type="button";edit.append(save);
  save.addEventListener("click",async()=>{
   save.disabled=true;
   try{const value=content();await pull("draft",kind,{payload:kind==="layout"||kind==="brand"?{title:kind==="brand"?"نشان و نقشهٔ شعبه":"ترتیب بخش‌های شعبه",body:JSON.stringify(value)}:value});const x=await pull("list",kind);renderEditor(kind,x.versions);status.textContent="نسخهٔ پیش‌نویس آزمایشی ذخیره شد.";}
   catch(error){status.textContent=error.status===400?(kind==="noticeInbox"||kind==="noticeSms"?"متن، طول و نام متغیرهای قالب را بررسی کنید.":kind==="brand"?"تنظیمات نشان معتبر نیست؛ وضوح باید بین ۴۰ تا ۱۰۰ باشد.":kind==="layout"?"جایگاه هر بخش باید یکی از عددهای ۱ تا ۳ باشد و تکرار نشود.":kind==="supportPhone"?"شماره را با +، کد کشور و ارقام انگلیسی وارد کنید.":"مقادیر نامعتبر است؛ رنگ متن و زمینه باید خوانا باشند."):"ذخیره نشد.";}
   finally{save.disabled=false;}
  });
  for(const item of versions){
   const line=text("div","","data-row");
   line.append(text("span","نسخهٔ "+num(item.revision)+" · "+date(item.savedUtc)));
   const pick=text("button",item.published?"نسخهٔ فعال محلی":"فعال‌کردن این نسخه در پیش‌نمایش");
   pick.type="button";pick.disabled=item.published;
   pick.addEventListener("click",async()=>{
    pick.disabled=true;
    try{await pull("publish",kind,{revision:item.id});const x=await pull("list",kind);renderEditor(kind,x.versions);status.textContent="این نسخه فقط در محیط آزمایشی فعال شد.";}
    catch{status.textContent="نسخه فعال نشد.";pick.disabled=false;}
   });
   line.append(pick);edit.append(line);
  }
  if(!versions.length)status.textContent="برای این بخش هنوز نسخه‌ای ذخیره نشده است.";
 }
 return area;
}


function chatControls(role,tickets){
 const area=text("section","","module");
 const status=text("p",role==="customer"?"پیام‌ها فقط در همین پیش‌نمایش خصوصی ذخیره می‌شوند.":"صف خصوصی صرفاً برای مدیر دارای مجوز پشتیبانی است.");
 status.setAttribute("role","status");
 const panel=text("div","","case-view");
 const messages=text("div","","case-messages");messages.setAttribute("aria-live","polite");
 const start=text("div","","connect-actions");
 const endpoint=(role==="customer"?customerApi:staffApi)+"/growth-v2/chat";
 const send=(action,body={})=>api(endpoint,{action,...body});
 const teamLabels={general:"عمومی",billing:"پرداخت و بازپرداخت",booking:"رزرو"};
 function teams(label,all=false){
  const result=text("select");result.setAttribute("aria-label",label);
  if(all){const a=text("option","همهٔ گروه‌ها");a.value="";result.append(a);}
  for(const [id,title] of Object.entries(teamLabels)){const o=text("option",title);o.value=id;result.append(o);}
  return result;
 }
 const filter=teams("فیلتر گروه پشتیبانی",true);
 const target=teams("گروه مقصد تیکت");
 const select=text("select");select.setAttribute("aria-label","انتخاب پروندهٔ خصوصی");
 function options(list){
  select.replaceChildren();let empty=text("option","انتخاب پرونده");empty.value="";select.append(empty);
  for(const entry of list??[]){const o=text("option",entry.team?entry.subject+" · "+teamLabels[entry.team]:entry.subject);o.value=entry.id;o.dataset.team=entry.team??"general";select.append(o);}
 }
 options(tickets);
 if(role==="customer"){
  const title=text("input");title.type="text";title.placeholder="موضوع پرونده";title.maxLength=150;title.setAttribute("aria-label","موضوع پرونده");
  const open=text("button","ایجاد پروندهٔ خصوصی");open.type="button";
  open.addEventListener("click",async()=>{
   if(!title.value.trim()){status.textContent="ابتدا موضوع پرونده را وارد کنید.";return;}
   open.disabled=true;
   try{const x=await send("open",{subject:title.value});const o=text("option",title.value);o.value=x.id;select.append(o);select.value=x.id;title.value="";await read();}
   catch{status.textContent="ثبت پرونده انجام نشد.";}
   finally{open.disabled=false;}
  });
  start.append(title,open);
 }else{
  const open=text("button","دریافت صف خصوصی");open.type="button";
  open.addEventListener("click",async()=>{
   open.disabled=true;
   try{let x=await send("queue",{team:filter.value||null});options(x.pending);panel.hidden=true;status.textContent="پرونده‌های مجاز دریافت شدند.";}
   catch(error){status.textContent=error.status===403?"این نقش مجوز صف خصوصی را ندارد.":"صف پشتیبانی غیرفعال است یا در دسترس نیست.";}
   finally{open.disabled=false;}
  });
  filter.addEventListener("change",()=>open.click());start.append(filter,open);
 }
 const body=text("textarea");body.rows=3;body.maxLength=5000;body.setAttribute("aria-label","متن خصوصی");
 const attach=text("input");attach.type="file";attach.accept="image/png";attach.setAttribute("aria-label","تصویر PNG آزمایشی");
 const attachLabel=text("label","تصویر نمونه PNG تا ۱۲۰ کیلوبایت؛ فایل شخصی وارد نکنید.");attachLabel.append(attach);
 async function toB64(file){
  if(file.size>120000||file.type!=="image/png")throw Error("invalid");
  const bytes=new Uint8Array(await file.arrayBuffer());
  let sample="";for(const b of bytes)sample+=String.fromCharCode(b);
  return btoa(sample);
 }
 async function download(thread,id){
  const response=await fetch(endpoint,{credentials:"same-origin",method:"POST",cache:"no-store",headers:{"Content-Type":"application/json"},
      body:JSON.stringify({action:"download",thread,attachment:id})});
  if(!response.ok)throw Error("download");
  const url=URL.createObjectURL(await response.blob());
  const a=text("a");a.href=url;a.download="kafeyab-support.png";
  document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),30000);
 }
 const reply=text("button","ثبت پیام خصوصی");reply.type="button";
 const close=text("button","بستن پرونده");close.type="button";
 async function read(){
  messages.replaceChildren();
  if(!select.value){panel.hidden=true;return;}
  panel.hidden=false;if(role!=="customer")target.value=select.selectedOptions[0]?.dataset.team??"general";
  try{
   const thread=select.value;
   const x=await send("read",{thread});
   if(thread!==select.value||!area.isConnected)return;
   for(const m of x.messages??[]){
    const line=text("div","","data-row");line.append(text("time",date(m.sentUtc)),text("p",m.text));
    for(const file of (x.attachments??[]).filter(v=>v.messageId===m.id)){
     const button=text("button","دریافت تصویر پیوست");button.type="button";
     button.addEventListener("click",async()=>{button.disabled=true;try{await download(thread,file.id);}catch{status.textContent="این پیوست در دسترس نیست.";}finally{button.disabled=false;}});
     line.append(button);
    }
    messages.append(line);
   }
   status.textContent=x.messages?.length?"پیام‌های خصوصی همین پرونده":"هنوز پیامی ثبت نشده است.";
  }catch{status.textContent="این پرونده در دسترس نیست.";}
 }
 select.addEventListener("change",read);
 reply.addEventListener("click",async()=>{
  if(!select.value||!body.value.trim()){status.textContent="متن پیام را وارد کنید.";return;}
  reply.disabled=true;
  try{const file=attach.files[0];const imagePng=file?await toB64(file):null;await send("reply",{thread:select.value,message:body.value,imagePng});body.value="";attach.value="";await read();}
  catch{status.textContent="پیام ثبت نشد؛ پرونده ممکن است بسته باشد.";}
  finally{reply.disabled=false;}
 });
 close.addEventListener("click",async()=>{
  if(!select.value)return;
  close.disabled=true;
  try{await send("close",{thread:select.value});await read();status.textContent="پرونده بسته شد.";}
  catch{status.textContent="بستن پرونده انجام نشد.";}
  finally{close.disabled=false;}
 });
 panel.hidden=true;panel.append(messages,body,attachLabel,reply,close);
 if(role!=="customer"){
  const transfer=text("button","ارجاع به این گروه");transfer.type="button";
  transfer.addEventListener("click",async()=>{
   const thread=select.value;if(!thread)return;
   transfer.disabled=true;
   try{
    const x=await send("route",{thread,team:target.value});
    const refreshed=await send("queue",{team:filter.value||null});options(refreshed.pending);
    select.value=thread;await read();
    status.textContent="گروه تیکت: "+teamLabels[x.team];
   }catch(error){status.textContent=error.status===409?"ارجاع تیکت بسته ممکن نیست.":"ارجاع انجام نشد.";}
   finally{transfer.disabled=false;}
  });
  const referral=text("div","","connect-actions");referral.append(target,transfer);panel.append(referral);
 }
 start.append(select);area.append(text("h3","پشتیبانی خصوصی آزمایشی"),start,status,panel);
 return area;
}


function ownerControls(branches){
 const area=text("section","","module");
 const status=text("p","گردش کار صرفاً برای شعبه‌های حساب آزمایشی است.");status.setAttribute("role","status");
 const choose=text("select");choose.setAttribute("aria-label","انتخاب شعبهٔ کافه‌دار");
 const none=text("option","انتخاب شعبه");none.value="";choose.append(none);
 for(const b of branches??[]){const o=text("option",b.name);o.value=b.branchId;choose.append(o);}
 const data=text("div","");
 const apiOwner=(action,body={})=>api(staffApi+"/growth-v2/owner",{action,branchId:choose.value,...body});
 area.append(text("h3","تنظیمات باشگاه و جشنوارهٔ شعبه"),choose,status,data);
 choose.addEventListener("change",refresh);
 async function refresh(){
  data.replaceChildren();if(!choose.value)return;
  const branch=choose.value;
  try{
   const r=await apiOwner("list");
   if(branch!==choose.value||!area.isConnected)return;
   status.textContent="شعبهٔ انتخابی: "+r.branch.name;
   data.append(mediaControls("owner",branch));
   data.append(ownerServiceControls(branch));
   data.append(adControls(branch));
   data.append(seatControls(branch));
   box(data,"طرح‌های باشگاه",r.plans,(c,x)=>row(c,x.code,x.enabled?"فعال":"خاموش"),r.clubOn?"طرحی ثبت نشده است.":"باشگاه آزمایشی شعبه خاموش است.");
   if(r.clubOn){
    const c=text("section","","module");c.append(text("h3","ساخت نمونهٔ باشگاه مراجعه"));
    const form=text("div","","edit-grid");
    function number(label,min,max,value){
     const x=text("label",label);const input=text("input");input.type="number";input.min=min;input.max=max;input.value=value;
     input.setAttribute("aria-label",label);x.append(input);form.append(x);return input;
    }
    const visits=number("تعداد مراجعه",1,100,5);
    const gift=number("هدیهٔ آزمایشی به ریال",1,100000000,100000);
    const days=number("مهلت مصرف به روز",1,3650,30);
    const commit=text("button","ثبت آزمایشی طرح ۳۰ روزه");commit.type="button";
    commit.addEventListener("click",async()=>{
     commit.disabled=true;
     try{
      const from=new Date(Date.now()+3600000);
      const until=new Date(from.getTime()+30*86400000);
      await apiOwner("club",{requestId:crypto.randomUUID(),kind:1,visits:Number(visits.value),giftRial:Number(gift.value),giftDays:Number(days.value),from,until});
      await refresh();
     }catch{status.textContent="طرح ثبت نشد؛ مقادیر و مجوز شعبه را بررسی کنید.";}
     finally{commit.disabled=false;}
    });
    c.append(form,commit);data.append(c);
   }
   box(data,"جشنواره‌ها",r.festivals,(c,x)=>{
    row(c,x.slug,date(x.endsUtc)+" · "+amount(x.minimumOrderRial));
    const b=text("button",x.status===1?"تأیید شرکت شعبه":x.status===2?"عضویت تأیید شده":"درخواست عضویت");
    b.type="button";b.disabled=x.status===2;
    b.addEventListener("click",async()=>{
     b.disabled=true;
     try{await apiOwner(x.status===1?"festival-decision":"festival-request",{festival:x.id,accepted:true});await refresh();}
     catch{status.textContent="جشنواره یا اجازهٔ شعبه معتبر نیست.";b.disabled=false;}
    });c.append(b);
   },r.festivalsOn?"جشنوارهٔ فعالی وجود ندارد.":"جشنوارهٔ آزمایشی خاموش است.");
   box(data,"نمایش جداگانهٔ تبلیغات",r.ads,(c,x)=>row(c,"تبلیغ · "+date(x.endsUtc),amount(x.spentRial)+" از "+amount(x.budgetRial)));
  }catch{status.textContent="این شعبه در محدودهٔ دسترسی نیست یا داده‌ها در دسترس نیستند.";}
 }
 return area;
}


function ownerServiceControls(branchId){
 const sec=text("section","","module");
 const status=text("p","تغییر قیمت برای انتخاب‌های تازه است؛ رزرو قبلی تغییر نمی‌کند.");status.setAttribute("role","status");
 const open=text("button","مدیریت خدمات این شعبه");open.type="button";
 const rows=text("div",""),editor=text("div","");sec.append(text("h3","مدیریت خدمات اختیاری"),open,status,rows,editor);
 const call=(action,service)=>api(staffApi+"/growth-v2/owner",{action,branchId,service});
 let generation=0;
 async function render(){
  const serial=++generation;
  try{
   const data=await call("service-list");
   if(serial!==generation||!sec.isConnected)return;
   rows.replaceChildren();
   const add=text("button","تعریف خدمت اختیاری");add.type="button";
   add.addEventListener("click",()=>edit(null));rows.append(add);
   for(const service of data.items){
    const card=text("section","","module");card.append(text("h4",service.name));
    row(card,"قیمت · مهلت آماده‌سازی · ظرفیت",amount(service.priceRial)+" · "+num(service.minimumLeadMinutes)+" دقیقه · "+num(service.capacityPerWindow));
    row(card,"وضعیت",service.enabled?"فعال":"خاموش");
    const amend=text("button","ویرایش شرایط");amend.type="button";
    const toggle=text("button",service.enabled?"غیرفعال‌کردن خدمت":"فعال‌کردن خدمت");toggle.type="button";
    amend.addEventListener("click",()=>edit(service));
    toggle.addEventListener("click",async()=>{
     toggle.disabled=true;
     try{await call("service-toggle",{id:service.id,enabled:!service.enabled});status.textContent=service.enabled?"خدمت برای سفارش تازه خاموش شد.":"خدمت برای سفارش تازه فعال شد.";await render();}
     catch{status.textContent="وضعیت خدمت تغییر نکرد.";toggle.disabled=false;}
    });
    card.append(amend,toggle);rows.append(card);
   }
  }catch(error){if(serial===generation&&sec.isConnected){rows.replaceChildren();editor.replaceChildren();status.textContent=error.status===409?"خدمات اختیاری این اجرا خاموش است.":"خدمات این شعبه در دسترس نیست.";}}
 }
 open.addEventListener("click",async()=>{open.disabled=true;try{await render();}finally{open.disabled=false;}});
 function edit(current){
  const grid=text("div","","edit-grid");
  const field=(title,type,value,min,max)=>{
   const label=text("label",title),input=text("input");input.type=type;input.value=String(value);
   input.setAttribute("aria-label",title);input.required=true;
   if(type==="number"){input.min=String(min);input.max=String(max);input.step=1;}else input.maxLength=100;
   label.append(input);grid.append(label);return input;
  };
  const title=field("نام خدمت","text",current?.name??"");
  const price=field("قیمت خدمت به ریال","number",current?.priceRial??50000,0,100000000);
  const lead=field("زمان آماده‌سازی به دقیقه","number",current?.minimumLeadMinutes??15,0,10080);
  const capacity=field("ظرفیت خدمت در هر نوبت","number",current?.capacityPerWindow??1,1,100);
  const id=current?.id??crypto.randomUUID();
  const save=text("button",current?"ثبت نسخهٔ تازهٔ شرایط":"ذخیرهٔ خدمت به‌صورت خاموش");save.type="button";
  save.addEventListener("click",async()=>{
   if([title,price,lead,capacity].some(x=>!x.reportValidity()))return;
   save.disabled=true;
   try{
    await call(current?"service-revise":"service-create",{id,name:title.value.trim(),priceRial:Number(price.value),
     leadMinutes:Number(lead.value),capacity:Number(capacity.value),expectedRevision:current?.revision??null});
    editor.replaceChildren();status.textContent=current?"نسخهٔ جدید شرایط ثبت شد.":"خدمت خاموش ثبت شد؛ فعال‌سازی جداست.";await render();
   }catch(error){status.textContent=error.status===409?"شرایط قبلاً تغییر کرده؛ دوباره فهرست را باز کنید.":"خدمت ذخیره نشد؛ مقادیر را بررسی کنید.";save.disabled=false;}
  });
  editor.replaceChildren(grid,save);title.focus();
 }
 return sec;
}
function regionControls(){
 const area=text("section","","module");
 const status=text("p","مدیر فقط شهرها و محله‌های حوزهٔ مجاز خودش را می‌بیند.");status.setAttribute("role","status");
 const load=text("button","باز کردن مدیریت شهر و محله");load.type="button";
 const view=text("div","");const ask=(action,body={})=>api(staffApi+"/growth-v2/region",{action,...body});
 area.append(text("h3","مدیریت شهر و محله"),load,status,view);
 load.addEventListener("click",update);
 async function update(){
  load.disabled=true;
  try{const x=await ask("list");render(x);status.textContent="فهرست حوزه‌های مجاز دریافت شد.";}
  catch(error){status.textContent=error.status===403?"این نقش مجوز مدیریت شهر و محله را ندارد.":"فهرست در دسترس نیست.";}
  finally{load.disabled=false;}
 }
 function render(model){
  view.replaceChildren();
  const c=text("section","","module");c.append(text("h4","ثبت مرکز محله روی نقشه"));
  const grid=text("div","","edit-grid");
  const cities=text("select");cities.setAttribute("aria-label","شهر محله");
  for(const x of model.cities){const o=text("option",x.name);o.value=x.id;cities.append(o);}
  function field(root,label,type="text"){
   const wrap=text("label",label);const input=text("input");input.type=type;
   input.setAttribute("aria-label",label);wrap.append(input);root.append(wrap);return input;
  }
  grid.append(cities);
  const title=field(grid,"نام محله");
  const slug=field(grid,"شناسهٔ لاتین محله");
  const lat=field(grid,"عرض جغرافیایی","number");lat.step="0.000001";lat.min=-90;lat.max=90;
  const lon=field(grid,"طول جغرافیایی","number");lon.step="0.000001";lon.min=-180;lon.max=180;
  const map=text("div","","map-coordinate-preview");
  const save=text("button","ثبت آزمایشی محله");save.type="button";
  c.append(grid,map,save);view.append(c);
  const display=()=>{map.replaceChildren();if(/بوشهر/.test(cities.selectedOptions[0]?.textContent??""))smallRegionMap(map,lat,lon);};
  cities.addEventListener("change",display);display();
  save.addEventListener("click",async()=>{
   if(!cities.value||!lat.value||!lon.value){status.textContent="شهر و مختصات را وارد کنید.";return;}
   save.disabled=true;
   try{await ask("area",{cityId:cities.value,kind:2,name:title.value,slug:slug.value,lat:Number(lat.value),lon:Number(lon.value)});await update();status.textContent="محله در محیط آزمایشی ثبت شد.";}
   catch(error){status.textContent=error.status===409?"همین شناسه با مشخصات دیگری ثبت شده است.":"مختصات، شناسه و دسترسی را بررسی کنید.";}
   finally{save.disabled=false;}
  });
  box(view,"محله‌های محدودهٔ مجاز",model.areas,(b,x)=>row(b,x.name,x.coordinate?"مختصات ثبت شده":"بدون مختصات"));
  if(model.global){
   const b=text("section","","module");
   const fields=text("div","","edit-grid");const city=field(fields,"نام شهر جدید");const zone=field(fields,"منطقهٔ زمانی");zone.value="Asia/Tehran";
   const add=text("button","افزودن آزمایشی شهر");add.type="button";
   b.append(text("h4","مدیر سراسری: شهر جدید"),fields,add);view.append(b);
   add.addEventListener("click",async()=>{
    add.disabled=true;
    try{await ask("city",{name:city.value,zone:zone.value});await update();status.textContent="شهر آزمایشی ثبت شد.";}
    catch{status.textContent="نام یا منطقهٔ زمانی معتبر نیست.";}
    finally{add.disabled=false;}
   });
  }
 }
 return area;
}
async function smallRegionMap(root,lat,lon){
 try{
  const data=await api("/maps/bushehr-streets.json");
  if(!root.isConnected)return;
  const [south,west,north,east]=data.bounds;
  if(!(north>south&&east>west))return;
  const ns="http://www.w3.org/2000/svg";
  const svg=document.createElementNS(ns,"svg");
  svg.setAttribute("viewBox","0 0 640 360");svg.setAttribute("preserveAspectRatio","none");
  svg.setAttribute("aria-label","نقشهٔ محلی بوشهر؛ برای انتخاب بدون ماوس، مختصات را دستی وارد کنید");
  const path=document.createElementNS(ns,"path");
  let d=[];
  for(const way of data.major.slice(0,480)){
   d.push(way.map((i,n)=>{
    const [a,b]=data.nodes[i];
    return (n?"L":"M")+((b/1e6-west)/(east-west)*640).toFixed(1)+" "+((north-a/1e6)/(north-south)*360).toFixed(1);
   }).join(""));
  }
  path.setAttribute("d",d.join(""));path.setAttribute("fill","none");path.setAttribute("stroke","#437068");
  path.setAttribute("stroke-width",".82");svg.append(path);
  const mark=document.createElementNS(ns,"circle");
  mark.setAttribute("r","6");mark.setAttribute("fill","#a03f06");mark.setAttribute("visibility","hidden");svg.append(mark);
  svg.addEventListener("click",event=>{
   const r=svg.getBoundingClientRect();
   const x=(event.clientX-r.left)/r.width;
   const y=(event.clientY-r.top)/r.height;
   lat.value=(north-y*(north-south)).toFixed(6);
   lon.value=(west+x*(east-west)).toFixed(6);
   mark.setAttribute("cx",String(x*640));mark.setAttribute("cy",String(y*360));mark.setAttribute("visibility","visible");
  });
  root.replaceChildren(svg,text("small","دادهٔ نقشه: مشارکت‌کنندگان نقشهٔ آزاد، ODbL 1.0"));
 }catch{if(root.isConnected)root.textContent="نقشهٔ محلی در دسترس نیست؛ مختصات را دستی وارد کنید.";}
}


function backupControls(){
 const box=text("section","","module");
 const status=text("p","نمایش وضعیت فقط برای مدیر سراسریِ دارای مجوز است.");status.setAttribute("role","status");
 const button=text("button","آخرین وضعیت پشتیبان آزمایشی");button.type="button";
 const info=text("div","");
 button.addEventListener("click",async()=>{
  button.disabled=true;info.replaceChildren();
  try{
   const r=await api(staffApi+"/growth-v2/backup-health");
   row(info,"آخرین پشتیبان تأییدشده",r.lastVerified?date(r.lastVerified):"تأیید نشده");
   row(info,"آخرین بازیابی مستقل",r.isolatedRestore==="Verified"?date(r.lastVerified):"تأیید نشده");
   row(info,"بازبینی نگهداری",r.reviewRetentionAfter?date(r.reviewRetentionAfter):num(r.retentionDays)+" روز");
   row(info,"آخرین شکست",r.lastFailure?date(r.lastFailure)+(r.failureKind==="SimulatedFailure"?" · خطای ساختگی":" · اعتبارسنجی محلی ناموفق"):"شکستی ثبت نشده است");
   row(info,"پشتیبان تراکنش و وضعیت میزبان","در این پیش‌نمایش پشتیبانی نمی‌شوند");
   row(info,"مقصد پشتیبان","فضای محافظت‌شدهٔ آزمایشی؛ قابل تغییر به مقصد دلخواه نیست");
   row(info,"موعد پیشنهادی در برنامه",date(r.nextPlannedBackup));row(info,"نتیجهٔ آخرین تلاش",r.lastAttempt==="Failed"?"ناموفق":r.lastAttempt==="Verified"?"تأییدشده":"ثبت نشده");
   row(info,"دورهٔ نگهداری در برنامه",num(r.retentionDays)+" روز");
   if(r.canConfigure){
    const inputs=text("div","","edit-grid");
    const periodLabel=text("label","فاصلهٔ پشتیبان");
    const period=text("select");period.setAttribute("aria-label","فاصلهٔ پشتیبان");
    for(const n of [24,48,72,168]){
     const item=text("option",num(n/24)+" روز");item.value=n;item.selected=n===r.cadenceHours;period.append(item);
    }
    const retentionLabel=text("label","نگهداری به روز");
    const retention=text("input");retention.type="number";retention.min=7;retention.max=90;retention.step=1;
    retention.setAttribute("aria-label","نگهداری به روز");retention.value=r.retentionDays;
    const save=text("button","ذخیرهٔ برنامهٔ آزمایشی");save.type="button";
    periodLabel.append(period);retentionLabel.append(retention);inputs.append(periodLabel,retentionLabel,save);info.append(inputs);
    let revision=r.revision;
    save.addEventListener("click",async()=>{
     if(!retention.value||!retention.checkValidity()){status.textContent="دورهٔ نگهداری باید بین ۷ تا ۹۰ روز باشد.";return;}
     save.disabled=true;
     try{
      const changed=await api(staffApi+"/growth-v2/backup-plan",{expectedRevision:revision,cadenceHours:Number(period.value),retentionDays:Number(retention.value)});
      revision=changed.revision;
      status.textContent="برنامهٔ آزمایشی ذخیره شد؛ اجرا و حذف فعال نیست. برای مشاهدهٔ موعد تازه، وضعیت را دوباره بگیرید.";
     }catch(error){status.textContent=error.status===409?"مدیر دیگری برنامه را تغییر داده است؛ وضعیت را دوباره بگیرید.":"برنامه ذخیره نشد.";}
     finally{save.disabled=false;}
    });
   }
   status.textContent="اجرای خودکار، حذف فایل و بازیابی از این پنل غیرفعال است.";
  }catch(error){status.textContent=error.status===403?"این نقش مجوز دیدن وضعیت پشتیبان را ندارد.":"وضعیت فعلاً در دسترس نیست.";}
  finally{button.disabled=false;}
 });
 box.append(text("h3","سلامت پشتیبان و بازیابی"),button,status,info);
 return box;
}


function quoteControls(venue){
 const root=text("section","","module");
 const status=text("p","برآورد صرفاً آزمایشی است و سفارش یا رزرو ثبت نمی‌کند.");status.setAttribute("role","status");
 const options=text("div","","edit-grid");
 const sample=text("div","");
 const load=text("button","پیش‌نمایش قیمت و کد تخفیف");load.type="button";
 root.append(text("h3","پیش‌نمایش مبلغ"),load,status,options,sample);
 load.addEventListener("click",async()=>{
  load.disabled=true;
  try{
   const data=await api("/api/v1/branches/"+encodeURIComponent(venue.branch.id)+"/menu");
   const menu=text("select");menu.setAttribute("aria-label","انتخاب قلم منو");
   const all=data.items.filter(x=>x.inStock);
   for(const item of all){const o=text("option",item.name+" · "+amount(item.priceRial));o.value=item.variantId;menu.append(o);}
   if(!all.length){status.textContent="قلم موجود در منوی آزمایشی نیست.";return;}
   options.replaceChildren(menu);
   const count=text("input");count.type="number";count.min=1;count.max=12;count.value=1;count.setAttribute("aria-label","تعداد");
   const code=text("input");code.type="text";code.maxLength=32;code.placeholder="کد تخفیف، اختیاری";code.setAttribute("aria-label","کد تخفیف");
   const service=text("select");service.hidden=!venue.services?.length;service.setAttribute("aria-label","خدمت اختیاری");
   const no=text("option","بدون خدمت اضافه");no.value="";service.append(no);
   for(const item of venue.services??[]){const o=text("option",item.name+" · "+amount(item.priceRial));o.value=item.id;service.append(o);}
   const consent=text("input");consent.type="checkbox";
   const check=text("label","قیمت خدمت اختیاری را می‌پذیرم");check.append(consent);check.hidden=true;
   service.addEventListener("change",()=>{consent.checked=false;check.hidden=!service.value;});
   const calculate=text("button","محاسبهٔ آزمایشی");calculate.type="button";
   options.append(count,code,service,check,calculate);
   calculate.addEventListener("click",async()=>{
    sample.replaceChildren();
    if(service.value&&!consent.checked){status.textContent="برای اضافه‌شدن خدمت، قیمتش را جداگانه تأیید کنید.";return;}
    calculate.disabled=true;
    try{
     const active=venue.offers?.find(x=>x.active);
     const quote=await api(customerApi+"/growth-v2/quote",{branchId:venue.branch.id,variantId:menu.value,quantity:Number(count.value),
         offerId:active?.id??null,serviceId:service.value||null,serviceConsent:consent.checked,coupon:code.value.trim()||null});
     row(sample,"قیمت منو پیش از تخفیف",amount(quote.menuBefore));
     row(sample,"قیمت منو بعد از تخفیف",amount(quote.menuAfter));
     row(sample,"خدمت اختیاری",amount(quote.serviceAfter));
     row(sample,"کاهش با کد",amount(quote.couponDiscount));
     row(sample,"مبلغ آزمایشی قابل پرداخت",amount(quote.total));
     status.textContent="این مبلغ برآورد است؛ رزرو یا پرداخت ثبت نشده.";
     if(venue.canHoldCoupon===true&&active&&quote.couponDiscount>0&&(!service.value||(consent.checked&&quote.serviceRevision>0))){
      const schedule=await api("/api/v1/branches/"+encodeURIComponent(venue.branch.id)+"/availability?offerId="+
        encodeURIComponent(active.id)+"&date="+encodeURIComponent(venue.calendar.localDate)+"&party=2");
      if(schedule.slots?.length){
       const label=text("label","زمان رزرو آزمایشی برای ۲ نفر");
       const time=text("select");time.setAttribute("aria-label","زمان رزرو آزمایشی");
       const dateFormat=new Intl.DateTimeFormat("fa-IR",{timeZone:schedule.timeZone,timeStyle:"short"});
       for(const entry of schedule.slots){
        const option=text("option",dateFormat.format(new Date(entry.startsUtc)));option.value=entry.startsUtc;time.append(option);
       }
       label.append(time);sample.append(label);
       const reserve=text("button","قفل آزمایشی رزرو و کوپن");reserve.type="button";sample.append(reserve);
       const input={requestId:crypto.randomUUID(),branchId:venue.branch.id,offerId:active.id,
         variantId:menu.value,quantity:Number(count.value),party:2,coupon:code.value.trim(),expectedRial:quote.total,
         ...(service.value?{serviceId:service.value,serviceConsent:consent.checked,serviceRevision:quote.serviceRevision,
           serviceUnitRial:quote.serviceUnitRial}:{})};
       const resetHold=()=>{reserve.disabled=true;};
       for(const field of [menu,count,service,code,consent])field.addEventListener("input",resetHold,{once:true});
       reserve.addEventListener("click",async()=>{
        reserve.disabled=true;
        try{
         const result=await api(customerApi+"/growth-v2/coupon-hold",{...input,startsUtc:time.value});
         row(sample,"مبلغ قفل‌شدهٔ آزمایشی",amount(result.order.customerDueRial));
         const actions=text("div");sample.append(actions);
         function showAction(name,label){
          const button=text("button",label);button.type="button";actions.append(button);
          button.addEventListener("click",async()=>{
           for(const b of actions.querySelectorAll("button"))b.disabled=true;
           try{
            const next=await api(customerApi+"/growth-v2/coupon-hold/"+encodeURIComponent(result.purchase)+"/simulate/"+name,{});
            actions.replaceChildren();
            if(next.outcome==="Cancelled"||next.order.calculatedRefundRial!=null){
             row(actions,"بازگشت محاسبه‌شده به کیف پول آزمایشی",amount(next.order.calculatedRefundRial));
             row(actions,"کوپن هنگام لغو دوباره قابل استفاده بود",next.order.couponReusableAtCancellation?"بله":"خیر");
             status.textContent="لغو ساختگی ثبت شد. هیچ مبلغ واقعی به کیف پول واریز نشد.";
            }else if(name==="decline"){
             status.textContent="رد پرداخت شبیه‌سازی شد و بودجهٔ آزمایشی کوپن آزاد شد.";
            }else{
             status.textContent="تأیید پرداخت ساختگی ثبت شد. هیچ درگاه بانکی فراخوانی نشد.";
             showAction("cancel","لغو خرید ساختگی");
            }
           }catch(error){
            status.textContent=error.reason==="Late"?"مهلت رزرو آزمایشی گذشته است.":"عملیات آزمایشی انجام نشد. دوباره تلاش کنید.";
            for(const b of actions.querySelectorAll("button"))b.disabled=false;
           }
          });
         }
         showAction("confirm","شبیه‌سازی پرداخت موفق");
         showAction("decline","شبیه‌سازی رد پرداخت");
         status.textContent="رزرو و کوپن در محیط آزمون موقتاً قفل شد. هیچ پرداختی انجام نشده است.";
        }catch(error){
         status.textContent=error.reason==="QuoteChanged"?"مبلغ تغییر کرد؛ دوباره محاسبه کنید.":"رزرو قفل نشد؛ شرایط و ظرفیت را دوباره بررسی کنید.";
         reserve.disabled=false;
        }
       });
      }
     }
    }catch(error){
     status.textContent=error.status===401?"ابتدا با حساب آزمایشی وارد شوید.":error.reason==="Budget"?"بودجهٔ این کد تمام شده است.":error.reason==="InvalidCode"?"کد تخفیف معتبر نیست.":"قیمت یا شرایط تغییر کرده است. دوباره بررسی کنید.";
    }finally{calculate.disabled=false;}
   });
  }catch{status.textContent="منوی آزمایشی دریافت نشد.";}
  finally{load.disabled=false;}
 });
 return root;
}


function preferenceControls(){
 const area=text("section","","module");
 const status=text("p","محدوده را دستی انتخاب کنید؛ موقعیت دستگاه خوانده نمی‌شود.");status.setAttribute("role","status");
 const edit=text("div","","edit-grid");
 const open=text("button","تنظیم محدوده و ساعت سکوت");open.type="button";
 const next=(action,x={})=>api(customerApi+"/growth-v2/preferences",{action,...x});
 function field(name,type,max){
  const label=text("label",name);const input=text("input");input.type=type;if(max)input.max=max;
  input.setAttribute("aria-label",name);label.append(input);edit.append(label);return input;
 }
 area.append(text("h3","ترجیحات موقعیت و اعلان"),open,status,edit);
 open.addEventListener("click",async()=>{
  open.disabled=true;edit.replaceChildren();
  try{
   const r=await next("list");
   const selected=text("select");selected.setAttribute("aria-label","انتخاب محدودهٔ اعلان");
   const initial=text("option","بدون محدوده");initial.value="";selected.append(initial);
   for(const a of r.areas){const o=text("option",a.name);o.value=a.id;selected.append(o);}
   selected.value=r.own?.savedAreaId??"";
   edit.append(selected);
   const radius=field("شعاع بر حسب متر","number",100000);radius.min=100;radius.value=r.own?.radiusMeters??"";
   const start=field("شروع سکوت","time");start.value=r.own?.quietFrom?.slice(0,5)??"";
   const end=field("پایان سکوت","time");end.value=r.own?.quietUntil?.slice(0,5)??"";
   const limit=field("حد اعلان روزانه","number",100);limit.min=0;limit.value=r.own?.dailyNoticeLimit??0;
   const check=field("با ذخیرهٔ این تنظیم در حساب آزمایشی موافقم","checkbox");
   const save=text("button","ذخیرهٔ تنظیم آزمایشی");save.type="button";
   const clear=text("button","پاک‌کردن تنظیمات آزمایشی");clear.type="button";
   edit.append(save,clear);
   save.addEventListener("click",async()=>{
    if(!check.checked){status.textContent="ابتدا برای ذخیره در حساب آزمایشی رضایت بدهید.";return;}
    save.disabled=true;
    try{
     await next("save",{area:selected.value||null,radius:radius.value?Number(radius.value):null,
         quietFrom:start.value?start.value+":00":null,quietUntil:end.value?end.value+":00":null,dailyLimit:Number(limit.value),consent:true});
     status.textContent="تنظیم خصوصی ذخیره شد؛ هیچ پیامی ارسال نشد.";
    }catch{status.textContent="محدوده، ساعت سکوت یا شعاع را بررسی کنید.";}
    finally{save.disabled=false;}
   });
   clear.addEventListener("click",async()=>{
    clear.disabled=true;
    try{await next("clear");edit.replaceChildren();status.textContent="تنظیم آزمایشی این حساب پاک شد.";}
    catch{status.textContent="حذف انجام نشد.";}
    finally{clear.disabled=false;}
   });
  }catch{status.textContent="تنظیم محدوده در این پیش‌نمایش غیرفعال است.";}
  finally{open.disabled=false;}
 });
 return area;
}


function marketerPayoutControls(manager){
 const area=text("section","","module");
 const status=text("p","همهٔ وضعیت‌های این بخش آزمایشی‌اند و هیچ پولی جابه‌جا نمی‌شود.");status.setAttribute("role","status");
 const open=text("button",manager?"باز کردن آزمون تسویهٔ بازاریاب":"مشاهدهٔ پیگیری تسویهٔ آزمایشی");open.type="button";
 const list=text("div","");area.append(text("h3",manager?"بازبینی تسویهٔ آزمایشی بازاریاب":"پیگیری وضعیت پاداش"),open,status,list);
 const states={0:"پاداش ثبت شده؛ بررسی آغاز نشده",1:"در حال بررسی آزمایشی",2:"موفقِ شبیه‌سازی‌شده؛ واریز واقعی نیست",3:"ناموفقِ شبیه‌سازی‌شده"};
 const types={1:"پاداش ثابت اولین فروش",2:"سهم مستمر",3:"پاداش جذب مشتری"};
 const call=(action,args={})=>api(staffApi+"/growth-v2/marketer-payout",{action,...args});
 async function show(){
  const data=await call("list");
  if(!area.isConnected)return;
  list.replaceChildren();
  if(!data.rows.length){list.append(text("p","پاداشی در محدودهٔ مجاز برای این حساب نیست."));return;}
  for(const entry of data.rows){
   const el=text("section","","module");
   el.append(text("h4",entry.branchName+" · "+(types[entry.awardKind]??"پاداش")));
   row(el,"مبلغ پاداش ثبت‌شده",amount(entry.grantedRial));
   row(el,"وضعیت",states[entry.state]);
   row(el,"آخرین تغییر",date(entry.changedUtc??entry.recordedUtc));
   const actions=entry.state===0?[["شروع بررسی","review"]]:entry.state===3?[["بررسی دوباره","review"]]:
    entry.state===1?[["شبیه‌سازی موفق","simulate-paid"],["شبیه‌سازی ناموفق","simulate-failed"]]:[];
   if(manager)for(const [title,decision] of actions){
    const btn=text("button",title);btn.type="button";
    btn.addEventListener("click",async()=>{
     btn.disabled=true;
     try{await call("transition",{award:entry.id,request:crypto.randomUUID(),revision:entry.revision,decision});
      await show();status.textContent="وضعیت ساختگی ثبت شد؛ هیچ واریزی انجام نشد.";}
     catch{status.textContent="وضعیت تغییر نکرد؛ فهرست را دوباره بررسی کنید.";btn.disabled=false;}
    });el.append(btn);
   }
   list.append(el);
  }
 }
 open.addEventListener("click",async()=>{
  open.disabled=true;
  try{await show();}
  catch(e){list.replaceChildren();status.textContent=e.status===409?"قابلیت پاداش بازاریابی در این اجرا خاموش است.":"ردیابی پاداش در دسترس نیست یا این نقش مجوز ندارد.";}
  finally{open.disabled=false;}
 });
 return area;
}
function reportScheduleControls(){
 const box=text("section","","module");
 const status=text("p","گزارش محلی است؛ ارسال واقعی یا اجرای خودکار در این پیش‌نمایش فعال نیست.");status.setAttribute("role","status");
 const open=text("button","باز کردن برنامهٔ گزارش روزانه");open.type="button";
 const view=text("div","");box.append(text("h3","گزارش‌های زمان‌دار مدیر"),open,status,view);
 const path=staffApi+"/growth-v2/report-schedule";
 const ask=(action,payload={})=>api(path,{action,...payload});
 async function refresh(){
  const data=await ask("list");
  if(!box.isConnected)return;
  status.textContent=data.autoExecution?"اجرای خودکار محلی فعال است؛ گزارش فقط در همین پنل می‌ماند.":"اجرای خودکار در این نمونه خاموش است؛ ارسال بیرونی فعال نیست.";
  const item=data.schedule;
  const fields=text("div","","edit-grid");
  const label=text("label","ساعت محلی گزارش"),clock=text("input");clock.type="time";
  clock.value=item?.scheduleRule?.slice(6)||"08:00";clock.required=true;label.append(clock);
  const check=text("label","گزارش روزانه فعال باشد"),enabled=text("input");enabled.type="checkbox";
  enabled.checked=item?.enabled??false;check.append(enabled);fields.append(label,check);
  const save=text("button","ذخیرهٔ برنامهٔ آزمایشی");save.type="button";
  const run=text("button","شبیه‌سازی نوبت بعدی");run.type="button";run.disabled=!item?.enabled||data.autoExecution;run.hidden=!!data.autoExecution;
  view.replaceChildren(fields,save,run);
  if(item?.enabled&&item.nextRunUtc){
   const f=new Intl.DateTimeFormat("fa-IR",{timeZone:data.zone,dateStyle:"medium",timeStyle:"short"});
   view.append(text("p","نوبت بعدی: "+f.format(new Date(item.nextRunUtc))));
  }
  save.addEventListener("click",async()=>{
   if(!clock.reportValidity())return;
   save.disabled=true;
   try{await ask("save",{time:clock.value,enabled:enabled.checked,id:item?.id??null,expected:item?.nextRunUtc??null});await refresh();
    status.textContent="برنامهٔ محلی ثبت شد؛ هیچ سرویس بیرونی فعال نشد.";}
   catch{status.textContent="برنامه ثبت نشد؛ ساعت یا نسخه را دوباره بررسی کنید.";}
   finally{save.disabled=false;}
  });
  run.addEventListener("click",async()=>{
   run.disabled=true;
   try{const r=await ask("run",{id:item.id,expected:item.nextRunUtc});await refresh();
    status.textContent="گزارش محلی برای "+num(r.branches)+" شعبه ساخته شد؛ هیچ پیامی ارسال نشد.";}
   catch{status.textContent="این نوبت ساخته نشد؛ محدوده یا نسخهٔ برنامه را بررسی کنید.";run.disabled=false;}
  });
  for(const entry of data.runs){
   const row=text("div","","data-row");row.append(text("span","گزارش "+date(entry.dueUtc)+" · "+num(entry.branchCount)+" شعبه"));
   const download=text("a","دریافت اکسل خصوصی");
   download.href=path+"/file/"+encodeURIComponent(entry.id);download.download="kafe2-daily-preview.xlsx";
   row.append(download);view.append(row);
  }
 }
 open.addEventListener("click",async()=>{
  open.disabled=true;
  try{await refresh();}
  catch(e){status.textContent=e.status===403?"این نقش مجوز گزارش زمان‌دار شهر را ندارد.":"گزارش‌های زمان‌دار در این اجرا خاموش یا در دسترس نیستند.";}
  finally{open.disabled=false;}
 });
 return box;
}
function compareControls(){
 const box=text("section","","module");
 const status=text("p","آمار فقط از شعبه‌های مجاز و به‌صورت مجموع نمایش داده می‌شود.");status.setAttribute("role","status");
 const open=text("button","گزارش مقایسه‌ای و نمودار تقاضا");open.type="button";
 const options=text("div","","edit-grid"),result=text("div","");
 box.append(text("h3","مقایسهٔ دوره و ساعات تقاضا"),open,status,options,result);
 async function data(params){return api(staffApi+"/growth-v2/reports?"+new URLSearchParams(params));}
 open.addEventListener("click",async()=>{
  open.disabled=true;
  try{
   const first=await data({compare:true});
   const select=text("select");select.setAttribute("aria-label","انتخاب شهر گزارش مقایسه");
   for(const c of first.cities){const o=text("option",c.name);o.value=c.id;o.selected=c.id===first.city;select.append(o);}
   const dateInput=name=>{const x=text("input");x.type="date";x.setAttribute("aria-label",name);return x;};
   const from=dateInput("شروع گزارش مقایسه"),to=dateInput("پایان گزارش مقایسه");
   const reload=text("button","مقایسه با دورهٔ پیش");reload.type="button";reload.disabled=!first.cities.length;
   options.replaceChildren(select,from,to,reload);
   paint(first);
   reload.addEventListener("click",async()=>{
    reload.disabled=true;
    const params={compare:true,city:select.value};
    if(from.value&&to.value){params.from=new Date(from.value+"T00:00:00+03:30").toISOString();
       params.until=new Date(new Date(to.value+"T00:00:00+03:30").getTime()+86400000).toISOString();}
    try{paint(await data(params));}catch{status.textContent="بازه معتبر تا ۹۰ روز یا یک شهر مجاز انتخاب کنید.";}
    finally{reload.disabled=false;}
   });
  }catch{status.textContent="گزارش در این اجرا در دسترس نیست.";}
  finally{open.disabled=false;}
 });
 function paint(data){
  result.replaceChildren();
  if(!data.rows.length){status.textContent="برای این حساب و بازه، داده‌ای از شعبهٔ مجاز وجود ندارد.";return;}
  status.textContent="مقایسهٔ بازه با دورهٔ قبل، فقط برای شهر و شعبه‌های مجاز.";
  const prior=new Map((data.past??[]).map(x=>[x.branchId,x]));
  for(const current of data.rows){
   const old=prior.get(current.branchId);
   row(result,current.name+" · دورهٔ فعلی",num(current.bookings)+" رزرو");
   if(old)row(result,current.name+" · دورهٔ پیش",num(old.bookings)+" رزرو");
  }
  if(!data.heat?.length){result.append(text("p","برای نمودار این بازه دادهٔ کافی وجود ندارد."));return;}
  const chart=text("section","","module"); chart.append(text("h4","تراکم رزرو به ساعت محلی"));
  const limit=Math.max(1,...data.heat.map(x=>x.bookingCount));
  for(const cell of data.heat){
   const caption=cell.persianDate+" · ساعت "+num(cell.localHour)+" · "+num(cell.bookingCount)+" رزرو";
   const bar=text("progress");bar.max=limit;bar.value=cell.bookingCount;bar.setAttribute("aria-label",caption);
   const item=text("div","","data-row");item.append(text("span",caption),bar);chart.append(item);
  }
  result.append(chart);
 }
 return box;
}


function promoControls(){
 const root=text("section","","module");
 const title=text("h3","کد تخفیف و بودجهٔ آزمایشی");
 const load=text("button","باز کردن مدیریت کدها");load.type="button";
 const status=text("p","فقط مدیر دارای مجوز همین شهر می‌تواند کد آزمایشی بسازد.");status.setAttribute("role","status");
 const list=text("div",""),workspace=text("div","");
 const ask=(action,payload={})=>api(staffApi+"/growth-v2/promo",{action,...payload});
 root.append(title,load,status,workspace,list);
 load.addEventListener("click",async()=>{
  load.disabled=true;
  try{const data=await ask("list");loadEditor();render(data.campaigns);}
  catch(error){status.textContent=error.status===403?"این نقش مجوز ساخت کد شهر را ندارد.":"فهرست کدها در دسترس نیست.";}
  finally{load.disabled=false;}
 });
 function render(campaigns){
  list.replaceChildren();
  for(const c of campaigns){
   const box=text("section","","module");box.append(text("h4",c.code));
   row(box,"هزینه و بودجه",amount(c.spentRial)+" از "+amount(c.budgetRial));
   row(box,"وضعیت",c.enabled?"فعال آزمایشی":"خاموش");
   const change=text("button",c.enabled?"متوقف‌کردن فروش جدید":"فعال‌کردن آزمایشی");change.type="button";
   change.addEventListener("click",async()=>{
    change.disabled=true;
    try{await ask("toggle",{id:c.id,active:!c.enabled});status.textContent="وضعیت آزمایشی تغییر کرد. رزروهای قبلی دست‌نخورده‌اند.";render((await ask("list")).campaigns);}
    catch{status.textContent="وضعیت تغییر نکرد.";}
    finally{change.disabled=false;}
   });box.append(change);list.append(box);
  }
 }
 function loadEditor(){
  workspace.replaceChildren();
  const form=text("div","","edit-grid");
  function f(name,value="",type="number"){
   const label=text("label",name);const i=text("input");i.type=type;i.value=value;i.setAttribute("aria-label",name);
   label.append(i);form.append(label);return i;
  }
  const code=f("کد لاتین","","text");code.maxLength=32;
  const cut=f("مبلغ ثابت تخفیف به ریال",10000);
  const percent=f("درصد تخفیف به جای مبلغ ثابت");percent.step=".01";
  const minimum=f("حداقل مبلغ خرید به ریال",0);
  const budget=f("سقف بودجه به ریال",400000);
  const share=f("درصد تأمین سایت",50);share.step=".01";
  const total=f("سقف تعداد استفاده",20);
  const each=f("سقف هر مشتری",1);
  const sample=f("مبلغ خرید برای پیش‌نمایش",100000);
  const effect=text("div","");
  const preview=text("button","پیش‌نمایش سهم‌ها");preview.type="button";
  const save=text("button","ذخیرهٔ کد خاموش برای ۱۴ روز");save.type="button";
  const dates={from:new Date(Date.now()+3600000).toISOString(),until:new Date(Date.now()+14*86400000).toISOString()};
  const payload=()=>({code:code.value,from:dates.from,until:dates.until,
    fixedRial:percent.value?null:Number(cut.value),percentBasis:percent.value?Math.round(Number(percent.value)*100):null,
    minimumRial:Number(minimum.value),budgetRial:Number(budget.value),siteBasis:Math.round(Number(share.value)*100),
    useLimit:Number(total.value),customerLimit:Number(each.value),sampleRial:Number(sample.value)});
  preview.addEventListener("click",async()=>{
   effect.replaceChildren();preview.disabled=true;
   try{const x=await ask("preview",payload());
    if(x.quote!=="Accepted"){status.textContent="این مبلغ با حداقل خرید یا سقف بودجه سازگار نیست.";return;}
    row(effect,"مبلغ مشتری",amount(x.customer));row(effect,"سهم بودجهٔ سایت",amount(x.site));row(effect,"سهم بودجهٔ شعبه",amount(x.branch));
    status.textContent="فقط پیش‌نمایش؛ هیچ مبلغی رزرو یا مصرف نشده است.";
   }catch{status.textContent="کد، درصد و بودجه معتبر نیستند.";}
   finally{preview.disabled=false;}
  });
  save.addEventListener("click",async()=>{
   save.disabled=true;
   try{await ask("create",payload());render((await ask("list")).campaigns);status.textContent="کد آزمایشی خاموش ذخیره شد.";}
   catch(error){status.textContent=error.status===409?"این کد در همین شهر تکراری است.":"کد ذخیره نشد؛ مقادیر را بررسی کنید.";}
   finally{save.disabled=false;}
  });
  workspace.append(form,preview,save,effect);
 }
 return root;
}


function mediaControls(role,branchId=null){
 const root=text("section","","module");
 root.append(text("h3","ثبت و بررسی مشخصات رسانه"));
 const open=text("button","رسانه‌های آزمایشی");open.type="button";
 const status=text("p","تنها تصویر PNG ساختگی پس از تأیید در همین پیش‌نمایش دیده می‌شود؛ فایل شخصی بارگذاری نکنید.");status.setAttribute("role","status");
 const pane=text("div",""),rows=text("div","");
 root.append(open,status,pane,rows);
 const call=(action,id,payload={})=>api(staffApi+"/growth-v2/media",{action,branchId:id,...payload});
 open.addEventListener("click",async()=>{
  open.disabled=true;
  try{
   pane.replaceChildren();rows.replaceChildren();
   let id=branchId;
   if(role==="manager"){
    const roleData=await api(staffApi+"/dashboard");
    const pick=text("select");pick.setAttribute("aria-label","شعبهٔ بررسی رسانه");
    const first=text("option","یک شعبه انتخاب کنید");first.value="";pick.append(first);
    for(const b of roleData.branches){const o=text("option",b.name);o.value=b.id;pick.append(o);}
    pick.addEventListener("change",()=>read(pick.value));pane.append(pick);
   }else{
    const grid=text("div","","edit-grid");
    const kind=text("select");kind.setAttribute("aria-label","نوع رسانه");
    for(const [k,t] of [[1,"عکس"],[2,"ویدئو"],[3,"پانوراما"]]){const o=text("option",t);o.value=k;kind.append(o);}
    const alt=text("input");alt.maxLength=240;alt.placeholder="توضیح قابل خواندن رسانه";alt.setAttribute("aria-label","توضیح رسانه");
    const time=text("input");time.type="number";time.min="1";time.max="3600";time.placeholder="مدت ویدئو به ثانیه";time.hidden=true;time.setAttribute("aria-label","مدت ویدئو");
    const sample=text("input");sample.type="checkbox";
    const sampleLabel=text("label","استفاده از ویدئوی نمونهٔ دوثانیه‌ای");sampleLabel.append(sample);sampleLabel.hidden=true;
    function videoChoice(){
      sampleLabel.hidden=kind.value!=="2";time.hidden=kind.value!=="2"||sample.checked;
      if(kind.value!=="2")sample.checked=false;
    }
    kind.addEventListener("change",videoChoice);sample.addEventListener("change",videoChoice);
    const png=text("input");png.type="file";png.accept="image/png";png.setAttribute("aria-label","تصویر PNG نمونه");
    const pngLabel=text("label","PNG نمونه تا ۱۲۰ کیلوبایت");pngLabel.append(png);
    kind.addEventListener("change",()=>{pngLabel.hidden=kind.value==="2";if(kind.value==="2")png.value="";});
    const add=text("button","ثبت مشخصات برای بررسی");add.type="button";grid.append(kind,alt,time,sampleLabel,pngLabel,add);pane.append(grid);
    add.addEventListener("click",async()=>{
     add.disabled=true;
     try{
       let imagePng=null;
       if(png.files.length){
        const file=png.files[0];if(file.size>120000||file.type!=="image/png")throw Error("fixture PNG");
        let buffer="";for(const value of new Uint8Array(await file.arrayBuffer()))buffer+=String.fromCharCode(value);imagePng=btoa(buffer);
       }
       await call("draft",id,{kind:Number(kind.value),alt:alt.value,durationSeconds:kind.value==="2"?(sample.checked?2:Number(time.value)):null,imagePng,useSampleVideo:kind.value==="2"&&sample.checked});
       png.value="";
       status.textContent="مشخصات ثبت شد و هنوز عمومی نیست.";alt.value="";await read(id);}
     catch{status.textContent="توضیح یا مدت معتبر نیست، یا قابلیت خاموش است.";}
     finally{add.disabled=false;}
    });
    await read(id);
   }
  }catch{status.textContent="فهرست شعب یا رسانه در دسترس نیست.";}
  finally{open.disabled=false;}
 });
 async function read(id){
  rows.replaceChildren();if(!id)return;
  try{
   const data=await call("list",id);
   for(const x of data.items){
    const r=text("div","","data-row");
    r.append(text("span",x.alternativeText+" · "+({1:"عکس",2:"ویدئو",3:"پانوراما"})[x.kind]),text("strong",({1:"در انتظار بررسی",2:"تأییدشده",3:"رد شده"})[x.review]));
    if(data.moderator&&x.review===1){
     for(const yes of [true,false]){
      const b=text("button",yes?"تأیید مشخصات":"رد مشخصات");b.type="button";
      b.addEventListener("click",async()=>{
       b.disabled=true;
       try{await call("review",id,{asset:x.id,approve:yes});await read(id);}
       catch{status.textContent="مجوز شعبه یا وضعیت بررسی تغییر کرده است.";b.disabled=false;}
      });r.append(b);
     }
    }
    rows.append(r);
   }
   if(!data.items.length)rows.append(text("p","موردی برای نمایش نیست."));
  }catch{status.textContent="رسانه برای این نقش یا در این اجرا در دسترس نیست.";}
 }
 return root;
}


function adControls(branchId){
 const sec=text("section","","module");
 const load=text("button","مدیریت تبلیغ آزمایشی");load.type="button";
 const status=text("p","تبلیغ از نتیجهٔ طبیعی جداست؛ این بخش پولی برداشت نمی‌کند.");status.setAttribute("role","status");
 const pane=text("div",""),list=text("div","");
 const ad=(action,data={})=>api(staffApi+"/growth-v2/ads",{action,branchId,...data});
 sec.append(text("h3","برنامه و بودجهٔ تبلیغ"),load,status,pane,list);
 load.addEventListener("click",async()=>{
  load.disabled=true;
  try{const x=await ad("list");render(x.own);form(x.available);}
  catch{status.textContent="تبلیغات در این شعبه خاموش است یا در دسترس نیست.";}
  finally{load.disabled=false;}
 });
 function render(rows){
  list.replaceChildren();
  for(const x of rows){
   const box=text("section","","module");box.append(text("h4","تبلیغ · "+(x.enabled?"فعال آزمایشی":"خاموش")));
   row(box,"بودجه",amount(x.spentRial)+" از "+amount(x.budgetRial));row(box,"رویداد تأیید شده / رد شده",num(x.valid)+" / "+num(x.invalid));
   const seen=(value)=>value==null?"در این مدل ثبت نمی‌شود":num(value);
   row(box,"نمایش معتبر",seen(x.impressions));
   row(box,"کلیک معتبر",seen(x.clicks));
   row(box,"خرید تأییدشدهٔ منتسب به این تبلیغ",seen(x.purchases));
   row(box,"در انتظار بررسی",num(x.pending));
   const toggle=text("button",x.enabled?"توقف تبلیغ آزمایشی":"فعال‌کردن آزمایشی");toggle.type="button";
   toggle.addEventListener("click",async()=>{
    toggle.disabled=true;
    try{await ad("toggle",{flight:x.id,enable:!x.enabled,confirmed:!x.enabled});render((await ad("list")).own);}
    catch{status.textContent="تعرفه یا وضعیت اعتبار تبلیغ تغییر کرده است.";}
    finally{toggle.disabled=false;}
   });box.append(toggle);list.append(box);
  }
 }
 function form(tariffs){
  pane.replaceChildren();
  if(!tariffs.length){status.textContent="برای این شهر تعرفهٔ فعال وجود ندارد.";return;}
  const grid=text("div","","edit-grid"), dropdown=text("select");
  dropdown.setAttribute("aria-label","تعرفهٔ تبلیغ");
  for(const t of tariffs){const j=text("option",t.code+" · "+({1:"زمانی",2:"کلیک",3:"هر هزار نمایش",4:"خرید تأییدشده"})[t.billing]+" · "+amount(t.unitPriceRial));j.value=t.id;dropdown.append(j);}
  const count=text("input");count.type="number";count.min=1;count.max=10000;count.value=10;count.setAttribute("aria-label","تعداد رویداد برآوردی");
  const budget=text("input");budget.type="number";budget.min=1;budget.value=50000;budget.setAttribute("aria-label","سقف بودجهٔ تبلیغ به ریال");
  grid.append(dropdown,count,budget);
  const preview=text("button","برآورد هزینه");preview.type="button";
  const save=text("button","ثبت پیش‌نویس خاموشِ یک‌هفته‌ای");save.type="button";
  const frame={from:new Date(Date.now()+90*60000).toISOString(),until:new Date(Date.now()+7*86400000).toISOString()};
  const data=()=>({...frame,tariff:dropdown.value,budgetRial:Number(budget.value),units:Number(count.value)});
  preview.addEventListener("click",async()=>{
   preview.disabled=true;
   try{const x=await ad("preview",data());status.textContent="برآورد تبلیغ: "+amount(x.estimated)+"؛ هیچ مبلغی پرداخت نشد.";}
   catch(error){status.textContent=error.reason==="Budget"?"برآورد از سقف بودجه بیشتر است.":"تعرفه یا ورودی معتبر نیست.";}
   finally{preview.disabled=false;}
  });
  save.addEventListener("click",async()=>{
   save.disabled=true;
   try{await ad("draft",{...data(),confirmed:true});render((await ad("list")).own);status.textContent="طرح با نشان تبلیغ و وضعیت خاموش ثبت شد.";}
   catch{status.textContent="طرح تبلیغ ثبت نشد.";}
   finally{save.disabled=false;}
  });
  pane.append(grid,preview,save);
 }
 return sec;
}


function integrationControls(){
 const section=text("section","","module");
 const status=text("p","وضعیت فقط برای سرویس‌های ساختگی و نقشهٔ محلی است.");status.setAttribute("role","status");
 const choice=text("select");choice.setAttribute("aria-label","نوع اتصال آزمایشی");
 for(const [value,title] of [["Payment","درگاه ساختگی"],["Messaging","پیام آزمایشی"],["Map","نقشهٔ محلی"],["Routing","مسیر محلی"]]){
  const o=text("option",title);o.value=value;choice.append(o);
 }
 const profile=text("select");profile.setAttribute("aria-label","پروفایل اتصال آزمایشی");
 for(const [key,title] of [["primary","مسیر اول"],["backup","مسیر پشتیبان"]]){
  const o=text("option",title);o.value=key;profile.append(o);
 }
 const priority=text("input");priority.type="number";priority.min=0;priority.max=99;priority.value=0;
 priority.setAttribute("aria-label","اولویت اتصال آزمایشی");
 const timeout=text("input");timeout.type="number";timeout.min=1;timeout.max=45;timeout.value=8;
 timeout.setAttribute("aria-label","حداکثر زمان پاسخ آزمایشی به ثانیه");
 const inspect=text("button","بررسی اتصال آزمایشی");inspect.type="button";
 const start=text("button","ذخیره و فعال‌کردن پروفایل");start.type="button";
 const stop=text("button","خاموش‌کردن پروفایل");stop.type="button";
 const form=text("div","","edit-grid"),box=text("div","","connect-actions");
 const labeled=(title,input)=>{const label=text("label",title);label.append(input);return label;};
 form.append(labeled("نوع اتصال",choice),labeled("پروفایل",profile),labeled("اولویت؛ عدد کمتر زودتر بررسی می‌شود",priority),labeled("مهلت پاسخ (ثانیه)",timeout));
 box.append(inspect,start,stop);
 const fail=text("button","شبیه‌سازی خطای اعلان");fail.type="button";
 const history=text("div","");
 fail.addEventListener("click",async()=>{
  fail.disabled=true;
  try{
   const result=await api(staffApi+"/growth-v2/notify-test",{action:"fail",requestId:crypto.randomUUID()});
   row(history,"شکست ساختگی اعلان","تلاش "+num(result.attempts)+" · هزینه "+amount(result.costRial));
   status.textContent="خطای فرضی ثبت شد؛ اعلان واقعی ارسال نشد.";
  }catch(error){
   status.textContent=error.reason==="NoConsent"?"حساب نمونه رضایت اعلان داخلی ندارد؛ هیچ اعلانی ایجاد نشد.":
      error.reason==="Disabled"?"اعلان آزمایشی خاموش است.":"شبیه‌سازی مجاز نیست یا حساب نمونه در دسترس نیست.";
  }finally{fail.disabled=false;}
 });
 const profiles=text("div","","preview-list");
 box.append(fail);
 section.append(text("h3","اتصالات و وضعیت آزمون"),form,box,status,profiles,history);
 const setDefaults=()=>{priority.value=profile.value==="backup"?"10":"0";timeout.value="8";};
 async function run(change=null){
  for(const control of [inspect,start,stop,choice,profile,timeout,priority])control.disabled=true;
  const body={action:change===null?"probe":"save",kind:choice.value,
    ...(change===null?{}:{backup:profile.value==="backup",enable:change,priority:Number(priority.value),
      timeout:Number(timeout.value),requestId:crypto.randomUUID()})};
  try{
   const p=await api(staffApi+"/growth-v2/integration-priority",body);
   profiles.replaceChildren();
   for(const r of p.profiles){
    const name=r.backup?"مسیر پشتیبان":"مسیر اول";
    row(profiles,name,"اولویت "+num(r.priority)+" · "+(r.enabled?(r.ready?"آمادهٔ آزمایش":"بررسی ناموفق"):"خاموش"));
   }
   status.textContent=p.chosen?(p.chosen.backup?"اتصال انتخاب‌شده: مسیر پشتیبان":"اتصال انتخاب‌شده: مسیر اول")
    +"؛ اتصال واقعی برقرار نشد.":"مسیر آزمایشی آماده نیست. هیچ اتصال واقعی برقرار نشد.";
   const current=p.profiles.find(r=>r.backup===(profile.value==="backup"));
   if(current){priority.value=String(current.priority);if(current.timeoutSeconds>=1)timeout.value=String(current.timeoutSeconds);}
  }catch(error){status.textContent=error.status===403?"این نقش اجازهٔ بررسی اتصال را ندارد.":
     error.status===400?"اولویت باید بین ۰ تا ۹۹ و مهلت پاسخ بین ۱ تا ۴۵ ثانیه باشد.":"بررسی اتصال آزمایشی ناموفق بود.";}
  finally{for(const control of [inspect,start,stop,choice,profile,timeout,priority])control.disabled=false;}
 }
 profile.addEventListener("change",()=>{setDefaults();run();});choice.addEventListener("change",()=>{setDefaults();run();});
 inspect.addEventListener("click",()=>run());start.addEventListener("click",()=>run(true));stop.addEventListener("click",()=>run(false));
 return section;
}


function birthdayControls(enabled){
 const sec=text("section","","module");
 const status=text("p",enabled?"فقط ماه و روز شمسی، با رضایت شما، در حساب آزمایشی ذخیره می‌شود.":"قابلیت تولد خاموش است؛ تنظیم قبلی را می‌توانید پاک کنید.");
 status.setAttribute("role","status");
 const show=text("button","مشاهده یا تنظیم تولد آزمایشی");show.type="button";
 const area=text("div","","edit-grid");sec.append(text("h3","تنظیم اختیاری روز تولد"),show,status,area);
 const send=(action,payload={})=>api(customerApi+"/growth-v2/birthday",{action,...payload});
 show.addEventListener("click",async()=>{
  show.disabled=true;
  try{
   const x=await send("show");area.replaceChildren();
   const make=(label,max,value)=>{const field=text("label",label);const i=text("input");i.type="number";i.min=1;i.max=max;i.value=value??"";i.setAttribute("aria-label",label);field.append(i);area.append(field);return i;};
   const month=make("ماه شمسی",12,x.month);const day=make("روز شمسی",31,x.day);
   const l=text("label","با ذخیرهٔ ماه و روز در پیش‌نمایش موافقم");const consent=text("input");consent.type="checkbox";l.append(consent);area.append(l);
   const save=text("button","ذخیرهٔ تنظیم تولد");save.type="button";save.disabled=!x.feature;
   const clear=text("button","پاک‌کردن تنظیم تولد");clear.type="button";clear.disabled=!x.active;
   area.append(save,clear);
   save.addEventListener("click",async()=>{
    if(!consent.checked){status.textContent="پیش از ذخیره رضایت را انتخاب کنید.";return;}
    save.disabled=true;
    try{await send("save",{month:Number(month.value),day:Number(day.value),consent:true});
     status.textContent="ماه و روز آزمایشی ذخیره شد؛ هیچ هدیه‌ای صادر نشد.";clear.disabled=false;}
    catch{status.textContent="تاریخ معتبر نیست یا این قابلیت خاموش شده است.";}
    finally{save.disabled=false;}
   });
   clear.addEventListener("click",async()=>{
    clear.disabled=true;
    try{await send("clear");month.value="";day.value="";consent.checked=false;status.textContent="تنظیم تولد پاک شد.";}
    catch{clear.disabled=false;status.textContent="پاک‌کردن انجام نشد.";}
   });
  }catch{status.textContent="تنظیم تولد در این اجرای محلی در دسترس نیست.";}
  finally{show.disabled=false;}
 });
 return sec;
}


function seatControls(branchId){
 const sec=text("section","","module");
 const open=text("button","ظرفیت و میزهای شعبه");open.type="button";
 const status=text("p","مدیریت ظرفیت فقط برای همین شعبهٔ آزمایشی است.");status.setAttribute("role","status");
 const out=text("div",""),form=text("div","","edit-grid");
 sec.append(text("h3","میزها و ظرفیت آنلاین"),open,status,out,form);
 const path=staffApi+"/owner-workspace?"+new URLSearchParams({branchId});
 async function read(){
  const x=await api(path);out.replaceChildren();
  for(const s of x.seats??[])row(out,s.label,num(s.onlineSeats)+" آنلاین از "+num(s.seats)+" صندلی");
  if(!x.seats?.length)out.append(text("p","میزی برای نمایش نیست."));
 }
 open.addEventListener("click",async()=>{
  open.disabled=true;
  try{await read();editor();}
  catch{status.textContent="این شعبه یا ظرفیت آن برای این حساب در دسترس نیست.";}
  finally{open.disabled=false;}
 });
 function editor(){
  form.replaceChildren();
  function field(title,value,type="number"){
   const label=text("label",title);const input=text("input");input.type=type;input.value=value;
   input.setAttribute("aria-label",title);label.append(input);form.append(label);return input;
  }
  const label=field("نام میز جدید","","text");label.maxLength=80;
  const seats=field("ظرفیت میز",2);
  const online=field("ظرفیت آنلاین",2);
  const minutes=field("زمان استفاده به دقیقه",60);
  const min=field("حداقل خرید به ریال",0);
  const save=text("button","افزودن میز آزمایشی");save.type="button";form.append(save);
  save.addEventListener("click",async()=>{
   save.disabled=true;
   try{
    await api(staffApi+"/new-seat",{branchId,label:label.value,seats:Number(seats.value),onlineSeats:Number(online.value),
        minutes:Number(minutes.value),minimumRial:Number(min.value)});
    label.value="";await read();status.textContent="میز در شعبهٔ آزمایشی ثبت شد.";
   }catch(error){status.textContent=error.status===409?"نام میز تکراری است.":"ظرفیت، زمان و دسترسی شعبه را بررسی کنید.";}
   finally{save.disabled=false;}
  });
 }
 return sec;
}


function riskControls(){
 const sec=text("section","","module");
 const status=text("p","مشاهده و بررسی دستی فقط برای شعبه‌های مجاز است؛ هیچ حساب یا شعبه‌ای خودکار مسدود نمی‌شود.");
 status.setAttribute("role","status");
 const open=text("button","باز کردن صف بررسی");open.type="button";
 const result=text("div",""),body=text("div","");
 sec.append(text("h3","گزارش‌های نیازمند بررسی"),open,status,body,result);
 const risk=(action,branchId,observation)=>api(staffApi+"/growth-v2/risk",{action,branchId,observation});
 open.addEventListener("click",async()=>{
  open.disabled=true;body.replaceChildren();result.replaceChildren();
  try{
   const source=await api(staffApi+"/dashboard");
   const choose=text("select");choose.setAttribute("aria-label","شعبهٔ بررسی گزارش مشکوک");
   const first=text("option","انتخاب شعبه");first.value="";choose.append(first);
   for(const x of source.branches){const o=text("option",x.name);o.value=x.id;choose.append(o);}
   choose.addEventListener("change",()=>render(choose.value));body.append(choose);
  }catch{status.textContent="فهرست شعبه‌های مجاز در دسترس نیست.";}
  finally{open.disabled=false;}
 });
 async function render(branch){
  result.replaceChildren();if(!branch)return;
  try{
   const x=await risk("list",branch);
   if(!x.values.length)result.append(text("p","گزارشی برای بررسی نیست."));
   for(const item of x.values){
    const r=text("div","","data-row");
    r.append(text("span","گزارش آزمایشی · "+date(item.recordedUtc)),text("span",item.reviewedUtc?"بررسی شده":"در صف بررسی دستی"));
    if(!item.reviewedUtc){
     const check=text("button","ثبت بررسی دستی");check.type="button";
     check.addEventListener("click",async()=>{
      check.disabled=true;
      try{await risk("review",branch,item.id);await render(branch);status.textContent="بررسی ثبت شد؛ هیچ مسدودی اعمال نشد.";}
      catch{status.textContent="بررسی ثبت نشد.";check.disabled=false;}
     });r.append(check);
    }
    result.append(r);
   }
  }catch{status.textContent="گزارش‌های این شعبه در دسترس نیستند یا قابلیت خاموش است.";}
 }
 return sec;
}


function roleAndCommissionControls(){
 const sec=text("section","","module");
 const load=text("button","دسترسی بازاریاب و نرخ شعبه");load.type="button";
 const status=text("p","تنظیم هر شعبه جداست. سفارش‌های قبلی تغییر نمی‌کنند.");status.setAttribute("role","status");
 const edit=text("div","");sec.append(text("h3","دسترسی و نرخ آزمایشی شعبه"),load,status,edit);
 load.addEventListener("click",async()=>{
  load.disabled=true;
  try{
   const dashboard=await api(staffApi+"/dashboard");
   const grants=await api(staffApi+"/manager-access");
   edit.replaceChildren();
   const select=text("select");select.setAttribute("aria-label","شعبهٔ تنظیم نقش و نرخ");
   const first=text("option","شعبه را انتخاب کنید");first.value="";select.append(first);
   for(const b of dashboard.branches){const o=text("option",b.name);o.value=b.id;select.append(o);}
   const pane=text("div","");edit.append(select,pane);
   select.addEventListener("change",async()=>{
    const id=select.value;pane.replaceChildren();if(!id)return;
    const who=grants.branches.find(x=>x.id===id);
    if(who){
     const grant=text("fieldset");grant.append(text("legend","بازاریاب آزمایشی"));
     function option(title,checked){
      const label=text("label",title);const toggle=text("input");toggle.type="checkbox";toggle.checked=checked;label.append(toggle);grant.append(label);return toggle;
     }
     const draft=option("اجازهٔ پیش‌نویس پیشنهاد",who.draft);
     const commission=option("اجازهٔ تنظیم کمیسیون",who.commission);
     const save=text("button","ثبت دسترسی آزمایشی");save.type="button";
     save.addEventListener("click",async()=>{
      save.disabled=true;
      try{await api(staffApi+"/manager-access",{requestId:crypto.randomUUID(),branchId:id,draft:draft.checked,commission:commission.checked});
        status.textContent="دسترسی آزمایشی این شعبه ثبت شد.";}
      catch{status.textContent="این نقش یا شعبه مجوز تغییر ندارد.";}
      finally{save.disabled=false;}
     });grant.append(save);pane.append(grant);
    }
    const box=text("section","","module");pane.append(box);
    try{
     const current=await api(staffApi+"/commission/"+encodeURIComponent(id));
     if(id!==select.value)return;
     const rates=text("textarea");rates.rows=4;rates.setAttribute("aria-label","پلکان کمیسیون آزمایشی");
     rates.value=current.bands.map(b=>[b.fromRial,b.throughRial??"-",b.basisPoints/100].join(",")).join("\n");
     const sample=text("input");sample.type="number";sample.min=0;sample.value=500000;sample.setAttribute("aria-label","مبلغ نمونهٔ سفارش");
     const result=text("p");
     const estimate=text("button","پیش‌نمایش اثر مالی");estimate.type="button";
     const save=text("button","ذخیره نرخ آزمایشی");save.type="button";save.disabled=true;
     function parse(){
       const clean=rates.value.replace(/[۰-۹]/g,d=>"۰۱۲۳۴۵۶۷۸۹".indexOf(d)).replace(/[٠-٩]/g,d=>"٠١٢٣٤٥٦٧٨٩".indexOf(d));
       const bands=clean.split("\n").filter(x=>x.trim()).map(line=>{
        const parts=line.split(/[,،]/).map(x=>x.trim());
        if(parts.length!==3||!/^\d+$/.test(parts[0])||!(parts[1]==="-"||/^\d+$/.test(parts[1]))||!/^\d+(?:\.\d{1,2})?$/.test(parts[2]))throw Error("rules");
        return {fromRial:Number(parts[0]),throughRial:parts[1]==="-"?null:Number(parts[1]),basisPoints:Math.round(Number(parts[2])*100)};
       }).sort((a,b)=>a.fromRial-b.fromRial);
       if(!bands.length||bands.length>8||bands[0].fromRial!==0||bands.at(-1).throughRial!==null)throw Error("rules");
       bands.forEach((b,k)=>{
        if(!Number.isSafeInteger(b.fromRial)||b.basisPoints>2500||
            b.throughRial!==null&&(!Number.isSafeInteger(b.throughRial)||b.throughRial<b.fromRial)||
            k<bands.length-1&&(b.throughRial===null||bands[k+1].fromRial!==b.throughRial+1))throw Error("rules");
       });
       return bands;
     }
     const cost=(value,rows)=>{
      const band=rows.find(r=>value>=r.fromRial&&(r.throughRial===null||value<=r.throughRial));
      return (BigInt(value)*BigInt(band.basisPoints)+5000n)/10000n;
     };
     let reviewed=null;
     rates.addEventListener("input",()=>{reviewed=null;save.disabled=true;});
     sample.addEventListener("input",()=>{reviewed=null;save.disabled=true;});
     estimate.addEventListener("click",()=>{
      try{
       const amountRial=Number(sample.value);
       if(!Number.isSafeInteger(amountRial)||amountRial<0)throw Error("amount");
       reviewed=parse();const prior=cost(amountRial,current.bands);const next=cost(amountRial,reviewed);
       result.textContent="سهم آزمایشی فعلی "+amount(prior)+"؛ با نرخ جدید "+amount(next)+
           (next<prior?"؛ هشدار: سهم سایت کمتر می‌شود.":"");
       save.disabled=false;
      }catch{reviewed=null;save.disabled=true;result.textContent="پلکان‌ها باید از صفر، پیوسته و با زیر ۲۵ درصد باشند.";}
     });
     save.addEventListener("click",async()=>{
      if(!reviewed)return;
      save.disabled=true;
      try{const x=await api(staffApi+"/commission",{requestId:crypto.randomUUID(),branchId:id,bands:reviewed});
       result.textContent="نسخهٔ "+num(x.revision)+" در پایگاه آزمایشی ذخیره شد.";
      }catch{result.textContent="ذخیره انجام نشد؛ دسترسی و نرخ را بررسی کنید.";save.disabled=false;}
     });
     box.append(text("h4","پلکان کمیسیون شعبه"),text("p","هر خط: از مبلغ، تا مبلغ یا خط تیره، درصد. نرخ روی مبلغ کامل همان سفارش محاسبه می‌شود."),
       rates,sample,estimate,save,result);
    }catch{box.append(text("p","نرخ این شعبه برای این نقش قابل ویرایش نیست."));}
   });
   status.textContent=grants.initialized?"فقط شعبه‌های مجاز نمایش داده می‌شوند.":"برای تنظیم دسترسی بازاریاب، ابتدا وارد پنل بازاریاب آزمایشی شوید.";
  }catch{status.textContent="فهرست دسترسی در این اجرا در دسترس نیست.";}
  finally{load.disabled=false;}
 });
 return sec;
}


function tariffControls(){
 const root=text("section","","module");
 const load=text("button","تعرفه‌های تبلیغ آزمایشی");load.type="button";
 const status=text("p","تعرفهٔ تازه، طرح فعال قبلی را قطع نمی‌کند.");status.setAttribute("role","status");
 const edit=text("div",""), list=text("div","");
 const apiTariff=(action,args={})=>api(staffApi+"/growth-v2/ad-tariff",{action,...args});
 root.append(text("h3","مدیریت تعرفهٔ تبلیغ"),load,status,edit,list);
 load.addEventListener("click",async()=>{
  load.disabled=true;
  try{const x=await apiTariff("list");editor();render(x.rates);}
  catch(error){status.textContent=error.status===403?"این نقش مجوز تعرفهٔ شهر را ندارد.":"تعرفه‌ها در دسترس نیستند.";}
  finally{load.disabled=false;}
 });
 function render(rates){
  list.replaceChildren();
  for(const t of rates)row(list,t.code+" · نسخهٔ "+num(t.revision),amount(t.unitPriceRial)+" · از "+date(t.effectiveFromUtc));
 }
 function editor(){
  edit.replaceChildren();
  const grid=text("div","","edit-grid");
  function input(label,kind,value){const wrap=text("label",label);const f=text("input");f.type=kind;f.value=value;f.setAttribute("aria-label",label);wrap.append(f);grid.append(wrap);return f;}
  const code=input("شناسهٔ جایگاه","text","");
  const price=input("نرخ واحد (ریال)","number",1000);
  const wait=input("مهلت انتساب (دقیقه)","number",60);
  const days=input("فعال‌شدن پس از چند روز","number",1);days.min=1;days.max=90;
  const billing=text("select");billing.setAttribute("aria-label","نوع تعرفه");
  for(const [k,title] of [[1,"زمانی"],[2,"کلیک"],[3,"هزار نمایش"],[4,"خرید موفق"]]){const o=text("option",title);o.value=k;billing.append(o);}
  grid.append(billing);edit.append(grid);
  const preview=text("button","مقایسهٔ نرخ قبل و بعد");preview.type="button";
  const save=text("button","ثبت نسخهٔ آزمایشی تعرفه");save.type="button";save.disabled=true;
  let draft=null;
  for(const f of [code,price,wait,days,billing])f.addEventListener("input",()=>{save.disabled=true;draft=null;});
  edit.append(preview,save);
  preview.addEventListener("click",async()=>{
   preview.disabled=true;
   try{
    draft={code:code.value,billing:Number(billing.value),unitRial:Number(price.value),attributions:Number(wait.value),
        from:new Date(Date.now()+Number(days.value)*86400000).toISOString()};
    const result=await apiTariff("preview",draft);
    status.textContent="نرخ فعلی "+amount(result.old)+"؛ نرخ پیشنهادی "+amount(result.proposed)+".";
    save.disabled=false;
   }catch(error){draft=null;save.disabled=true;status.textContent=error.status===409?"این تغییر با تعرفه یا طرح فعال قبلی تداخل دارد.":"نوع تعرفه، مبلغ یا زمان معتبر نیست.";}
   finally{preview.disabled=false;}
  });
  save.addEventListener("click",async()=>{
   if(!draft)return;
   save.disabled=true;
   try{const r=await apiTariff("save",{...draft,confirmed:true});render((await apiTariff("list")).rates);
    status.textContent="نسخهٔ "+num(r.revision)+" ثبت شد و از تاریخ انتخاب‌شده در پیش‌نمایش قابل استفاده است.";}
   catch{status.textContent="تعرفه ثبت نشد یا از زمان برآورد تغییر کرده است.";}
  });
 }
 return root;
}

select("customer");

