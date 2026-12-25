"use strict";
const by = id => document.getElementById(id);
const fa = new Intl.NumberFormat("fa-IR");
const loc = {center:[28.968,50.84],north:[28.978,50.838],coast:[28.968,50.825]};
const svg = "http://www.w3.org/2000/svg";
const g = by("markers"), results = by("results"), panel = by("panel"), status = by("status");
let selected = null, chosen = null, origin = null, nonce = 0, detailNonce = 0, visitDay = "";
// Keep scroll position and explicit recent search terms only in page memory; no storage or location persistence.
let listReturnScroll=null,listReturnFocus=null;
let auth = false, challenge = null, challengeAccount = null, attempt = null, purchaseToken = null, sessionLoaded = false;
let timer = null, expiresAt = 0, pendingPayment=null, walletOnly=false, pendingQuote=null, paymentRevision=0;
const previewApi = "/api/discovery/preview";

let bookingView="current", recentBookingId=null, accountTarget=null, customerReadRevision=0, customerSessionEpoch=0;
const bookingDate=new Intl.DateTimeFormat("fa-IR",{timeZone:"Asia/Tehran",year:"numeric",month:"long",day:"numeric",hour:"2-digit",minute:"2-digit"});
function showBookings(mode){
    bookingView=mode==="history"?"history":"current";
    for(const name of ["current","history"]){
        by("booking-tab-"+name).setAttribute("aria-pressed",String(name===bookingView));
        by("booking-list-"+name).hidden=name!==bookingView;
    }
}
function bookingGroup(order,asOf){
    if(["Expired","Cancelled","Transferred","NoShow","Completed"].includes(order.state))return "history";
    if(order.state==="Held"&&order.holdExpiresUtc&&asOf>=Date.parse(order.holdExpiresUtc))return "history";
    if(order.state==="Confirmed"&&order.blocksUntilUtc&&asOf>=Date.parse(order.blocksUntilUtc))return "history";
    if(order.state==="Arrived"&&order.invoice?.state==="Accepted")return "history";
    return "current";
}
const selectedBookingCard=id=>id?[...by("my-orders").querySelectorAll("[data-booking-id]")].find(node=>node.dataset.bookingId===id):null;
function scrollBookings(id){
    const card=selectedBookingCard(id);
    if(card){showBookings(card.dataset.bookingGroup);card.scrollIntoView({block:"start"});card.focus({preventScroll:true});}
    else {by("my-orders").scrollIntoView({block:"start"});by("bookings-title").focus({preventScroll:true});}
}
for(const name of ["current","history"])by("booking-tab-"+name).addEventListener("click",()=>showBookings(name));

