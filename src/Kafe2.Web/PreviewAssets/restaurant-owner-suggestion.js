const root=document.querySelector('#owner-suggestion');
const reason=document.querySelector('#owner-suggestion-reason');
const stats=document.querySelector('#owner-suggestion-stats');
const slot=document.querySelector('#owner-suggestion-slot');
const fa=new Intl.NumberFormat('fa-IR');
const percentage=new Intl.NumberFormat('fa-IR',{style:'percent',maximumFractionDigits:1});
const edit=document.querySelector('#owner-suggestion-edit');
const form=document.querySelector('#owner-suggestion-form');
const draft=document.querySelector('#owner-suggestion-draft');
const reject=document.querySelector('#owner-suggestion-reject');
const dialog=document.querySelector('#owner-suggestion-confirm');
const status=document.querySelector('#owner-suggestion-status');
const refresh=document.querySelector('#owner-suggestion-refresh');
const path='/plan-editor/quiet-suggestion';
const {ends,discount,quota}=form.elements;
let targetKey=null,busy=false;
function clearView() {
    targetKey=null;
    for(const node of [edit,form,draft,reject]) node.hidden=true;
    slot.textContent=reason.textContent=stats.textContent=draft.textContent='';
}
async function load() {
    try {
        const response=await fetch(path,{cache:'no-store'});
        if(!response.ok) return false;
        const data=await response.json();
        if(!/^\d{4}-\d{2}-\d{2}$/.test(data.localDate) || !/^\d{2}:\d{2}:\d{2}$/.test(data.localStart) ||
            !Number.isInteger(data.sampleCount) || data.sampleCount<0 || data.sampleCount>90) return;
        const date=new Date(data.localDate+'T'+data.localStart+'Z');
        if(!Number.isFinite(date.getTime())) return;
        const labels={
            candidate:'در بازه‌های مشابه، صندلی‌های خالی وجود داشته و تقاضا هم ثبت شده است.',
            insufficient_history:'برای پیشنهاد این بازه هنوز دادهٔ کافی از روزهای مشابه وجود ندارد.',
            likely_busy:'در بازه‌های مشابه، سالن معمولاً شلوغ بوده است.',
            no_demand:'برای این بازه در روزهای مشابه نشانهٔ کافی از تقاضا دیده نشد.'
        };
        if(!Object.hasOwn(labels,data.decision)) return;
        slot.textContent=new Intl.DateTimeFormat('fa-IR',{dateStyle:'medium',timeStyle:'short',timeZone:'UTC'}).format(date)+'، به وقت شعبه';
        reason.textContent=labels[data.decision];
        stats.textContent=fa.format(data.sampleCount)+' بازهٔ مشابه';
        if(typeof data.occupancyRate==='number' && data.occupancyRate>=0 && data.occupancyRate<=1)
            stats.textContent+=' · اشغال صندلی‌ها: '+percentage.format(data.occupancyRate);
        if(Number.isFinite(data.medianDemand) && data.medianDemand>=0)
            stats.textContent+=' · میانهٔ درخواست‌ها: '+fa.format(data.medianDemand);
        if(!/^[a-f0-9-]{36}$/i.test(data.targetKey))return false;
        targetKey=data.targetKey;
        if(!data.draft && data.decision==='candidate'){
            discount.min=String(data.minimumBasisPoints/100);
            discount.max=String(data.maximumBasisPoints/100);
            edit.hidden=false;
        }else if(data.draft){
            const item=data.draft;
            const labels={pending:'پیش‌نویس ذخیره شد؛ هنوز منتشر نشده است.',
                rejected:'پیش‌نویس رد شده و منتشر نشده است.',reviewed:'پیش‌نویس از مرحلهٔ بررسی اولیه عبور کرده است.'};
            const [h,m]=item.localEnd.slice(0,5).split(':').map(Number);
            draft.textContent=labels[item.status]+' پایان '+new Intl.DateTimeFormat('fa-IR',
                {timeStyle:'short',timeZone:'UTC'}).format(new Date(Date.UTC(2020,0,1,h,m)))+
                ' · تخفیف '+fa.format(item.basisPoints/100)+'٪ · ظرفیت '+fa.format(item.quota);
            draft.hidden=false;
            reject.hidden=item.status!=='pending';
        }
        root.hidden=false;
        refresh.hidden=true;
        return true;
    } catch { return false; }
}
async function write(segment,payload) {
    if(busy || !targetKey) return;
    busy=true;
    form.querySelector('button[type=submit]').disabled=true;
    reject.disabled=true;
    try {
        const response=await fetch(path+'/'+segment,{method:'POST',cache:'no-store',
            headers:{'Content-Type':'application/json'},body:JSON.stringify({targetKey,...payload})});
        if(response.status===422){
            status.textContent='ساعت پایان باید ۱۵ تا ۱۲۰ دقیقه بعد از شروع باشد. درصد و ظرفیت را هم بررسی کنید.';
            ends.focus();
            return;
        }
        if(!response.ok && response.status!==409) throw Error('write');
        clearView();
        status.textContent=response.status===409?'وضعیت پیشنهاد تغییر کرده است.':'';
        if(!await load()) throw Error('reload');
        (draft.hidden?edit:draft).focus();
    } catch {
        clearView();
        status.textContent='وضعیت ثبت مشخص نیست. پیش از تلاش دوباره، وضعیت را بررسی کنید.';
        refresh.hidden=false;
        refresh.focus();
    } finally {
        busy=false;
        form.querySelector('button[type=submit]').disabled=false;
        reject.disabled=false;
    }
}
edit.addEventListener('click',()=>{form.hidden=false;edit.hidden=true;status.textContent='';ends.focus();});
document.querySelector('#owner-suggestion-cancel').addEventListener('click',()=>{
    if(busy)return;
    form.reset();form.hidden=true;edit.hidden=false;status.textContent='تغییری ذخیره نشد.';edit.focus();
});
form.addEventListener('submit',event=>{
    event.preventDefault();
    if(!form.reportValidity() || !/^\d\d:\d\d$/.test(ends.value)) return;
    void write('draft',{endsAtLocal:ends.value+':00',basisPoints:Math.round(discount.valueAsNumber*100),quota:quota.valueAsNumber});
});
reject.addEventListener('click',()=>{dialog.returnValue='';dialog.showModal();});
dialog.addEventListener('close',()=>{if(dialog.returnValue==='reject')void write('reject',{});});
refresh.addEventListener('click',async ()=>{
    if(busy)return;
    status.textContent='';
    if(!await load())status.textContent='وضعیت پیشنهاد در دسترس نیست.';
});
void load();
