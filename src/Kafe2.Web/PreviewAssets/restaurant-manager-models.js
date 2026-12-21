const rows=document.querySelector('#model-usage-list');
const status=document.querySelector('#model-usage-status');
const refresh=document.querySelector('#model-usage-refresh');
const providers=new Map([['openai','OpenAI'],['gemini','Gemini'],['cloudflare-workers-ai','Cloudflare Workers AI'],
    ['nvidia','NVIDIA'],['openrouter','OpenRouter'],['ollama','Ollama']]);
const fa=new Intl.NumberFormat('fa-IR');
const dateFormat=new Intl.DateTimeFormat('fa-IR',{dateStyle:'long',timeZone:'UTC'});
let version=0;
function metric(node,label,value) {
    const key=document.createElement('dt'),text=document.createElement('dd');
    key.textContent=label;text.textContent=value;node.append(key,text);
}
function money(rial){
    const remainder=rial%10;
    return fa.format((rial-remainder)/10)+' تومان'+(remainder?' و '+fa.format(remainder)+' ریال':'');
}
async function load(){
    const request=++version;
    rows.replaceChildren();
    refresh.disabled=true;
    status.textContent='در حال دریافت گزارش…';
    try {
        const response=await fetch('/manager-models/usage',{cache:'no-store',signal:AbortSignal.timeout(8000)});
        if(!response.ok)throw Error('not_available');
        const result=await response.json();
        if(request!==version)return;
        if(result.mode!=='synthetic_only'||result.liveEnabled!==false||
            !/^\d{4}-\d{2}-\d{2}$/.test(result.utcDay)||!Array.isArray(result.usage)||
            result.usage.length>providers.size)throw Error('invalid_report');
        const day=new Date(result.utcDay+'T00:00:00Z');
        const list=document.createDocumentFragment(),seen=new Set();
        for(const row of result.usage){
            if(!providers.has(row.provider)||seen.has(row.provider)||
                [row.usedUnits,row.reservedUnits,row.simulatedSpentRial,row.simulatedReservedRial]
                .some(n=>!Number.isSafeInteger(n)||n<0))throw Error('invalid_total');
            seen.add(row.provider);
            const item=document.createElement('li'),heading=document.createElement('bdi'),details=document.createElement('dl');
            heading.textContent=providers.get(row.provider);
            metric(details,'واحد مصرف‌شده',fa.format(row.usedUnits));
            metric(details,'واحد رزروشده',fa.format(row.reservedUnits));
            metric(details,'هزینهٔ شبیه‌سازی‌شده',money(row.simulatedSpentRial));
            metric(details,'مبلغ رزروشده در شبیه‌سازی',money(row.simulatedReservedRial));
            item.append(heading,details);list.append(item);
        }
        status.textContent=dateFormat.format(day)+' به وقت جهانی'+(seen.size?'':'؛ برای این روز مصرفی ثبت نشده است.');
        rows.replaceChildren(list);
    }catch{
        if(request!==version)return;
        rows.replaceChildren();
        status.textContent='گزارش در دسترس نیست یا دسترسی شما تغییر کرده است.';
    }finally{
        if(request===version)refresh.disabled=false;
    }
}
refresh.addEventListener('click',()=>void load());
window.addEventListener('pagehide',()=>{version++;rows.replaceChildren();status.textContent='';});
window.addEventListener('pageshow',()=>void load());
document.addEventListener('visibilitychange',()=>{if(document.visibilityState==='visible')void load();});

const selected=document.querySelector('#model-config-provider');
const config=document.querySelector('#model-config-form');
const configStatus=document.querySelector('#model-config-status');
const reload=document.querySelector('#model-config-reload');
const submit=config.querySelector('button[type=submit]');
const fields=config.elements;
let revision=0,editSeq=0,activeProvider=null,saving=false;
const path=provider=>'/manager-models/drafts/'+encodeURIComponent(provider);

function clearConfig(){
    config.hidden=true;config.reset();revision=0;activeProvider=null;
}
async function loadConfig(){
    if(saving)return;
    const seq=++editSeq,provider=selected.value;
    clearConfig();
    configStatus.textContent='در حال خواندن تنظیمات…';
    try{
        const res=await fetch(path(provider),{cache:'no-store',signal:AbortSignal.timeout(8000)});
        if(!res.ok)throw Error('not_available');
        const result=await res.json();
        if(seq!==editSeq)return;
        if(result.liveEnabled!==false)throw Error('not_draft');
        if(result.locked){
            configStatus.textContent='این مسیر در فرایند دیگری در حال بررسی است و از این صفحه تغییر نمی‌کند.';
            return;
        }
        activeProvider=provider;
        const draft=result.draft;
        revision=draft?.revision??0;
        fields.model.value=draft?.model??'';
        fields.basePrompt.value=draft?.basePrompt??'';
        fields.dailyUnits.value=draft?.dailyUnits??'';
        for(const name of ['dailyRial','monthlyRial','perCallRial'])fields[name].value=draft?.[name]??0;
        config.hidden=false;
        configStatus.textContent=draft?'نسخهٔ '+fa.format(revision)+'، ذخیره شده ولی غیرفعال است.':'هنوز پیش‌نویسی برای این ارائه‌دهنده ثبت نشده است.';
    }catch{if(seq===editSeq)configStatus.textContent='تنظیمات در دسترس نیست یا دسترسی شما تغییر کرده است.';}
}
selected.addEventListener('change',()=>void loadConfig());
reload.addEventListener('click',()=>void loadConfig());
window.addEventListener('pageshow',()=>void loadConfig());
window.addEventListener('pagehide',()=>{editSeq++;clearConfig();configStatus.textContent='';});
config.addEventListener('submit',async event=>{
    event.preventDefault();
    if(saving||activeProvider!==selected.value||!config.reportValidity())return;
    const body={expectedRevision:revision,model:fields.model.value.trim(),basePrompt:fields.basePrompt.value,
        dailyUnits:fields.dailyUnits.valueAsNumber,dailyRial:fields.dailyRial.valueAsNumber,
        monthlyRial:fields.monthlyRial.valueAsNumber,perCallRial:fields.perCallRial.valueAsNumber};
    if(body.monthlyRial<body.dailyRial||body.dailyRial<body.perCallRial){
        configStatus.textContent='سقف ماهانه نباید کمتر از سقف روزانه باشد؛ سقف هر درخواست هم نباید از سقف روزانه بیشتر باشد.';
        return;
    }
    saving=true;
    selected.disabled=reload.disabled=submit.disabled=true;
    const seq=editSeq;
    let saved=false;
    try{
        const res=await fetch(path(activeProvider),{method:'POST',cache:'no-store',
            headers:{'Content-Type':'application/json'},body:JSON.stringify(body),signal:AbortSignal.timeout(12000)});
        if(seq!==editSeq)return;
        if(res.status===204)saved=true;
        else if(res.status===409)configStatus.textContent='نسخهٔ دیگری ثبت شده است. پیش از تلاش دوباره آخرین نسخه را بخوانید.';
        else if(res.status===422||res.status===413)configStatus.textContent='نام مدل، اندازهٔ متن و حدود بودجه را بررسی کنید.';
        else if(res.status===401||res.status===404){clearConfig();configStatus.textContent='دسترسی به این تنظیمات در دسترس نیست.';}
        else throw Error('unavailable');
    }catch{if(seq===editSeq)configStatus.textContent='وضعیت ذخیره قطعی نیست. آخرین نسخه را بخوانید.';}
    finally{saving=false;selected.disabled=reload.disabled=submit.disabled=false;}
    if(saved)await loadConfig();
});