function setSession(yes) {
    const next=!!yes;
    if(auth!==next)customerSessionEpoch++;
    auth=next; by("purchase-auth").hidden=auth; by("start-auth").hidden=auth; by("start-purchase").hidden=!auth;
    by("end-session").hidden=!auth;
    by("customer-panel").hidden=!auth;by("favorite-action").hidden=!auth;
    by("accept-transfer").hidden=!auth;by("account-choice").disabled=auth;by("wallet-use").hidden=!auth;
    if(auth){by("test-code-group").hidden=true;}
    else {
        customerReadRevision++;
        by("customer-panel").open=false;
        showBookings("current");
        for(const id of ["booking-list-current","booking-list-history","my-favorites","my-tickets","my-devices"])by(id).replaceChildren();
        for(const id of ["display-name","ticket-subject","ticket-message","transfer-code","device-label","test-code"])by(id).value="";
        by("my-wallet").textContent="";by("customer-status").textContent="";favoriteBranchIds=new Set();
        by("wallet-request").value="0";by("wallet-request").max="0";by("wallet-limit").textContent="";
        challenge=null;challengeAccount=null;by("test-code-group").hidden=true;by("test-auth-status").textContent="";
        resetPayment();
    }
}
let favoriteBranchIds=new Set();
function updateFavoriteLabel(){
    by("favorite-action").textContent=chosen&&favoriteBranchIds.has(chosen.branchId)?"حذف از علاقه‌مندی‌ها":"افزودن به علاقه‌مندی‌ها";
}
async function refreshCustomer(){
    if(!auth)return;
    const read=++customerReadRevision;const [r,profile]=await Promise.all([request("/customer"),request("/profile")]);if(!auth||read!==customerReadRevision)return;
    by("display-name").value=profile.displayName??"";
    const devices=by("my-devices");devices.replaceChildren();
    for(const entry of profile.devices){
        const row=el("li",entry.label+(entry.current?" · این نشست":""));
        const revoke=el("button",entry.current?"خروج از این نشست":"لغو دسترسی این نشست","secondary");
        revoke.addEventListener("click",async()=>{
            revoke.disabled=true;
            try{
                const r=await request("/session-revoke",{sessionId:entry.id});setSession(r.signedIn);
                if(r.signedIn)await refreshCustomer();else resetPayment();
            }catch(e){by("customer-status").textContent=e.message;}finally{revoke.disabled=false;}
        });
        row.append(revoke);devices.append(row);
    }
    const status={Confirmed:"قطعی",Held:"در انتظار پرداخت",Expired:"منقضی",Arrived:"حضور ثبت شد",
        Cancelled:"لغوشده",Transferred:"منتقل‌شده",NoShow:"عدم مراجعه"};
    const groups={current:by("booking-list-current"),history:by("booking-list-history")};
    const counts={current:0,history:0};
    for(const list of Object.values(groups))list.replaceChildren();
    const asOf=Date.parse(r.asOfUtc);
    for(const o of r.orders){
        const group=bookingGroup(o,asOf);
        counts[group]++;
        const item=el("li","","booking-card");
        item.dataset.bookingId=o.bookingId;item.dataset.bookingGroup=group;item.tabIndex=-1;
        const header=el("div","","booking-card-top");
        const state=(group==="history"&&o.state==="Held")?"منقضی":(group==="history"&&o.state==="Confirmed")?"پایان بازهٔ رزرو":(group==="history"&&o.state==="Arrived")?"انجام‌شده":(status[o.state]||"در حال بررسی");
        const badge=el("span",state,"booking-state");badge.dataset.state=o.state;
        header.append(el("strong",o.name),badge);
        item.append(header,el("p",bookingDate.format(new Date(o.startsUtc))+" · "+fa.format(o.partySize)+" نفر","booking-meta"));
        if(o.paidRial!=null)item.append(el("small","مبلغ سفارش: "+fa.format(o.paidRial/10)+" تومان","booking-money"));
        const actions=document.createElement("details");actions.className="booking-actions";
        actions.append(el("summary","جزئیات و مدیریت رزرو"));
        const action=(title,run)=>{
            const button=el("button",title,"secondary");button.type="button";
            button.addEventListener("click",async()=>{
                button.disabled=true;
                try{await run();}catch(e){by("customer-status").textContent=e.message;}finally{button.disabled=false;}
            });
            actions.append(button);
        };
        if(o.state==="Confirmed"&&group==="current")action("نمایش کد حضور تازه",async()=>{
            const r=await request("/pin",{bookingId:o.bookingId});
            by("customer-status").textContent="کد حضور فقط برای استفاده در این دمو: "+r.pin;
            actions.querySelector(".visit-qr")?.remove();
            const card=el("div","","visit-qr"), image=document.createElement("img");
            image.src="data:image/png;base64,"+r.qrPng;image.width=168;image.height=168;image.alt="کد QR حضور";
            const text=document.createElement("input");text.value=r.qr;text.readOnly=true;text.dir="ltr";
            text.setAttribute("aria-label","متن QR برای کافه‌دار");
            card.append(image,text);actions.append(card);
        });
        if(o.state==="Confirmed"&&group==="current"){
            action("در مسیرم",async()=>{
                await request("/on-my-way",{bookingId:o.bookingId});
                by("customer-status").textContent="به کافه اطلاع دادید در مسیر هستید؛ موقعیت مکانی ارسال نشد.";
            });
            const clock=document.createElement("input");clock.type="time";clock.setAttribute("aria-label","ساعت تازه در همان روز");
            const offerFlag=el("label"," استفاده از پیشنهاد فعال جدید");
            const useNew=document.createElement("input");useNew.type="checkbox";offerFlag.prepend(useNew);
            actions.append(clock,offerFlag);
            action("تغییر ساعت رزرو",async()=>{
                if(!clock.value)throw new Error("ساعت جدید را وارد کنید.");
                const r=await request("/change-time",{requestId:crypto.randomUUID(),bookingId:o.bookingId,time:clock.value,
                    useCurrentOffer:useNew.checked});
                if(!r.quote){await refreshCustomer();by("customer-status").textContent="ساعت رزرو تغییر کرد.";return;}
                actions.querySelector(".move-difference")?.remove();
                const box=el("div","","move-difference");
                box.append(el("p","رزرو قبلی تا تأیید اختلاف حفظ می‌شود. "+
                    (r.differenceRial<0?"برگشت به کیف پول: ":"مبلغ اضافه: ")+fa.format(Math.abs(r.differenceRial)/10)+" تومان."));
                const choice=(title,bank)=>{
                    const control=el("button",title,"secondary");control.type="button";box.append(control);
                    control.addEventListener("click",async()=>{
                        control.disabled=true;
                        try{
                            const x=await request("/confirm-change-time",{bookingId:o.bookingId,requestId:r.requestId,
                                differenceRial:r.differenceRial,bank});
                            if(x.pending){
                                const pay=el("button","تأیید اختلاف بدون کسر مبلغ","secondary");pay.type="button";box.append(pay);
                                pay.addEventListener("click",async()=>{
                                    pay.disabled=true;
                                    try{
                                        const y=await request("/change-time-receipt",{attemptId:x.attemptId});
                                        await refreshCustomer();by("customer-status").textContent=y.moved?
                                            "اختلاف بدون کسر مبلغ تأیید شد و ساعت رزرو تغییر کرد.":"رسید قبلاً بررسی شده بود.";
                                    }catch(e){by("customer-status").textContent=e.message;pay.disabled=false;}
                                });
                            }else{
                                await refreshCustomer();by("customer-status").textContent="اختلاف ثبت شد و ساعت رزرو تغییر کرد.";
                            }
                        }catch(e){by("customer-status").textContent=e.message;control.disabled=false;}
                    });
                };
                choice(r.differenceRial<0?"تأیید برگشت و تغییر ساعت":"تسویهٔ اختلاف با کیف پول",false);
                if(r.differenceRial>0)choice("ادامهٔ تسویهٔ اختلاف",true);
                actions.append(box);
            });
            const destination=el("select","");destination.setAttribute("aria-label","حساب گیرنده");
            for(const i of [1,2]){const opt=el("option","گیرنده: مشتری "+fa.format(i));opt.value=String(i);destination.append(opt);}
            destination.value=by("account-choice").value==="1"?"2":"1";actions.append(destination);
            action("ساخت دعوت انتقال",async()=>{
                const r=await request("/transfer-request",{bookingId:o.bookingId,account:Number(destination.value)});
                const invitation=document.createElement("input");invitation.readOnly=true;invitation.dir="ltr";
                invitation.value=r.transferId;invitation.setAttribute("aria-label","شناسهٔ دعوت انتقال؛ برای گیرنده کپی کنید");
                actions.append(invitation);invitation.select();by("customer-status").textContent="شناسهٔ دعوت را کپی کنید و در حساب مقصد، پذیرش انتقال را بزنید.";
            });
            let asked=false;
            action("لغو رزرو",async()=>{
                if(!asked){
                    asked=true;by("customer-status").textContent="برای لغو قطعی، همین دکمه را دوباره بزنید. مبلغ برگشت تابع ساعت لغو است.";return;
                }
                const r=await request("/cancel",{bookingId:o.bookingId});
                await refreshCustomer();
                by("customer-status").textContent=r.status==="Replayed"?"لغو قبلاً ثبت شده است.":
                    "لغو شد. برگشت به کیف پول: "+fa.format(r.walletRial/10)+" تومان.";
            });
        }
        if(o.state==="NoShow"){
            const claim=document.createElement("input");claim.maxLength=500;claim.placeholder="دلیل درخواست برگشت";actions.append(claim);
            action("درخواست بازگشت وجه",async()=>{
                if(!claim.value.trim())throw new Error("دلیل را وارد کنید.");
                await request("/no-show-refund",{bookingId:o.bookingId,reason:claim.value});
                by("customer-status").textContent="درخواست به بررسی مدیر رفت؛ وجهی خودکار برنگشت.";
            });
        }
        if(o.state==="Arrived"){
            const stars=el("select","");stars.setAttribute("aria-label","امتیاز کافه");
            for(let i=5;i>=1;i--){const o=el("option",fa.format(i)+" ستاره");o.value=String(i);stars.append(o);}
            const privateNote=document.createElement("input");privateNote.maxLength=500;privateNote.placeholder="نظر اختیاری؛ فقط برای مدیر";
            actions.append(stars,privateNote);
            action("ثبت امتیاز",async()=>{
                await request("/rating",{bookingId:o.bookingId,stars:Number(stars.value),privateComment:privateNote.value});
                privateNote.value="";by("customer-status").textContent="امتیاز ثبت شد؛ متن نظر فقط برای مدیر است.";
            });
        }
        if(o.state==="Arrived"&&!o.invoice){
            const extra=document.createElement("input");extra.type="number";extra.min="1";extra.max="100000";extra.step="1";
            extra.placeholder="مبلغ افزایش به تومان";extra.setAttribute("aria-label","مبلغ افزایش سفارش");
            actions.append(extra);
            action("ادامهٔ افزایش خرید",async()=>{
                if(!extra.value||!extra.checkValidity())throw new Error("مبلغ اضافه را به تومان وارد کنید.");
                const r=await request("/increase",{requestId:crypto.randomUUID(),purchaseId:o.purchaseId,nominalRial:Number(extra.value)*10});
                const ready=el("div","مبلغ اضافه پس از تخفیف: "+fa.format(r.amountRial/10)+" تومان");
                const pay=el("button","تأیید افزایش بدون کسر مبلغ","secondary");pay.type="button";ready.append(pay);actions.append(ready);
                pay.addEventListener("click",async()=>{
                    pay.disabled=true;
                    try{
                        await request("/increase-receipt",{paymentId:r.paymentId,attemptId:r.attemptId});
                        await refreshCustomer();by("customer-status").textContent="افزایش خرید به سفارش اضافه شد؛ کافه‌دار فقط مطلع شد.";
                    }catch(e){by("customer-status").textContent=e.message;pay.disabled=false;}
                });
            });
        }
        if(o.invoice){
            actions.append(el("small","فاکتور · "+fa.format(o.invoice.nominalRial/10)+" تومان"+
                (o.invoice.state==="Accepted"?" · تأیید شده":o.invoice.state==="Disputed"?" · در بررسی اعتراض":"")));
            if(o.invoice.state==="Issued"){
                action("تأیید فاکتور",async()=>{
                    await request("/invoice",{purchaseId:o.purchaseId,invoiceId:o.invoice.id,accept:true});
                    await refreshCustomer();by("customer-status").textContent="فاکتور تأیید شد.";
                });
                const reason=document.createElement("input");reason.maxLength=300;reason.placeholder="دلیل اعتراض";
                reason.setAttribute("aria-label","دلیل اعتراض به فاکتور");
                actions.append(reason);
                action("ثبت اعتراض",async()=>{
                    if(!reason.value.trim())throw new Error("دلیل اعتراض را بنویسید.");
                    await request("/invoice",{purchaseId:o.purchaseId,invoiceId:o.invoice.id,accept:false,reason:reason.value});
                    await refreshCustomer();by("customer-status").textContent="اعتراض ثبت شد.";
                });
            }
        }
        if(actions.children.length>1)item.append(actions);
        groups[group].append(item);
    }
    for(const key of ["current","history"]){
        by("booking-tab-"+key).textContent=(key==="current"?"رزروهای جاری":"تاریخچهٔ رزروها")+" · "+fa.format(counts[key]);
        if(!counts[key])groups[key].append(el("li",key==="current"?"رزرو جاری نداری.":"هنوز رزروی در تاریخچه نیست.","booking-empty"));
    }
    showBookings(bookingView);
    favoriteBranchIds=new Set(r.favorites.map(x=>x.id));updateFavoriteLabel();
    by("my-favorites").replaceChildren(...(r.favorites.length?r.favorites.map(x=>el("li",x.name)):[el("li","هنوز کافه‌ای ذخیره نشده.")]));
    const balance=Math.floor((r.wallet?.availableRial??0)/10);
    by("my-wallet").textContent=fa.format(balance)+" تومان قابل استفاده";
    by("wallet-request").max=String(balance);
    by("wallet-limit").textContent="اعتبار قابل استفاده: "+fa.format(balance)+" تومان";
    by("my-tickets").replaceChildren(...(r.tickets.length?r.tickets.map(x=>el("li",x.subject)):[el("li","تیکتی ثبت نشده.")]));
}
by("customer-panel").addEventListener("toggle",()=>{
    if(by("customer-panel").open&&auth)refreshCustomer().catch(e=>{by("customer-status").textContent=e.message;});
});
asyncButton("favorite-action",async()=>{
    if(!chosen)return;
    await request("/favorite",{branchId:chosen.branchId,add:!favoriteBranchIds.has(chosen.branchId)});
    await refreshCustomer();
},"customer-status");
asyncButton("save-profile",async()=>{
    await request("/profile",{displayName:by("display-name").value});
    await refreshCustomer();by("customer-status").textContent="نام نمایشی ذخیره شد.";
},"customer-status");
asyncButton("send-ticket",async()=>{
    await request("/ticket",{requestId:crypto.randomUUID(),subject:by("ticket-subject").value,
        message:by("ticket-message").value});
    by("ticket-subject").value="";by("ticket-message").value="";
    await refreshCustomer();by("customer-status").textContent="درخواست پشتیبانی ثبت شد.";
},"customer-status");

function showReservationTerms(quote){
    const percent=value=>fa.format(value/100)+"٪", timing=quote.cancellation;
    const fact=(label,value)=>{const box=el("div","","reservation-fact");box.append(el("dt",label),el("dd",value));return box;};
    const facts=el("dl","","reservation-facts"), time=fact("ساعت رزرو","");
    const hour=el("bdi",String(quote.localTime).replace(/\d/g,d=>fa.format(Number(d))));hour.dir="ltr";
    time.querySelector("dd").append(hour,document.createTextNode(" به وقت بوشهر"));
    facts.append(time,fact("حداقل خرید قبل از تخفیف",quote.minimumRial>0?fa.format(quote.minimumRial/10)+" تومان":"بدون حداقل"));
    const rules=el("div","","reservation-refunds");
    rules.append(el("h4","لغو قبل از شروع","reservation-terms-title"),el("p","برگشت به کیف پول","reservation-terms-subtitle"));
    const rows=el("dl","","refund-rows");
    for(const [label,value] of [
        ["بیش از ۲۴ ساعت مانده",timing.overTwentyFourHours],
        ["۶ تا ۲۴ ساعت مانده",timing.sixToTwentyFourHours],
        ["۲ تا کمتر از ۶ ساعت مانده",timing.twoToSixHours],
        ["کمتر از ۲ ساعت مانده",timing.underTwoHours]
    ]){
        const row=el("div","","refund-row");row.append(el("dt",label),el("dd",percent(value)));rows.append(row);
    }
    rules.append(rows);
    const late=el("div","","reservation-no-show");
    late.append(el("h4","بعد از شروع","reservation-terms-title"),
        el("p","قواعد دیرکرد و عدم مراجعه اعمال می‌شود. در صورت عدم مراجعه، مبلغ خودکار برنمی‌گردد."));
    if(quote.noShowManualRefundBasisPoints>0)
        late.append(el("p","درخواست برگشت "+percent(quote.noShowManualRefundBasisPoints)+" به کیف پول، نیاز به تأیید مدیر دارد."));
    by("test-purchase-terms").replaceChildren(facts,rules,late);
}

