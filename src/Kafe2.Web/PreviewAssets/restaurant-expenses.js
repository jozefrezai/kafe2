const form=document.querySelector('#expense-form');
const card=document.querySelector('#expense-manual');
const list=document.querySelector('#expense-list');
const status=document.querySelector('#expense-status');
const refresh=document.querySelector('#expense-refresh');
const submit=form.querySelector('button');
const path='/restaurant-expenses/data';
const date=new Intl.DateTimeFormat('fa-IR',{dateStyle:'medium',timeStyle:'short',timeZone:'UTC'});
const fa=new Intl.NumberFormat('fa-IR');
const f=form.elements;
let busy=false,version=0,prior=null;
const review=document.querySelector('#expense-review');
let selectedReview=null;
const labels={pending:'در انتظار تأیید',approved:'تأییدشده',rejected:'ردشده',posted:'در دفتر مالی'};
function money(value){
    const signed=BigInt(value),abs=signed<0n?-signed:signed,rest=abs%10n;
    return (signed<0n?'منفی ':'')+fa.format(abs/10n)+' تومان'+(rest?' و '+fa.format(rest)+' ریال':'');
}
function options(control,data,placeholder){
    const selected=control.value;
    control.replaceChildren(new Option(placeholder,''));
    for(const row of data)control.add(new Option(row.name,row.id));
    if(data.some(row=>row.id===selected))control.value=selected;
}
async function load(message=null){
    const seq=++version;
    list.replaceChildren();
    refresh.disabled=true;
    status.textContent=message??'در حال دریافت فهرست…';
    try{
        const res=await fetch(path,{cache:'no-store',signal:AbortSignal.timeout(8000)});
        if(!res.ok)throw Error('not_available');
        const workspace=await res.json();
        if(seq!==version)return;
        card.hidden=!workspace.canRecord;
        if(!workspace.canRecord){form.reset();prior=null;}
        options(f.category,workspace.categories,'انتخاب دستهٔ هزینه');
        options(f.costCenter,workspace.costCenters,'انتخاب مرکز هزینه');
        submit.disabled=!workspace.categories.length||!workspace.costCenters.length;
        const fragment=document.createDocumentFragment();
        for(const row of workspace.recent){
            if(!Object.hasOwn(labels,row.status)||!['manual','automatic'].includes(row.source)||
                !/^-?\d{1,20}$/.test(row.signedRial)||!row.localOccurrence)throw Error('invalid_row');
            const item=document.createElement('li'),heading=document.createElement('strong'),meta=document.createElement('p');
            heading.textContent=row.category+' · '+money(row.signedRial);
            meta.textContent=(row.source==='automatic'?'خودکار':'دستی')+' · '+labels[row.status]+' · '+
                row.costCenter+' · '+date.format(new Date(row.localOccurrence+'Z'))+' به وقت شعبه';
            item.append(heading,meta);
            if(row.source==='manual' && row.status==='pending' && /^[a-f0-9-]{36}$/i.test(row.reviewItem??'')){
                const open=document.createElement('button');
                open.type='button';open.textContent='بررسی هزینه';open.addEventListener('click',()=>{
                    if(busy)return;
                    selectedReview=row.reviewItem;
                    document.querySelector('#expense-review-detail').textContent=heading.textContent+' · '+row.costCenter;
                    review.returnValue='';review.showModal();
                });
                item.append(open);
            }
            fragment.append(item);
        }
        list.replaceChildren(fragment);
        status.textContent=message??(workspace.recent.length?'آخرین ردیف‌های قابل مشاهده':'هنوز هزینه‌ای برای نمایش نیست.');
    }catch{
        if(seq!==version)return;
        card.hidden=true;form.reset();prior=null;
        status.textContent='فهرست هزینه‌ها در دسترس نیست یا دسترسی شما تغییر کرده است.';
    }finally{if(seq===version)refresh.disabled=false;}
}
refresh.addEventListener('click',()=>{if(!busy)void load();});
window.addEventListener('pageshow',()=>void load());
window.addEventListener('pagehide',()=>{
    selectedReview=null;version++;card.hidden=true;form.reset();prior=null;list.replaceChildren();status.textContent='';
});
review.addEventListener('close',async ()=>{
    const item=selectedReview,decision=review.returnValue;
    selectedReview=null;
    if(busy||!item||!['approve','reject'].includes(decision))return;
    busy=true;submit.disabled=refresh.disabled=true;
    const seq=version;
    let message;
    try{
        const res=await fetch(path+'/review',{method:'POST',cache:'no-store',signal:AbortSignal.timeout(12000),
            headers:{'Content-Type':'application/json'},body:JSON.stringify({item,decision})});
        message=res.ok?(decision==='approve'?'هزینه تأیید شد.':'هزینه رد شد.'):'نتیجهٔ ثبت بررسی را از فهرست تازه بررسی کنید.';
    }catch{message='وضعیت بررسی مشخص نیست؛ فهرست را دوباره بررسی کنید.';}
    finally{busy=false;submit.disabled=refresh.disabled=false;}
    if(seq===version)await load(message);
});
form.addEventListener('submit',async event=>{
    event.preventDefault();
    if(busy||card.hidden||!form.reportValidity())return;
    const rial=f.toman.valueAsNumber*10+f.remainder.valueAsNumber;
    if(!Number.isSafeInteger(rial)||rial<=0||rial>1000000000000){status.textContent='مبلغ معتبر وارد کنید.';return;}
    const input={category:f.category.value,costCenter:f.costCenter.value,localOccurrence:f.when.value,rial};
    const fingerprint=JSON.stringify(input);
    if(prior?.fingerprint!==fingerprint)prior={fingerprint,key:crypto.randomUUID()};
    busy=true;submit.disabled=refresh.disabled=true;
    const seen=version;
    let message=null;
    try{
        const res=await fetch(path,{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},
            body:JSON.stringify({requestKey:prior.key,...input}),signal:AbortSignal.timeout(12000)});
        if(seen!==version)return;
        if(res.status===201||res.status===200){
            message=res.status===201?'هزینه برای بررسی ثبت شد.':'این هزینه قبلاً ثبت شده است.';
            form.reset();prior=null;
        }else if(res.status===409){
            const result=await res.json();
            status.textContent=result.code==='no_open_period'?'برای این تاریخ دورهٔ مالی باز نیست.':'این درخواست قبلاً با اطلاعات دیگری ثبت شده است.';
        }else if(res.status===422||res.status===400)status.textContent='مبلغ، تاریخ، دسته و مرکز هزینه را بررسی کنید.';
        else if(res.status===401||res.status===404){card.hidden=true;list.replaceChildren();form.reset();prior=null;
            status.textContent='دسترسی به ثبت هزینه در دسترس نیست.';}
        else throw Error('unavailable');
    }catch{if(seen===version)status.textContent='وضعیت ثبت مشخص نیست. فهرست را بررسی کنید یا همان درخواست را دوباره بفرستید.';}
    finally{busy=false;submit.disabled=refresh.disabled=false;}
    if(message)await load(message);
});
