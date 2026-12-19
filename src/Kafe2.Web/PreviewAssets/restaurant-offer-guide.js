import {makeOfferCards} from '/restaurant-offer-cards.mjs';
const endpoint = '/customer-plan/offer-guide';
const q = (name)=>document.querySelector('#offer-guide'+name);
const panel = q(''), results = q('-results'), status = q('-status'), form = q('-form'), submit = q('-submit');
const dialog = q('-review'), reviewStatus = q('-review-status'), reviewDetails = q('-review-details');
let busy = false;
let reviewRequest, visibleReceipt;
let confirming = false;
const confirmButton=q('-confirm'), closeReview=dialog.querySelector('[value="close"]');
function setReceipt(value) {
    visibleReceipt=typeof value==='string' && value.length>0 && value.length<=1024 ? value : undefined;
    confirmButton.hidden=!visibleReceipt;
}
dialog.addEventListener('cancel',e=>{ if(confirming) e.preventDefault(); });
confirmButton.addEventListener('click',async ()=>{
    if(confirming || !visibleReceipt) return;
    const receipt=visibleReceipt;
    confirming=true;
    closeReview.disabled=confirmButton.disabled=true;
    reviewStatus.textContent='در حال ثبت درخواست رزرو…';
    try {
        const response=await fetch(endpoint+'/confirm',{method:'POST',
            headers:{'Content-Type':'application/json'},body:JSON.stringify({receipt}),signal:AbortSignal.timeout(12000)});
        if(response.status===409) {
            setReceipt();
            reviewStatus.textContent='مبلغ یا اعتبار پیشنهاد تغییر کرده است. پنجره را ببندید و دوباره بازبینی کنید.';
            return;
        }
        if(response.status===401) {
            setReceipt();
            reviewStatus.textContent='نشست شما پایان یافته است. دوباره وارد حساب شوید.';
            return;
        }
        if(!response.ok) throw Error();
        const value=await response.json();
        if(value?.status!=='held') throw Error();
        setReceipt();
        reviewStatus.textContent='درخواست رزرو ثبت شد و میز موقتاً نگه داشته شد. مبلغی پرداخت نشده است.';
    } catch {
        reviewStatus.textContent='نتیجهٔ ثبت تأیید نشد. برای تلاش دوباره همین دکمه را بزنید.';
    } finally { confirming=false;closeReview.disabled=confirmButton.disabled=false; }
});
function paragraph(text) {
    const node=document.createElement('p');
    node.textContent=text;
    return node;
}
dialog.addEventListener('close',()=> {
    reviewRequest?.abort();
    reviewRequest=undefined;
    setReceipt();
    reviewDetails.replaceChildren();
});
async function review(card,query) {
    reviewRequest?.abort();
    const controller=new AbortController();
    reviewRequest=controller;
    setReceipt();
    reviewDetails.replaceChildren();
    reviewStatus.textContent='در حال بازبینی قیمت و ظرفیت…';
    if(!dialog.open) dialog.showModal();
    try {
        const response=await fetch(endpoint+'/recheck',{method:'POST',headers:{'Content-Type':'application/json'},
            body:JSON.stringify({...query,offerId:card.offerId}),signal:controller.signal});
        if(!dialog.open || reviewRequest!==controller) return;
        if(response.status===409) {
            reviewStatus.textContent='این پیشنهاد دیگر با همان شرایط در دسترس نیست. دوباره جست‌وجو کنید.';
            results.replaceChildren();
            status.textContent='برای قیمت و ظرفیت تازه دوباره جست‌وجو کنید.';
            return;
        }
        if(!response.ok) throw Error();
        const value=await response.json();
        if(!dialog.open || reviewRequest!==controller) return;
        const checked=makeOfferCards(value,value.timeZone);
        const current=checked?.cards?.[0];
        if(!current || current.offerId!==card.offerId) throw Error();
        reviewStatus.textContent=current.indicativePrice===card.indicativePrice ?
            'قیمت و ظرفیت دوباره بررسی شد. هنوز خریدی ثبت نشده است.' :
            'قیمت تغییر کرده است. مبلغ تازه را بخوانید؛ هنوز خریدی ثبت نشده است.';
        reviewDetails.append(paragraph(current.title),paragraph('زمان مراجعه: '+current.startsLabel),
            paragraph('قیمت فعلی: '+current.indicativePrice),paragraph('زمان بررسی: '+checked.checkedLabel),
            paragraph(current.capacityLabel),paragraph(current.disclaimer));
        setReceipt(value.reviewReceipt);
    } catch {
        if(dialog.open && reviewRequest===controller && !controller.signal.aborted)
            reviewStatus.textContent='بازبینی امکان‌پذیر نبود. هیچ خریدی ثبت نشد.';
    }
}
function render(model,query) {
    results.replaceChildren();
    if(model.state==='clarify') {
        status.textContent='تعداد نفر و سقف بودجه را مشخص کنید؛ مثلاً «برای دو نفر تا ۷۰۰ هزار تومان».';
        return;
    }
    if(model.state==='nothing_verified') {
        status.textContent='برای این زمان و بودجه پیشنهادی پیدا نشد. زمان یا بودجه را تغییر دهید.';
        return;
    }
    status.textContent='آخرین بررسی: '+model.checkedLabel;
    for(const card of model.cards) {
        const item=document.createElement('li');
        const title=document.createElement('h3');
        title.textContent=card.title;
        item.append(title,paragraph('زمان مراجعه: '+card.startsLabel),
            paragraph('قیمت برآوردی: '+card.indicativePrice+' · '+card.discountLabel+' تخفیف'),
            paragraph(card.capacityLabel),paragraph(card.disclaimer));
        const button=document.createElement('button');
        button.type='button';
        button.textContent='بازبینی پیش از خرید';
        button.addEventListener('click',()=>void review(card,query));
        item.append(button);
        results.append(item);
    }
}
async function init() {
    try {
        const response=await fetch(endpoint,{cache:'no-store'});
        if(!response.ok) return;
        const config=await response.json();
        if(typeof config.timeZone==='string' && config.timeZone) panel.hidden=false;
    } catch { /* Leave unavailable catalog hidden. */ }
}
form.addEventListener('submit',async event=>{
    event.preventDefault();
    if(busy) return;
    const fields=Object.fromEntries(new FormData(form));
    const query=Object.freeze({phrase:fields.phrase,visitLocal:fields.visitLocal,preferredCreditToman:Number(fields.preferredCreditToman)});
    results.replaceChildren();
    busy=true;
    submit.disabled=true;
    status.textContent='در حال بررسی قیمت و ظرفیت…';
    try {
        const response=await fetch(endpoint,{method:'POST',headers:{'Content-Type':'application/json'},
            body:JSON.stringify(query)});
        if(response.status===400) {
            status.textContent='تاریخ، ساعت و اعتبار خرید را بررسی کنید. ساعت به فاصله‌های ۱۵ دقیقه وارد شود.';
            return;
        }
        if(!response.ok) throw Error();
        const value=await response.json();
        const model=makeOfferCards(value,value.timeZone);
        if(!model) throw Error();
        render(model,query);
    } catch {
        status.textContent='بررسی پیشنهادها ممکن نشد. دوباره تلاش کنید.';
    } finally { submit.disabled=false;busy=false; }
});
void init();
const supportEndpoint = endpoint+'/support';
const supportOpen=q('-support-open'), support=q('-support'), supportForm=q('-support-form');
const supportMessage=q('-support-message'), supportStatus=q('-support-status'), supportSubmit=q('-support-send');
const supportClose=q('-support-close'), supportResult=q('-support-result');
let pendingSupport, sendingSupport=false;
supportOpen.addEventListener('click',()=>{
    supportStatus.textContent='';
    supportResult.textContent='';
    support.showModal();
});
supportClose.addEventListener('click',()=>{ if(!sendingSupport) support.close(); });
support.addEventListener('cancel',e=>{ if(sendingSupport) e.preventDefault(); });
supportForm.addEventListener('submit',async e=>{
    e.preventDefault();
    const message=supportMessage.value.trim();
    if(sendingSupport || !message) {
        if(!sendingSupport) supportStatus.textContent='پیام خود را بنویسید.';
        return;
    }
    if(!pendingSupport || pendingSupport.message!==message)
        pendingSupport=Object.freeze({requestKey:crypto.randomUUID(),message});
    sendingSupport=true;
    supportSubmit.disabled=supportClose.disabled=true;
    supportMessage.readOnly=true;
    supportStatus.textContent='در حال ثبت درخواست…';
    try {
        const response=await fetch(supportEndpoint,{method:'POST',
            headers:{'Content-Type':'application/json'},body:JSON.stringify(pendingSupport),
            signal:AbortSignal.timeout(12000)});
        if(response.status===401) {
            supportStatus.textContent='برای ارسال پیام، دوباره وارد حساب مشتری شوید.';
            return;
        }
        if(!response.ok) throw Error();
        pendingSupport=undefined;
        supportForm.reset();
        support.close();
        supportResult.textContent='پیام شما برای پشتیبانی ثبت شد.';
    } catch {
        supportStatus.textContent='ثبت پیام تأیید نشد. برای تلاش دوباره، همین پیام را ارسال کنید.';
    } finally {
        sendingSupport=false;
        supportSubmit.disabled=supportClose.disabled=false;
        supportMessage.readOnly=false;
    }
});
async function checkSupport() {
    try {
        supportOpen.hidden=(await fetch(supportEndpoint,{cache:'no-store'})).status!==204;
    } catch { supportOpen.hidden=true; }
}
void checkSupport();