const isReceiptId=value=>typeof value==="string"&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)&&!/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(value);
const isReceiptRial=value=>Number.isSafeInteger(value)&&value>=0;
const isReceiptRate=value=>Number.isInteger(value)&&value>=0&&value<=10000;
function quoteMoney(rial){
    const n=BigInt(rial), fraction=n%10n;
    return fa.format(n/10n)+(fraction?"٫"+fa.format(fraction):"");
}
function validPurchaseQuote(r,walletRial){
    if(!r||r.sample!==true||!isReceiptId(r.bookingId)||!isReceiptId(r.paymentId)||
       ![r.originalRial,r.amountRial,r.walletRial,r.gatewayRial,r.minimumRial,walletRial].every(isReceiptRial)||
       r.originalRial===0||r.amountRial===0||r.walletRial!==walletRial||!isReceiptRate(r.discountBasisPoints)||
       r.discountBasisPoints===0||!isReceiptRate(r.noShowManualRefundBasisPoints)||
       !Number.isInteger(r.remainingSeconds)||r.remainingSeconds<0||r.remainingSeconds>7200||
       typeof r.localTime!=="string"||!/^(?:[01][0-9]|2[0-3]):[0-5][0-9]$/.test(r.localTime)||
       !r.cancellation||![r.cancellation.overTwentyFourHours,r.cancellation.sixToTwentyFourHours,r.cancellation.twoToSixHours,r.cancellation.underTwoHours].every(isReceiptRate))return false;
    if(r.gatewayRial===0?r.attemptId!==null:!isReceiptId(r.attemptId))return false;
    // Same exact integer midpoint-up calculation as PriceAndRefundPolicy; no client total override.
    return BigInt(r.walletRial)+BigInt(r.gatewayRial)===BigInt(r.amountRial)&&
        (BigInt(r.originalRial)*BigInt(10000-r.discountBasisPoints)+5000n)/10000n===BigInt(r.amountRial);
}
function hideUnverifiedPayment(){
    attempt=null;pendingPayment=null;pendingQuote=null;walletOnly=false;expiresAt=0;
    clearInterval(timer);timer=null;by("payment-options").hidden=true;by("hold-timer").textContent="";
    by("test-purchase-terms").replaceChildren();by("receipt-bookings").hidden=true;recentBookingId=null;
}
function resetPayment() {
    paymentRevision++;
    by("start-purchase").hidden=!auth;
    attempt=null; purchaseToken=null; by("payment-options").hidden=true; by("test-receipt").textContent="";
    clearInterval(timer);timer=null;expiresAt=0;pendingPayment=null;pendingQuote=null;walletOnly=false;by("hold-timer").textContent="";by("test-purchase-terms").textContent="";by("receipt-bookings").hidden=true;recentBookingId=null;
}
async function request(path, body) {
    const opts=body===undefined?{cache:"no-store"}:{cache:"no-store",method:"POST",
        headers:{"Content-Type":"application/json"},body:JSON.stringify(body)};
    const epoch=customerSessionEpoch;
    const reply=await fetch(previewApi+path,opts);
    if(epoch!==customerSessionEpoch)throw new Error("نشست تغییر کرده است. دوباره تلاش کنید.");
    if(reply.status===401){setSession(false);throw new Error("برای ادامه وارد شوید.");}
    if(reply.status===404)throw new Error("این امکان در این نسخه فعال نیست.");
    const data=await reply.json();
    if(epoch!==customerSessionEpoch)throw new Error("نشست تغییر کرده است. دوباره تلاش کنید.");
    if(!reply.ok)throw new Error(data.message||"عملیات انجام نشد.");
    return data;
}
function asyncButton(id, run, errorTarget="test-receipt") {
    by(id).addEventListener("click", async event => {
        const button=event.currentTarget;if(button.disabled)return;button.disabled=true;
        try{await run();}catch(e){by(errorTarget).textContent=e instanceof TypeError?"اتصال موقتاً قطع است. دوباره امتحان کنید.":e.message;}
        finally{button.disabled=false;}
    });
}
asyncButton("start-auth",async()=>{
    const r=await request("/challenge",{account:Number(by("account-choice").value)});challenge=r.challenge;challengeAccount=r.account;
    by("test-auth-status").textContent="پیامک ارسال نشد. کد ورود: "+r.sampleCode;
    by("test-code-group").hidden=false;by("test-code").focus();
},"test-auth-status");
asyncButton("verify-code",async()=>{
    if(!challenge)throw new Error("ابتدا کد ورود دریافت کنید.");
    const code=by("test-code").value.trim().replace(/[۰-۹]/g,c=>String(c.charCodeAt(0)-1776))
        .replace(/[٠-٩]/g,c=>String(c.charCodeAt(0)-1632));
    const r=await request("/signin",{challenge,code,account:challengeAccount,deviceLabel:by("device-label").value});
    const forPurchase=accountReturn===by("purchase-auth")&&!by("test-purchase").hidden;
    setSession(r.signedIn);by("test-code").value="";by("test-auth-status").textContent="وارد شدید. انتخاب شما حفظ شد.";
    if(r.signedIn&&forPurchase){accountClose();by("start-purchase").focus();by("test-receipt").textContent="وارد شدید. انتخاب شما حفظ شد.";}await refreshCustomer();if(r.signedIn&&accountTarget==="my-orders"){by("customer-panel").open=true;scrollBookings();}
},"test-auth-status");
asyncButton("start-purchase",async()=>{
    if(!auth||!chosen||!by("slot-select").value)throw new Error("یک زمان آزاد انتخاب کنید.");
    const revision=paymentRevision;
    const mode=by("order-mode").value, fromWallet=by("wallet-request");
    if(!fromWallet.checkValidity())throw new Error("مبلغ کیف پول از اعتبار موجود بیشتر است یا معتبر نیست.");
    const requestedWalletRial=Number(fromWallet.value||0)*10;
    if(!isReceiptRial(requestedWalletRial))throw new Error("مبلغ کیف پول معتبر نیست.");
    purchaseToken??=crypto.randomUUID();
    let r;
    try{r=await request("/purchase",{requestId:purchaseToken,branchId:chosen.branchId,offerId:chosen.offerId,
        startsUtc:by("slot-select").value,party:Number(by("party").value),variantId:mode==="credit"?null:mode,
        walletRial:requestedWalletRial});}catch(error){if(revision!==paymentRevision)return;throw error;}
    // An old server hold may still exist; do not attach its receipt to a new selection.
    if(revision!==paymentRevision||!auth)return;
    if(!validPurchaseQuote(r,requestedWalletRial)){hideUnverifiedPayment();throw new Error("اطلاعات خرید قابل تأیید نیست؛ دوباره تلاش کنید.");}
    if(r.remainingSeconds===0){hideUnverifiedPayment();throw new Error("نگه‌داشت پایان یافت؛ پرداخت انجام نشد.");}
    pendingQuote=Object.freeze({bookingId:r.bookingId.toLowerCase(),amountRial:r.amountRial});
    attempt=r.attemptId;pendingPayment=r.paymentId;walletOnly=r.gatewayRial===0;
    by("payment-options").hidden=false;by("simulation-options").hidden=walletOnly;
    by("confirm-payment").textContent=walletOnly?"تأیید از اعتبار پیش‌نمایش":"تأیید بدون کسر مبلغ";
    clearInterval(timer);
    expiresAt=performance.now()+r.remainingSeconds*1000;
    const countdown=()=>{
        const seconds=Math.max(0,Math.ceil((expiresAt-performance.now())/1000));
        by("hold-timer").textContent="زمان باقی‌مانده: "+"\u2066"+fa.format(Math.floor(seconds/60))+":"+String(seconds%60).padStart(2,"0").replace(/\d/g,d=>fa.format(Number(d)))+"\u2069";
        if(!seconds){
            hideUnverifiedPayment();
            by("test-receipt").textContent="نگه‌داشت پایان یافت. پرداخت انجام نشد.";
        }
    };
    timer=setInterval(countdown,500);countdown();
    showReservationTerms(r);
    by("test-receipt").textContent="مبلغ اولیه: "+quoteMoney(r.originalRial)+" تومان · تخفیف: "+
        fa.format(r.discountBasisPoints/100)+"٪ · مبلغ نهایی: "+quoteMoney(r.amountRial)+" تومان · کیف پول: "+
        quoteMoney(r.walletRial)+" تومان · درگاه: "+quoteMoney(r.gatewayRial)+" تومان.";
});
asyncButton("confirm-payment",async()=>{
    if(!auth||!pendingQuote||!walletOnly&&!attempt||walletOnly&&!pendingPayment)throw new Error("ابتدا خرید را آغاز کنید.");
    const revision=paymentRevision,quote=pendingQuote;
    if(expiresAt<=performance.now())throw new Error("مهلت نگه‌داشت به پایان رسیده؛ پرداخت انجام نشد.");
    let r;
    try{r=walletOnly?await request("/wallet-receipt",{paymentId:pendingPayment}):
        await request("/receipt",{attemptId:attempt,simulation:by("simulation").value});}catch(error){if(revision!==paymentRevision)return;throw error;}
    // A confirmed old purchase is not cancelled; its authoritative history remains separate.
    if(revision!==paymentRevision||!auth)return;
    if(r?.sample===true&&r.pending===true&&r.confirmed===false&&typeof r.message==="string"&&r.message.trim()){by("test-receipt").textContent=r.message;return;}
    if(r?.sample!==true||r.confirmed!==true||r.pending===true||!isReceiptId(r.bookingId)||
       r.bookingId.toLowerCase()!==quote.bookingId||!isReceiptRial(r.amountRial)||r.amountRial!==quote.amountRial){
        hideUnverifiedPayment();by("start-purchase").hidden=true;
        throw new Error("نتیجه پرداخت قابل تأیید نیست؛ رزروهای من را بررسی کنید.");
    }
    by("payment-options").hidden=true;by("start-purchase").hidden=true;clearInterval(timer);timer=null;
    try{await refreshCustomer();}catch(error){if(revision!==paymentRevision)return;throw error;}
    if(revision!==paymentRevision||!auth)return;
    recentBookingId=r.bookingId;by("receipt-bookings").hidden=false;
    by("test-receipt").textContent="رزرو قطعی شد. مبلغ: "+quoteMoney(r.amountRial)+
        " تومان. هیچ پولی پرداخت نشد. شناسه: "+r.bookingId;
});
asyncButton("end-session",async()=>{
    await request("/logout",{});setSession(false);resetPayment();challenge=null;challengeAccount=null;
    by("test-code-group").hidden=true;by("test-code").value="";by("test-auth-status").textContent="از حساب خارج شدید.";
},"test-auth-status");
asyncButton("accept-transfer-btn",async()=>{
    const r=await request("/transfer-accept",{transferId:by("transfer-code").value.trim()});
    by("transfer-code").value="";await refreshCustomer();
    by("test-auth-status").textContent=r.pin?"انتقال پذیرفته شد. کد ورود تازه: "+r.pin:"انتقال قبلاً پذیرفته شده است.";
},"test-auth-status");
for(const id of ["slot-select","order-mode","wallet-request"])by(id).addEventListener("change",resetPayment);
by("wallet-request").addEventListener("input",resetPayment);
by("party").addEventListener("change", () => {partyUi();if(chosen) branchDetail(chosen);});

