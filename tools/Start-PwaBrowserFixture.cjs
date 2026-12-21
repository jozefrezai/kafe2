"use strict";
// Local browser-only fixture: does not contact the app, SQL, a real payment provider or the internet.
const http = require("node:http"), fs = require("node:fs"), path = require("node:path");
const port = Number(process.env.KAFE2_PWA_FIXTURE_PORT || 5210);
if (!Number.isInteger(port) || port < 5210 || port > 5219) throw new Error("Use a dedicated fixture port 5210–5219.");
const host = "127.0.0.1:" + port, origin = "http://" + host;
const root = path.resolve(__dirname, "../src/Kafe2.Web/wwwroot");
const assets = new Set(["index.html","offline.html","discovery.css","discovery.js","google-map.js",
    "street-map.js","theme.js","typography.css","maps/bushehr-streets.json","manifest.webmanifest","cafe-icon.svg","cafe-192.png",
    "cafe-512.png","app-install.js","form-feedback.js","fonts/Vazirmatn.woff2","sw.js"]);
const types = {".html":"text/html; charset=utf-8",".css":"text/css; charset=utf-8",".js":"application/javascript; charset=utf-8",
    ".svg":"image/svg+xml",".webmanifest":"application/manifest+json",".png":"image/png",".woff2":"font/woff2",
    ".json":"application/json"};
const networkProbe = Buffer.from('if("serviceWorker" in navigator)navigator.serviceWorker.ready.then(()=>{document.getElementById("worker-check").textContent=navigator.serviceWorker.controller?"TEST PUBLIC CACHE CONTROLS PAGE":"TEST PUBLIC CACHE READY";});');
let disconnected = false;
http.createServer((req,res)=>{
    if(req.headers.host!==host || req.socket.remoteAddress!=="127.0.0.1")return res.writeHead(403).end();
    const url = new URL(req.url, origin);
    if(req.method==="POST" && url.pathname==="/fixture-transport" && req.headers["x-kafe2-fixture"]==="transport"){
        if (!["open","drop"].includes(url.searchParams.get("mode"))) return res.writeHead(400).end();
        disconnected=url.searchParams.get("mode")==="drop"; return res.writeHead(204).end();
    }
    if(req.method!=="GET")return res.writeHead(403).end();
    if(disconnected){req.socket.destroy();return;}
    res.setHeader("Permissions-Policy","geolocation=()");
    res.setHeader("Cache-Control","no-store");
    if(url.pathname==="/test-worker-ready.js")
        return res.writeHead(200,{"Content-Type":types[".js"]}).end(networkProbe);
    if(url.pathname.startsWith("/api/")){
        if(url.pathname==="/api/discovery/preview/receipt")
            return res.writeHead(200,{"Content-Type":types[".json"]}).end('{"receipt":"synthetic-cache-canary"}');
        return res.writeHead(200,{"Content-Type":types[".json"]})
            .end(JSON.stringify(url.pathname.endsWith("map-provider")?{enabled:false}:{preview:true,offers:[]}));
    }
    const asset = url.pathname==="/" ? "index.html" : url.pathname.slice(1);
    if(!assets.has(asset)) return res.writeHead(404).end();
    let body;
    try{body=fs.readFileSync(path.join(root,asset));}catch{return res.writeHead(404).end();}
    if(asset==="index.html")body=body.toString("utf8").replace("</body>",'<p id="worker-check">TEST PUBLIC CACHE WAITING</p><script src="/test-worker-ready.js" defer></script></body>');
    return res.writeHead(200,{"Content-Type":types[path.extname(asset)]}).end(body);
}).listen(port,"127.0.0.1",()=>console.log("Isolated browser fixture at "+port));
