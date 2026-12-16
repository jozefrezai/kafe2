"use strict";
const by = id => document.getElementById(id);
const fa = new Intl.NumberFormat("fa-IR");
const loc = {center:[28.968,50.84],north:[28.978,50.838],coast:[28.968,50.825]};
const svg = "http://www.w3.org/2000/svg";
const g = by("markers"), results = by("results"), panel = by("panel"), status = by("status");
let selected = null, chosen = null, origin = null, nonce = 0, detailNonce = 0;
let auth = false, challenge = null, challengeAccount = null, attempt = null, purchaseToken = null, sessionLoaded = false;
let timer = null, expiresAt = 0, pendingPayment=null, walletOnly=false;
const previewApi = "/api/discovery/preview";
function setSession(yes) {
    auth=!!yes; by("purchase-auth").hidden=auth; by("start-auth").hidden=auth; by("start-purchase").hidden=!auth;
    by("end-session").hidden=!auth;
    by("customer-panel").hidden=!auth;by("favorite-action").hidden=!auth;
    by("accept-transfer").hidden=!auth;by("account-choice").disabled=auth;by("wallet-use").hidden=!auth;
    if(auth){by("test-code-group").hidden=true;}
    else {
        for(const id of ["my-orders","my-favorites","my-tickets","my-devices"])by(id).replaceChildren();by("display-name").value="";
        by("my-wallet").textContent="";by("customer-status").textContent="";favoriteBranchIds=new Set();by("wallet-request").value="0";by("wallet-request").max="0";by("wallet-limit").textContent="";
    }
}
let favoriteBranchIds=new Set();
function updateFavoriteLabel(){
    by("favorite-action").textContent=chosen&&favoriteBranchIds.has(chosen.branchId)?"حذف از علاقه‌مندی‌ها":"افزودن به علاقه‌مندی‌ها";
}
async function refreshCustomer(){
    if(!auth)return;
    const [r,profile]=await Promise.all([request("/customer"),request("/profile")]);if(!auth)return;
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
    const orders=by("my-orders");orders.replaceChildren();
    for(const o of r.orders){
        const item=el("li",o.name+" · "+
            new Intl.DateTimeFormat("fa-IR",{timeZone:"Asia/Tehran",hour:"2-digit",minute:"2-digit"}).format(new Date(o.startsUtc))+
            " · "+(status[o.state]||"در حال بررسی"));
        const action=(title,run)=>{
            const button=el("button",title,"secondary");button.type="button";
            button.addEventListener("click",async()=>{
                button.disabled=true;
                try{await run();}catch(e){by("customer-status").textContent=e.message;}finally{button.disabled=false;}
            });
            item.append(button);
        };
        if(o.state==="Confirmed")action("نمایش کد حضور تازه",async()=>{
            const r=await request("/pin",{bookingId:o.bookingId});
            by("customer-status").textContent="کد حضور فقط برای استفاده در این دمو: "+r.pin;
            item.querySelector(".visit-qr")?.remove();
            const card=el("div","","visit-qr"), image=document.createElement("img");
            image.src="data:image/png;base64,"+r.qrPng;image.width=168;image.height=168;image.alt="کد QR حضور آزمایشی";
            const text=document.createElement("input");text.value=r.qr;text.readOnly=true;text.dir="ltr";
            text.setAttribute("aria-label","متن QR آزمایشی برای کافه‌دار");
            card.append(image,text);item.append(card);
        });
        if(o.state==="Confirmed"){
            action("در مسیرم",async()=>{
                await request("/on-my-way",{bookingId:o.bookingId});
                by("customer-status").textContent="به کافه اطلاع دادید در مسیر هستید؛ موقعیت مکانی ارسال نشد.";
            });
            const clock=document.createElement("input");clock.type="time";clock.setAttribute("aria-label","ساعت تازه در همان روز");
            const offerFlag=el("label"," استفاده از پیشنهاد فعال جدید");
            const useNew=document.createElement("input");useNew.type="checkbox";offerFlag.prepend(useNew);
            item.append(clock,offerFlag);
            action("تغییر ساعت آزمایشی",async()=>{
                if(!clock.value)throw new Error("ساعت جدید را وارد کنید.");
                const r=await request("/change-time",{requestId:crypto.randomUUID(),bookingId:o.bookingId,time:clock.value,
                    useCurrentOffer:useNew.checked});
                if(!r.quote){await refreshCustomer();by("customer-status").textContent="ساعت رزرو تغییر کرد.";return;}
                item.querySelector(".move-difference")?.remove();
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
                                const pay=el("button","پرداخت ساختگی اختلاف","secondary");pay.type="button";box.append(pay);
                                pay.addEventListener("click",async()=>{
                                    pay.disabled=true;
                                    try{
                                        const y=await request("/change-time-receipt",{attemptId:x.attemptId});
                                        await refreshCustomer();by("customer-status").textContent=y.moved?
                                            "اختلاف ساختگی پرداخت و ساعت جدید ثبت شد.":"رسید آزمایشی قبلاً بررسی شده بود.";
                                    }catch(e){by("customer-status").textContent=e.message;pay.disabled=false;}
                                });
                            }else{
                                await refreshCustomer();by("customer-status").textContent="اختلاف ثبت شد و ساعت رزرو تغییر کرد.";
                            }
                        }catch(e){by("customer-status").textContent=e.message;control.disabled=false;}
                    });
                };
                choice(r.differenceRial<0?"تأیید برگشت و تغییر ساعت":"تسویهٔ اختلاف با کیف پول نمونه",false);
                if(r.differenceRial>0)choice("آغاز پرداخت ساختگی اختلاف",true);
                item.append(box);
            });
            const destination=el("select","");destination.setAttribute("aria-label","حساب نمونهٔ گیرنده");
            for(const i of [1,2]){const opt=el("option","گیرنده: مشتری نمونه "+fa.format(i));opt.value=String(i);destination.append(opt);}
            destination.value=by("account-choice").value==="1"?"2":"1";item.append(destination);
            action("ساخت دعوت انتقال",async()=>{
                const r=await request("/transfer-request",{bookingId:o.bookingId,account:Number(destination.value)});
                const invitation=document.createElement("input");invitation.readOnly=true;invitation.dir="ltr";
                invitation.value=r.transferId;invitation.setAttribute("aria-label","شناسهٔ دعوت انتقال؛ برای گیرنده کپی کنید");
                item.append(invitation);invitation.select();by("customer-status").textContent="شناسهٔ دعوت را کپی کنید و در حساب مقصد، پذیرش انتقال را بزنید.";
            });
            let asked=false;
            action("لغو رزرو آزمایشی",async()=>{
                if(!asked){
                    asked=true;by("customer-status").textContent="برای لغو قطعی، همین دکمه را دوباره بزنید. مبلغ برگشت تابع ساعت لغو است.";return;
                }
                const r=await request("/cancel",{bookingId:o.bookingId});
                await refreshCustomer();by("customer-status").textContent="لغو شد. برگشت به کیف پول آزمایشی: "+fa.format(r.walletRial/10)+" تومان.";
            });
        }
        if(o.state==="NoShow"){
            const claim=document.createElement("input");claim.maxLength=500;claim.placeholder="دلیل درخواست برگشت";item.append(claim);
            action("درخواست برگشت آزمایشی",async()=>{
                if(!claim.value.trim())throw new Error("دلیل را وارد کنید.");
                await request("/no-show-refund",{bookingId:o.bookingId,reason:claim.value});
                by("customer-status").textContent="درخواست به بررسی مدیر رفت؛ وجهی خودکار برنگشت.";
            });
        }
        if(o.state==="Arrived"){
            const stars=el("select","");stars.setAttribute("aria-label","امتیاز کافه");
            for(let i=5;i>=1;i--){const o=el("option",fa.format(i)+" ستاره");o.value=String(i);stars.append(o);}
            const privateNote=document.createElement("input");privateNote.maxLength=500;privateNote.placeholder="نظر اختیاری؛ فقط برای مدیر";
            item.append(stars,privateNote);
            action("ثبت امتیاز",async()=>{
                await request("/rating",{bookingId:o.bookingId,stars:Number(stars.value),privateComment:privateNote.value});
                privateNote.value="";by("customer-status").textContent="امتیاز ثبت شد؛ متن نظر فقط برای مدیر است.";
            });
        }
        if(o.state==="Arrived"&&!o.invoice){
            const extra=document.createElement("input");extra.type="number";extra.min="1";extra.max="100000";extra.step="1";
            extra.placeholder="مبلغ افزایش به تومان";extra.setAttribute("aria-label","مبلغ افزایش سفارش");
            item.append(extra);
            action("آغاز افزایش خرید آزمایشی",async()=>{
                if(!extra.value||!extra.checkValidity())throw new Error("مبلغ اضافه را به تومان وارد کنید.");
                const r=await request("/increase",{requestId:crypto.randomUUID(),purchaseId:o.purchaseId,nominalRial:Number(extra.value)*10});
                const ready=el("div","مبلغ اضافه پس از تخفیف: "+fa.format(r.amountRial/10)+" تومان");
                const pay=el("button","پرداخت ساختگی افزایش","secondary");pay.type="button";ready.append(pay);item.append(ready);
                pay.addEventListener("click",async()=>{
                    pay.disabled=true;
                    try{
                        await request("/increase-receipt",{paymentId:r.paymentId,attemptId:r.attemptId});
                        await refreshCustomer();by("customer-status").textContent="افزایش آزمایشی به سفارش اضافه شد؛ کافه‌دار فقط مطلع شد.";
                    }catch(e){by("customer-status").textContent=e.message;pay.disabled=false;}
                });
            });
        }
        if(o.invoice){
            item.append(el("small","فاکتور نمونه · "+fa.format(o.invoice.nominalRial/10)+" تومان"+
                (o.invoice.state==="Accepted"?" · تأیید شده":o.invoice.state==="Disputed"?" · در بررسی اعتراض":"")));
            if(o.invoice.state==="Issued"){
                action("تأیید فاکتور",async()=>{
                    await request("/invoice",{purchaseId:o.purchaseId,invoiceId:o.invoice.id,accept:true});
                    await refreshCustomer();by("customer-status").textContent="فاکتور تأیید شد.";
                });
                const reason=document.createElement("input");reason.maxLength=300;reason.placeholder="دلیل اعتراض آزمایشی";
                reason.setAttribute("aria-label","دلیل اعتراض به فاکتور");
                item.append(reason);
                action("ثبت اعتراض",async()=>{
                    if(!reason.value.trim())throw new Error("دلیل اعتراض را بنویسید.");
                    await request("/invoice",{purchaseId:o.purchaseId,invoiceId:o.invoice.id,accept:false,reason:reason.value});
                    await refreshCustomer();by("customer-status").textContent="اعتراض ثبت شد.";
                });
            }
        }
        orders.append(item);
    }
    if(!r.orders.length)orders.append(el("li","هنوز سفارشی ندارید."));
    favoriteBranchIds=new Set(r.favorites.map(x=>x.id));updateFavoriteLabel();
    by("my-favorites").replaceChildren(...(r.favorites.length?r.favorites.map(x=>el("li",x.name)):[el("li","هنوز کافه‌ای ذخیره نشده.")]));
    const balance=Math.floor((r.wallet?.availableRial??0)/10);
    by("my-wallet").textContent=fa.format(balance)+" تومان قابل استفاده (نمونه)";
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
    await refreshCustomer();by("customer-status").textContent="نام نمایشی نمونه ذخیره شد.";
},"customer-status");
asyncButton("send-ticket",async()=>{
    await request("/ticket",{requestId:crypto.randomUUID(),subject:by("ticket-subject").value,
        message:by("ticket-message").value});
    by("ticket-subject").value="";by("ticket-message").value="";
    await refreshCustomer();by("customer-status").textContent="تیکت آزمایشی ثبت شد.";
},"customer-status");
function resetPayment() {
    attempt=null; purchaseToken=null; by("payment-options").hidden=true; by("test-receipt").textContent="";
    clearInterval(timer);timer=null;expiresAt=0;pendingPayment=null;walletOnly=false;by("hold-timer").textContent="";by("test-purchase-terms").textContent="";
}
async function request(path, body) {
    const opts=body===undefined?{cache:"no-store"}:{cache:"no-store",method:"POST",
        headers:{"Content-Type":"application/json"},body:JSON.stringify(body)};
    const reply=await fetch(previewApi+path,opts);
    if(reply.status===401){setSession(false);throw new Error("برای ادامه وارد شوید.");}
    if(reply.status===404)throw new Error("این کار فقط در نسخهٔ آزمایشی فعال است.");
    const data=await reply.json();
    if(!reply.ok)throw new Error(data.message||"عملیات آزمایشی انجام نشد.");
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
    by("test-auth-status").textContent="پیامک واقعی ارسال نشد. کد نمونه: "+r.sampleCode;
    by("test-code-group").hidden=false;by("test-code").focus();
},"test-auth-status");
asyncButton("verify-code",async()=>{
    if(!challenge)throw new Error("ابتدا کد نمونه دریافت کنید.");
    const code=by("test-code").value.trim().replace(/[۰-۹]/g,c=>String(c.charCodeAt(0)-1776))
        .replace(/[٠-٩]/g,c=>String(c.charCodeAt(0)-1632));
    const r=await request("/signin",{challenge,code,account:challengeAccount,deviceLabel:by("device-label").value});
    const forPurchase=accountReturn===by("purchase-auth")&&!by("test-purchase").hidden;
    setSession(r.signedIn);by("test-code").value="";by("test-auth-status").textContent="وارد شدید. انتخاب شما حفظ شد.";
    if(r.signedIn&&forPurchase){accountClose();by("start-purchase").focus();by("test-receipt").textContent="وارد شدید. انتخاب شما حفظ شد.";}await refreshCustomer();
},"test-auth-status");
asyncButton("start-purchase",async()=>{
    if(!chosen||!by("slot-select").value)throw new Error("یک زمان آزاد انتخاب کنید.");
    const mode=by("order-mode").value, fromWallet=by("wallet-request");
    if(!fromWallet.checkValidity())throw new Error("مبلغ کیف پول از اعتبار موجود بیشتر است یا معتبر نیست.");
    purchaseToken??=crypto.randomUUID();
    const r=await request("/purchase",{requestId:purchaseToken,branchId:chosen.branchId,offerId:chosen.offerId,
        startsUtc:by("slot-select").value,party:Number(by("party").value),variantId:mode==="credit"?null:mode,
        walletRial:Number(fromWallet.value||0)*10});
    attempt=r.attemptId;pendingPayment=r.paymentId;walletOnly=r.gatewayRial===0;
    by("payment-options").hidden=false;by("simulation-options").hidden=walletOnly;
    by("confirm-payment").textContent=walletOnly?"تأیید پرداخت از کیف پول نمونه":"اجرای پرداخت ساختگی";
    clearInterval(timer);
    expiresAt=performance.now()+r.remainingSeconds*1000;
    const countdown=()=>{
        const seconds=Math.max(0,Math.ceil((expiresAt-performance.now())/1000));
        by("hold-timer").textContent="زمان باقی‌ماندهٔ آزمایشی: "+"\u2066"+fa.format(Math.floor(seconds/60))+":"+String(seconds%60).padStart(2,"0").replace(/\d/g,d=>fa.format(Number(d)))+"\u2069";
        if(!seconds){
            clearInterval(timer);timer=null;by("payment-options").hidden=true;attempt=null;
            by("test-receipt").textContent="نگه‌داشت پایان یافت. پرداخت انجام نشد.";
        }
    };
    timer=setInterval(countdown,500);countdown();
    const percent=x=>fa.format(x/100)+"٪", c=r.cancellation;
    by("test-purchase-terms").textContent="ساعت رزرو: "+r.localTime+" به وقت بوشهر · حداقل خرید این میز پیش از تخفیف: "+
        (r.minimumRial>0?fa.format(r.minimumRial/10)+" تومان":"بدون حداقل")+"؛ برگشت لغو به کیف پول: بیش از ۲۴ ساعت "+percent(c.overTwentyFourHours)+
        "، ۶ تا ۲۴ ساعت "+percent(c.sixToTwentyFourHours)+"، ۲ تا کمتر از ۶ ساعت "+percent(c.twoToSixHours)+
        "، از شروع تا کمتر از ۲ ساعت مانده "+percent(c.underTwoHours)+
        ". پس از شروع، قواعد دیرکرد و عدم مراجعه اعمال می‌شود. در صورت عدم مراجعه، برگشت خودکار نیست"+
        (r.noShowManualRefundBasisPoints>0?"؛ درخواست بازگشت "+percent(r.noShowManualRefundBasisPoints)+" به کیف پول نیاز به تأیید مدیر دارد.":".");
    by("test-receipt").textContent="مبلغ اولیه: "+fa.format(r.originalRial/10)+" تومان · تخفیف: "+
        fa.format(r.discountBasisPoints/100)+"٪ · مبلغ نهایی: "+fa.format(r.amountRial/10)+" تومان · کیف پول: "+
        fa.format(r.walletRial/10)+" تومان · درگاه: "+fa.format(r.gatewayRial/10)+" تومان.";
});
asyncButton("confirm-payment",async()=>{
    if(!walletOnly&&!attempt||walletOnly&&!pendingPayment)throw new Error("ابتدا خرید آزمایشی را آغاز کنید.");
    if(expiresAt<=performance.now())throw new Error("مهلت نگه‌داشت به پایان رسیده؛ پرداخت انجام نشد.");
    const r=walletOnly?await request("/wallet-receipt",{paymentId:pendingPayment}):
        await request("/receipt",{attemptId:attempt,simulation:by("simulation").value});
    if(r.pending){by("test-receipt").textContent=r.message;return;}
    if(!r.confirmed)throw new Error("رزرو آزمایشی قطعی نشد.");
    by("payment-options").hidden=true;by("start-purchase").hidden=true;clearInterval(timer);timer=null;await refreshCustomer();
    by("test-receipt").textContent="رزرو آزمایشی قطعی شد. مبلغ: "+fa.format(r.amountRial/10)+
        " تومان. هیچ پولی پرداخت نشد. شناسه: "+r.bookingId;
});
asyncButton("end-session",async()=>{
    await request("/logout",{});setSession(false);resetPayment();challenge=null;challengeAccount=null;
    by("test-code-group").hidden=true;by("test-code").value="";by("test-auth-status").textContent="از حساب آزمایشی خارج شدید.";
},"test-auth-status");
asyncButton("accept-transfer-btn",async()=>{
    const r=await request("/transfer-accept",{transferId:by("transfer-code").value.trim()});
    by("transfer-code").value="";await refreshCustomer();
    by("test-auth-status").textContent=r.pin?"انتقال آزمایشی پذیرفته شد. کد ورود تازه: "+r.pin:"انتقال قبلاً پذیرفته شده است.";
},"test-auth-status");
for(const id of ["slot-select","order-mode","wallet-request"])by(id).addEventListener("change",resetPayment);
by("party").addEventListener("change", () => {if(chosen) branchDetail(chosen);});
async function branchDetail(offer) {
    const call=++detailNonce, box=by("branch-details");
    box.hidden=false;by("branch-title").textContent=offer.branchName;by("public-stars").textContent="";
    resetPayment();by("test-purchase").hidden=true;
    by("branch-app").textContent="در حال گرفتن ظرفیت و منو…";
    by("branch-slots").replaceChildren();by("branch-menu").replaceChildren();
    try {
        const response=await fetch("/api/discovery/branch/"+encodeURIComponent(offer.branchId)+"?"+
            new URLSearchParams({offerId:offer.offerId,party:by("party").value}),{cache:"no-store"});
        if(!response.ok)throw new Error();
        const data=await response.json();if(call!==detailNonce)return;
        request("/stars/"+encodeURIComponent(offer.branchId)).then(r=>{
            if(call===detailNonce)by("public-stars").textContent=r.count?
                fa.format(Number(r.average.toFixed(1)))+" از ۵ · "+fa.format(r.count)+" امتیاز":"هنوز امتیازی ثبت نشده.";
        }).catch(()=>{});
        by("branch-app").textContent="ظرفیت نمایش‌داده‌شده آزمایشی است و رزرو را قطعی نمی‌کند.";
        const slots=data.slots??[];
        by("branch-slots").append(el("li",slots.length?"ساعت‌های دارای میز:":"برای این تعداد نفر میز آزادی در بازهٔ نمونه نیست."));
        for(const x of slots)by("branch-slots").append(el("li",x.time+" · "+fa.format(x.tables)+" میز"+
            (x.minimumRial>0?" · حداقل "+fa.format(x.minimumRial/10)+" تومان":"")));
        by("branch-menu").append(el("li",data.menu.length?"منوی کافه:":"در این شعبهٔ نمونه هنوز منو ثبت نشده."));
        by("slot-select").replaceChildren(...slots.map(s=>{const o=el("option",s.time);o.value=s.startsUtc;return o;}));
        const credit=el("option","اعتبار ۳۰۰٬۰۰۰ تومانی (نمونه)");credit.value="credit";
        by("order-mode").replaceChildren(credit,...data.menu.filter(x=>x.inStock).map(x=>{
            const o=el("option","پیش‌سفارش: "+x.name);o.value=x.variantId;return o;
        }));
        by("test-purchase").hidden=!data.preview||slots.length===0;
        if(!by("test-purchase").hidden)request("/session").then(r=>{if(call===detailNonce){setSession(r.signedIn);if(r.signedIn)refreshCustomer().catch(()=>{});}}).catch(()=>{});
        for(const x of data.menu)by("branch-menu").append(el("li",x.name+(x.size?" · "+x.size:"")+
            " · "+fa.format(x.priceRial/10)+" تومان"+(x.inStock?"":" (ناموجود)")));
    }catch{if(call===detailNonce)by("branch-app").textContent="جزئیات شعبه فعلاً در دسترس نیست.";}
}
by("filters").addEventListener("submit", e => { e.preventDefault(); render(); });
by("sort").addEventListener("change", render);
by("area").addEventListener("change", () => { origin = null; render(); });
by("locate").addEventListener("click", () => {
    if (!navigator.geolocation) { status.textContent = "موقعیت در دسترس نیست؛ محله‌ای را انتخاب کنید."; return; }
    navigator.geolocation.getCurrentPosition(data => {
        origin = [data.coords.latitude,data.coords.longitude]; by("sort").value = "near"; render();
    }, () => { status.textContent = "دسترسی به موقعیت داده نشد. مرتب‌سازی با محلهٔ انتخابی کار می‌کند."; }, {timeout: 7000});
});
const el = (tag, text, cls) => {const e=document.createElement(tag);e.textContent=text;if(cls)e.className=cls;return e;};
const linkFor = offer => {
    const url = new URL("https://www.google.com/maps/dir/");
    url.searchParams.set("api","1");url.searchParams.set("destination",offer.latitude+","+offer.longitude);
    return url.href;
};
function highlight(offer, openPanel) {
    selected = offer.branchId; chosen = offer; panel.dataset.view="detail"; panel.open=true; collapseDesktop(false); by("branch-address").textContent=offer.address; branchDetail(offer); window.KafeGoogleMap?.select(selected);
    for (const marker of g.children) marker.classList.toggle("active", marker.dataset.id === selected);
    for (const card of results.children) card.classList.toggle("active", card.dataset.id === selected);
    routeUI(offer);
    if(openPanel){by("branch-title").focus({preventScroll:true});if(mobile.matches)panel.scrollIntoView({block:"start"});}
    else panel.scrollTop=0;
}
let routeRun=0,pickRoute=false;
function clearRouteDrawing(){
    routeRun++;pickRoute=false;mapRoot.classList.remove("pick-route");
    window.KafeStreetMap?.clear();
}
function fitStreetRoute(points){
    const xs=points.map(p=>p[0]),ys=points.map(p=>p[1]),r=mapRoot.getBoundingClientRect();
    const sheet=mobile.matches?0:by("panel").getBoundingClientRect().width+81;
    const freeW=Math.max(r.width-sheet,150),freeH=mobile.matches?Math.max(r.height*.47,150):r.height*.8;
    const available=Math.max((Math.max(...xs)-Math.min(...xs)+45)*r.height/freeW,(Math.max(...ys)-Math.min(...ys)+40)*r.height/freeH);
    const unit=mobile.matches?645:630;
    const found=zoomSizes.findLastIndex(z=>unit/z>=available);
    zoomLevel=Math.min(Math.max(0,found),mobile.matches?5:7);
    focusX=(Math.max(...xs)+Math.min(...xs))/2;
    focusY=(Math.max(...ys)+Math.min(...ys))/2+(mobile.matches?unit/zoomSizes[zoomLevel]*.15:0);
    zoom(0);
}
function routeUI(offer){
    clearRouteDrawing();
    const pane=by("route");
    const anchor=el("a","مسیریابی در گوگل‌مپ");
    anchor.href=linkFor(offer);anchor.target="_blank";anchor.rel="noopener noreferrer";
    const note=el("p","مبدأ پیش‌فرض: محلهٔ انتخابی؛ اگر موقعیت را فعال کرده باشید، موقعیت شما در همین مرورگر.","status");
    note.setAttribute("role","status");
    const actions=el("div","","route-actions");
    const show=el("button","نمایش مسیر پیاده","secondary");
    const pick=el("button","انتخاب مبدأ روی نقشه","secondary");
    for(const b of [show,pick])b.type="button";
    async function run(start){
        const generation=++routeRun;
        window.KafeStreetMap?.clear();show.disabled=true;pick.disabled=true;note.textContent="در حال محاسبهٔ مسیر…";
        try{
            const to=[offer.latitude,offer.longitude];
            if(window.KafeGoogleMap?.available()){
                // Precise browser location stays in the local route engine.
                if(origin===start)window.KafeGoogleMap.useLocal();
                else {
                    const ok=await window.KafeGoogleMap.route(start,offer);
                    if(generation!==routeRun)return;
                    if(ok){note.textContent="مسیر پیاده روی نقشه نمایش داده شد.";return;}
                }
            }
            const result=await window.KafeStreetMap.route(start,to);
            if(generation!==routeRun)return;
            if(result.kind==="outside"){note.textContent="مبدأ یا کافه نزدیک خیابان‌های پوشش‌داده‌شده نیست. مبدأ دیگری انتخاب کنید یا از لینک بیرونی استفاده کنید.";return;}
            if(result.kind==="same"){note.textContent="مبدأ و کافه به یک نقطه از شبکهٔ خیابان نزدیک‌اند. برای مسیر بلندتر مبدأ دیگری انتخاب کنید.";return;}
            if(result.kind!=="ok"){note.textContent="در دادهٔ محلی مسیر پیادهٔ پیوسته پیدا نشد. از لینک بیرونی استفاده کنید.";return;}
            fitStreetRoute(window.KafeStreetMap.paint(result.route));
            const dist=result.length<1000?fa.format(result.length)+" متر":fa.format(Number((result.length/1000).toFixed(1)))+" کیلومتر";
            const minutes=fa.format(Math.max(1,Math.round(result.length/75)));
            note.textContent="مسیر پیاده: "+dist+"، حدود "+minutes+" دقیقه. مسیر تا نزدیک‌ترین خیابان به کافه محاسبه شده است.";
        }catch{if(generation===routeRun)note.textContent="دادهٔ مسیر در دسترس نیست. از لینک بیرونی استفاده کنید.";}
        finally{if(generation===routeRun){show.disabled=false;pick.disabled=false;}}
    }
    function stopPicking(){pickRoute=false;mapRoot.classList.remove("pick-route");pick.setAttribute("aria-pressed","false");}
    show.addEventListener("click",()=>{stopPicking();run(origin??loc[by("area").value]??loc.center);});
    pick.setAttribute("aria-pressed","false");
    pick.addEventListener("click",()=>{
        if(window.KafeGoogleMap?.available()){note.textContent="برای نقشهٔ زنده از «موقعیت من» یا انتخاب محله استفاده کنید.";return;}
        if(pickRoute){stopPicking();note.textContent="انتخاب مبدأ لغو شد.";return;}
        pickRoute=(coords)=>{stopPicking();run(coords);};pick.setAttribute("aria-pressed","true");mapRoot.classList.add("pick-route");
        note.textContent="یک نقطه روی نقشه را بزنید؛ با صفحه‌کلید می‌توانید نقشه را جابه‌جا کنید و Enter بزنید.";
        mapRoot.focus({preventScroll:true});
    });
    actions.append(show,pick,anchor);pane.replaceChildren(actions,note);pane.hidden=false;
}