function icon(shape){
    const paths={
        cup:"M4 8h13v6a4 4 0 0 1-4 4H8a4 4 0 0 1-4-4Zm13 1h2a2 2 0 0 1 0 4h-2M3 21h17M8 3v2m5-2v2",
        food:"M4 3v5a3 3 0 0 0 6 0V3M7 3v18M17 12v9m-3-13c0-2.8 1.3-5 3-5s3 2.2 3 5-1.3 4-3 4-3-1.2-3-4z",
        place:"M12 22s6-5.3 6-11a6 6 0 0 0-12 0c0 5.7 6 11 6 11zM12 8.5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5z",
        arrow:"M15 5l-7 7 7 7",
        route:"m13 4 7 7a1.4 1.4 0 0 1 0 2l-7 7a1.4 1.4 0 0 1-2 0l-7-7a1.4 1.4 0 0 1 0-2l7-7a1.4 1.4 0 0 1 2 0zM9 15v-4h6m-2-2 2 2-2 2",
        clock:"M12 7v5l3 2m6-2a9 9 0 1 1-18 0 9 9 0 0 1 18 0"
    };
    const graphic=document.createElementNS(svg,"svg");
    graphic.setAttribute("viewBox","0 0 24 24");graphic.setAttribute("aria-hidden","true");graphic.classList.add("ui-icon");
    const path=document.createElementNS(svg,"path");path.setAttribute("d",paths[shape]);graphic.append(path);return graphic;
}

function venuePin(offer){
    const type=String(offer.venueType).toLowerCase();
    const kind=type==="2"||type==="restaurant"?"restaurant":type==="1"||type==="cafe"?"cafe":"venue";
    const title={restaurant:"رستوران",cafe:"کافه",venue:"مکان"}[kind];
    const shape={restaurant:"food",cafe:"cup",venue:"place"}[kind];
    const pct=Number(offer.discountBasisPoints)/100;
    const discount=Number.isFinite(pct)&&pct>0&&pct<=100?fa.format(pct)+"٪":"";
    return {kind,discount,icon:icon(shape),label:title+"، "+offer.branchName+(discount?"، "+discount+" تخفیف":"")};
}

function partyUi(){
    const select=by("party"),n=Number(select.value);
    by("party-count").textContent=fa.format(n)+" نفر";
    by("party-minus").disabled=select.selectedIndex===0;
    by("party-plus").disabled=select.selectedIndex===select.options.length-1;
}
for(const [id,direction] of [["party-minus",-1],["party-plus",1]]){
    by(id).addEventListener("click",()=>{
        const select=by("party"),i=select.selectedIndex+direction;
        if(i<0||i>=select.options.length)return;
        select.selectedIndex=i;
        select.dispatchEvent(new Event("change",{bubbles:true}));
    });
}
partyUi();
function syncSlotUi(){
    const value=by("slot-select").value;
    for(const slot of by("branch-slots").querySelectorAll(".slot-chip")){
        slot.setAttribute("aria-pressed",String(slot.dataset.startsUtc===value));
    }
}
let guideContext=null, guideRequest=null;
function resetGuide(dropContext=false){
    guideRequest?.abort();guideRequest=null;
    by("guide-status").textContent="";by("guide-results").replaceChildren();
    by("guide-submit").disabled=false;
    if(dropContext){
        guideContext=null;by("purchase-guide").hidden=true;by("purchase-guide").open=false;
        by("guide-phrase").value="";
    }
}
by("slot-select").addEventListener("change",()=>{syncSlotUi();resetGuide();});
by("guide-phrase").addEventListener("input",()=>resetGuide());
by("guide-form").addEventListener("submit",async event=>{
    event.preventDefault();
    const context=guideContext, slot=by("slot-select").value, phi=by("guide-phrase").value.trim();
    if(!context||context.call!==detailNonce||!chosen||!phi||phi.length>120)return;
    const message=by("guide-status");
    if(!slot||!Number.isFinite(Date.parse(slot))){message.textContent="ابتدا یک سانس انتخاب کن.";return;}
    resetGuide();
    const controller=new AbortController();guideRequest=controller;
    const stillCurrent=()=>guideRequest===controller&&context.call===detailNonce&&slot===by("slot-select").value;
    by("guide-submit").disabled=true;
    message.textContent="در حال بررسی ظرفیت و قیمت…";
    try{
        const opts={cache:"no-store",credentials:"omit",signal:controller.signal};
        const locationReply=await fetch("/api/v1/branches/"+encodeURIComponent(chosen.branchId),opts);
        if(!stillCurrent())return;
        if(!locationReply.ok)throw Error();
        const {cityId}=await locationReply.json();
        if(!stillCurrent())return;
        if(typeof cityId!=="string")throw Error();
        const reply=await fetch("/api/v1/search/purchase-guidance",{...opts,method:"POST",
            headers:{"Content-Type":"application/json"},body:JSON.stringify({phrase:phi,cityId,
                localDate:context.date,startsUtc:new Date(slot).toISOString(),preferredCreditRial:3000000})});
        if(!stillCurrent())return;
        if(reply.status===429){message.textContent="درخواست‌ها زیاد است. چند ثانیهٔ دیگر دوباره امتحان کن.";return;}
        if(!reply.ok)throw Error();
        const data=await reply.json();
        if(!stillCurrent())return;
        if(!["options","clarify","nothing_verified"].includes(data.state)||typeof data.nextStep!=="string")throw Error();
        message.textContent=data.nextStep;
        if(data.state!=="options"||!Array.isArray(data.offers))return;
        for(const offer of data.offers.slice(0,6)){
            if(typeof offer.branchName!=="string"||!Number.isSafeInteger(offer.indicativeRial)||offer.indicativeRial<0||
               !Number.isInteger(offer.discountBasisPoints)||offer.discountBasisPoints<1000||offer.discountBasisPoints>=10000)continue;
            const row=el("li","","guide-option");
            row.append(el("strong",offer.branchName),el("small",fa.format(offer.discountBasisPoints/100)+"٪ تخفیف · برآورد "+fa.format(offer.indicativeRial/10)+" تومان"));
            const listed=mapOfferList.find(o=>o.branchId===offer.branchId&&o.offerId===offer.offerId);
            if(listed){
                const open=el("button","دیدن کافه","secondary");open.type="button";
                open.addEventListener("click",()=>highlight(listed,true));row.append(open);
            }
            by("guide-results").append(row);
        }
    }catch{if(stillCurrent())message.textContent="راهنمای خرید فعلاً در دسترس نیست. انتخاب شما تغییر نکرد.";}
    finally{if(guideRequest===controller){guideRequest=null;by("guide-submit").disabled=false;}}
});
function drawSlots(slots){
    const list=by("branch-slots"), select=by("slot-select");
    const prompt=el("option","یک سانس انتخاب کن");prompt.value="";prompt.disabled=true;prompt.selected=true;
    select.replaceChildren(prompt);list.replaceChildren();
    by("slot-status").textContent="";
    if(!slots.length){
        list.append(el("li","برای این تعداد نفر میز آزادی در بازهٔ انتخاب‌شده نیست.","empty-slots"));
        return;
    }
    for(const s of slots){
        const option=el("option",s.time);option.value=s.startsUtc;select.append(option);
        const row=el("li","","slot-item"),button=el("button","","slot-chip");button.type="button";
        button.dataset.startsUtc=s.startsUtc;button.setAttribute("aria-pressed","false");
        const top=el("span","","slot-top");
        top.append(icon("clock"),el("strong",s.time),el("small",fa.format(s.tables)+" میز آزاد"));
        button.append(top);
        if(s.minimumRial>0)button.append(el("small","حداقل خرید: "+fa.format(s.minimumRial/10)+" تومان","slot-price"));
        button.addEventListener("click",()=>{
            select.value=s.startsUtc;
            select.dispatchEvent(new Event("change",{bubbles:true}));
            by("slot-status").textContent="سانس "+s.time+" برای "+by("party-count").textContent+" انتخاب شد.";
        });
        row.append(button);list.append(row);
    }
}

