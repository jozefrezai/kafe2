"use strict";
// Local read-only browser fixture. No calls to the application or a database.
const http=require("node:http"),fs=require("node:fs"),path=require("node:path");
const port=5298,source=path.join(__dirname,"../src/Kafe2.Web/wwwroot");
const assets={"/ops.html":"text/html; charset=utf-8","/ops.js":"text/javascript; charset=utf-8","/theme.js":"text/javascript; charset=utf-8","/form-feedback.js":"text/javascript; charset=utf-8","/discovery.css":"text/css; charset=utf-8","/fonts/Vazirmatn.woff2":"font/woff2"};
const responses={
 "/api/discovery/ops/dashboard":{role:"Manager",branches:[{id:"fixture",name:"کافهٔ فرضی",owner:"Accepted",map:"Accepted",business:"Accepted",offers:[]}]},
 "/api/discovery/ops/manager-workspace":{reports:[],cases:[],ratings:[]},
 "/api/discovery/ops/manager-access":{initialized:true,branches:[]},
 "/api/discovery/ops/manager-offer-rules":{minimumPercent:10,maximumPercent:80,revision:0,live:false},
 "/api/discovery/ops/commission/fixture":{revision:1,bands:[{fromRial:0,throughRial:5000000,basisPoints:1000},{fromRial:5000001,throughRial:null,basisPoints:800}]}
};
http.createServer((req,res)=>{
 if(req.headers.host!=="127.0.0.1:"+port||req.socket.remoteAddress!=="127.0.0.1")return res.writeHead(403).end();
 const pathname=new URL(req.url,"http://127.0.0.1:"+port).pathname;
 res.setHeader("Cache-Control","no-store");
 if(req.method!=="GET")return res.writeHead(405).end();
 if(Object.hasOwn(responses,pathname))return res.writeHead(200,{"Content-Type":"application/json"}).end(JSON.stringify(responses[pathname]));
 if(!Object.hasOwn(assets,pathname))return res.writeHead(404).end();
 return res.writeHead(200,{"Content-Type":assets[pathname]}).end(fs.readFileSync(path.join(source,pathname.slice(1))));
}).listen(port,"127.0.0.1",()=>console.log("Read-only browser fixture ready on loopback."));

