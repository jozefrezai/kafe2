"use strict";
const fs=require("node:fs"),path=require("node:path"),assert=require("node:assert/strict"),{spawn}=require("node:child_process");
const origin=process.argv[2]??"";
if(!/^http:\/\/127\.0\.0\.1:(519[2-7]|5200)$/.test(origin))throw Error("Expected an isolated literal loopback origin.");
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
const dir=fs.mkdtempSync(path.resolve(__dirname,"../artifacts/phase11-role-browser/session-"));
const profile=path.join(dir,"profile");
const child=spawn(path.join(process.env.ProgramFiles,"Google/Chrome/Application/chrome.exe"),[
    "--headless=new","--no-first-run","--disable-default-apps","--disable-background-networking","--no-proxy-server",
    "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1",
    "--user-data-dir="+profile,"--remote-debugging-port=0","about:blank"],{windowsHide:true,stdio:"ignore"});
let socket;
async function run(){
    const marker=path.join(profile,"DevToolsActivePort");
    for(let i=0;i<100&&!fs.existsSync(marker);i++)await sleep(75);
    const port=fs.readFileSync(marker,"utf8").split(/\r?\n/)[0];
    const pages=await (await fetch("http://127.0.0.1:"+port+"/json/list")).json();
    socket=new WebSocket(pages.find(x=>x.type==="page").webSocketDebuggerUrl);
    await new Promise((ok,bad)=>{socket.addEventListener("open",ok,{once:true});socket.addEventListener("error",bad,{once:true});});
    const pending=new Map(),errors=[];
    let seq=0;
    socket.addEventListener("message",e=>{
        const m=JSON.parse(e.data);
        if(m.id&&pending.has(m.id)){const f=pending.get(m.id);pending.delete(m.id);f(m);}
        if(m.method==="Runtime.exceptionThrown")errors.push(m.params.exceptionDetails.text);
    });
    const send=(method,params={})=>new Promise((resolve,reject)=>{
        const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error(method+" timed out"));},7000);
        pending.set(id,m=>{clearTimeout(t);m.error?reject(Error(m.error.message)):resolve(m.result);});
        socket.send(JSON.stringify({id,method,params}));
    });
    const ev=async expression=>{
        const payload=await send("Runtime.evaluate",{expression,returnByValue:true,awaitPromise:true});
        if(payload.exceptionDetails)throw Error(payload.exceptionDetails.exception?.description??payload.exceptionDetails.text);
        return payload.result.value;
    };
    const wait=async(expression,msg)=>{
        for(let i=0;i<90;i++){if(await ev(expression))return;await sleep(100);}
        throw Error(msg);
    };
    const metrics=(width)=>send("Emulation.setDeviceMetricsOverride",{width,height:900,deviceScaleFactor:1,mobile:width<850});
    const sweep=async(selector,label)=>{
        const query=JSON.stringify(selector), widths=[360,390,768,1024,1366,1440,1920];
        for(const width of widths){
            await metrics(width);
            await wait(`(()=>{const e=document.querySelector(${query});return innerWidth===${width}&&document.documentElement.dir==="rtl"&&document.documentElement.scrollWidth<=${width}&&e?.getBoundingClientRect().width>0;})()`,label+" at "+width+"px");
        }
        console.log("PASS: Browser "+label+" RTL at 360,390,768,1024,1366,1440,1920px without horizontal overflow");
        await metrics(390);
    };
    const save=async name=>fs.writeFileSync(path.join(dir,name),Buffer.from((await send("Page.captureScreenshot",{format:"png"})).data,"base64"));
    await send("Runtime.enable");await send("Page.enable");await send("Network.enable");
    await metrics(390);
    await send("Page.navigate",{url:origin+"/ops.html"});
    await wait("document.readyState==='complete'&&typeof window.kafeOpsRead==='function'&&!!document.querySelector('[data-role=Owner]')","synthetic role screen unavailable");
    await ev("window.kafeOpsRead().catch(()=>null)");
    assert.equal(await ev("fetch('/api/discovery/ops/dashboard',{cache:'no-store'}).then(r=>r.status)"),401);
    await ev("document.querySelector('[data-role=Owner]').click()");
    await wait("!document.querySelector('#owner-workspace')?.hidden&&document.querySelector('#owner-menu-list')?.children.length>0&&document.querySelector('#manager-workspace')?.hidden","signed café owner workspace not ready");
    await sweep('#owner-workspace','café owner panel with SQL-backed menu');
    assert.equal(await ev("fetch('/api/discovery/ops/manager-workspace',{cache:'no-store'}).then(r=>r.status)"),403);
    await save("cafe-owner-mobile.png");
    await ev("document.querySelector('#ops-logout').click()");
    await wait("document.querySelector('#owner-workspace')?.hidden&&document.querySelector('#ops-logout')?.hidden","owner logout did not hide workspace");
    assert.equal(await ev("fetch('/api/discovery/ops/dashboard',{cache:'no-store'}).then(r=>r.status)"),401);
    await ev("document.querySelector('[data-role=Manager]').click()");
    await wait("!document.querySelector('#manager-workspace')?.hidden&&document.querySelector('#manager-report')?.children.length>0&&document.querySelector('#owner-workspace')?.hidden","signed manager workspace not ready");
    await sweep('#manager-workspace','manager operations panel');
    assert.equal(await ev("fetch('/api/discovery/ops/owner-workspace',{cache:'no-store'}).then(r=>r.status)"),403);
    await save("manager-operations-mobile.png");
    assert.deepEqual(errors,[]);
    console.log("PASS: Real synthetic café and manager sessions are separate; owner logout revokes access, manager cannot load owner workspace.");

    await ev("document.querySelector('#ops-logout').click()");
    await wait("document.querySelector('#ops-logout')?.hidden","manager logout did not finish");
    await send("Page.navigate",{url:origin+"/"});
    await wait("document.readyState==='complete'&&document.querySelector('#account-link')&&!document.querySelector('#account-link').hidden","customer login not ready");
    await ev("document.querySelector('#account-link').click()");
    const signin=async id=>{
        await ev(`(()=>{document.querySelector('#account-choice').value='${id}';document.querySelector('#start-auth').click();})()`);
        await wait("!document.querySelector('#test-code-group').hidden&&/[0-9]{6}/.test(document.querySelector('#test-auth-status').textContent)","no synthetic customer code");
        await ev(`(()=>{document.querySelector('#test-code').value=document.querySelector('#test-auth-status').textContent.match(/[0-9]{6}/)[0];document.querySelector('#verify-code').click();})()`);
        await wait("!document.querySelector('#customer-panel').hidden&&document.querySelector('#my-wallet').textContent.trim().length>0&&document.querySelector('#my-devices').children.length>0","customer data unavailable");
    };
    await signin(1);
    await ev("document.querySelector('#customer-panel').open=true;document.querySelector('#display-name').value='حساب ساختگی اول';document.querySelector('#save-profile').click()");
    await wait("document.querySelector('#customer-status').textContent.includes('ذخیره شد')","first customer profile marker not saved");
    const profileOne=await ev("fetch('/api/discovery/preview/profile',{cache:'no-store'}).then(r=>r.json()).then(j=>j.displayName??'')");
    assert.equal(profileOne,"حساب ساختگی اول");
    await ev(`(()=>{
        const g=id=>document.getElementById(id);
        g('customer-panel').open=true;g('booking-tab-history').click();
        g('ticket-subject').value='نشان خصوصی ساختگی ۱';g('ticket-message').value='پیش‌نویس ساختگی حساب اول';
        g('transfer-code').value='350f3ad7-aebc-4cd7-8b78-096f8eeaf1d0';
        g('device-label').value='دستگاه ساختگی حساب اول';
        g('end-session').click();
    })()`);
    await wait("document.querySelector('#customer-panel').hidden&&!document.querySelector('#end-session').disabled","customer logout did not finish");
    assert.equal(await ev("fetch('/api/discovery/preview/customer',{cache:'no-store'}).then(r=>r.status)"),401);
    const clean=await ev(`(()=>{const g=id=>document.getElementById(id);return {
      stale:['ticket-subject','ticket-message','transfer-code','device-label','display-name'].filter(id=>g(id).value!==''),
      rows:['booking-list-current','booking-list-history','my-favorites','my-tickets','my-devices'].reduce((n,id)=>n+g(id).children.length,0),
      wallet:g('my-wallet').textContent,history:g('booking-tab-history').getAttribute('aria-pressed'),
      panelOpen:g('customer-panel').open
    };})()`);
    assert.deepEqual(clean,{stale:[],rows:0,wallet:"",history:"false",panelOpen:false},"customer logout must clear private form drafts and pane state");
    await signin(2);
    const profileTwo=await ev("fetch('/api/discovery/preview/profile',{cache:'no-store'}).then(r=>r.json()).then(j=>j.displayName??'')");
    assert.notEqual(profileOne,profileTwo,"the browser must receive the other customer's profile");
    await wait("document.querySelector('#display-name').value==="+JSON.stringify(profileTwo),"customer two does not own displayed profile");
    const noCanary=await ev("['ticket-subject','ticket-message','transfer-code','device-label'].every(id=>document.getElementById(id).value==='')");
    assert.equal(noCanary,true);
    console.log("PASS: In one browser two customer accounts are sequentially authenticated; first logout clears private data and second sees only its profile.");

    const summary=()=>ev("fetch('/api/discovery/preview/customer',{cache:'no-store'}).then(r=>r.json()).then(j=>({available:j.wallet.availableRial,orders:j.orders.map(x=>({booking:x.bookingId,purchase:x.purchaseId,state:x.state}))}))");
    const before=await summary();
    await wait("document.querySelector('.result button')","no publicly listed synthetic offer for checkout");
    await ev("document.querySelector('.result button').click()");
    await wait("document.querySelectorAll('.slot-chip').length>0&&!document.querySelector('#start-purchase').hidden","no available synthetic slot for checkout");
    await ev("(()=>{const slots=document.querySelectorAll('.slot-chip');slots[slots.length-1].click();document.querySelector('#start-purchase').click();})()");
    await wait("!document.querySelector('#payment-options').hidden&&!document.querySelector('#simulation-options').hidden&&!!attempt","synthetic gateway checkout did not open");
    await ev("document.querySelector('#simulation').value='ok';document.querySelector('#confirm-payment').click()");
    await wait("!document.querySelector('#receipt-bookings').hidden&&!!recentBookingId&&!document.querySelector('#confirm-payment').disabled","first synthetic browser payment did not confirm");
    const first=await summary();
    const added=first.orders.filter(x=>!before.orders.some(y=>y.booking===x.booking));
    assert.equal(added.length,1,"first return must produce just one new booking");
    assert.equal(added[0].state,"Confirmed");
    assert.equal(first.available,before.available,"gateway-only purchase must not debit the wallet");
    assert.equal(await ev("recentBookingId"),added[0].booking,"receipt must match the confirmed reservation");
    const replay=await ev("request('/receipt',{attemptId:attempt,simulation:'ok'}).then(j=>({confirmed:j.confirmed,booking:j.bookingId,amount:j.amountRial}))");
    assert.ok(replay.confirmed&&replay.booking===added[0].booking&&replay.amount>0,"second return must show the same confirmation");
    assert.deepEqual(await summary(),first,"second return must not create another booking, purchase, or wallet debit");
    assert.deepEqual(errors,[]);
    console.log("PASS: repeated synthetic gateway return in Chromium confirmed the same single booking and purchase, without a wallet debit.");


}
run().catch(e=>{console.error(e.message);process.exitCode=1;}).finally(()=>{socket?.close();if(child.exitCode===null)child.kill();});
