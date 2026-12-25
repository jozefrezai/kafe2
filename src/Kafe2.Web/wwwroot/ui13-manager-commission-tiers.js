const endpoint="/ui13/organization/manager/commission-tiers", id="manager-commission-tiers";
const number=new Intl.NumberFormat("fa-IR");
const utc=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{timeZone:"Asia/Tehran",dateStyle:"medium",timeStyle:"short"});
const guid=/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i, rial=/^(?:0|[1-9]\d{0,18})$/, maxRial=9223372036854775807n;
const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&
    Object.keys(value).length===keys.length&&keys.every(key=>Object.hasOwn(value,key));
const validGuid=value=>typeof value==="string"&&guid.test(value)&&!/^[0-]+$/.test(value);
function validDirectory(data){
    if(!exact(data,["branches","truncated"])||!Array.isArray(data.branches)||data.branches.length>100||
        typeof data.truncated!=="boolean"||data.truncated&&data.branches.length!==100)return false;
    const ids=new Set();
    return data.branches.every(row=>{
        if(!exact(row,["id","name"])||!validGuid(row.id)||typeof row.name!=="string"||!row.name.trim()||row.name.length>160)return false;
        const id=row.id.toLowerCase();if(ids.has(id))return false;ids.add(id);return true;
    });
}
const messages={
    unconfigured:"در این لحظه پلکان فعالی تنظیم نشده است.",
    conflict:"بازه‌های اعتبار پلکان روی هم افتاده‌اند و نرخ فعلی قابل نمایش نیست.",
    invalid:"پلکان ثبت شده کامل یا معتبر نیست و نرخ فعلی قابل نمایش نیست.",
    unavailable:"نمایش کامل پلکان فعلاً ممکن نیست؛ نرخ پیش‌فرضی اعمال یا نمایش داده نشده است."
};
function el(tag,props={},text=""){
    const node=document.createElement(tag);for(const [k,v] of Object.entries(props))node.setAttribute(k,v);
    if(text)node.textContent=text;return node;
}
// Mirror the server's ordered full-order schedule contract before displaying financial rates.
function validBands(bands){
    if(!Array.isArray(bands)||bands.length<1||bands.length>64)return false;
    let next=0n;
    for(let i=0;i<bands.length;i++){
        const b=bands[i],last=i===bands.length-1;
        if(!exact(b,["minimumRialInclusive","maximumRialInclusive","rateBasisPoints"])||typeof b.minimumRialInclusive!=="string"||!rial.test(b.minimumRialInclusive)||
            !Number.isInteger(b.rateBasisPoints)||b.rateBasisPoints<0||b.rateBasisPoints>10000)return false;
        const from=BigInt(b.minimumRialInclusive);
        if(from!==next||from>maxRial)return false;
        if(last)return b.maximumRialInclusive===null;
        if(typeof b.maximumRialInclusive!=="string"||!rial.test(b.maximumRialInclusive))return false;
        const through=BigInt(b.maximumRialInclusive);
        if(through<from||through>=maxRial)return false;
        next=through+1n;
    }
    return false;
}
function exactUtc(value){
    if(typeof value!=="string")return null;
    const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d{1,7})?(?:Z|\+00:00)$/.exec(value);
    if(!m||m[1]==="0000")return null;
    const d=new Date(value);
    if(!Number.isFinite(d.getTime())||d.getUTCFullYear()!==Number(m[1])||d.getUTCMonth()+1!==Number(m[2])||
        d.getUTCDate()!==Number(m[3])||d.getUTCHours()!==Number(m[4])||d.getUTCMinutes()!==Number(m[5])||
        d.getUTCSeconds()!==Number(m[6]))return null;
    return d;
}
function toman(value){
    const n=BigInt(value),p=n%10n;
    return number.format(n/10n)+(p?"٫"+number.format(p):"");
}
export function mount(account,onUnauthorized){
    if(!account||document.body.dataset.role!=="manager")return;
    const nav=el("nav",{"aria-label":"پلکان کارمزد شعبه‌ها"});
    const open=el("button",{id:id+"-open",type:"button",class:"secondary","aria-controls":id+"-panel","aria-expanded":"false"},"پلکان کارمزد شعبه‌ها");
    const panel=el("section",{id:id+"-panel",hidden:"","aria-labelledby":id+"-title"});
    const heading=el("h3",{id:id+"-title",tabindex:"-1"},"پلکان فعال کارمزد شعبه‌ها");
    const branch=el("select",{id:id+"-branch"}),note=el("p",{id:id+"-note",role:"status"}),status=el("p",{id:id+"-status",role:"status"});
    const searchForm=el("form"), search=el("input",{id:id+"-search",type:"search",maxlength:"80",autocomplete:"off",dir:"auto","aria-describedby":id+"-note"});
    const submit=el("button",{type:"submit",class:"secondary"},"جست‌وجو");
    searchForm.append(el("label",{for:search.id},"جست‌وجوی نام شعبه"),search,submit);
    const table=el("table",{id:id+"-table",hidden:"","aria-label":"پلکان کارمزد روی کل مبلغ خالص سفارش"});
    const header=el("tr"),thead=el("thead"),rows=el("tbody");
    for(const x of ["از (تومان، شامل)","تا (تومان، شامل)","نرخ کارمزد"])
        header.append(el("th",{scope:"col"},x));
    thead.append(header);table.append(thead,rows);
    nav.append(open);
    panel.append(heading,el("p",{},"این جدول فقط نرخ تنظیم‌شده بر مبنای کل مبلغ خالص سفارشِ تکمیل‌شده را نشان می‌دهد، نه درآمد یا مبلغ کارمزد."),
        searchForm,el("label",{for:id+"-branch"},"شعبه را انتخاب کنید"),branch,note,status,table);
    let list=[],truncated=false,epoch=0,controller,pageHidden=false;
    const eligible=()=>!pageHidden&&!document.hidden&&!account.hidden&&document.body.dataset.role==="manager";
    function interrupt(){epoch++;controller?.abort();}
    function clear(){rows.replaceChildren();table.hidden=true;status.textContent="";}
    function hide(){
        const focused=nav.contains(document.activeElement)||panel.contains(document.activeElement);
        interrupt();clear();nav.remove();panel.remove();panel.hidden=true;open.setAttribute("aria-expanded","false");
        list=[];search.value="";branch.replaceChildren();note.textContent="";
        if(focused&&eligible())account.querySelector("#portal-logout")?.focus();
    }
    function newRequest(){interrupt();controller=new AbortController();return [epoch,controller.signal];}
    const current=(token)=>token===epoch&&eligible();
    function responseDenied(r){
        if(r.status===401){hide();onUnauthorized();return true;}
        if(r.status===403){hide();return true;}
        return false;
    }
    async function readList(apply=false){
        if(!eligible()){hide();return false;}
        if(!apply)hide();
        else if(!nav.isConnected||!panel.isConnected||panel.hidden)return false;
        const draft=search.value, query=draft.trim();
        if(apply){
            clear();list=[];branch.replaceChildren();branch.disabled=true;
            note.textContent="در حال جست‌وجوی شعبه‌ها.";
        }
        const [token,signal]=newRequest();
        try{
            const url=apply&&query ? endpoint+"?"+new URLSearchParams({q:query}) : endpoint;
            const r=await fetch(url,{cache:"no-store",mode:"same-origin",redirect:"error",signal});
            if(!current(token)||responseDenied(r))return false;
            if(r.status!==200||r.redirected)throw Error();
            const data=await r.json();
            if(!current(token)||(apply&&(panel.hidden||search.value!==draft)))return false;
            if(!validDirectory(data)||!apply&&data.branches.length===0)throw Error();
            list=data.branches;truncated=data.truncated;
            if(!nav.isConnected)account.append(nav,panel);
            if(apply){
                branch.replaceChildren(el("option",{value:""},"انتخاب شعبه"),...list.map(x=>el("option",{value:x.id},x.name)));
                branch.disabled=list.length===0;
                note.textContent=truncated?"فقط ۱۰۰ شعبهٔ اول نمایش داده می‌شود. نام دقیق‌تری جست‌وجو کنید."
                    :list.length===0?"شعبه‌ای با این نام در محدودهٔ شما پیدا نشد.":"";
            }
            return true;
        }catch{if(current(token)){if(!apply)hide();else if(!panel.hidden){note.textContent="";status.textContent="فهرست شعبه‌ها دریافت نشد؛ دوباره تلاش کنید.";}}return false;}
    }
    async function readBranch(){
        if(!eligible()||!nav.isConnected||!panel.isConnected||panel.hidden){hide();return;}
        const selected=branch.value;
        const [token,signal]=newRequest();clear();
        if(!list.some(x=>x.id===selected))return;
        status.textContent="در حال دریافت پلکان…";
        try{
            const r=await fetch(endpoint+"/"+selected,{cache:"no-store",mode:"same-origin",redirect:"error",signal});
            if(!current(token)||responseDenied(r))return;
            if(r.status===404){status.textContent="شعبه برای این حساب در دسترس نیست.";return;}
            if(r.status!==200||r.redirected)throw Error();
            const data=await r.json();
            if(!current(token)||branch.value!==selected||panel.hidden)return;
            // Bind the response to the selected branch, and refuse a renamed/stale selector.
            const expected=list.find(item=>item.id===selected);
            if(!exact(data,["branchId","branchName","asOfUtc","status","bands"])||!expected||!validGuid(data.branchId)||data.branchId.toLowerCase()!==selected.toLowerCase()||
                data.branchName!==expected.name)throw Error();
            const time=exactUtc(data.asOfUtc);
            if(!time)throw Error();
            if(Object.hasOwn(messages,data.status)&&data.bands===null){status.textContent=messages[data.status];return;}
            if(data.status!=="configured"||!validBands(data.bands))throw Error();
            for(const band of data.bands){
                const row=el("tr");
                row.append(el("td",{},toman(band.minimumRialInclusive)),el("td",{},band.maximumRialInclusive===null?"بدون سقف":toman(band.maximumRialInclusive)),
                    el("td",{},number.format(band.rateBasisPoints/100)+"٪"));
                rows.append(row);
            }
            table.hidden=false;status.textContent="زمان بررسی: "+utc.format(time);
        }catch{if(current(token)&&!panel.hidden){clear();status.textContent="پلکان دریافت نشد؛ دوباره شعبه را انتخاب کنید.";}}
    }
    open.addEventListener("click",async()=>{
        if(!eligible()||!nav.isConnected){hide();return;}
        if(!panel.hidden){interrupt();clear();panel.hidden=true;open.setAttribute("aria-expanded","false");open.focus();return;}
        panel.hidden=false;open.setAttribute("aria-expanded","true");heading.focus();clear();branch.disabled=true;
        search.value="";
        await readList(true);
    });
    searchForm.addEventListener("submit",event=>{event.preventDefault();void readList(true);});
    search.addEventListener("input",()=>{
        interrupt();clear();list=[];branch.replaceChildren();branch.disabled=true;note.textContent="";
    });
    branch.addEventListener("change",()=>void readBranch());
    const reevaluate=()=>void readList();
    new MutationObserver(reevaluate).observe(account,{attributes:true,attributeFilter:["hidden"]});
    new MutationObserver(reevaluate).observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    document.addEventListener("visibilitychange",reevaluate);
    window.addEventListener("pagehide",()=>{pageHidden=true;hide();});
    window.addEventListener("pageshow",()=>{pageHidden=false;reevaluate();});
    void readList();
}
