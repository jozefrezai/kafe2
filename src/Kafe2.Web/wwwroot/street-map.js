"use strict";
(()=>{
    const svg="http://www.w3.org/2000/svg";
    const C={lat:29.008,lng:50.777};
    const xy=(lat,lng)=>[(lng-C.lng)/.12*760,(C.lat-lat)/.13*590];
    const geo=(x,y)=>[C.lat-y/590*.13,C.lng+x/760*.12];
    const point=n=>[n[0]/1e6,n[1]/1e6];
    const meters=(a,b)=>Math.hypot((a[0]-b[0])*111195,(a[1]-b[1])*97300);
    function heap(){
        const h=[];
        return {push(pair){let i=h.length;h.push(pair);while(i>0){const p=(i-1)>>1;if(h[p][0]<=pair[0])break;h[i]=h[p];i=p;}h[i]=pair;},
            pop(){if(!h.length)return null;const top=h[0], end=h.pop();if(!h.length)return top;let i=0;
                for(let c=1;c<h.length;c=2*i+1){if(c+1<h.length&&h[c+1][0]<h[c][0])c++;if(h[c][0]>=end[0])break;h[i]=h[c];i=c;}h[i]=end;return top;}};
    }
    function makeGraph(data) {
        if(data.version!==1||!Array.isArray(data.nodes)||data.nodes.length<1)throw Error("Invalid graph");
        const pts=data.nodes.map(point), edges=pts.map(()=>[]);
        for(const [a,b,f,r] of data.edges) {
            const len=meters(pts[a],pts[b]);if(len<=0||len>550)continue;
            if(f&1)edges[a].push([b,len]);if(r&1)edges[b].push([a,len]);
        }
        return {pts,edges,data};
    }
    function nearest(graph,p){
        let best=-1, d=Infinity;
        for(let i=0;i<graph.pts.length;i++)if(graph.edges[i].length){const t=meters(graph.pts[i],p);if(t<d){best=i;d=t;}}
        return {best,d};
    }
    function find(graph,from,to) {
        const a=nearest(graph,from),b=nearest(graph,to);
        if(a.best===-1||b.best===-1||a.d>270||b.d>270)return {kind:"outside"};
        if(a.best===b.best)return {kind:"same",gap:a.d+b.d};
        const d=new Float64Array(graph.pts.length).fill(Infinity), previous=new Int32Array(graph.pts.length).fill(-1);
        const queue=heap();d[a.best]=0;queue.push([0,a.best]);
        for(let pair=queue.pop();pair;pair=queue.pop()){
            const [cost,i]=pair;if(cost!==d[i])continue;if(i===b.best)break;
            for(const [j,l] of graph.edges[i])if(cost+l<d[j]){d[j]=cost+l;previous[j]=i;queue.push([d[j],j]);}
        }
        if(!Number.isFinite(d[b.best]))return {kind:"unreachable"};
        const route=[];for(let i=b.best;i!==-1;i=previous[i])route.push(graph.pts[i]);
        route.reverse();
        return {kind:"ok",route,length:Math.round(d[b.best]),headGap:Math.round(a.d),tailGap:Math.round(b.d)};
    }
    if(typeof module!=="undefined"&&module.exports){module.exports={makeGraph,find,xy,geo};return;}
    let inflight;
    const get=()=>inflight??=fetch("/maps/bushehr-streets.json",{credentials:"same-origin"}).then(r=>{
        if(!r.ok)throw Error("Unavailable");return r.json();}).then(makeGraph).catch(e=>{inflight=null;throw e;});
    const addPath=(g,d,cls)=>{const path=document.createElementNS(svg,"path");path.setAttribute("class",cls);path.setAttribute("d",d);g.append(path);};
    const pathFor=pts=>pts.map((p,i)=>(i?"L":"M")+xy(...p).map(a=>a.toFixed(2)).join(" ")).join("");
    const routeLayer=()=>document.getElementById("map-route-layer");
    const roadLayer=document.getElementById("map-road-layer");
    function clear(){routeLayer()?.replaceChildren();}
    async function streets(){
        if(!roadLayer||roadLayer.dataset.loaded)return;
        const g=await get();
        if(roadLayer.dataset.loaded)return;
        for(const id of ["minor","major"]){
            const d=g.data[id].map(ids=>pathFor(ids.map(i=>g.pts[i]))).join("");
            addPath(roadLayer,d,id==="major"?"osm-major":"osm-minor");
        }
        roadLayer.dataset.loaded="true";
        document.getElementById("map").classList.add("osm-ready");
        document.getElementById("map-attribution").hidden=false;
        document.getElementById("map-mode").textContent="خیابان‌های بوشهر؛ پس‌زمینهٔ شماتیک";
    }
    window.KafeStreetMap={xy,geo,clear,streets,async route(from,to){return find(await get(),from,to);},
        paint(route){
            clear();const layer=routeLayer(),path=pathFor(route);
            addPath(layer,path,"route-edge");addPath(layer,path,"route-line");
            const [x,y]=xy(...route[0]),dot=document.createElementNS(svg,"circle");
            dot.setAttribute("cx",x);dot.setAttribute("cy",y);dot.setAttribute("r",5);dot.setAttribute("class","route-origin");layer.append(dot);
            return route.map(p=>xy(...p));
        }};
})();