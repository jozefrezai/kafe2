"use strict";
// Bounded, loopback-only browser capture destination for synthetic development evidence.
const fs=require("node:fs"),path=require("node:path"),http=require("node:http");
const host="127.0.0.1:5212", origin="http://"+host;
const dir=path.resolve(__dirname,"../docs/Screenshots/V1");
const names=new Set(["home-1366","marketer-390","owner-390","manager-390","checkout-390"]);
const page='<!doctype html><meta charset="utf-8"><title>KAFE2 synthetic capture</title><h1>KAFE2 synthetic capture</h1><form action="/save" method="post"><label>Role and size <select id="name" name="name">'+[...names].map(n=>'<option>'+n+'</option>').join("")+'</select></label><p><label>JPEG evidence <textarea id="jpeg" name="jpeg" required></textarea></label></p><button>Save synthetic screenshot</button></form>';
http.createServer(async(req,res)=>{
  res.setHeader("Cache-Control","no-store");
  res.setHeader("Content-Security-Policy","default-src 'none'; form-action 'self'; frame-ancestors 'none'");
  res.setHeader("Content-Type","text/html; charset=utf-8");
  if(req.headers.host!==host||req.socket.remoteAddress!=="127.0.0.1")return res.writeHead(403).end();
  if(req.method==="GET"&&req.url==="/")return res.end(page);
  if(req.method!=="POST"||req.url!=="/save"||req.headers.origin!==origin)return res.writeHead(403).end();
  try{
    let size=0; const chunks=[];
    for await(const chunk of req){size+=chunk.length;if(size>1400000){res.writeHead(413).end();return;}chunks.push(chunk);}
    const fields=new URLSearchParams(Buffer.concat(chunks).toString("utf8"));
    const name=fields.get("name"), raw=fields.get("jpeg");
    if(!names.has(name)||!raw||!/^[-A-Za-z0-9+/=]+$/.test(raw))return res.writeHead(400).end("Invalid evidence");
    const jpeg=Buffer.from(raw,"base64");
    if(jpeg.length<1000||jpeg.length>1048576||jpeg[0]!==255||jpeg[1]!==216||jpeg.at(-2)!==255||jpeg.at(-1)!==217)
      return res.writeHead(400).end("Invalid JPEG evidence");
    fs.mkdirSync(dir,{recursive:true});
    fs.writeFileSync(path.join(dir,name+".jpg"),jpeg,{flag:"wx"});
    return res.writeHead(201).end("<h1>Saved "+name+"</h1><a href='/'>Next capture</a>");
  }catch(e){return res.writeHead(e.code==="EEXIST"?409:500).end("Screenshot not saved");}
}).listen(5212,"127.0.0.1");
