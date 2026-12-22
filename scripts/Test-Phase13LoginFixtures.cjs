"use strict";
// Renders the actual login routes using the no-SQL TestServer fixture, then
// tests only synthetic browser requests. Never contacts a SQL server or SMS provider.
const fs=require("node:fs"),path=require("node:path"),crypto=require("node:crypto"),{spawnSync}=require("node:child_process");
const root=path.resolve(__dirname,".."),dotnet=process.env.DOTNET_PATH||"dotnet";
if(Object.keys(process.env).some(k=>/^KAFE2_|^ConnectionStrings__/i.test(k)))throw Error("Clean isolated test environment required.");
if(!process.env.CHROMIUM_PATH||!path.isAbsolute(process.env.CHROMIUM_PATH)||!fs.existsSync(process.env.CHROMIUM_PATH))throw Error("Provide the absolute CHROMIUM_PATH.");
const project="tests/Kafe2.NormalBootstrap1255/Kafe2.NormalBootstrap1255.csproj";
const dll="tests/Kafe2.NormalBootstrap1255/bin/Release/net10.0/Kafe2.NormalBootstrap1255.dll";
const output="artifacts/ui13-step03-b-"+crypto.randomBytes(4).toString("hex");
const env={...process.env,DOTNET_GENERATE_ASPNET_CERTIFICATE:"false",DOTNET_CLI_TELEMETRY_OPTOUT:"1"};
function run(exe,args){const p=spawnSync(exe,args,{cwd:root,env,stdio:"inherit",timeout:120000});if(p.error||p.status!==0)throw Error("Fixture stage failed: "+args.join(" "));}
run(dotnet,["build",project,"-c","Release","--no-restore","-m:1"]);
run(dotnet,[dll,"--configuration-only"]);
run(dotnet,[dll,"--render-fixture",output]);
run(process.execPath,["tests/Kafe2.Step03A/forms03b.cjs",output]);
run(process.execPath,["tests/Kafe2.Step03A/customer-retry03b.cjs",output]);
console.log("PASS configuration, four rendered pages, eight role/viewport checks, four retry scenarios; no SQL or SMS. Evidence: "+output);