const visitDateFormat=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{timeZone:"Asia/Tehran",weekday:"long",year:"numeric",month:"long",day:"numeric"});
function drawVisitDays(data){
    const select=by("visit-day"), field=by("visit-day-field"), dates=[];
    const first=Date.parse(data.firstDate+"T12:00:00Z"), last=Date.parse(data.lastDate+"T12:00:00Z");
    if(!Number.isFinite(first)||!Number.isFinite(last)||last<first||last-first>6*86400000){field.hidden=true;return;}
    for(let n=first;n<=last;n+=86400000){
        const utc=new Date(n), option=el("option",(n===first?"امروز · ":"")+visitDateFormat.format(utc));
        option.value=utc.toISOString().slice(0,10);
        dates.push(option);
    }
    const selectedDay=visitDay||data.date;
    if(select.options.length!==dates.length||dates.some((o,i)=>select.options[i].value!==o.value))select.replaceChildren(...dates);
    select.value=selectedDay;
    field.hidden=false;
}
by("visit-day").addEventListener("change",()=>{if(chosen){visitDay=by("visit-day").value;branchDetail(chosen);}});
by("branch-retry").addEventListener("click",()=>{if(chosen)branchDetail(chosen);});
// Filter only the public menu rows already returned for this active catalog detail.
let catalogMenuRows=[],catalogMenuCategory=null,catalogMenuCategoryButtons=[];
const catalogMenuQuery=by("catalog-menu-query"),catalogMenuFilter=by("catalog-menu-filter"),catalogMenuStatus=by("catalog-menu-status"),catalogMenuList=by("branch-menu"),catalogMenuCategories=by("catalog-menu-categories");
function catalogSearchText(value){
    return typeof value==="string"?value.normalize("NFKC").replace(/[يى]/g,"ی").replace(/ك/g,"ک").replace(/[\s\u200c\u200d]+/g," ").trim().toLocaleLowerCase("fa-IR"):"";
}
// Keep exact published category names; never infer categories from item names or reorder rows.
function validCatalogCategory(value){
    return typeof value==="string"&&value.length<=120&&!/^[\s\u200c\u200d]*$/u.test(value)&&!/[\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]/u.test(value)?value:null;
}
function clearCatalogMenuCategories(){
    catalogMenuCategory=null;catalogMenuCategoryButtons=[];catalogMenuCategories.replaceChildren();catalogMenuCategories.hidden=true;
}
function paintCatalogMenuCategories(){
    clearCatalogMenuCategories();
    const names=[...new Set(catalogMenuRows.map(entry=>entry.category).filter(name=>typeof name==="string"))];
    if(!names.length)return;
    for(const name of [null,...names]){
        const button=el("button",name===null?"همه اقلام":name);button.type="button";
        button.setAttribute("aria-controls","branch-menu");button.setAttribute("aria-pressed",name===null?"true":"false");
        catalogMenuCategoryButtons.push({name,button});catalogMenuCategories.append(button);
        button.addEventListener("click",()=>{
            if(catalogMenuFilter.hidden||catalogMenuCategories.hidden||!catalogMenuCategoryButtons.some(entry=>entry.button===button)||catalogMenuCategory===name)return;
            catalogMenuCategory=name;
            for(const entry of catalogMenuCategoryButtons)entry.button.setAttribute("aria-pressed",entry.name===name?"true":"false");
            applyCatalogMenuFilter();catalogMenuList.scrollTop=0;
        });
    }
    catalogMenuCategories.hidden=false;
}
// The nested scrollable list must have an authored focus stop and a name in the normal catalog.
function setCatalogMenuFocus(visible){
    if(visible){
        catalogMenuList.setAttribute("tabindex","0");
        catalogMenuList.setAttribute("aria-label","اقلام منوی نمایش‌داده‌شده");
    }else{
        catalogMenuList.removeAttribute("tabindex");catalogMenuList.removeAttribute("aria-label");
    }
}
function resetCatalogMenuFilter(){
    catalogMenuRows=[];catalogMenuQuery.value="";catalogMenuStatus.textContent="";catalogMenuFilter.hidden=true;clearCatalogMenuCategories();setCatalogMenuFocus(false);
}
function applyCatalogMenuFilter(){
    if(catalogMenuFilter.hidden)return;
    const query=catalogSearchText(catalogMenuQuery.value.slice(0,120)),total=catalogMenuRows.length;
    let visible=0;
    for(const entry of catalogMenuRows){const match=(catalogMenuCategory===null||entry.category===catalogMenuCategory)&&(!query||entry.text.includes(query));entry.row.hidden=!match;if(match)visible++;}
    setCatalogMenuFocus(visible>0);
    catalogMenuStatus.textContent=visible?fa.format(visible)+" از "+fa.format(total)+" قلم نمایش‌داده‌شده":"موردی در اقلام نمایش‌داده‌شده با این جستجو پیدا نشد.";
}
catalogMenuQuery.addEventListener("input",applyCatalogMenuFilter);
async function branchDetail(offer) {
    const call=++detailNonce, box=by("branch-details");
    box.hidden=false;by("branch-title").textContent=offer.branchName;by("public-stars").textContent="";
    resetPayment();resetGuide(true);resetCatalogMenuFilter();by("test-purchase").hidden=true;
    by("branch-retry").hidden=true;
    by("branch-app").textContent="در حال گرفتن ظرفیت و منو…";
    by("branch-slots").replaceChildren();by("branch-menu").replaceChildren();by("slot-status").textContent="";by("slot-select").replaceChildren();
    try {
        const response=await fetch("/api/discovery/branch/"+encodeURIComponent(offer.branchId)+"?"+
            new URLSearchParams({offerId:offer.offerId,party:by("party").value,...(visitDay?{date:visitDay}:{})}),{cache:"no-store"});
        if(!response.ok)throw new Error();
        const data=await response.json();if(call!==detailNonce)return;
        const catalogOnly=data.catalogOnly===true,normalCatalog=catalogOnly&&data.preview===false;
        if(normalCatalog&&(!Array.isArray(data.menu)||data.menu.length>40))throw Error();
        // Ratings in this route family belong to preview only. A normal
        // read-only catalog must not request or imply preview customer data.
        if(data.preview===true&&!catalogOnly)request("/stars/"+encodeURIComponent(offer.branchId)).then(r=>{
            if(call===detailNonce)by("public-stars").textContent=r.count?
                fa.format(Number(r.average.toFixed(1)))+" از ۵ · "+fa.format(r.count)+" امتیاز":"هنوز امتیازی ثبت نشده.";
        }).catch(()=>{});
        by("branch-app").textContent=catalogOnly?"در این صفحه فقط منو نمایش داده می‌شود":"انتخاب زمان به‌تنهایی رزرو را قطعی نمی‌کند.";
        const slots=data.slots??[];
        for(const target of box.querySelectorAll(".party-box,.slots-heading,#branch-slots"))target.hidden=catalogOnly;
        if(catalogOnly)by("visit-day-field").hidden=true;
        else{drawVisitDays(data);drawSlots(slots);}
        if(!catalogOnly&&data.preview&&slots.length&&typeof data.date==="string"&&/^\d{4}-\d{2}-\d{2}$/.test(data.date)){
            guideContext={call,date:data.date};by("purchase-guide").hidden=false;
        }
        by("branch-menu").append(el("li",data.menu.length?(venuePin(offer).kind==="restaurant"?"منوی رستوران:":"منوی کافه:"):"برای این شعبه هنوز منو ثبت نشده."));
        const credit=el("option","اعتبار ۳۰۰٬۰۰۰ تومانی ");credit.value="credit";
        by("order-mode").replaceChildren(credit,...data.menu.filter(x=>x.inStock).map(x=>{
            const o=el("option","پیش‌سفارش: "+x.name);o.value=x.variantId;return o;
        }));
        by("test-purchase").hidden=catalogOnly||!data.preview||slots.length===0;
        if(!by("test-purchase").hidden)request("/session").then(r=>{if(call===detailNonce){if(auth!==!!r.signedIn)setSession(r.signedIn);if(r.signedIn)refreshCustomer().catch(()=>{});}}).catch(()=>{});
        for(const x of data.menu){
            const row=el("li",x.name+(x.size?" · "+x.size:"")+" · "+fa.format(x.priceRial/10)+" تومان"+(x.inStock?"":" (ناموجود)"));
            by("branch-menu").append(row);
            if(normalCatalog)catalogMenuRows.push({row,text:catalogSearchText(x.name+" "+(x.size??"")),category:validCatalogCategory(x.categoryName)});
        }
        if(normalCatalog&&catalogMenuRows.length){catalogMenuFilter.hidden=false;paintCatalogMenuCategories();applyCatalogMenuFilter();}
    }catch{if(call===detailNonce){resetCatalogMenuFilter();by("branch-menu").replaceChildren();by("branch-app").textContent="جزئیات شعبه فعلاً در دسترس نیست.";by("branch-retry").hidden=false;}}
}
// Explicit public query history and suggestions from current normal public results only; no storage, identity or location history.
let recentSearches=[], recentSearchEpoch=0;
const recentSearchToggle=by("recent-search-toggle"), recentSearchPanel=by("recent-search-panel");
const suggestionPanel=by("current-suggestion-panel"),suggestionList=by("current-suggestion-list"),suggestionStatus=by("current-suggestion-status");
const searchRegion=by("filters").closest(".search");
let currentSuggestionNames=[];
function closeCurrentSuggestions(restoreFocus=false){
    suggestionPanel.hidden=true;suggestionList.replaceChildren();suggestionStatus.textContent="";
    if(restoreFocus)by("query").focus();
}
function invalidateCurrentSuggestions(){
    const restoreFocus=suggestionList.contains(document.activeElement);
    currentSuggestionNames=[];closeCurrentSuggestions(restoreFocus);
}
function setCurrentSuggestionNames(offers){
    // Keep only searchable display names, in this painted result window's original order.
    const keys=new Set();
    currentSuggestionNames=[];
    for(const offer of offers){
        const name=offer?.branchName;
        if(typeof name!=="string"||name.length>120)continue;
        const key=catalogSearchText(name);
        if(!key||keys.has(key))continue;
        keys.add(key);currentSuggestionNames.push({name,key});
    }
}
function paintCurrentSuggestions(){
    const query=catalogSearchText(by("query").value);
    if([...query].length<2){closeCurrentSuggestions();return;}
    const matches=currentSuggestionNames.filter(entry=>entry.key.includes(query));
    const options=[...matches.filter(entry=>entry.key.startsWith(query)),...matches.filter(entry=>!entry.key.startsWith(query))].slice(0,5);
    if(!options.length){closeCurrentSuggestions();return;}
    closeRecentSearch();suggestionList.replaceChildren();
    for(const entry of options){
        const row=el("li",""),button=el("button",entry.name,"secondary");
        button.type="button";button.dir="auto";
        button.addEventListener("click",()=>{
            by("query").value=entry.name;searchClearVisibility();closeCurrentSuggestions(true);render(true);
        });
        row.append(button);suggestionList.append(row);
    }
    suggestionPanel.hidden=false;suggestionStatus.textContent=fa.format(options.length)+" پیشنهاد از نتایج فعلی";
}
function closeRecentSearch(restoreFocus=false){
    recentSearchPanel.hidden=true;recentSearchToggle.setAttribute("aria-expanded","false");
    if(restoreFocus)by("query").focus();
}
function clearRecentSearch(){
    recentSearchEpoch++;recentSearches=[];by("recent-search-list").replaceChildren();
    closeRecentSearch();recentSearchToggle.hidden=true;
}
function paintRecentSearch(){
    const list=by("recent-search-list"), restoreFocus=list.contains(document.activeElement);list.replaceChildren();
    recentSearchToggle.hidden=recentSearches.length===0;
    for(const entry of recentSearches){
        const row=el("li",""),button=el("button",entry.term,"secondary");
        button.type="button";button.dir="auto";
        button.addEventListener("click",()=>{
            by("query").value=entry.term;searchClearVisibility();closeRecentSearch(true);render(true);
        });
        row.append(button);list.append(row);
    }
    if(restoreFocus)recentSearchToggle.focus();
}
function rememberRecentSearch(term,epoch){
    if(epoch!==recentSearchEpoch||term.length>120)return;
    term=term.trim();const key=catalogSearchText(term);
    if(!key)return;
    recentSearches=[{term,key},...recentSearches.filter(x=>x.key!==key)].slice(0,5);
    paintRecentSearch();
}
recentSearchToggle.addEventListener("click",()=>{
    closeCurrentSuggestions();
    if(recentSearchPanel.hidden&&!recentSearchToggle.hidden){
        recentSearchPanel.hidden=false;recentSearchToggle.setAttribute("aria-expanded","true");
    }else closeRecentSearch();
});
by("recent-search-clear").addEventListener("click",()=>{clearRecentSearch();by("query").focus();});
searchRegion.addEventListener("keydown",e=>{
    if(e.key!=="Escape")return;
    if(!suggestionPanel.hidden){e.preventDefault();closeCurrentSuggestions(true);}
    else if(!recentSearchPanel.hidden){e.preventDefault();closeRecentSearch(true);}
});
searchRegion.addEventListener("focusout",e=>{
    if(e.relatedTarget&&!searchRegion.contains(e.relatedTarget))closeCurrentSuggestions();
});
document.addEventListener("pointerdown",e=>{
    if(!searchRegion.contains(e.target))closeCurrentSuggestions();
});
window.addEventListener("pagehide",()=>{clearRecentSearch();invalidateCurrentSuggestions();});
by("filters").addEventListener("submit", e => { e.preventDefault(); closeRecentSearch();closeCurrentSuggestions();render(true); });
function searchClearVisibility(){by("clear-search").hidden=!by("query").value;}
by("query").addEventListener("input",()=>{searchClearVisibility();paintCurrentSuggestions();});
by("clear-search").addEventListener("click",()=>{
    by("query").value="";searchClearVisibility();closeRecentSearch();clearBranch();render();by("query").focus();
});
searchClearVisibility();
// A delayed locate receipt must not override a newer explicit area/sort or locate choice.
let locateAttempt=0;
window.addEventListener("pagehide",()=>{locateAttempt++;});
by("sort").addEventListener("change", () => { locateAttempt++; render(); });
by("area").addEventListener("change", () => { locateAttempt++; origin = null; render(); });
by("locate").addEventListener("click", () => {
    const attempt=++locateAttempt;
    if (!navigator.geolocation) { status.textContent = "موقعیت در دسترس نیست؛ محله‌ای را انتخاب کنید."; return; }
    navigator.geolocation.getCurrentPosition(data => {
        if(attempt!==locateAttempt)return;
        origin = [data.coords.latitude,data.coords.longitude]; by("sort").value = "near"; render();
    }, () => {
        if(attempt!==locateAttempt)return;
        status.textContent = "دسترسی به موقعیت داده نشد. مرتب‌سازی با محلهٔ انتخابی کار می‌کند.";
    }, {timeout: 7000});
});
const el = (tag, text, cls) => {const e=document.createElement(tag);e.textContent=text;if(cls)e.className=cls;return e;};
const linkFor = offer => {
    const url = new URL("https://www.google.com/maps/dir/");
    url.searchParams.set("api","1");url.searchParams.set("destination",offer.latitude+","+offer.longitude);
    return url.href;
};
function highlight(offer, openPanel, rememberList=true) {
    if(rememberList&&panel.dataset.view!=="detail"){
        const top=panel.scrollTop,max=Math.max(0,panel.scrollHeight-panel.clientHeight);
        listReturnScroll=Number.isFinite(top)&&Number.isFinite(max)?Math.min(max,Math.max(0,top)):null;
        listReturnFocus=results.contains(document.activeElement)?document.activeElement:
            !openPanel?[...results.children].find(x=>x.dataset.id===offer.branchId)?.querySelector("button"):null;
    }
    if(chosen?.offerId!==offer.offerId){visitDay="";by("visit-day-field").hidden=true;}
    selected = offer.branchId; chosen = offer; panel.dataset.view="detail"; panel.open=true; collapseDesktop(false); by("branch-address").textContent=offer.address; branchDetail(offer);
    for (const marker of g.children) marker.classList.toggle("active", marker.dataset.id === selected);
    for (const card of results.children) card.classList.toggle("active", card.dataset.id === selected);
    routeUI(offer);window.KafeOpenMap?.select(selected);
    if(openPanel){by("branch-title").focus({preventScroll:true});if(mobile.matches)panel.scrollIntoView({block:"start"});}
    else {panel.scrollTop=0;if(rememberList)by("branch-title").focus({preventScroll:true});}
}
function routeUI(offer){
    const pane=by("route");
    const anchor=el("a","مسیریابی در گوگل‌مپ","directions-link");
    anchor.prepend(icon("route"));anchor.href=linkFor(offer);
    anchor.target="_blank";
    anchor.rel="noopener noreferrer";
    anchor.append(el("span"," (باز شدن در تب جدید)","sr"));
    pane.replaceChildren(anchor);
    pane.hidden=false;
}
// PUBLIC_BOUNDED_VENUE_STATUS_BEGIN
function publicDiscoveryResultStatus(data,shownCount,venue){
    const chooseMessage="کارت یا نشان را انتخاب کنید.";
    const noneMessage="کافه‌ای با این جست‌وجو پیدا نشد.";
    // Normal catalog ranks a bounded 30-branch response before this client-side venue filter.
    if(data.preview===false&&data.catalogEnabled===true&&Array.isArray(data.offers)){
        const emptyVenue=venue==="2"?"رستورانی":venue==="1"?"کافه‌ای":"کافه یا رستورانی";
        const received=data.offers.length;
        if(received>=30){
            const windowMessage="فهرست دریافت‌شده شامل "+fa.format(received)+" نتیجه است و ممکن است کامل نباشد.";
            return (shownCount?chooseMessage:"در فهرست دریافت‌شده، "+emptyVenue+" با این فیلتر پیدا نشد.")+
                " "+windowMessage+" برای یافتن نتایج دیگر جست‌وجو را دقیق‌تر کنید.";
        }
        return shownCount?chooseMessage:emptyVenue+" با این جست‌وجو پیدا نشد.";
    }
    return shownCount?chooseMessage:data.preview===true||data.catalogEnabled===true?noneMessage:
        "هنوز فهرست این محیط پیکربندی نشده است.";
}
// PUBLIC_BOUNDED_VENUE_STATUS_END
async function render(rememberSearch=false) {
    const call = ++nonce, historyEpoch=recentSearchEpoch;
    invalidateCurrentSuggestions();
    const explicitTerm=rememberSearch===true?by("query").value:null;
    status.textContent="در حال گرفتن فهرست…";
    const [lat,lon] = origin ?? loc[by("area").value] ?? loc.center;
    const params = new URLSearchParams({q:by("query").value,sort:by("sort").value,lat:String(lat),lon:String(lon)});
    try {
        const response = await fetch("/api/discovery?"+params,{cache:"no-store"});
        if (!response.ok) throw new Error("unavailable");
        const data = await response.json();
        if (call !== nonce) return;
        by("preview").hidden = !data.preview; by("ops-link").hidden = !data.preview;
        by("customer-login-link").hidden=data.preview;by("account-link").hidden=!data.preview;by("my-bookings-open").hidden=!data.preview;
        by("open-favorites").hidden=!data.preview;by("open-orders").hidden=!data.preview;
        if(!data.preview)by("account-access").hidden=true;
        mapOfferList=venueFilter?data.offers.filter(o=>String(o.venueType)===venueFilter):data.offers;
        if(data.preview&&!sessionLoaded){
            if(new URLSearchParams(location.search).get("customer")==="login") accountOpen(null,by("account-link"));
            sessionLoaded=true;request("/session").then(r=>{if(auth!==!!r.signedIn)setSession(r.signedIn);if(r.signedIn)refreshCustomer().catch(()=>{});}).catch(()=>{sessionLoaded=false;});
        }
        listReturnScroll=null;listReturnFocus=null;results.replaceChildren();g.replaceChildren();by("route").hidden=true;
        detailNonce++; chosen=null; resetPayment();resetGuide(true);resetCatalogMenuFilter();by("branch-menu").replaceChildren(); delete panel.dataset.view; by("branch-details").hidden=true;
        by("count").textContent=fa.format(mapOfferList.length);
        status.textContent=publicDiscoveryResultStatus(data,mapOfferList.length,venueFilter);
        panel.querySelector(".discovery-ad-slots")?.remove();
        const placementOffers = (value) => {
            const ids = new Set(Array.isArray(value)?value:[]);
            return mapOfferList.filter(v=>ids.has(v.branchId));
        };
        const searchAds=placementOffers(data.advertising?.search).slice(0,3);
        const mapAds=new Set(placementOffers(data.advertising?.map).map(v=>v.branchId));
        if(searchAds.length){
            const ads=el("section","","discovery-ad-slots");ads.setAttribute("aria-label","تبلیغات جدا از نتایج جست‌وجو");
            ads.append(el("h2","تبلیغات","discovery-ad-title"));
            for(const offer of searchAds){
                const ad=el("button",offer.branchName,"secondary discovery-ad-card");ad.type="button";
                ad.setAttribute("aria-label",offer.branchName+"، آگهی");
                ad.append(el("span","تبلیغ","badge"));
                ad.addEventListener("click",()=>highlight(offer,true));
                ads.append(ad);
            }
            results.after(ads);
        }
        mapOfferList.forEach(v => {
            const pinInfo=venuePin(v);
            const row = el("li","","result");row.dataset.id=v.branchId;
            const choose = el("button","","venue-choice");choose.type="button";
            const symbol=el("span","","venue-symbol");symbol.append(pinInfo.icon.cloneNode(true));
            const text=el("span","","venue-copy");
            text.append(el("strong",v.branchName),el("small",v.address));
            if(v.distanceKilometers!=null)text.append(el("small",fa.format(Number(v.distanceKilometers.toFixed(1)))+" کیلومتر فاصلهٔ تقریبی"));
            const end=el("span","","venue-end");end.append(el("span",fa.format(v.discountBasisPoints/100)+"٪","discount"),icon("arrow"));
            choose.append(symbol,text,end);choose.addEventListener("click",()=>highlight(v,false));
            row.append(choose);
            results.append(row);
            const marker=document.createElementNS(svg,"g");marker.setAttribute("class","pin");marker.setAttribute("tabindex","0");marker.setAttribute("role","button");marker.setAttribute("aria-label",pinInfo.label);
            marker.dataset.id=v.branchId;marker.dataset.venueKind=pinInfo.kind;
            const x=Math.min(728,Math.max(32,(v.longitude-50.777)/.12*760));
            const y=Math.min(558,Math.max(32,(29.008-v.latitude)/.13*590));
            marker.setAttribute("transform","translate("+x+" "+y+")");
            const display=document.createElementNS(svg,"g");display.setAttribute("class","pin-display");
            const width=pinInfo.discount?61:38,left=-width/2;
            const face=document.createElementNS(svg,"rect");face.classList.add("pin-face");
            for(const [key,value] of Object.entries({x:left,y:-36,width,height:35,rx:11}))face.setAttribute(key,value);
            display.append(face);
            const pointer=document.createElementNS(svg,"path");pointer.classList.add("pin-pointer");
            pointer.setAttribute("d","M-5 -3 0 3 5 -3");display.append(pointer);
            for(const [key,value] of Object.entries({x:left+7,y:-29,width:22,height:22}))pinInfo.icon.setAttribute(key,value);
            display.append(pinInfo.icon);
            if(pinInfo.discount){
                const badge=document.createElementNS(svg,"text");badge.setAttribute("class","pin-discount");
                badge.setAttribute("x","14");badge.setAttribute("y","-14");badge.textContent=pinInfo.discount;display.append(badge);
            }
            marker.append(display);marker.addEventListener("click",()=>highlight(v,true));

            if(mapAds.has(v.branchId)){
                marker.setAttribute("aria-label",pinInfo.label+"، تبلیغ روی نقشه");
                const plaque=document.createElementNS(svg,"rect");plaque.classList.add("map-ad-plaque");
                for(const [key,value] of Object.entries({x:-24,y:18,width:48,height:20,rx:9}))plaque.setAttribute(key,value);
                const adLabel=document.createElementNS(svg,"text");adLabel.classList.add("map-ad-label");
                adLabel.setAttribute("x","0");adLabel.setAttribute("y","32");adLabel.textContent="تبلیغ";
                display.append(plaque,adLabel);
            }
            marker.addEventListener("keydown",ev=>{if(ev.key==="Enter"||ev.key===" "){ev.preventDefault();highlight(v,true);}});
            g.append(marker);
        });
        redrawMapBox();window.KafeOpenMap?.render(mapOfferList,v=>highlight(v,true),venuePin);
        const current=mapOfferList.find(v=>v.branchId===selected);if(current) highlight(current,false,false);
        if(explicitTerm!==null&&(data.preview===true||data.catalogEnabled===true))
            rememberRecentSearch(explicitTerm,historyEpoch);
        if(data.preview===false&&data.catalogEnabled===true)setCurrentSuggestionNames(mapOfferList);
    } catch { if(call===nonce){panel.querySelector(".discovery-ad-slots")?.remove();for(const marker of g.children){if(!marker.querySelector(".map-ad-label"))continue;marker.querySelector(".map-ad-label")?.remove();marker.querySelector(".map-ad-plaque")?.remove();const shown=mapOfferList.find(o=>o.branchId===marker.dataset.id);if(shown)marker.setAttribute("aria-label",venuePin(shown).label);}status.textContent="فهرست کافه‌ها فعلاً در دسترس نیست. دوباره جست‌وجو کنید.";} }
}
const mapRoot=by("map"), zoomSizes=[.72,.87,1,1.22,1.5,1.85,2.25,2.75,3.35,4.1,5];
let zoomLevel=2, mapOfferList=[], venueFilter="",accountReturn=null, mobile=matchMedia("(max-width: 850px)");
let focusX=395,focusY=225;
if(mobile.matches)panel.open=false;
function redrawMapBox(){
    const rect=mapRoot.getBoundingClientRect();
    if(rect.width===0||rect.height===0)return;
    const h=(mobile.matches?645:630)/zoomSizes[zoomLevel], w=h*rect.width/rect.height;
    const rightSheet=mobile.matches||discoveryLayout.classList.contains("panel-collapsed")?0:by("panel").getBoundingClientRect().width+81;
    const targetX=mobile.matches?.5:(rect.width-rightSheet)*.56/rect.width;
    const targetY=mobile.matches?.45:.52;
    mapRoot.setAttribute("viewBox",[focusX-w*targetX,focusY-h*targetY,w,h].join(" "));
    const screenScale=h/rect.height;
    for(const pin of g.querySelectorAll(".pin-display"))pin.setAttribute("transform","scale("+screenScale+")");
    by("map-route-layer").querySelector("circle")?.setAttribute("r",String(5*screenScale));
    mapRoot.classList.toggle("street-close",zoomLevel>=4);
}
function zoom(delta,point){if(window.KafeOpenMap?.zoom(delta))return;
    const v=mapRoot.viewBox.baseVal, bbox=mapRoot.getBoundingClientRect();
    const tx=point?(point.x-bbox.left)/bbox.width:0,ty=point?(point.y-bbox.top)/bbox.height:0;
    const anchored=point&&bbox.width>0&&bbox.height>0?[v.x+tx*v.width,v.y+ty*v.height]:null;
    zoomLevel=Math.min(zoomSizes.length-1,Math.max(0,zoomLevel+delta));
    redrawMapBox();
    if(anchored){
        focusX+=anchored[0]-(v.x+tx*v.width);focusY+=anchored[1]-(v.y+ty*v.height);
        redrawMapBox();
    }
    by("zoom-in").disabled=zoomLevel===zoomSizes.length-1;by("zoom-out").disabled=zoomLevel===0;
}
by("zoom-in").addEventListener("click",()=>zoom(1));by("zoom-out").addEventListener("click",()=>zoom(-1));
by("map-reset").addEventListener("click",()=>{
    if(window.KafeOpenMap?.reset())return;focusX=395;focusY=225;zoomLevel=2;zoom(0);
});
function panPixels(dx,dy){
    const size=mapRoot.getBoundingClientRect(),v=mapRoot.viewBox.baseVal;
    if(size.width<=0||size.height<=0)return;
    focusX=Math.max(-500,Math.min(1260,focusX-dx*v.width/size.width));
    focusY=Math.max(-500,Math.min(1090,focusY-dy*v.height/size.height));
    redrawMapBox();
}
const pointers=new Map();
let blockedClick=0,wheelBudget=0,previousWheel=0,gesture=null;
function touchFrame(){
    const entries=[...pointers.values()];if(!entries.length)return null;
    const a=entries[0], b=entries[1];
    return b?{x:(a.x+b.x)/2,y:(a.y+b.y)/2,d:Math.hypot(a.x-b.x,a.y-b.y)}:{x:a.x,y:a.y,d:0};
}
mapRoot.addEventListener("pointerdown",event=>{
    if(event.pointerType==="mouse"&&event.button!==0)return;
    pointers.set(event.pointerId,{x:event.clientX,y:event.clientY});
    const frame=touchFrame();gesture={...frame,base:frame.d,started:pointers.size>1};
    if(pointers.size>1)for(const id of pointers.keys()){try{mapRoot.setPointerCapture(id);}catch{}}
});
mapRoot.addEventListener("pointermove",event=>{
    if(!pointers.has(event.pointerId)||!gesture)return;
    pointers.set(event.pointerId,{x:event.clientX,y:event.clientY});const f=touchFrame();
    if(!gesture.started&&Math.hypot(f.x-gesture.x,f.y-gesture.y)<5)return;
    if(!gesture.started){gesture.started=true;try{mapRoot.setPointerCapture(event.pointerId);}catch{}}
    mapRoot.classList.add("dragging");panPixels(f.x-gesture.x,f.y-gesture.y);
    if(f.d&&gesture.base&&Math.abs(Math.log(f.d/gesture.base))>.15){zoom(f.d>gesture.base?1:-1,f);gesture.base=f.d;}
    gesture.x=f.x;gesture.y=f.y;
});
function releasePointer(event){
    if(!pointers.has(event.pointerId))return;
    if(gesture?.started)blockedClick=performance.now()+220;
    pointers.delete(event.pointerId);const f=touchFrame();gesture=f?{...f,base:f.d,started:true}:null;
    if(!gesture)mapRoot.classList.remove("dragging");
}
for(const type of ["pointerup","pointercancel","lostpointercapture"])mapRoot.addEventListener(type,releasePointer);
window.addEventListener("pointerup",releasePointer);window.addEventListener("pointercancel",releasePointer);
mapRoot.addEventListener("click",event=>{
    if(performance.now()<blockedClick){event.preventDefault();event.stopPropagation();return;}
},true);
mapRoot.addEventListener("dblclick",event=>{if(!event.target.closest(".pin"))zoom(1,{x:event.clientX,y:event.clientY});});
mapRoot.addEventListener("wheel",event=>{
    event.preventDefault();
    if(performance.now()-previousWheel>160)wheelBudget=0;
    previousWheel=performance.now();
    wheelBudget+=event.deltaY*(event.deltaMode===1?15:event.deltaMode===2?150:1);
    if(Math.abs(wheelBudget)>=45){zoom(wheelBudget<0?1:-1,{x:event.clientX,y:event.clientY});wheelBudget=0;}
},{passive:false});
mapRoot.addEventListener("keydown",event=>{
    if(event.target!==mapRoot)return;
    const pan={ArrowLeft:[50,0],ArrowRight:[-50,0],ArrowUp:[0,50],ArrowDown:[0,-50]};
    if(pan[event.key]){event.preventDefault();panPixels(...pan[event.key]);}
    else if(["+","=","-"].includes(event.key)){event.preventDefault();zoom(event.key==="-"?-1:1);}
});
function accountOpen(target,trigger=document.activeElement){
    if(by("account-link").hidden)return;
    const access=by("account-access");accountReturn=trigger;accountTarget=target;access.hidden=false;
    const pane=by("customer-panel");if(target&&auth)pane.open=true;
    access.scrollTop=0;by("account-title").focus();
    if(target&&auth){if(target==="my-orders")scrollBookings(trigger===by("receipt-bookings")?recentBookingId:null);else by(target).scrollIntoView({block:"start"});}
}
function accountClose(){
    by("account-access").hidden=true;accountTarget=null;
    if(accountReturn instanceof HTMLElement)accountReturn.focus();
}
by("account-link").addEventListener("click",event=>{event.preventDefault();accountOpen();});
by("my-bookings-open").prepend(icon("clock"));
by("my-bookings-open").addEventListener("click",event=>{showBookings("current");accountOpen("my-orders",event.currentTarget);});
by("receipt-bookings").addEventListener("click",event=>{showBookings("current");accountOpen("my-orders",event.currentTarget);});
by("account-close").addEventListener("click",accountClose);
for(const button of document.querySelectorAll("[data-account-section]"))
    button.addEventListener("click",()=>accountOpen(button.dataset.accountSection));
