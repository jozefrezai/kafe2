"use strict";
const http=require("node:http");
const fs=require("node:fs");
const path=require("node:path");
const port=5517, host="127.0.0.1";
const key=process.env.KAFE2_GOOGLE_DEMO_KEY?.trim()??"";
const consent=process.env.KAFE2_GOOGLE_DEMO_ELIGIBLE==="yes";
if(key && !/^[A-Za-z0-9_-]{20,100}$/.test(key)){
  console.error("Invalid Demo Key format. No request was made.");
  process.exit(1);
}
const enabled=consent&&!!key;
const types={".html":"text/html; charset=utf-8",".css":"text/css; charset=utf-8",
  ".js":"text/javascript; charset=utf-8",".svg":"image/svg+xml",".png":"image/png",
  ".woff2":"font/woff2",".json":"application/json",".webmanifest":"application/manifest+json",".txt":"text/plain; charset=utf-8"};
const names=["index.html","offline.html","discovery.css","typography.css","discovery.js","google-map.js","street-map.js",
  "app-install.js","form-feedback.js","theme.js","cafe-icon.svg","cafe-192.png","cafe-512.png","manifest.webmanifest",
  "fonts/Vazirmatn.woff2","fonts/OFL-Vazirmatn.txt","maps/bushehr-streets.json"];
const files=new Map(names.map(s=>["/"+s,s]));
files.set("/","index.html");
const pub=path.join(__dirname,"web");
const locationBase="http://"+host+":"+port;
const csp="default-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'; "+
  (enabled?"script-src 'self' https://maps.googleapis.com https://maps.gstatic.com; "+
    "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; "+
    "connect-src 'self' https://*.google.com https://*.gstatic.com https://*.googleapis.com; "+
    "img-src 'self' data: blob: https://*.google.com https://*.gstatic.com https://*.googleapis.com https://*.googleusercontent.com; "+
    "worker-src 'self' blob:;":"img-src 'self' data:;");
const fixed={
  "Cache-Control":"no-store", "X-Content-Type-Options":"nosniff", "Content-Security-Policy":csp,
  "Referrer-Policy":enabled?"strict-origin-when-cross-origin":"no-referrer"
};
http.createServer((request,response)=>{
  function send(status,data,type="application/json; charset=utf-8"){
    response.writeHead(status,{...fixed,"Content-Type":type});
    response.end(data);
  }
  if(request.headers.host!==host+":"+port || request.method!=="GET")return send(403,"{}");
  const url=new URL(request.url,locationBase);
  if(url.pathname==="/api/discovery/map-provider"){
    return send(200,JSON.stringify(enabled?{enabled:true,publicKey:key,mapId:"DEMO_MAP_ID"}:{enabled:false}));
  }
  if(url.pathname==="/api/discovery")return send(200,'{"preview":false,"offers":[]}');
  const file=files.get(url.pathname);
  if(!file)return send(404,"{}");
  try{return send(200,fs.readFileSync(path.join(pub,file)),types[path.extname(file)]);}
  catch{return send(500,"{}");}
}).listen(port,host,()=>{
  console.log("KAFE2 isolated map prototype: "+locationBase+"/");
  console.log(enabled?"Demo provider configured; eligibility and tile access are decided by Google.":"Local map only; no Google request.")
});