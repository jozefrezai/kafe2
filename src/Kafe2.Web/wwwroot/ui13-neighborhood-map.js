"use strict";
(() => {
    const bounds = Object.freeze({ west:50.800, east:50.898, south:28.877, north:29.011 });
    const center = Object.freeze([50.8372, 28.9710]);
    const width=540, height=640, ns="http://www.w3.org/2000/svg";
    function el(name, attributes) {
        const node=document.createElementNS(ns,name);
        for(const [key,value] of Object.entries(attributes))node.setAttribute(key,String(value));
        return node;
    }
    function project([lon,lat]) {
        return [(lon-bounds.west)/(bounds.east-bounds.west)*width,
            (bounds.north-lat)/(bounds.north-bounds.south)*height];
    }
    function valid(data){
        const nodes=data?.nodes;
        if(data?.version!==1||!Array.isArray(nodes)||nodes.length<2||nodes.length>50000)return false;
        if(!nodes.every(p=>Array.isArray(p)&&p.length===2&&p.every(Number.isSafeInteger)&&
            p[0]/1e6>=bounds.south&&p[0]/1e6<=bounds.north&&
            p[1]/1e6>=bounds.west&&p[1]/1e6<=bounds.east))return false;
        let refs=0;
        return [data.minor,data.major].every(lines=>Array.isArray(lines)&&lines.length>0&&
            lines.every(line=>{
                if(!Array.isArray(line)||line.length<2||(refs+=line.length)>100000||
                    !line.every(i=>Number.isSafeInteger(i)&&i>=0&&i<nodes.length))return false;
                const [y,x]=nodes[line[0]];
                return line.some(i=>nodes[i][0]!==y||nodes[i][1]!==x);
            }));
    }
    function manual(host,signal,onPick){
        const note=document.createElement("p"), use=document.createElement("button");
        note.setAttribute("role","status");
        note.textContent="نقشه در دسترس نیست. مختصات را به درجه وارد کنید و سپس نقطه را تأیید کنید.";
        const field=title=>{
            const label=document.createElement("label"), input=document.createElement("input");
            input.dir="ltr";input.inputMode="decimal";input.maxLength=14;
            label.append(title,input);
            return {label,input};
        };
        const lat=field("عرض جغرافیایی"),lon=field("طول جغرافیایی");
        use.type="button";use.textContent="انتخاب مختصات دستی";
        function read(input,max){
            const s=input.value.trim().replace(/[۰-۹٠-٩]/g,d=>String(d.charCodeAt(0)&15))
                .replace(/٫/g,".").replace(/−/g,"-");
            return /^-?\d{1,3}(?:\.\d{1,6})?$/.test(s)&&Math.abs(Number(s))<=max?Number(s):null;
        }
        use.addEventListener("click",()=>{
            if(signal.aborted||!host.contains(use))return;
            const latitude=read(lat.input,90),longitude=read(lon.input,180);
            if(latitude===null||longitude===null){
                note.textContent="عرض از منفی ۹۰ تا ۹۰ و طول از منفی ۱۸۰ تا ۱۸۰، حداکثر شش رقم اعشار.";
                (latitude===null?lat:lon).input.focus();
                return;
            }
            lat.input.readOnly=lon.input.readOnly=true;
            use.disabled=true;
            note.textContent="مختصات انتخاب شد. نقطه را تأیید کنید یا انصراف دهید.";
            onPick({longitude,latitude});
        },{signal});
        host.replaceChildren(note,lat.label,lon.label,use);
        lat.input.focus();
    }
    async function render(host, signal, onPick) {
        if(signal.aborted)return;
        let data;
        try{
            const response=await fetch("/maps/bushehr-streets.json",{
                signal:AbortSignal.any([signal,AbortSignal.timeout(10000)]),
                cache:"force-cache",credentials:"same-origin",redirect:"error"});
            if(!response.ok)throw Error("Map unavailable");
            data=await response.json();
            if(!valid(data))throw Error("Invalid streets");
        }catch{
            if(!signal.aborted)manual(host,signal,onPick);
            return;
        }
        if(signal.aborted)return;
        const svg=el("svg",{viewBox:"0 0 "+width+" "+height,tabindex:0,role:"group",
            "aria-label":"نقشهٔ خیابان‌های بوشهر، برای انتخاب نقطه از کلیدهای جهت‌دار استفاده کنید"});
        svg.append(el("rect",{width,height,class:"neighborhood-map-background"}));
        for(const layer of ["minor","major"]){
            const d=data[layer].map(line=>line.map((id,i)=>{
                const [y,x]=data.nodes[id];
                return (i?"L":"M")+project([x/1e6,y/1e6]).map(n=>n.toFixed(2)).join(" ");
            }).join(" ")).join(" ");
            svg.append(el("path",{d,class:"neighborhood-map-"+layer}));
        }



        const marker=el("circle",{r:7,visibility:"hidden",class:"neighborhood-map-marker"});
        svg.append(marker);
        let point;
        const limit=(v,min,max)=>Math.max(min,Math.min(max,v));
        function pick(lon,lat){
            if(signal.aborted)return;
            point=[Number(limit(lon,bounds.west,bounds.east).toFixed(6)),
                Number(limit(lat,bounds.south,bounds.north).toFixed(6))];
            const [x,y]=project(point);
            marker.setAttribute("cx",x);marker.setAttribute("cy",y);marker.setAttribute("visibility","visible");
            onPick({longitude:point[0],latitude:point[1]});
        }
        svg.addEventListener("click",event=>{
            const matrix=svg.getScreenCTM();if(!matrix)return;
            const p=new DOMPoint(event.clientX,event.clientY).matrixTransform(matrix.inverse());
            if(p.x<0||p.y<0||p.x>width||p.y>height)return;
            pick(bounds.west+p.x/width*(bounds.east-bounds.west),bounds.north-p.y/height*(bounds.north-bounds.south));
        });
        svg.addEventListener("keydown",event=>{
            const step={ArrowUp:[0,.0001],ArrowDown:[0,-.0001],ArrowLeft:[-.0001,0],ArrowRight:[.0001,0]}[event.key];
            if(!step)return;
            event.preventDefault();
            const p=point||center;pick(p[0]+step[0],p[1]+step[1]);
        });
        host.replaceChildren(svg);
        svg.focus();
    }
    window.KafeNeighborhoodMap=Object.freeze({render});
})();