document.addEventListener("keydown",event=>{if(event.key==="Escape"&&!by("account-access").hidden)accountClose();});
const discoveryLayout=document.querySelector(".layout");
const panelControl=by("panel-visibility");zoom(0);new ResizeObserver(redrawMapBox).observe(mapRoot);
function collapseDesktop(collapse){
    discoveryLayout.classList.toggle("panel-collapsed",collapse);
    panelControl.setAttribute("aria-expanded",String(!collapse));
    panelControl.textContent=collapse?"‹":"›";
    panel.inert=collapse;redrawMapBox();
}
panelControl.addEventListener("click",()=>collapseDesktop(!discoveryLayout.classList.contains("panel-collapsed")));
// RESPONSIVE_PANEL_CONTEXT_BEGIN
mobile.addEventListener("change",()=>{
    // Do not hide the currently focused public result, or an open cafe detail,
    // when the viewport becomes narrow. A deliberately collapsed panel stays closed.
    const active=document.activeElement,summary=panel.querySelector("summary");
    const focusedContent=panel.contains(active)&&!summary?.contains(active);
    const keepOpen=panel.open&&!panel.inert&&(focusedContent||panel.dataset.view==="detail");
    collapseDesktop(false);
    panel.open=!mobile.matches||keepOpen;
});
// RESPONSIVE_PANEL_CONTEXT_END
function clearBranch(){
    listReturnScroll=null;listReturnFocus=null;
    const previous=selected;selected=null;chosen=null;visitDay="";by("visit-day-field").hidden=true;detailNonce++;resetPayment();resetGuide(true);resetCatalogMenuFilter();by("branch-menu").replaceChildren();
    delete panel.dataset.view;by("branch-details").hidden=true;by("route").hidden=true;
    for(const node of [...g.children,...results.children])node.classList.remove("active");
    window.KafeOpenMap?.select(null);return previous;
}
by("branch-back").addEventListener("click",()=>{
    const returnTop=listReturnScroll,returnFocus=listReturnFocus,last=clearBranch();
    const buttons=[...results.querySelectorAll(".venue-choice")];
    const card=buttons.find(x=>x.closest(".result")?.dataset.id===last);
    const max=Math.max(0,panel.scrollHeight-panel.clientHeight);
    panel.scrollTop=Number.isFinite(returnTop)&&Number.isFinite(max)?Math.min(max,Math.max(0,returnTop)):0;
    // Do not move focus into a result hidden outside the restored scroll viewport.
    const viewport=panel.getBoundingClientRect(),summary=panel.querySelector("summary"),header=summary?.getBoundingClientRect();
    const top=Math.max(viewport.top,0,header?.height>0&&header.bottom>viewport.top&&header.top<=viewport.top+2?header.bottom:viewport.top),bottom=Math.min(viewport.bottom,window.innerHeight);
    const visible=target=>{
        if(!target?.isConnected||!results.contains(target))return false;
        const box=target.getBoundingClientRect();
        return box.width>0&&box.height>0&&Math.min(bottom,box.bottom)-Math.max(top,box.top)>=Math.min(16,box.height);
    };
    (visible(card)?card:visible(returnFocus)?returnFocus:buttons.find(visible)??(header?.height>0&&header.bottom>0&&header.top<window.innerHeight?summary:by("query"))).focus({preventScroll:true});
});
document.querySelector(".skip").addEventListener("click",event=>{event.preventDefault();clearBranch();collapseDesktop(false);panel.open=true;results.focus();});
by("browse-map").addEventListener("click",()=>{
    if(!by("account-access").hidden)accountClose();clearBranch();collapseDesktop(false);panel.open=true;
    window.scrollTo({top:0});by("query").focus({preventScroll:true});
});
for(const button of document.querySelectorAll("[data-venue]")){
    if(button.dataset.venue)button.prepend(venuePin({venueType:button.dataset.venue,branchName:""}).icon);
    button.addEventListener("click",()=>{
    venueFilter=button.dataset.venue;clearBranch();
    for(const candidate of document.querySelectorAll("[data-venue]"))candidate.setAttribute("aria-pressed",String(candidate===button));
    render();
});}
by("purchase-auth").addEventListener("click",event=>accountOpen(null,event.currentTarget));
window.KafeStreetMap.streets().catch(()=>{});
render();
