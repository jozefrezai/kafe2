"use strict";
const assert=require("node:assert/strict");
const {makeGraph,find,xy,geo}=require("../src/Kafe2.Web/wwwroot/street-map.js");
const data=require("../src/Kafe2.Web/wwwroot/maps/bushehr-streets.json"), graph=makeGraph(data);
assert.equal(data.source,'OpenStreetMap contributors; ODbL 1.0');
const center=[28.968,50.84], north=[28.978,50.838], west=[28.968,50.825];
const sample=[28.958,50.83], second=[28.9854,50.839];
for(const from of [center,north,west])for(const to of [sample,second]){
    const r=find(graph,from,to);assert.equal(r.kind,"ok");
    assert.ok(r.route.length>2 && r.length>500 && r.length<7000);
    for(let i=1;i<r.route.length;i++){const a=r.route[i-1],b=r.route[i];
        assert.ok(Math.hypot((a[0]-b[0])*111195,(a[1]-b[1])*97300)<=550);}
}
assert.equal(find(graph,[31,50],sample).kind,"outside");
assert.equal(find(graph,center,center).kind,"same");
const tiny=makeGraph({version:1,nodes:[[28950000,50840000],[28950000,50841000],[28950000,50842000],[28955000,50845000],[28955000,50846000]],edges:[[0,1,1,0],[1,2,1,1],[3,4,1,1]]});
assert.equal(find(tiny,[28.95,50.84],[28.95,50.842]).kind,"ok");
assert.equal(find(tiny,[28.95,50.842],[28.95,50.84]).kind,"unreachable");
assert.equal(find(tiny,[28.95,50.84],[28.955,50.846]).kind,"unreachable");
const rounded=geo(...xy(...sample));assert.ok(rounded.every((x,i)=>Math.abs(x-sample[i])<1e-8));
console.log("PASS: six real-graph sample routes, path edges, projection, isolated network, no route outside coverage.");
