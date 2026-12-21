import {tableOutline,validateFloor} from "/restaurant-plan-geometry.js";
const by=id=>document.getElementById(id);
let floor={widthMm:6400,heightMm:4200};
let inventory=[
 {seatId:"t1",label:"میز ۱",capacity:2,widthMm:960,depthMm:760},
 {seatId:"t2",label:"میز ۲",capacity:4,widthMm:1180,depthMm:850},
 {seatId:"t3",label:"میز ۳",capacity:6,widthMm:1280,depthMm:1000},
 {seatId:"t4",label:"میز ۴",capacity:2,widthMm:960,depthMm:760}
];
let placements=[
 {...inventory[0],xMm:1600,yMm:1400,rotationDegrees:0},
 {...inventory[1],xMm:3600,yMm:2300,rotationDegrees:0}
];
const fa=new Intl.NumberFormat("fa-IR");
const map=by("map"), layer=by("tables"), select=by("inventory");
let selected=null, zoom=1, drag=null;
const connected=document.documentElement.dataset.planMode==="private";
// Only the guarded host may opt in by serving the private-mode HTML. No URL parameter enables it.
const draftUrl="/plan-editor/draft",publicationUrl="/plan-editor/publication";
let floors=[], allPlacements=[], revision=null, ready=!connected, busy=false, dirty=false, stale=false;
let preview=null, history=[], published=null;
const editable=()=>ready&&!busy&&!preview;
function publishButton(){
 const entry=preview&&history.find(x=>x.revision===preview.revision);
 return entry?.status==="draft"?"publish":entry?.status==="archived"?"restore":null;
}
function historyButtons(){
 const list=by("history-choice"), selection=list.value;
 by("plan-history").hidden=!connected||!history.length;
 const labels={draft:"پیش‌نویس",live:"فعال",archived:"بایگانی", "stale-draft":"پیش‌نویس ناسازگار با نسخهٔ فعال"};
 list.replaceChildren(...history.map(x=>new Option("نسخهٔ "+fa.format(x.revision)+" · "+labels[x.status],x.revision)));
 if([...list.options].some(o=>o.value===selection))list.value=selection;
 by("published-plan").textContent=published===null?"هنوز چیدمانی منتشر نشده است.":"نسخهٔ فعال: "+fa.format(published);
 by("preview-label").hidden=!preview;
 if(preview)by("preview-label").textContent="پیش‌نمایش فقط‌خواندنی نسخهٔ "+fa.format(preview.revision);
 by("close-preview").hidden=!preview;by("close-preview").disabled=busy;
 list.disabled=busy||dirty;
 by("open-preview").disabled=busy||dirty||!list.value;
 const apply=by("apply-version"),action=publishButton();
 apply.hidden=!action;apply.disabled=busy||stale;
 if(action)apply.textContent=action==="publish"?"انتشار این نسخه":"بازگرداندن این نسخه";
}
function adoptSnapshot(data){
 if(!Number.isSafeInteger(data.latestRevision)||!Array.isArray(data.floors)||!data.floors.length||!Array.isArray(data.inventory)||!Array.isArray(data.placements))throw Error();
 const nextFloors=data.floors.map(f=>({...f,widthMm:f.widthMm??6400,heightMm:f.heightMm??4200}));
 const nextPlacements=data.placements.map(p=>{
  const seat=data.inventory.find(s=>s.seatId===p.seatId);
  if(!seat||!nextFloors.some(f=>f.floorId===p.floorId))throw Error();
  return {...seat,floorId:p.floorId,xMm:p.xMm??p.xmm,yMm:p.yMm??p.ymm,rotationDegrees:p.rotationDegrees};
 });
 const control=by("floor-choice"), active=control.value;
 control.replaceChildren(...nextFloors.map(f=>new Option(f.label,f.floorId)));
 if(nextFloors.some(f=>f.floorId===active))control.value=active;
 floors=nextFloors;inventory=data.inventory;allPlacements=nextPlacements;
 published=data.publishedRevision??null;history=data.history??[];
 revision=data.latestRevision;ready=true;dirty=false;stale=false;
 selectFloor(control.value);
}
async function previewVersion(){
 const target=Number(by("history-choice").value);
 if(busy||dirty||!history.some(x=>x.revision===target))return;
 busy=true;drag=null;rebuild();draftButtons();
 try{
  const res=await fetch(publicationUrl+"?revision="+target,{cache:"no-store",credentials:"same-origin",redirect:"error",headers:{Accept:"application/json"}});
  if(!res.ok)throw Error();
  const data=await res.json();
  if(data.viewingRevision!==target)throw Error();
  adoptSnapshot(data);preview={revision:target,expected:published};
  tell("پیش‌نمایش تغییر دیگری در چیدمان ایجاد نکرد.");
 }catch{tell("پیش‌نمایش نسخه در دسترس نیست. دوباره تلاش کنید.");}
 finally{busy=false;rebuild();draftButtons();}
}
async function applyPreview(){
 const action=publishButton(), current=preview;
 if(!current||!action||busy||stale)return;
 busy=true;draftButtons();
 let applied=false;
 try{
  const response=await fetch(publicationUrl,{method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",
   headers:{Accept:"application/json","Content-Type":"application/json"},
   body:JSON.stringify({action,targetRevision:current.revision,expectedPublishedRevision:current.expected})});
  if(response.status===409){stale=true;tell("نسخهٔ فعال تغییر کرده است. قبل از ادامه، پیش‌نمایش را دوباره باز کنید.");return;}
  if(!response.ok)throw Error();
  const body=await response.json();
  if(body.publishedRevision!==current.revision)throw Error();
  applied=true;stale=true;
 }catch{tell("تغییر چیدمان تأیید نشد. نسخهٔ فعال را بازخوانی کنید.");stale=true;}
 finally{busy=false;draftButtons();}
 if(applied)await loadDraft("چیدمان فعال به نسخهٔ "+fa.format(current.revision)+" تغییر کرد. رزروهای موجود دست‌نخورده‌اند.");
}
function draftButtons(){
 by("save-draft").disabled=!editable()||!dirty||stale;
 by("reload-draft").disabled=busy;
 by("floor-choice").disabled=!ready||busy;
 historyButtons();
}
function changed(){if(connected){dirty=true;draftButtons();}}
function selectFloor(id){
 floor=floors.find(f=>f.floorId===id);
 placements=allPlacements.filter(p=>p.floorId===id);
 selected=null;zoom=1;drag=null;rebuild();
}
async function loadDraft(successText){
 if(busy||dirty&&!window.confirm("ویرایش‌های ذخیره‌نشده کنار گذاشته شوند؟"))return;
 busy=true;draftButtons();
 try{
  const res=await fetch(draftUrl,{cache:"no-store",credentials:"same-origin",redirect:"error",headers:{Accept:"application/json"}});
  if(!res.ok)throw Error();
  const data=await res.json();
  adoptSnapshot(data);preview=null;
  tell(typeof successText==="string"?successText:"پلان بارگذاری شد. ذخیره، پلان فعال را عوض نمی‌کند.");
 }catch{tell("پلان بارگذاری نشد. دسترسی را بررسی کنید و دوباره تلاش کنید.");}
 finally{busy=false;rebuild();draftButtons();}
}
async function saveDraft(){
 if(!editable()||!dirty||stale)return;
 busy=true;drag=null;rebuild();draftButtons();
 try{
  const request={expectedLatestRevision:revision,floors:floors.map(({floorId,widthMm,heightMm})=>({floorId,widthMm,heightMm})),placements:allPlacements.map(({floorId,seatId,xMm,yMm,rotationDegrees})=>({floorId,seatId,xMm,yMm,rotationDegrees}))};
  const res=await fetch(draftUrl,{method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",headers:{Accept:"application/json","Content-Type":"application/json"},body:JSON.stringify(request)});
  if(res.status===409){stale=true;tell("نسخهٔ جدیدتری ثبت شده است. پیش از ذخیره، پلان را بازخوانی کنید.");return;}
  if(res.status===400||res.status===422){tell("پلان پذیرفته نشد. جای میزها و ابعاد را بررسی کنید.");return;}
  if(!res.ok)throw Error();
  const result=await res.json();
  if(!Number.isSafeInteger(result.revision)||result.revision!==revision+1)throw Error();
  revision=result.revision;dirty=false;
  tell("پیش‌نویس ذخیره شد؛ پلان فعال تغییری نکرد.");
 }catch{tell("ذخیره تأیید نشد. تلاش دوباره یا بازخوانی پلان را انتخاب کنید.");}
 finally{busy=false;rebuild();draftButtons();}
}
const selectedTable=()=>placements.find(p=>p.seatId===selected);
const tell=text=>{by("status").textContent=text;};
function svg(name,attrs={}){
 const el=document.createElementNS("http://www.w3.org/2000/svg",name);
 Object.entries(attrs).forEach(([key,val])=>el.setAttribute(key,val));return el;
}
function draw(){
 layer.replaceChildren();
 for(const p of placements) {
   const shape=svg("g",{"data-table":p.seatId,"class":p.seatId===selected?"selected":""});
   const poly=svg("polygon",{points:tableOutline(p).map(pt=>pt.join(",")).join(" ")});
   const text=svg("text",{x:p.xMm,y:p.yMm,"text-anchor":"middle","dominant-baseline":"middle"});
   text.textContent=p.label;
   shape.append(poly,text);layer.append(shape);
 }
 for(const rect of map.querySelectorAll("rect.floor,rect.grid")){
  rect.setAttribute("width",floor.widthMm);rect.setAttribute("height",floor.heightMm);
 }
 const w=floor.widthMm/zoom,h=floor.heightMm/zoom;
 map.setAttribute("viewBox",[(floor.widthMm-w)/2,(floor.heightMm-h)/2,w,h].join(" "));
 by("zoom-in").disabled=zoom>=1.6;by("zoom-out").disabled=zoom<=1;
}
function details(){
 for(const button of by("seat-list").querySelectorAll("button"))
   button.setAttribute("aria-pressed",String(button.dataset.seat===selected));
 const p=selectedTable();
 by("position").disabled=!p||!editable();
 by("seat-details").textContent=p?`${p.label} · ${fa.format(p.capacity)} نفر · گردش ${fa.format(p.rotationDegrees)} درجه`:"";
 draw();
}
function choose(id){
 if(!placements.some(p=>p.seatId===id))return;
 selected=id;details();tell(selectedTable().label+" انتخاب شد.");
}
function rebuild(){
 const pending=select.value;
 by("seat-list").replaceChildren();
 for(const p of placements){
  const li=document.createElement("li"), button=document.createElement("button");
  button.type="button";button.dataset.seat=p.seatId;
  button.textContent=p.label;button.addEventListener("click",()=>choose(p.seatId));li.append(button);by("seat-list").append(li);
 }
 select.replaceChildren();
 for(const r of inventory.filter(r=>!(connected?allPlacements:placements).some(p=>r.seatId===p.seatId))){
   const opt=document.createElement("option");opt.value=r.seatId;opt.textContent=r.label;select.append(opt);
 }
 if([...select.options].some(o=>o.value===pending))select.value=pending;
 select.disabled=!editable()||!select.options.length;by("add").disabled=select.disabled;details();
}
function update(fields,announce=true){
 const p=selectedTable();if(!p||!editable())return false;
 const next={...p,...fields};
 const err=validateFloor(floor,placements.map(q=>q===p?next:q))[0];
 if(err){
   if(announce)tell(err.reason==="overlap"?"میزها با هم برخورد دارند.":"میز باید داخل محدودهٔ سالن بماند.");
   return false;
 }
 Object.assign(p,fields);changed();details();
 if(announce)tell("جای "+p.label+" به‌روز شد.");
 return true;
}
by("add-form").addEventListener("submit",e=>{
 e.preventDefault();if(!editable())return;
 const seat=inventory.find(p=>p.seatId===select.value);if(!seat)return;
 const stepX=Math.max(400,Math.ceil(floor.widthMm/24)),stepY=Math.max(400,Math.ceil(floor.heightMm/24));
 for(let y=800;y<=floor.heightMm-800;y+=stepY)for(let x=800;x<=floor.widthMm-800;x+=stepX){
  const p={...seat,xMm:x,yMm:y,rotationDegrees:0};
  if(validateFloor(floor,[...placements,p]).length)continue;
  if(connected){p.floorId=floor.floorId;allPlacements.push(p);} placements.push(p);changed();selected=p.seatId;rebuild();
  by("seat-list").querySelector('[aria-pressed="true"]').focus();tell(p.label+" به پلان اضافه شد.");return;
 }
 tell("برای این میز در سالن جای کافی نیست.");
});
by("remove").addEventListener("click",()=>{
 if(!editable())return; const i=placements.findIndex(p=>p.seatId===selected);if(i<0)return;
 const [p]=placements.splice(i,1);if(connected)allPlacements=allPlacements.filter(q=>q!==p);changed();selected=null;rebuild();select.focus();
 tell(p.label+" از پلان برداشته شد.");
});
by("rotate").addEventListener("click",()=>{
 const p=selectedTable();if(p)update({rotationDegrees:(p.rotationDegrees+15)%360});
});
for(const button of by("position").querySelectorAll("[data-shift]"))
 button.addEventListener("click",()=>{
  const p=selectedTable();if(!p)return;
  const [dx,dy]=button.dataset.shift.split(",").map(Number);
  update({xMm:p.xMm+dx*200,yMm:p.yMm+dy*200});
 });
const setZoom=n=>{zoom=Math.min(1.6,Math.max(1,Math.round(n*10)/10));draw();tell("اندازهٔ پلان: "+fa.format(100*zoom)+" درصد.");};
by("zoom-in").addEventListener("click",()=>setZoom(zoom+.2));
by("zoom-out").addEventListener("click",()=>setZoom(zoom-.2));
by("zoom-reset").addEventListener("click",()=>setZoom(1));
function point(ev){
 const transform=map.getScreenCTM();
 if(!transform)return null;
 return new DOMPoint(ev.clientX,ev.clientY).matrixTransform(transform.inverse());
}
map.addEventListener("pointerdown",e=>{
 const shape=e.target.closest("[data-table]");
 if(!editable()||!shape || !e.isPrimary || (e.pointerType==="mouse"&&e.button!==0))return;
 const q=point(e);if(!q)return;
 // The SVG host stays in the document even when its shapes are redrawn.
 map.setPointerCapture(e.pointerId);choose(shape.dataset.table);
 const p=selectedTable();drag={id:e.pointerId,dx:q.x-p.xMm,dy:q.y-p.yMm,blocked:false,moved:false};
});
map.addEventListener("pointermove",e=>{
 if(!drag||drag.id!==e.pointerId)return;
 const q=point(e);if(!q)return;
 drag.moved=true;
 drag.blocked=!update({xMm:Math.round((q.x-drag.dx)/50)*50,yMm:Math.round((q.y-drag.dy)/50)*50},false);
});
function end(e){
 if(!drag||drag.id!==e.pointerId)return;
 if(drag.moved)tell(drag.blocked?"این جایگاه قابل استفاده نیست؛ آخرین جای معتبر حفظ شد.":"جای میز به‌روز شد.");
 drag=null;
}
for(const type of ["pointerup","pointercancel","lostpointercapture"])map.addEventListener(type,end);
rebuild();

if(connected){
 placements=[];inventory=[];rebuild();
 by("draft-actions").hidden=false;
 by("notice").textContent="ذخیره فقط پیش‌نویس را تغییر می‌دهد؛ چیدمان فعال برای مشتریان دست‌نخورده می‌ماند.";
 by("floor-choice").addEventListener("change",e=>selectFloor(e.target.value));
 by("save-draft").addEventListener("click",saveDraft);
 by("reload-draft").addEventListener("click",loadDraft);
 by("open-preview").addEventListener("click",previewVersion);
 by("close-preview").addEventListener("click",loadDraft);
 by("apply-version").addEventListener("click",()=>{
  const action=publishButton();if(!action||busy||stale)return;
  by("publication-question").textContent=(action==="publish"?"این پیش‌نویس را منتشر می‌کنید؟ ":"به این نسخه برمی‌گردید؟ ")+"چیدمان قابل مشاهده برای مشتری تغییر می‌کند، نه رزروهای ثبت‌شده.";
  const dialog=by("publication-dialog");dialog.returnValue="cancel";dialog.showModal();
 });
 by("publication-dialog").addEventListener("close",e=>{if(e.target.returnValue==="apply")void applyPreview();});
 window.addEventListener("beforeunload",e=>{if(dirty){e.preventDefault();e.returnValue="";}});
 void loadDraft();
}