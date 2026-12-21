"use strict";
(() => {
    const host = document.getElementById("openfreemap");
    const svg = document.getElementById("map");
    if (!host || !svg || !window.maplibregl) return;
    const library = window.maplibregl;
    const home = [50.8372, 28.9710]; // Downtown Bushehr, inland of the northern waterfront.
    const cityZoom = () => window.innerWidth <= 850 ? 14.35 : 14.5;
    const markers = new Map();
    let map, active=false, failed=false, timeout, current=null;
    let offers=[], onSelect=()=>{}, describe=null;
    const cleanup=()=>{
        for (const {marker} of markers.values()) marker.remove();
        markers.clear();
    };
    function fallback() {
        if(failed)return;
        failed=true;active=false;
        clearTimeout(timeout);
        cleanup();
        map?.remove();
        host.classList.remove("open-map-ready");
        svg.removeAttribute("aria-hidden");
        svg.tabIndex=0;
        document.getElementById("open-map-mode").hidden=true;
        document.getElementById("map-mode").hidden=false;
        if(svg.classList.contains("osm-ready"))document.getElementById("map-attribution").hidden=false;
        for(const id of ["zoom-in","zoom-out"])document.getElementById(id).disabled=false;
    }
    function select(id){
        current=id;
        for(const [key,{node}] of markers)node.setAttribute("aria-pressed",String(key===current));
    }
    function render(items, callback, describePin=describe) {
        offers=items;onSelect=callback;describe=describePin;
        if(!active||!describe)return;
        cleanup();
        items.forEach(offer=>{
            if (!Number.isFinite(offer.latitude)||!Number.isFinite(offer.longitude)||
                Math.abs(offer.latitude)>85||Math.abs(offer.longitude)>180) return;
            const node=document.createElement("button");
            node.type="button";node.className="open-map-pin";
            const pin=describe(offer);node.dataset.venueKind=pin.kind;node.append(pin.icon);
            if(pin.discount){
                const badge=document.createElement("span");badge.className="open-pin-discount";
                badge.textContent=pin.discount;badge.setAttribute("aria-hidden","true");node.append(badge);
            }
            node.setAttribute("aria-label",pin.label);
            node.setAttribute("aria-pressed",String(current===offer.branchId));
            node.addEventListener("click", event=>{event.stopPropagation();onSelect(offer);});
            const marker=new library.Marker({element:node,anchor:"bottom"})
                .setLngLat([offer.longitude,offer.latitude]).addTo(map);
            markers.set(offer.branchId,{node,marker});
        });
    }
    function focusHome(){
        if(!active)return;
        const panel=document.getElementById("panel");
        const right=window.innerWidth>850 && panel?.open ? Math.round(panel.getBoundingClientRect().width) : 0;
        map.jumpTo({center:home,zoom:cityZoom(),bearing:0,pitch:0,padding:{right,left:0,top:0,bottom:0}});
    }
    function zoom(delta){
        if(!active)return false;
        map.easeTo({zoom:map.getZoom()+delta,duration:matchMedia("(prefers-reduced-motion: reduce)").matches?0:180});
        return true;
    }
    window.KafeOpenMap={render,select,zoom,reset(){if(!active)return false;focusHome();return true;}};
    try {
        library.setWorkerUrl("/vendor/maplibre-5.24.0/maplibre-gl-csp-worker.js");
        map=new library.Map({
            container:host,center:home,zoom:cityZoom(),minZoom:3,maxZoom:19,
            style:"https://tiles.openfreemap.org/styles/liberty",
            renderWorldCopies:false,dragRotate:false,pitchWithRotate:false,attributionControl:false
        });
        map.touchZoomRotate.disableRotation();
        map.addControl(new library.AttributionControl({compact:true,
            customAttribution:'<a href="https://openfreemap.org/" target="_blank" rel="noopener noreferrer">OpenFreeMap</a> · <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener noreferrer">© OpenStreetMap</a>'
        }),"bottom-left");
        timeout=setTimeout(fallback,12000);
        const enable=()=>{
            if(active||failed||!map.isStyleLoaded()||!map.isSourceLoaded("openmaptiles")||
                map.queryRenderedFeatures().length===0)return;
            clearTimeout(timeout);active=true;
            host.classList.add("open-map-ready");
            host.setAttribute("aria-label","نقشهٔ تعاملی بوشهر");
            svg.setAttribute("aria-hidden","true");svg.tabIndex=-1;
            document.getElementById("open-map-mode").hidden=false;
            document.getElementById("map-mode").hidden=true;
            document.getElementById("map-attribution").hidden=true;
            for(const id of ["zoom-in","zoom-out"])document.getElementById(id).disabled=false;
            focusHome();
            render(offers,onSelect);
        };
        map.on("idle",enable);
        map.on("moveend",()=>{
            host.dataset.center=map.getCenter().lng.toFixed(5)+","+map.getCenter().lat.toFixed(5);
            host.dataset.zoom=map.getZoom().toFixed(2);
        });
        map.on("error",event=>{
            // A missing label is not a map outage. Fatal style/tile errors before the first complete view use local fallback.
            if(!active&&event.error?.status>=400&&event.error?.url?.includes("/styles/"))fallback();
        });
        window.addEventListener("offline",fallback,{once:true});
    } catch {fallback();}
})();
            // Map labels are rendered on canvas by the worker, not by the page's RTL styles.
            if (library.getRTLTextPluginStatus?.() === "unavailable") {
                void library.setRTLTextPlugin("/vendor/mapbox-rtl-0.2.3/mapbox-gl-rtl-text.min.js", true).catch(error=>console.warn("Map RTL text unavailable",error));
            }