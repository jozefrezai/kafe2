
"use strict";
(()=>{
    const $=id=>document.getElementById(id);
    const dialog=$("branch-location-dialog"), form=$("branch-register"), trigger=$("branch-location-open");
    if(!dialog||!form||!trigger)return;
    const host=$("branch-location-map"),feedback=$("branch-location-feedback"), centerBtn=$("branch-location-center"),
        apply=$("branch-location-apply"), lat=$("branch-lat"),lon=$("branch-lon"),saved=$("branch-location-saved");
    const home=[50.8372,28.9710];
    const valid=(x,y)=>Number.isFinite(x)&&Number.isFinite(y)&&Math.abs(x)<=180&&Math.abs(y)<=90;
    const read=()=>lat.value!==""&&lon.value!==""&&valid(Number(lon.value),Number(lat.value))?[Number(lon.value),Number(lat.value)]:null;
    const caption=p=>"عرض "+p[1].toFixed(6)+"، طول "+p[0].toFixed(6);
    let point,map,marker,localMarker,request=0,timer,ready=false;
    function fieldsChanged(){
        const p=read();
        saved.textContent=p?caption(p):"هنوز موقعیتی انتخاب نشده";
        saved.dir=p?"auto":"rtl";
        if(p)for(const field of [lat,lon])field.removeAttribute("aria-invalid");
    }
    function pick(lng,latitude){
        if(!valid(lng,latitude))return;
        point=[lng,latitude];
        feedback.textContent=caption(point);
        apply.disabled=false;
        if(map){
            marker??=new window.maplibregl.Marker({color:"#0b57d0"});
            marker.setLngLat(point).addTo(map);
        }
        localMarker?.(point);
    }
    function clean(){
        ready=false;
        clearTimeout(timer);
        marker?.remove();marker=null;
        if(map){map.remove();map=null;}
        localMarker=null;
        host.replaceChildren();
        $("branch-location-crosshair").hidden=false;
        centerBtn.disabled=true;
    }
    async function offline(ticket){
        clean();
        $("branch-location-crosshair").hidden=true;
        feedback.textContent="نقشهٔ آنلاین در دسترس نیست؛ از نقشهٔ محلی بوشهر استفاده کنید.";
        const ns="http://www.w3.org/2000/svg";
        const el=(name,data)=>{const a=document.createElementNS(ns,name);for(const [k,v] of Object.entries(data))a.setAttribute(k,v);return a;};
        try{
            const r=await fetch("/maps/bushehr-streets.json",{cache:"force-cache"});
            if(!r.ok)throw Error();
            const d=await r.json();
            if(ticket!==request||!dialog.open)return;
            const xmin=50.800,xmax=50.898,ymin=28.877,ymax=29.011;
            const width=540,height=640,px=(x,y)=>[(x-xmin)/(xmax-xmin)*width,(ymax-y)/(ymax-ymin)*height];
            const svg=el("svg",{viewBox:"0 0 "+width+" "+height,class:"branch-location-fallback",tabindex:0,role:"group","aria-label":"نقشه محلی بوشهر؛ با لمس یا کلید جهت‌دار نقطه را انتخاب کنید"});
            svg.append(el("rect",{width,height,fill:"#dae9f4"}));
            for(const type of ["minor","major"]){
                const path=d[type].map(line=>line.map((id,i)=>{const [y,x]=d.nodes[id];return (i?"L":"M")+px(x/1e6,y/1e6).map(n=>n.toFixed(2)).join(" ");}).join(" ")).join(" ");
                svg.append(el("path",{d:path,class:type}));
            }
            const name=el("text",{x:20,y:32});name.textContent="بوشهر · © OpenStreetMap";svg.append(name);
            const dot=el("circle",{r:7,class:"picked",visibility:"hidden"});svg.append(dot);
            localMarker=p=>{
                const [x,y]=px(...p);
                dot.setAttribute("visibility", x>=0&&x<=width&&y>=0&&y<=height?"visible":"hidden");
                dot.setAttribute("cx",x);dot.setAttribute("cy",y);
            };
            svg.addEventListener("click",ev=>{
                const screen=svg.getScreenCTM();if(!screen)return;
                const p=new DOMPoint(ev.clientX,ev.clientY).matrixTransform(screen.inverse());
                if(p.x<0||p.y<0||p.x>width||p.y>height)return;
                pick(xmin+p.x/width*(xmax-xmin),ymax-p.y/height*(ymax-ymin));
            });
            svg.addEventListener("keydown",ev=>{
                const delta={ArrowUp:[0,.0001],ArrowDown:[0,-.0001],ArrowLeft:[-.0001,0],ArrowRight:[.0001,0]}[ev.key];
                if(!delta)return;
                ev.preventDefault();
                const p=point||home, x=p[0]+delta[0], y=p[1]+delta[1];
                if(x<xmin||x>xmax||y<ymin||y>ymax)return;
                pick(x,y);
            });
            host.append(svg);
            if(point)localMarker(point);
        }catch{
            if(ticket!==request||!dialog.open)return;
            feedback.textContent="نقشه بارگیری نشد. انصراف را بزنید و ورود دستی مختصات را باز کنید.";
        }
    }
    trigger.addEventListener("click",()=>{
        if(dialog.open)return;
        point=read();
        const ticket=++request;
        apply.disabled=!point;
        feedback.textContent=point?caption(point):"در حال بارگیری نقشهٔ بوشهر…";
        dialog.showModal();
        try{
            const lib=window.maplibregl;
            if(!lib)throw Error();
            lib.setWorkerUrl("/vendor/maplibre-5.24.0/maplibre-gl-csp-worker.js");
            map=new lib.Map({container:host,center:point||home,zoom:15.5,minZoom:3,maxZoom:19,renderWorldCopies:false,
                dragRotate:false,pitchWithRotate:false,style:"https://tiles.openfreemap.org/styles/liberty"});
            map.addControl(new lib.NavigationControl({showCompass:false}),"top-right");
            map.touchZoomRotate?.disableRotation();
            timer=setTimeout(()=>{if(ticket===request&&dialog.open)void offline(ticket);},9000);
            map.on("load",()=>{
                if(ticket!==request||!dialog.open||!map)return;
                clearTimeout(timer);map.resize();ready=true;centerBtn.disabled=false;
                if(point)pick(...point);else feedback.textContent="نقطهٔ ورودی کافه را روی نقشه انتخاب کنید.";
            });
            map.on("click",e=>pick(e.lngLat.lng,e.lngLat.lat));
            map.on("dragend",()=>{const p=ready&&map?.getCenter();if(p)pick(p.lng,p.lat);});
        }catch{void offline(ticket);}
    });
    centerBtn.addEventListener("click",()=>{const p=map?.getCenter();if(p)pick(p.lng,p.lat);});
    apply.addEventListener("click",()=>{
        if(!point)return;
        lon.value=point[0].toFixed(6);
        lat.value=point[1].toFixed(6);
        fieldsChanged();dialog.close("confirmed");
    });
    $("branch-location-cancel").addEventListener("click",()=>dialog.close());
    dialog.addEventListener("close",()=>{++request;clean();if(trigger.offsetWidth)trigger.focus();});
    form.addEventListener("submit",e=>{
        if(read())return;
        e.preventDefault();e.stopImmediatePropagation();
        trigger.click();
        feedback.textContent="برای ثبت شعبه ابتدا موقعیت کافه را انتخاب کنید.";
    },true);
    form.addEventListener("reset",()=>setTimeout(fieldsChanged,0));
    [lat,lon].forEach(field=>field.addEventListener("input",fieldsChanged));
    fieldsChanged();
})();
