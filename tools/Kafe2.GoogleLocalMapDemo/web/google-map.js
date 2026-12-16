"use strict";
(() => {
    const center={lat:28.9234,lng:50.8357};
    const container=document.getElementById("google-map"), caption=document.getElementById("map-mode");
    if(!container||!caption)return;
    let markers=[], latest=[], selected=null, selectOffer=null, promise, map, AdvancedMarkerElement;
    let active=false, stopped=false, drawn=[], routeVersion=0, loader=null;
    const signal=()=>window.dispatchEvent(new Event("kafemap-change"));
    const local=document.getElementById("map"), attribution=document.getElementById("map-attribution");
    let captionWatcher;
    function googleSurface(){
        if(!active)return;
        if(caption.textContent!=="گوگل‌مپ")caption.textContent="گوگل‌مپ";
        if(attribution && !attribution.hidden)attribution.hidden=true;
    }
    function showGoogle(){
        // Only the base layer swaps; existing controls, search and side sheet are above this layer.
        container.style.zIndex="1";
        if(local?.style)local.style.visibility="hidden";
        if(local?.setAttribute)local.setAttribute("aria-hidden","true");
        googleSurface();
        if(typeof MutationObserver!=="undefined"){
            captionWatcher=new MutationObserver(googleSurface);
            captionWatcher.observe(caption,{childList:true,characterData:true,subtree:true});
            if(attribution)captionWatcher.observe(attribution,{attributes:true,attributeFilter:["hidden"]});
        }
    }
    function showLocal(){
        captionWatcher?.disconnect();captionWatcher=null;
        if(local?.style)local.style.visibility="";
        if(local?.removeAttribute)local.removeAttribute("aria-hidden");
        if(attribution)attribution.hidden=!local?.classList?.contains("osm-ready");
    }

    function deadline(p, duration){
        let timer;
        return Promise.race([p,new Promise((_,reject)=>{
            timer=setTimeout(()=>reject(new Error("Map timed out")),duration);
        })]).finally(()=>clearTimeout(timer));
    }
    function clearRoute(){
        routeVersion++;
        for(const line of drawn){try{line.setMap(null);}catch{}}
        drawn=[];
    }
    function fallback(){
        if(stopped)return;
        stopped=true;active=false;clearRoute();
        for(const entry of markers){try{entry.marker.map=null;}catch{}}
        markers=[];map=null;
        if(loader?.isConnected)loader.remove();
        container.hidden=true;container.style.opacity="0";container.replaceChildren();
        showLocal();
        caption.textContent="نقشهٔ محلی بوشهر";
        signal();
    }
    function paint(){
        if(!active||!map)return;
        for(const entry of markers)entry.marker.map=null;
        markers=[];
        for(const item of latest){
            if(!Number.isFinite(item.latitude)||!Number.isFinite(item.longitude))continue;
            const marker=new AdvancedMarkerElement({map,position:{lat:item.latitude,lng:item.longitude},title:item.branchName,
                gmpClickable:true,zIndex:item.branchId===selected?10:1});
            marker.addListener("click",()=>selectOffer?.(item));
            markers.push({id:item.branchId,marker});
        }
    }
    const start=async()=>{
        if(stopped)return;
        const controller=new AbortController();
        const timer=setTimeout(()=>controller.abort(),3000);
        let config;
        try{
            const r=await fetch("/api/discovery/map-provider",{cache:"no-store",signal:controller.signal});
            if(!r.ok)throw new Error("Provider unavailable");
            config=await r.json();
        }finally{clearTimeout(timer);}
        if(stopped||config?.enabled!==true||!config.publicKey||!config.mapId)return;
        const url=new URL("https://maps.googleapis.com/maps/api/js");
        url.search=new URLSearchParams({key:config.publicKey,callback:"kafeGoogleMapReady",language:"fa",v:"weekly",loading:"async"});
        await deadline(new Promise((resolve,reject)=>{
            loader=document.createElement("script");loader.async=true;
            loader.src=url.href;loader.referrerPolicy="strict-origin-when-cross-origin";
            window.kafeGoogleMapReady=resolve;
            window.gm_authFailure=()=>{fallback();reject(new Error("Map authorization failed"));};
            loader.onerror=()=>reject(new Error("Map script unavailable"));
            document.head.append(loader);
        }),8000).finally(()=>{
            // Ignore an SDK callback that arrives after the allowed loading window.
            window.kafeGoogleMapReady=()=>{};
        });
        if(stopped)return;
        const maps=window.google.maps;
        const [{Map},marker]=await deadline(Promise.all([maps.importLibrary("maps"),maps.importLibrary("marker")]),5000);
        if(stopped)return;
        AdvancedMarkerElement=marker.AdvancedMarkerElement;
        container.hidden=false;container.style.opacity="0";
        map=new Map(container,{center,zoom:13,mapId:config.mapId,streetViewControl:false,mapTypeControl:false});
        await deadline(new Promise(resolve=>maps.event.addListenerOnce(map,"tilesloaded",resolve)),5000);
        if(stopped||!map)return;
        active=true;paint();container.style.opacity="1";showGoogle();signal();
    };
    window.KafeGoogleMap={
        render(items,callback){
            latest=items;selectOffer=callback;promise??=start().catch(fallback);
            try{paint();}catch{fallback();}
        },
        available(){return active;},
        useLocal(){fallback();},
        reset(){if(active&&map)try{map.setCenter(center);map.setZoom(13);}catch{fallback();}},
        zoom(delta){if(active&&map)try{map.setZoom(Math.max(8,Math.min(20,(map.getZoom()??13)+delta)));}catch{fallback();}},
        select(id){if(id!==selected)clearRoute();selected=id;for(const entry of markers)entry.marker.zIndex=entry.id===id?10:1;},
        async route(origin,item){
            if(!active||!map)return false;
            clearRoute();const id=routeVersion;
            try{
                const {Route}=await deadline(window.google.maps.importLibrary("routes"),3000);
                if(id!==routeVersion||!active||!map)return false;
                const response=await deadline(Route.computeRoutes({origin:{lat:origin[0],lng:origin[1]},
                    destination:{lat:item.latitude,lng:item.longitude},travelMode:"WALKING",fields:["path"]}),5000);
                if(id!==routeVersion||!active||!map)return false;
                const route=response.routes?.[0];
                if(!route?.path?.length){fallback();return false;}
                const {LatLngBounds}=await deadline(window.google.maps.importLibrary("core"),3000);
                if(id!==routeVersion||!active||!map)return false;
                drawn=route.createPolylines();
                if(!drawn.length){fallback();return false;}
                for(const line of drawn)line.setMap(map);
                const bounds=new LatLngBounds();
                for(const point of route.path)bounds.extend(point);
                map.fitBounds(bounds,56);
                return true;
            }catch{
                if(id===routeVersion)fallback();
                return false;
            }
        }
    };
})();
