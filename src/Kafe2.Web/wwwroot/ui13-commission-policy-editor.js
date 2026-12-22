// Configuration candidate only, never mounted without the explicit server
// acceptance gate. Money is exact integer rial on the wire, never JS Number.
const guid=/^(?!0{8}-0{4}-0{4}-0{4}-0{12}$)[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const maxRial=9223372036854775807n;
const node=(tag,text)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
const button=(text,type="button")=>{const b=node("button",text);b.type=type;return b;};
const digits=s=>s.trim().replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)).replace(/٫/g,".").replace(/٬/g,"");
function amount(value){const s=digits(value);if(!/^\d{1,19}(?:\.\d)?$/.test(s))return null;
    const [whole,fraction="0"]=s.split("."),v=BigInt(whole)*10n+BigInt(fraction);return v<=maxRial?v:null;}
function rate(value){const s=digits(value);if(!/^\d{1,3}(?:\.\d{1,2})?$/.test(s))return null;
    const [whole,fraction=""]=s.split("."),v=Number(whole)*100+Number(fraction.padEnd(2,"0"));
    return v>=0&&v<=10000?v:null;}
function toman(v){return (v/10n).toString()+(v%10n?"."+(v%10n).toString():"");}
function percent(v){return (v/100).toFixed(2).replace(/\.?0+$/,"")||"0";}
function parseWire(value){if(typeof value!=="string"||!/^\d{1,19}$/.test(value))return null;const p=BigInt(value);return p<=maxRial?p:null;}
export function mountCommissionPolicyEditor(account,role){
    if(!(account instanceof HTMLElement)||account.hidden||!["manager","marketer"].includes(role)||document.body.dataset.role!==role)return ()=>{};
    const endpoint="/ui13/organization/"+role+"/commission-policy";
    const details=node("details"),summary=node("summary","ویرایش پلکان پورسانت"),status=node("p");status.setAttribute("role","status");
    details.id="commission-policy-editor";
    const help=node("p","مبلغ‌ها به تومان هستند و نرخ هر پله روی کل سفارش خالص اعمال می‌شود. سفارش‌های قبلی با نسخهٔ خودشان باقی می‌مانند.");
    const label=node("label","شعبه"),select=node("select");label.htmlFor=select.id="commission-policy-branch";
    const form=node("form");form.method="post";form.hidden=true;
    const rows=node("div"),add=button("افزودن پله"),remove=button("حذف آخرین پله");
    const confirmLabel=node("label"),confirm=node("input");confirm.type="checkbox";confirm.required=true;
    confirmLabel.append(confirm," تغییر نرخ برای خریدهای جدید همین شعبه را تأیید می‌کنم.");
    const save=button("ذخیرهٔ پلکان جدید","submit");
    form.append(rows,add,remove,confirmLabel,save);details.append(summary,help,label,select,status,form);account.append(details);
    let active=true,controller,generation=0,busy=false,branches=new Set(),revision=null,draft=[],retry;
    const live=g=>active&&g===generation&&!controller?.signal.aborted&&details.open&&!account.hidden;
    function interrupt(){controller?.abort();controller=undefined;generation++;busy=false;}
    function clear(){interrupt();branches.clear();select.replaceChildren();select.disabled=true;form.hidden=true;
        draft=[];rows.replaceChildren();revision=null;retry=undefined;confirm.checked=false;status.textContent="";}
    function lock(v){busy=v;select.disabled=v||branches.size===0;for(const c of form.elements)c.disabled=v;
        if(!v){add.disabled=draft.length>=64;remove.disabled=draft.length<=1;
            const last=rows.lastElementChild?.querySelector("input[data-upper]");if(last)last.disabled=true;}}
    const get=(part)=>fetch(endpoint+part,{cache:"no-store",credentials:"same-origin",mode:"same-origin",redirect:"error",signal:controller.signal});
    function begin(){controller?.abort();controller=new AbortController();lock(true);return ++generation;}
    function denied(g){if(live(g)){clear();status.textContent="مجوز یا نشست تنظیم پورسانت معتبر نیست.";}}
    function edit(){confirm.checked=false;retry=undefined;}
    function render(){
        rows.replaceChildren();
        for(const [i,row] of draft.entries()){
            const group=node("fieldset");group.append(node("legend","پلهٔ "+new Intl.NumberFormat("fa-IR").format(i+1)));
            const upperLabel=node("label",i===draft.length-1?"سقف: بدون سقف":"سقف شامل (تومان)"),upper=node("input");
            upperLabel.htmlFor=upper.id="commission-policy-upper-"+i;upper.dataset.upper="";upper.dir="ltr";upper.inputMode="decimal";upper.maxLength=21;
            upper.value=row.upper??"";upper.disabled=i===draft.length-1;upper.placeholder=i===draft.length-1?"بدون سقف":"مثلاً ۵۰۰۰۰۰";
            const rateLabel=node("label","درصد پورسانت"),input=node("input");rateLabel.htmlFor=input.id="commission-policy-rate-"+i;
            input.dir="ltr";input.inputMode="decimal";input.maxLength=7;input.required=true;input.value=row.rate;
            upper.oninput=()=>{row.upper=upper.value;edit();};input.oninput=()=>{row.rate=input.value;edit();};
            group.append(upperLabel,upper,rateLabel,input);rows.append(group);
        }
        lock(false);
    }
    function serialize(){
        const bands=[];let from=0n;
        for(const [i,row] of draft.entries()){
            const bps=rate(row.rate);if(bps===null)return null;
            const last=i===draft.length-1,upper=last?null:amount(row.upper??"");
            if(!last&&(upper===null||upper<from||upper===maxRial))return null;
            bands.push({fromRial:from.toString(),throughRial:upper?.toString()??null,basisPoints:bps});
            if(!last)from=upper+1n;
        }
        return bands.length?bands:null;
    }
    function wireDraft(data){
        if(!Number.isInteger(data.revision)||data.revision<0||data.revision>=2147483647||!Array.isArray(data.bands)||data.bands.length>64)return null;
        if(data.state==="unconfigured")return data.revision===0&&data.bands.length===0?[{upper:null,rate:""}]:null;
        if(data.state!=="configured"||data.revision<1||data.bands.length===0)return null;
        let from=0n;const result=[];
        for(const [i,row] of data.bands.entries()){
            const low=parseWire(row?.fromRial),high=row?.throughRial===null?null:parseWire(row?.throughRial),last=i===data.bands.length-1;
            if(low!==from||!Number.isInteger(row?.basisPoints)||row.basisPoints<0||row.basisPoints>10000||
                (last?row.throughRial!==null:high===null||high<from||high===maxRial))return null;
            result.push({upper:last?null:toman(high),rate:percent(row.basisPoints)});
            if(!last)from=high+1n;
        }
        return result;
    }
    async function readBranch(message=""){
        if(!branches.has(select.value))return;
        form.hidden=true;rows.replaceChildren();draft=[];revision=null;retry=undefined;confirm.checked=false;
        const id=select.value,g=begin();status.textContent="در حال دریافت پلکان…";
        try{
            const r=await get("/"+id);if(!live(g))return;
            if([401,403,404].includes(r.status)){denied(g);return;}if(!r.ok)throw Error();
            const d=await r.json();if(!live(g))return;
            if(d?.state==="unavailable"&&d.editable===false){status.textContent="تاریخچه پلکان نیازمند بررسی است و ویرایش فعلاً مجاز نیست.";return;}
            if(d?.editable!==true)throw Error();const v=wireDraft(d);if(!v)throw Error();
            revision=d.revision;draft=v;form.hidden=false;render();
            status.textContent=message||"نسخهٔ فعلی را بررسی کنید.";
        }catch{if(live(g))status.textContent="دریافت پلکان ممکن نشد؛ دوباره شعبه را انتخاب کنید.";}
        finally{if(live(g))lock(false);}
    }
    async function load(){
        clear();if(!details.open||account.hidden)return;
        const g=begin();status.textContent="در حال دریافت شعبه‌های مجاز…";
        try{
            const r=await get("/branches");if(!live(g))return;
            if([401,403].includes(r.status)){denied(g);return;}if(!r.ok)throw Error();
            const d=await r.json();if(!live(g))return;
            if(!Array.isArray(d?.branches)||d.branches.length>100||typeof d.truncated!=="boolean")throw Error();
            const options=[];
            for(const b of d.branches){if(!b||typeof b.id!=="string"||!guid.test(b.id)||branches.has(b.id.toLowerCase())||
                typeof b.name!=="string"||!b.name.trim()||b.name.length>160)throw Error();
                const o=node("option",b.name);o.value=b.id.toLowerCase();branches.add(o.value);options.push(o);}
            const empty=node("option","انتخاب شعبه");empty.value="";select.replaceChildren(empty,...options);
            status.textContent=d.truncated?"۱۰۰ شعبهٔ اول نمایش داده شده‌اند.":"شعبه را انتخاب کنید.";
        }catch{if(live(g)){branches.clear();select.replaceChildren();status.textContent="فهرست شعبه‌ها دریافت نشد؛ پنل را دوباره باز کنید.";}}
        finally{if(live(g))lock(false);}
    }
    details.addEventListener("toggle",()=>{if(details.open)void load();else clear();});
    select.onchange=()=>void readBranch();
    add.onclick=()=>{if(busy||draft.length>=64)return;draft.at(-1).upper="";draft.push({upper:null,rate:""});edit();render();};
    remove.onclick=()=>{if(busy||draft.length<=1)return;draft.pop();draft.at(-1).upper=null;edit();render();};
    form.onsubmit=async e=>{
        e.preventDefault();if(busy||form.hidden||revision===null||!confirm.checked||!branches.has(select.value))return;
        const bands=serialize();if(!bands){status.textContent="سقف‌های پیوسته و درصدهای معتبر را بررسی کنید.";return;}
        const body={expectedRevision:revision,bands},key=JSON.stringify(body),requestId=retry?.key===key?retry.id:crypto.randomUUID();
        retry={key,id:requestId};const branch=select.value,g=begin();status.textContent="در حال ذخیرهٔ نسخهٔ جدید…";
        try{
            const r=await fetch(endpoint+"/"+branch,{method:"POST",cache:"no-store",credentials:"same-origin",mode:"same-origin",redirect:"error",
                headers:{"Content-Type":"application/json"},signal:controller.signal,body:JSON.stringify({requestId,...body})});
            if(!live(g))return;
            if([401,403,404].includes(r.status)){denied(g);return;}
            if(r.status===409){await readBranch("پلکان تغییر کرده است. نسخهٔ تازه را دوباره بررسی کنید.");return;}
            if(!r.ok)throw Error();
            const d=await r.json();if(!live(g))return;
            if(r.status!==200||typeof d?.scheduleId!=="string"||!guid.test(d.scheduleId)||d.revision!==revision+1||typeof d.replay!=="boolean")throw Error();
            await readBranch("نسخهٔ جدید ثبت شد. سفارش‌های قبلی تغییر نکرده‌اند.");
        }catch{if(live(g))status.textContent="نتیجه تأیید نشد. برای بررسی همان درخواست، دوباره ذخیره را بزنید.";}
        finally{if(live(g))lock(false);}
    };
    const observer=new MutationObserver(()=>{if(account.hidden){details.open=false;clear();}});
    observer.observe(account,{attributes:true,attributeFilter:["hidden"]});
    window.addEventListener("pagehide",clear);
    return ()=>{active=false;observer.disconnect();window.removeEventListener("pagehide",clear);clear();details.remove();};
}
const account=document.getElementById("portal-account"),role=document.body.dataset.role;
if(document.body.dataset.commissionPolicyEditor==="true"&&account&&["manager","marketer"].includes(role)){
    let dispose;const sync=()=>{if(account.hidden){dispose?.();dispose=undefined;}else dispose??=mountCommissionPolicyEditor(account,role);};
    new MutationObserver(sync).observe(account,{attributes:true,attributeFilter:["hidden"]});sync();
}
