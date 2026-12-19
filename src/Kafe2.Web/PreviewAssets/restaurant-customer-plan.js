import {tableOutline} from "/restaurant-plan-geometry.js";
const q=id=>document.getElementById("cp-"+id);
const number=new Intl.NumberFormat("fa-IR");
const map=q("svg"), layer=q("tables"), select=q("floor");
let floors=[], active=0, selected=-1, zoom=1, loading=false;
const tell=message=>{q("status").textContent=message;};
const svg=(kind,attrs)=>{
 const el=document.createElementNS("http://www.w3.org/2000/svg",kind);
 for(const [key,val] of Object.entries(attrs))el.setAttribute(key,val);
 return el;
};
const between=(n,lo,hi)=>Number.isInteger(n)&&n>=lo&&n<=hi;
const text=(s)=>typeof s==="string"&&s.length>0&&s.length<=120;
function validate(input){
 if(!text(input?.hallLabel)||!Array.isArray(input.floors)||input.floors.length<1||input.floors.length>12)throw Error();
 let total=0;
 const view=input.floors.map(f=>{
  if(!text(f?.label)||!between(f.level,-32768,32767)||!between(f.widthMm,500,1000000)||
    !between(f.heightMm,500,1000000)||!Array.isArray(f.tables)||f.tables.length>200)throw Error();
  total+=f.tables.length;
  const tables=f.tables.map(t=>{
   const coords={...t,xMm:t.xMm??t.xmm,yMm:t.yMm??t.ymm};
   const outline=tableOutline(coords);
   if(!text(t.label)||!between(t.capacity,1,32767)||!outline||
    outline.some(([x,y])=>x<-.001||y<-.001||x>f.widthMm+.001||y>f.heightMm+.001))throw Error();
   return {...coords,outline};
  });
  return {label:f.label,widthMm:f.widthMm,heightMm:f.heightMm,tables};
 });
 if(total<1||total>200)throw Error();
 return view;
}
function draw(){
 const floor=floors[active], chosen=floor.tables[selected];
 const w=floor.widthMm/zoom,h=floor.heightMm/zoom;
 const clamp=(n,max)=>Math.max(0,Math.min(max,n));
 map.setAttribute("viewBox",[clamp((chosen?.xMm??floor.widthMm/2)-w/2,floor.widthMm-w),
  clamp((chosen?.yMm??floor.heightMm/2)-h/2,floor.heightMm-h),w,h].join(" "));
 q("background").setAttribute("width",floor.widthMm);q("background").setAttribute("height",floor.heightMm);
 q("scale").value=number.format(zoom*100)+"٪";
 q("plus").disabled=zoom>=2.5;q("minus").disabled=zoom<=1;
 for(const [i,el] of [...layer.children].entries())el.classList.toggle("current",i===selected);
 for(const [i,b] of [...q("list").querySelectorAll("button")].entries())b.setAttribute("aria-pressed",String(i===selected));
}
function choose(i){
 selected=i;
 const t=floors[active].tables[i];
 draw();tell(t.label+"، ظرفیت نمایش‌داده‌شده "+number.format(t.capacity)+" نفر.");
}
function setFloor(i){
 active=i;selected=-1;zoom=1;
 const f=floors[i];layer.replaceChildren();q("list").replaceChildren();
 q("caption").textContent="نقشهٔ "+f.label;
 q("svg-title").textContent="چیدمان "+f.label;
 f.tables.forEach((t,index)=>{
  const g=svg("g",{"data-table":index});
  const polygon=svg("polygon",{points:t.outline.map(p=>p.join(",")).join(" ")});
  const label=svg("text",{x:t.xMm,y:t.yMm,"font-size":Math.min(188,Math.max(96,f.widthMm/47))});label.textContent=number.format(index+1);
  polygon.addEventListener("click",()=>choose(index));g.append(polygon,label);layer.append(g);
  const li=document.createElement("li"),button=document.createElement("button");
  button.type="button";button.textContent=number.format(index+1)+". "+t.label+" · "+number.format(t.capacity)+" نفر";
  button.addEventListener("click",()=>choose(index));li.append(button);q("list").append(li);
 });
 if(!f.tables.length){
  const li=document.createElement("li");li.textContent="میزی برای نمایش در این طبقه نیست.";q("list").append(li);
 }
 draw();tell(f.label+" · "+number.format(f.tables.length)+" میز قابل نمایش");
}
async function load(){
 if(loading)return;
 loading=true;
 q("plan").hidden=true;q("retry").hidden=true;
 tell("در حال دریافت چیدمان…");
 try{
  const res=await fetch("/customer-plan/layout",{cache:"no-store",credentials:"omit",redirect:"error",headers:{Accept:"application/json"}});
  if(res.status===404){tell("چیدمانی برای نمایش در دسترس نیست.");return;}
  if(!res.ok)throw Error();
  const data=await res.json();
  floors=validate(data);q("title").textContent="چیدمان "+data.hallLabel;
  select.replaceChildren(...floors.map((f,i)=>new Option(f.label,i)));
  q("plan").hidden=false;setFloor(0);
 }catch{q("retry").hidden=false;tell("چیدمان دریافت نشد. دوباره تلاش کنید.");}
 finally{loading=false;}
}
select.addEventListener("change",()=>setFloor(Number(select.value)));
q("plus").addEventListener("click",()=>{zoom=Math.min(2.5,zoom+.25);draw();});
q("minus").addEventListener("click",()=>{zoom=Math.max(1,zoom-.25);draw();});
q("reset").addEventListener("click",()=>{zoom=1;draw();});
q("retry").addEventListener("click",load);
window.addEventListener("pageshow",e=>{if(e.persisted)void load();});
void load();
