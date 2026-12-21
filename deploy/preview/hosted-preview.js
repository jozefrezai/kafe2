"use strict";
(() => {
  const b=id=>document.getElementById(id), fa=new Intl.NumberFormat("fa-IR"), cash=n=>fa.format(n)+" تومان";
  const places=[
    {id:"a", name:"کافه موج (نمونه)", area:"بافت قدیم بوشهر · نشان نمایشی", kind:"cafe", icon:"☕", discount:15, point:[50.8364,28.9709], menu:[["اسپرسو",80000],["صبحانهٔ ایرانی",185000],["کیک شکلاتی",100000]], times:[["۱۶:۰۰",2],["۱۷:۳۰",4],["۱۹:۰۰",4]]},
    {id:"b", name:"کافه ماهور (نمونه)", area:"مرکز بوشهر · نشان نمایشی", kind:"cafe", icon:"☕", discount:20, point:[50.8391,28.9665], menu:[["لاته",110000],["ساندویچ پنیر",140000],["کیک هویج",95000]], times:[["۱۰:۰۰",2],["۱۶:۰۰",4],["۱۸:۰۰",4]]},
    {id:"c", name:"رستوران خورشید (نمونه)", area:"ساحل بوشهر · نشان نمایشی", kind:"restaurant", icon:"🍴", discount:12, point:[50.8414,28.9618], menu:[["خوراک ماهی",310000],["قلیه‌ماهی",295000],["سالاد شیرازی",65000]], times:[["۱۲:۳۰",4],["۱۴:۰۰",2],["۲۰:۰۰",4]]}
  ];
  let kind="all", venue=null, item=0, slot=-1, signed=false, records=[], map=null, pins=[];
  const loc=[50.8372,28.971], normalized=s=>s.toLocaleLowerCase("fa").replace(/ي/g,"ی").replace(/ك/g,"ک").replace(/\u200c/g," ").replace(/\s+/g," ").trim();
  const key="kafe2-public-preview-1";
  try{
    const x=JSON.parse(sessionStorage.getItem(key)||"null");
    signed=x?.signed===true;
    if(Array.isArray(x?.records))records=x.records.slice(0,30).filter(r=>r && places.some(p=>p.id===r.place)&&Number.isInteger(r.amount)&&r.amount>=0&&r.amount<=1e7&&typeof r.code==="string"&&/^D-\d{4}$/.test(r.code)&&typeof r.time==="string"&&r.time.length<=12&&typeof r.item==="string"&&r.item.length<=50&&Number.isInteger(r.party)&&r.party>=1&&r.party<=4);
  }catch{}
  const saved=()=>{try{sessionStorage.setItem(key,JSON.stringify({signed,records}));}catch{}};
  const text=(tag,value,cls)=>{const a=document.createElement(tag);a.textContent=value;if(cls)a.className=cls;return a;};
  const btn=(title,fn,cls)=>{const e=text("button",title,cls);e.type="button";e.addEventListener("click",fn);return e;};
  const cost=()=>venue?Math.round(venue.menu[item][1]*Number(b("party").value)*(100-venue.discount)/100):0;
  function account(){
    b("signin").textContent=signed?"خروج از حساب نمونه":"ورود به حساب نمونه";
    b("account-status").textContent=signed?"وارد حساب نمایشی این تب شدی.":"شماره یا رمز لازم نیست.";
  }
  b("signin").onclick=()=>{signed=!signed;saved();account();orders();if (venue) b("result-status").textContent=signed?"حساب نمونه فعال شد. انتخابت حفظ شده.":"";};
  function showOrders(open){b("orders").hidden=!open;b("orders-toggle").setAttribute("aria-expanded",String(open));if(open){orders();b("orders").scrollIntoView({block:"nearest"});}}
  b("orders-toggle").onclick=()=>showOrders(b("orders").hidden);b("orders-close").onclick=()=>showOrders(false);
  function orders(){
    const list=b("orders-list");list.replaceChildren();
    b("wallet").textContent=signed?"کیف پول نمایشی: "+cash(records.filter(r=>r.cancelled).reduce((a,r)=>a+Math.floor(r.amount/2),0)):"برای دیدن تاریخچه، وارد حساب نمونه شو.";
    if(!signed)return;
    if(!records.length)list.append(text("li","هنوز رزرو ثبت نشده."));
    for(const r of records){
      const p=places.find(x=>x.id===r.place), node=text("li",""), copy=text("span",p.name+" · "+r.time+" · "+fa.format(r.party)+" نفر · "+r.code+" · "+(r.cancelled?"لغوشده":"ثبت در پیش‌نمایش"));
      node.append(copy);
      if(!r.cancelled)node.append(btn("لغو",()=>{r.cancelled=true;saved();orders();if(venue)details(false);}));
      list.append(node);
    }
  }
  const inView=()=>{const q=normalized(b("query").value);const all=places.filter(p=>(kind==="all"||p.kind===kind)&&normalized(p.name+" "+p.area).includes(q));const sort=b("sort").value;
    return all.sort((a,c)=>sort==="name"?a.name.localeCompare(c.name,"fa"):sort==="center"?
      Math.hypot((a.point[0]-loc[0])*.875,a.point[1]-loc[1])-Math.hypot((c.point[0]-loc[0])*.875,c.point[1]-loc[1]):c.discount-a.discount);};
  function markers(list){
    pins.forEach(m=>m.remove());pins=[];const s=b("schematic-pins");s.replaceChildren();
    for(const p of list){const name=p.icon+" "+fa.format(p.discount)+"٪";
      const stub=btn(name,()=>open(p),"schematic-pin pin-"+p.id+" "+p.kind);stub.setAttribute("aria-label",p.name);s.append(stub);
      if(map){const e=btn(name,()=>open(p),"map-pin "+p.kind);e.setAttribute("aria-label",p.name);pins.push(new maplibregl.Marker({element:e}).setLngLat(p.point).addTo(map));}
    }
  }
  function showList(){
    const list=inView(), ul=b("results");ul.replaceChildren();
    b("search-status").textContent=list.length?fa.format(list.length)+" مکان نمونه":"مکانی با این جست‌وجو پیدا نشد.";
    for(const p of list){
      const li=text("li",""), action=btn("",()=>open(p)), copy=text("span",p.name);copy.append(text("small",p.area));
      action.append(text("span",p.icon,"symbol"),copy,text("span",fa.format(p.discount)+"٪ تخفیف","chip-label"));li.append(action);ul.append(li);
    }
    if(venue&&!list.includes(venue)){venue=null;b("details").hidden=true;}
    markers(list);
  }
  function open(p){
    venue=p;item=0;slot=-1;b("details").hidden=false;b("result-status").textContent="";details(true);
  }
  const available=(time,capacity)=>capacity>=Number(b("party").value)&&!records.some(r=>r.place===venue.id&&r.time===time&&!r.cancelled);
  function details(focus){
    if(!venue)return;
    b("venue-name").textContent=venue.name;b("venue-address").textContent=venue.area;
    const menu=b("menu");menu.replaceChildren();
    venue.menu.forEach(([name,price],i)=>{const li=text("li","");const choose=btn(name,()=>{item=i;details(false);});
      choose.setAttribute("aria-pressed",String(i===item));li.append(choose,text("span",cash(price)+" برای هر نفر"));menu.append(li);});
    const slots=b("slots");slots.replaceChildren();
    venue.times.forEach(([time,capacity],i)=>{const choose=btn(time,()=>{slot=i;details(false);});choose.disabled=!available(time,capacity);choose.setAttribute("aria-pressed",String(i===slot));slots.append(choose);});
    b("price").textContent="مبلغ نمونه پس از تخفیف: "+cash(cost());
    b("reserve").disabled=slot<0||!available(...venue.times[slot])||records.length>=30;
    b("maps-link").hidden=false;
    if(focus){b("venue-name").focus({preventScroll:true});b("details").scrollIntoView({block:"nearest"});}
  }
  b("party").onchange=()=>{slot=-1;b("result-status").textContent="";details(false);};
  b("details-close").onclick=()=>{venue=null;b("details").hidden=true;};
  b("maps-link").onclick=()=>{if(!venue)return;const u=new URL("https://www.google.com/maps/dir/");u.searchParams.set("api","1");u.searchParams.set("destination",venue.point[1]+","+venue.point[0]);window.open(u.href,"_blank","noopener,noreferrer");};
  b("reserve").onclick=()=>{
    if(!venue||slot<0||!available(...venue.times[slot])||records.length>=30)return;
    if(!signed){b("result-status").textContent="ابتدا وارد حساب نمونه شو؛ انتخابت حفظ می‌شود.";b("signin").focus();return;}
    const r={place:venue.id,item:venue.menu[item][0],party:Number(b("party").value),amount:cost(),time:venue.times[slot][0],code:"D-"+String(1001+records.length),cancelled:false};
    records.unshift(r);saved();slot=-1;details(false);orders();
    b("result-status").textContent="رزرو ثبت شد. کد "+r.code+"؛ هیچ پرداختی انجام نشد.";
  };
  document.querySelectorAll("[data-kind]").forEach(e=>e.onclick=()=>{kind=e.dataset.kind;document.querySelectorAll("[data-kind]").forEach(v=>v.setAttribute("aria-pressed",String(v===e)));showList();});
  b("query").oninput=showList;b("sort").onchange=showList;b("map-home").onclick=()=>{if(map)map.jumpTo({center:loc,zoom:14.5});};
  account();showList();
  try{
    if(!window.maplibregl)return;
    maplibregl.setWorkerUrl("/vendor/maplibre-5.24.0/maplibre-gl-csp-worker.js");
    // Map labels are rendered on canvas by the worker, not by the page's RTL styles.
    if (maplibregl.getRTLTextPluginStatus?.() === "unavailable") {
        void maplibregl.setRTLTextPlugin("/vendor/mapbox-rtl-0.2.3/mapbox-gl-rtl-text.min.js", true).catch(error=>console.warn("Map RTL text unavailable",error));
    }
    map=new maplibregl.Map({container:"map",center:loc,zoom:14.5,minZoom:11,maxZoom:18,style:"https://tiles.openfreemap.org/styles/liberty",dragRotate:false,renderWorldCopies:false,attributionControl:false});
    map.addControl(new maplibregl.NavigationControl({showCompass:false}),"bottom-right");
    map.addControl(new maplibregl.AttributionControl({compact:true,customAttribution:"OpenFreeMap · © OpenStreetMap"}),"bottom-left");
    map.once("idle",()=>{if(!map.isStyleLoaded()||!map.queryRenderedFeatures().length)return;b("fallback").hidden=true;b("map-mode").textContent="نقشهٔ تعاملی";markers(inView());});
  }catch{}
})();