async function render() {
    const call = ++nonce;
    status.textContent="در حال گرفتن فهرست…";
    const [lat,lon] = origin ?? loc[by("area").value] ?? loc.center;
    const params = new URLSearchParams({q:by("query").value,sort:by("sort").value,lat:String(lat),lon:String(lon)});
    try {
        const response = await fetch("/api/discovery?"+params,{cache:"no-store"});
        if (!response.ok) throw new Error("unavailable");
        const data = await response.json();
        if (call !== nonce) return;
        by("preview").hidden = !data.preview; by("ops-link").hidden = !data.preview;
        by("account-link").hidden=!data.preview;
        by("open-favorites").hidden=!data.preview;by("open-orders").hidden=!data.preview;
        if(!data.preview)by("account-access").hidden=true;
        mapOfferList=venueFilter?data.offers.filter(o=>String(o.venueType)===venueFilter):data.offers;
        if(data.preview&&!sessionLoaded){
            sessionLoaded=true;request("/session").then(r=>{setSession(r.signedIn);if(r.signedIn)refreshCustomer().catch(()=>{});}).catch(()=>{sessionLoaded=false;});
        }
        clearRouteDrawing();results.replaceChildren();g.replaceChildren();by("route").hidden=true;
        detailNonce++; chosen=null; delete panel.dataset.view; by("branch-details").hidden=true;
        by("count").textContent=fa.format(mapOfferList.length);
        status.textContent=mapOfferList.length ? "کارت یا نشان را انتخاب کنید." :
            data.preview ? "کافه‌ای با این جست‌وجو پیدا نشد." : "هنوز فهرست این محیط پیکربندی نشده است.";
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
        mapOfferList.forEach((v,i) => {
            const row = el("li","","result");row.dataset.id=v.branchId;
            const choose = el("button",v.branchName); choose.type="button";
            const disc = el("span",fa.format(v.discountBasisPoints/100)+"٪","discount");choose.append(disc);
            choose.addEventListener("click",()=>highlight(v,false));
            row.append(choose,el("p",v.address));if(v.distanceKilometers!=null)row.append(el("small",fa.format(Number(v.distanceKilometers.toFixed(1)))+" کیلومتر فاصلهٔ مستقیم"));
            results.append(row);
            const marker=document.createElementNS(svg,"g");marker.setAttribute("class","pin");marker.setAttribute("tabindex","0");marker.setAttribute("role","button");marker.setAttribute("aria-label",v.branchName);
            marker.dataset.id=v.branchId;
            const x=Math.min(728,Math.max(32,(v.longitude-50.777)/.12*760));
            const y=Math.min(558,Math.max(32,(29.008-v.latitude)/.13*590));
            marker.setAttribute("transform","translate("+x+" "+y+")");
            const circle=document.createElementNS(svg,"circle");circle.setAttribute("r","17");
            const label=document.createElementNS(svg,"text");label.setAttribute("dy",".35em");label.textContent=fa.format(i+1);
            const display=document.createElementNS(svg,"g");display.setAttribute("class","pin-display");display.append(circle,label);marker.append(display);marker.addEventListener("click",()=>highlight(v,true));
            if(mapAds.has(v.branchId)){
                marker.setAttribute("aria-label",v.branchName+"، تبلیغ روی نقشه");
                const plaque=document.createElementNS(svg,"rect");plaque.classList.add("map-ad-plaque");
                for(const [key,value] of Object.entries({x:-24,y:18,width:48,height:20,rx:9}))plaque.setAttribute(key,value);
                const adLabel=document.createElementNS(svg,"text");adLabel.classList.add("map-ad-label");
                adLabel.setAttribute("x","0");adLabel.setAttribute("y","32");adLabel.textContent="تبلیغ";
                display.append(plaque,adLabel);
            }
            marker.addEventListener("keydown",ev=>{if(ev.key==="Enter"||ev.key===" "){ev.preventDefault();highlight(v,true);}});
            g.append(marker);
        });
        redrawMapBox();window.KafeGoogleMap?.render(mapOfferList, v=>highlight(v,true));
        const current=mapOfferList.find(v=>v.branchId===selected);if(current) highlight(current,false);
    } catch { if(call===nonce){panel.querySelector(".discovery-ad-slots")?.remove();for(const marker of g.children){if(!marker.querySelector(".map-ad-label"))continue;marker.querySelector(".map-ad-label")?.remove();marker.querySelector(".map-ad-plaque")?.remove();const shown=mapOfferList.find(o=>o.branchId===marker.dataset.id);if(shown)marker.setAttribute("aria-label",shown.branchName);}status.textContent="فهرست کافه‌ها فعلاً در دسترس نیست. دوباره جست‌وجو کنید.";} }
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
function zoom(delta,point){
    const live=window.KafeGoogleMap?.available();
    if(live){window.KafeGoogleMap.zoom(delta);return;}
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
    if(window.KafeGoogleMap?.available()){window.KafeGoogleMap.reset();return;}
    focusX=395;focusY=225;zoomLevel=2;zoom(0);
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
    if(pickRoute){const r=mapRoot.getBoundingClientRect(),v=mapRoot.viewBox.baseVal;event.preventDefault();event.stopPropagation();pickRoute(window.KafeStreetMap.geo(v.x+(event.clientX-r.left)*v.width/r.width,v.y+(event.clientY-r.top)*v.height/r.height));}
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
    if(pickRoute&&event.key==="Enter"){event.preventDefault();pickRoute(window.KafeStreetMap.geo(focusX,focusY));return;}
    const pan={ArrowLeft:[50,0],ArrowRight:[-50,0],ArrowUp:[0,50],ArrowDown:[0,-50]};
    if(pan[event.key]){event.preventDefault();panPixels(...pan[event.key]);}
    else if(["+","=","-"].includes(event.key)){event.preventDefault();zoom(event.key==="-"?-1:1);}
});
function accountOpen(target,trigger=document.activeElement){
    if(by("account-link").hidden)return;
    const access=by("account-access");accountReturn=trigger;access.hidden=false;
    const pane=by("customer-panel");if(target&&auth)pane.open=true;
    access.scrollTop=0;by("account-title").focus();
    if(target&&auth)by(target).scrollIntoView({block:"start"});
}
function accountClose(){
    by("account-access").hidden=true;
    if(accountReturn instanceof HTMLElement)accountReturn.focus();
}
by("account-link").addEventListener("click",event=>{event.preventDefault();accountOpen();});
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
mobile.addEventListener("change",()=>{collapseDesktop(false);panel.open=!mobile.matches;});
function clearBranch(){
    const previous=selected;selected=null;chosen=null;detailNonce++;clearRouteDrawing();
    delete panel.dataset.view;by("branch-details").hidden=true;by("route").hidden=true;
    for(const node of [...g.children,...results.children])node.classList.remove("active");
    window.KafeGoogleMap?.select(null);return previous;
}
by("branch-back").addEventListener("click",()=>{
    const last=clearBranch();
    const card=[...results.children].find(x=>x.dataset.id===last);
    (card?.querySelector("button")??results).focus({preventScroll:true});panel.scrollTop=0;
});
document.querySelector(".skip").addEventListener("click",event=>{event.preventDefault();clearBranch();collapseDesktop(false);panel.open=true;results.focus();});
by("browse-map").addEventListener("click",()=>{
    if(!by("account-access").hidden)accountClose();clearBranch();collapseDesktop(false);panel.open=true;
    window.scrollTo({top:0});by("query").focus({preventScroll:true});
});
for(const button of document.querySelectorAll("[data-venue]"))button.addEventListener("click",()=>{
    venueFilter=button.dataset.venue;clearBranch();
    for(const candidate of document.querySelectorAll("[data-venue]"))candidate.setAttribute("aria-pressed",String(candidate===button));
    render();
});
window.addEventListener("kafemap-change",()=>{
    if(window.KafeGoogleMap?.available()){by("zoom-in").disabled=false;by("zoom-out").disabled=false;}
});
by("purchase-auth").addEventListener("click",event=>accountOpen(null,event.currentTarget));
window.KafeStreetMap.streets().catch(()=>{});
render();
// Map switching preserves the currently open branch and in-flight local route.
