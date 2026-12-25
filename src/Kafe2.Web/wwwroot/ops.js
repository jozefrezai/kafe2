"use strict";
const $=id=>document.getElementById(id);
const api="/api/discovery/ops";
const label={Owner:"پنل کافه‌دار",Marketer:"پنل بازاریاب",Manager:"پنل مدیر"};
const state={Pending:"در انتظار",Accepted:"تأییدشده",Rejected:"ردشده"};
const number=new Intl.NumberFormat("fa-IR");
const node=(tag,text,cls)=>{const a=document.createElement(tag);a.textContent=text;if(cls)a.className=cls;return a;};
let role=null, busy=false, ownerBranch=null;
async function call(path,payload){
    const reply=await fetch(api+path,payload===undefined?{cache:"no-store"}:{cache:"no-store",method:"POST",
        headers:{"Content-Type":"application/json"},body:JSON.stringify(payload)});
    if(reply.status===401)return null;
    if(reply.status===403)throw new Error("این اقدام در دسترس این نقش نیست.");
    if(!reply.ok){
        let e;try{e=await reply.json();}catch{}
        throw new Error(e?.message||"اقدام انجام نشد.");
    }
    return await reply.json();
}
async function run(action){
    if(busy)return;busy=true;const controls=[$("ops-logout"),...document.querySelectorAll("button[data-role]")];for(const control of controls)control.disabled=true;$("ops-status").textContent="";
    try{await action();}catch(e){$("ops-status").textContent=e instanceof TypeError?"ارتباط محلی برقرار نیست.":e.message;}
    finally{busy=false;for(const control of controls)control.disabled=false;}
}
function btn(text, action){
    const button=node("button",text,"secondary");button.type="button";button.addEventListener("click",()=>run(action));return button;
}
const commissionPreview=node("section","","result");
commissionPreview.id="commission-preview";
commissionPreview.setAttribute("aria-live","polite");
commissionPreview.hidden=true;
$("commission-form").before(commissionPreview);
const commissionMoney=new Intl.NumberFormat("fa-IR",{maximumFractionDigits:1});
function commissionBoundaryPreview(bands){
    commissionPreview.replaceChildren();
    commissionPreview.hidden=bands.length<2;
    if(commissionPreview.hidden)return;
    const showMoney=rial=>commissionMoney.format(Number(rial)/10)+" تومان";
    const share=(gross,bps)=>(gross*BigInt(bps)+5000n)/10000n;
    commissionPreview.append(node("strong","پیش‌نمایش مبلغ کمیسیون در مرز پلکان"));
    for(let i=0;i<bands.length-1;i++){
        const current=bands[i], next=bands[i+1];
        if(!Number.isSafeInteger(current.throughRial)||current.throughRial<10)continue;
        const border=BigInt(current.throughRial);
        const row=node("div","");
        const points=[["یک تومان کمتر",border-10n],["روی مرز",border],["یک تومان بیشتر",border+10n]];
        const selected=points.map(([label,amount])=>{
            const band=bands.find(b=>amount>=BigInt(b.fromRial)&&(b.throughRial===null||amount<=BigInt(b.throughRial)));
            const fee=share(amount,band.basisPoints);
            row.append(node("p",label+": سفارش "+showMoney(amount)+"، نرخ "+number.format(band.basisPoints/100)+"٪، کمیسیون "+showMoney(fee)));
            return fee;
        });
        if(selected[1]>selected[2])
            row.append(node("strong","هشدار: با عبور از مرز، مبلغ کمیسیون "+showMoney(selected[1]-selected[2])+" کمتر می‌شود؛ نرخ جدید روی کل مبلغ سفارش اعمال می‌شود."));
        commissionPreview.append(row);
    }
}
function previewEditedCommission(){
    const cap=$("commission-split").valueAsNumber*10;
    const first=Math.round($("commission-first").valueAsNumber*100),next=Math.round($("commission-next").valueAsNumber*100);
    if(!Number.isSafeInteger(cap)||cap<10||cap>90000000000||!Number.isInteger(first)||!Number.isInteger(next)||first<0||next<0||first>2500||next>2500){
        commissionBoundaryPreview([]);return;
    }
    commissionBoundaryPreview([{fromRial:0,throughRial:cap,basisPoints:first},{fromRial:cap+1,throughRial:null,basisPoints:next}]);
}
$("commission-form").addEventListener("input",previewEditedCommission);

async function readCommission(){
    const id=$("commission-branch").value, chart=$("commission-chart");
    chart.replaceChildren(); $("commission-current").textContent=""; commissionBoundaryPreview([]);
    if(!id)return;
    const r=await call("/commission/"+encodeURIComponent(id));
    if(!r)return;
    $("commission-current").textContent="نسخهٔ فعلی: "+number.format(r.revision);
    for(const tier of r.bands){
        const value=tier.basisPoints/100,row=node("li",number.format(value)+"٪ · "+
            (tier.throughRial===null?"از "+number.format(tier.fromRial/10)+" تومان به بالا":"تا "+number.format(tier.throughRial/10)+" تومان"));
        const meter=document.createElement("meter");meter.min=0;meter.max=25;meter.value=value;
        meter.setAttribute("aria-label","نرخ پلکان");row.append(meter);chart.append(row);
    }
    $("commission-first").value=String(r.bands[0].basisPoints/100);
    $("commission-split").value=r.bands[0].throughRial===null?"":String(r.bands[0].throughRial/10);
    if(r.bands.length>1)$("commission-next").value=String(r.bands[1].basisPoints/100);
    $("commission-form").hidden=r.bands.length>2; commissionBoundaryPreview(r.bands);
}
$("commission-branch").addEventListener("change",()=>run(readCommission));
$("commission-form").addEventListener("submit",e=>{e.preventDefault();run(async()=>{
    const first=Math.round(Number($("commission-first").value)*100), next=Math.round(Number($("commission-next").value)*100);
    const cap=$("commission-split").value===""?null:Number($("commission-split").value)*10;
    const bands=cap===null?[{fromRial:0,throughRial:null,basisPoints:first}]:
        [{fromRial:0,throughRial:cap,basisPoints:first},{fromRial:cap+1,throughRial:null,basisPoints:next}];
    const r=await call("/commission",{requestId:crypto.randomUUID(),branchId:$("commission-branch").value,bands});
    await readCommission();$("ops-status").textContent="نسخهٔ "+number.format(r.revision)+" ذخیره شد؛ سفارش‌های قبلی بی‌تغییرند.";
});});
async function marketerAccess(){
    const area=$("manager-access"),r=await call("/manager-access");area.replaceChildren();
    if(!r?.initialized){area.append(node("p","ابتدا یک‌بار بازاریاب وارد شود."));return;}
    if(!r.branches.length)area.append(node("p","شعبهٔ دیگری برای تخصیص پیدا نشد."));
    for(const b of r.branches){
        const row=node("div","","result");row.append(node("strong",b.name));
        const flag=(what,on)=>{
            const label=node("label",what+" ");
            const input=document.createElement("input");input.type="checkbox";input.checked=on;label.append(input);row.append(label);return input;
        };
        const draft=flag("ثبت پیشنهاد",b.draft),commission=flag("پلکان پورسانت",b.commission);
        row.append(btn("ذخیرهٔ دسترسی شعبه",async()=>{
            await call("/manager-access",{requestId:crypto.randomUUID(),branchId:b.id,draft:draft.checked,commission:commission.checked});
            await marketerAccess();
    try{await readOfferRule();}catch(e){$("manager-ceiling-status").textContent=e.message;}$("ops-status").textContent="دسترسی بازاریاب فقط برای همین شعبه به‌روز شد.";
        }));
        area.append(row);
    }
}
async function managerWorkspace(){
    const part=$("manager-workspace");part.hidden=role!=="Manager";
    if(part.hidden)return;
    const r=await call("/manager-workspace");if(!r)return;
    $("manager-report").replaceChildren(...r.reports.map(b=>node("li",b.name+" · رزرو "+number.format(b.report.bookings)+
        " · اعتراض باز "+number.format(b.report.openDisputes)+" · تسویه بدون واریز بانکی "+number.format(b.report.paidSettlementRial/10)+" تومان")));
    const cases=$("manager-cases");cases.replaceChildren();
    if(!r.cases.length)cases.append(node("p","پروندهٔ باز برای بررسی نیست."));
    $("manager-ratings").replaceChildren(...(r.ratings??[]).map(x=>node("li",x.branch+" · "+number.format(x.stars)+
        " ستاره"+(x.privateComment?" · "+x.privateComment:""))));
    await marketerAccess();
    try{await readOfferRule();}catch(e){$("manager-ceiling-status").textContent=e.message;}
    for(const entry of r.cases){
        const row=node("article","","result");
        row.append(node("strong",entry.branch+(entry.kind==="Dispute"?" · اعتراض به فاکتور":" · درخواست برگشت عدم مراجعه")),
            node("p",entry.reason));
        if(entry.kind==="NoShowRefund"){
            for(const [text,approve] of [["تأیید برگشت به کیف پول",true],["رد درخواست",false]])row.append(btn(text,async()=>{
                await call("/manager-refund",{caseId:entry.id,approve});await managerWorkspace();
                $("ops-status").textContent="تصمیم دربارهٔ درخواست ثبت شد.";
            }));
        } else {
            const amount=document.createElement("input");amount.type="number";amount.step="1";amount.min="0";
            amount.max=String(Math.floor(entry.nominalRial/10));amount.placeholder="مصرف اصلاح‌شده (تومان)";
            amount.setAttribute("aria-label","مصرف اصلاح‌شده فاکتور به تومان");
            row.append(amount,btn("صدور نسخهٔ اصلاحی",async()=>{
                if(amount.value===""||!amount.checkValidity())throw new Error("مبلغ اصلاحی را وارد کنید.");
                const r=await call("/manager-correct",{requestId:crypto.randomUUID(),purchaseId:entry.purchaseId,consumedRial:Number(amount.value)*10});
                await ownerWorkspace();
                await managerWorkspace();$("ops-status").textContent="نسخهٔ "+number.format(r.revision)+" برای مشتری صادر شد.";
            }));
        }
        cases.append(row);
    }
}
let offerRuleRevision=null;
async function readOfferRule(){
    const save=$("manager-save-ceiling");
    save.disabled=true;offerRuleRevision=null;
    const r=await call("/manager-offer-rules");
    if(!r)return;
    offerRuleRevision=r.revision;
    $("manager-max-discount").value=r.maximumPercent;
    $("manager-ceiling-status").textContent="سقف فعلی: "+number.format(r.maximumPercent)+"٪؛ نسخهٔ "+number.format(r.revision);
    save.disabled=false;
}
$("manager-offer-rules").addEventListener("submit",event=>{
    event.preventDefault();run(async()=>{
        if(role!=="Manager"||offerRuleRevision===null)return;
        try{
            const r=await call("/manager-offer-rules",{expectedRevision:offerRuleRevision,maximumPercent:Number($("manager-max-discount").value)});
            if(!r)throw new Error("لطفاً دوباره وارد پنل شوید.");
            offerRuleRevision=r.revision;
            $("manager-ceiling-status").textContent="سقف "+number.format(r.maximumPercent)+"٪ ذخیره شد؛ نسخهٔ "+number.format(r.revision)+".";
        }catch(e){try{await readOfferRule();}catch{};throw e;}
    });
});
$("integration-form").addEventListener("submit",e=>{e.preventDefault();run(async()=>{
    const r=await call("/manager-integration",{requestId:crypto.randomUUID(),kind:$("integration-kind").value,
        enable:$("integration-enable").checked,timeout:Number($("integration-timeout").value)});
    $("ops-status").textContent="نسخهٔ "+number.format(r.revision)+" ثبت شد؛ هیچ اتصال زنده‌ای فعال نشد.";
});});
$("integration-kind").addEventListener("change",()=>{$("integration-result").textContent="";});
$("integration-probe").addEventListener("click",()=>run(async()=>{
    const r=await call("/manager-integration-probe?kind="+encodeURIComponent($("integration-kind").value));
    if(!r)throw new Error("لطفاً دوباره وارد پنل شوید.");
    const names={ready:"تنظیمات آماده است",disabled:"اتصال فعال نشده است",missing:"یکی از داده‌های محلی لازم آماده نیست"};
    $("integration-result").textContent=(names[r.status]??"وضعیت نامشخص")+
        (r.revision?"؛ نسخهٔ "+number.format(r.revision):"")+". هیچ پیامی ارسال نشد و هیچ درگاهی فراخوانی نشد.";
}));
let cameraStream=null;
function stopVisitCamera(){
    const video=$("visit-camera");
    if(cameraStream)for(const track of cameraStream.getTracks())track.stop();
    cameraStream=null;video.hidden=true;video.srcObject=null;
}
window.addEventListener("pagehide",stopVisitCamera);
document.addEventListener("visibilitychange",()=>{if(document.hidden)stopVisitCamera();});
window.addEventListener("keydown",event=>{if(event.key==="Escape")stopVisitCamera();});
async function scanVisit(target,fmt){
    if(!("BarcodeDetector" in window)||!navigator.mediaDevices?.getUserMedia)
        throw new Error("اسکن در این مرورگر در دسترس نیست؛ کد شش‌رقمی یا متن QR را وارد کنید.");
    stopVisitCamera();const video=$("visit-camera"), detector=new BarcodeDetector({formats:["qr_code"]});
    try{
        cameraStream=await navigator.mediaDevices.getUserMedia({video:{facingMode:{ideal:"environment"}},audio:false});
        video.hidden=false;video.srcObject=cameraStream;await video.play();
        const until=performance.now()+12000;
        while(cameraStream&&performance.now()<until){
            const hits=await detector.detect(video);
            const code=hits.find(x=>/^[0-9a-f]{64}$/i.test(x.rawValue))?.rawValue;
            if(code){fmt.value="qr";target.value=code;return;}
            await new Promise(resolve=>setTimeout(resolve,200));
        }
        throw new Error("کد پیدا نشد؛ متن QR یا کد دستی را وارد کنید.");
    }finally{stopVisitCamera();}
}
let ownerWorkspaceRevision=0;
function clearOwnerWorkspace(){
    ownerWorkspaceRevision++;
    $("owner-workspace").setAttribute("aria-busy","false");
    for(const id of ["owner-settlements","owner-notices","owner-bookings","owner-menu-list","owner-seats","owner-blocks","calendar-seat"])$(id).replaceChildren();
    for(const id of ["owner-summary","hours-open","hours-close"]){const field=$(id);if(field instanceof HTMLInputElement)field.value="";else field.textContent="";}
    for(const section of $("owner-workspace").querySelectorAll("[data-owner-section]"))section.inert=true;
    document.dispatchEvent(new CustomEvent("kafe:owner-workspace",{detail:null}));
    return ownerWorkspaceRevision;
}
async function ownerWorkspace(){
    const part=$("owner-workspace"), branchSelect=$("owner-branch"), revision=clearOwnerWorkspace();
    part.hidden=role!=="Owner";
    if(part.hidden||!ownerBranch){branchSelect.disabled=false;return;}
    const requestedBranch=ownerBranch;
    const current=()=>revision===ownerWorkspaceRevision&&role==="Owner"&&ownerBranch===requestedBranch&&branchSelect.value===requestedBranch;
    let activeRevision=revision;
    branchSelect.disabled=true;part.setAttribute("aria-busy","true");
    const loading="در حال خواندن اطلاعات شعبه…";
    $("ops-status").textContent=loading;
    try{
    const r=await call("/owner-workspace?branchId="+encodeURIComponent(requestedBranch));
    if(!current())return;
    if(!r){$("ops-status").textContent="اطلاعات شعبه تأیید نشد؛ دوباره تلاش کنید.";return;}
    const settlementStatus={Queued:"در صف",Sent:"ارسال‌شده",Unknown:"نامشخص",Paid:"تأییدشده",Failed:"ناموفق"};
    const ownerSettlements=$("owner-settlements");
    ownerSettlements.replaceChildren(...(r.settlements??[]).map(x=>node("li",number.format(x.amountRial/10)+" تومان؛ "+(settlementStatus[x.state]??"نامشخص"))));
    if(!ownerSettlements.children.length)ownerSettlements.append(node("li","هنوز تسویه‌ای برای این شعبه ثبت نشده است."));
    const noteList=$("owner-notices");noteList.replaceChildren();
    for(const n of r.notices??[]){
        const template=n.template??n.templateKey;
        if(template==="onsite-increase-funded")noteList.append(node("li","یک افزایش خرید توسط مشتری پرداخت شد."));
    }
    const bookings=$("owner-bookings");bookings.replaceChildren();
    const localStart=new Intl.DateTimeFormat("fa-IR",{timeZone:"Asia/Tehran",hour:"2-digit",minute:"2-digit"});
    if(!r.bookings.length)bookings.append(node("p","رزرو فعالی برای نمایش نیست."));
    for(const entry of r.bookings){
        const row=node("article","","result");
        const arrived=entry.state==="Arrived";
        row.append(node("strong",arrived?"حضور ثبت شد":"رزرو قطعی","ops-state "+(arrived?"ops-state-arrived":"ops-state-confirmed")),
            node("span"," · "+localStart.format(new Date(entry.startsUtc))+" · "+number.format(entry.partySize)+" نفر"+
                (r.onMyWay?.includes(entry.bookingId)?" · مشتری در مسیر است":"")));
        if(entry.state==="Confirmed"){
            const pin=document.createElement("input");pin.maxLength=64;pin.placeholder="کد ۶ رقمی یا متن QR";
            pin.setAttribute("aria-label","کد حضور مشتری");
            const fmt=node("select","");fmt.setAttribute("aria-label","نوع کد حضور");
            for(const [text,value] of [["کد ۶ رقمی","pin"],["متن QR","qr"]]){const opt=node("option",text);opt.value=value;fmt.append(opt);}
            row.append(fmt,pin,btn("اسکن QR مشتری",async()=>{await scanVisit(pin,fmt);$("ops-status").textContent="کد QR خوانده شد؛ ثبت حضور را بزنید.";}),btn("ثبت حضور در ساعت رزرو",async()=>{
                const code=pin.value.trim().replace(/[۰-۹]/g,c=>String(c.charCodeAt(0)-1776)).replace(/[٠-٩]/g,c=>String(c.charCodeAt(0)-1632));
                await call("/owner-arrival",{bookingId:entry.bookingId,pin:code,format:fmt.value});await ownerWorkspace();
                $("ops-status").textContent="حضور مشتری ثبت شد.";
            }));
        } else if (entry.invoiceState) {
            const invoiceText={Issued:"فاکتور ارسال شد؛ در انتظار پاسخ مشتری",Accepted:"فاکتور تأیید شده است",
                Disputed:"فاکتور در انتظار بررسی مدیر است",Superseded:"نسخهٔ فاکتور جایگزین شده است"};
            row.append(node("p",invoiceText[entry.invoiceState]??"فاکتور قبلاً ثبت شده است.","status"));
        } else {
            const amount=document.createElement("input");amount.type="number";amount.min="0";amount.step="1";
            amount.max=String(Math.floor(entry.nominalRial/10));amount.placeholder="مصرف به تومان";amount.setAttribute("aria-label","مصرف فاکتور به تومان");
            row.append(amount,btn("ارسال فاکتور",async()=>{
                if(amount.value===""||!amount.checkValidity())throw new Error("مبلغ مصرف را به تومان وارد کنید.");
                await call("/owner-invoice",{requestId:crypto.randomUUID(),purchaseId:entry.purchaseId,consumedRial:Number(amount.value)*10});
                await ownerWorkspace();
                $("ops-status").textContent="فاکتور برای مشتری ثبت شد.";
            }));
        }
        bookings.append(row);
    }
    const stats=r.today;$("owner-summary").textContent=stats?"رزرو: "+number.format(stats.bookings)+" · حضور: "+number.format(stats.arrivals):"";
    $("hours-open").value=r.opening[0]?.opensAt.slice(0,5)??"08:00";
    $("hours-close").value=r.opening[0]?.closesAt.slice(0,5)??"22:00";
    $("owner-menu-list").replaceChildren();
    for(const entry of r.menu){
        const row=node("p",entry.name+" · "+(entry.published?"منتشر‌شده":"پنهان")+" ");
        row.append(btn(entry.published?"پنهان‌کردن":"انتشار",async()=>{
            await call("/owner-menu",{itemId:entry.id,publish:!entry.published,branchId:ownerBranch});await ownerWorkspace();
            $("ops-status").textContent="وضعیت منو ثبت شد.";
        }));
        for(const v of entry.variants){
            const cost=document.createElement("input");cost.type="number";cost.step="1";cost.min="100";cost.max="10000000";
            cost.setAttribute("aria-label","قیمت "+entry.name+" "+v.sizeName+" به تومان");
            cost.value=v.priceRial===null?"":String(v.priceRial/10);
            row.append(node("small",v.sizeName+" · قیمت به تومان"),cost,btn("ثبت قیمت تازه",async()=>{
                if(cost.value===""||!cost.checkValidity())throw new Error("مبلغ معتبر به تومان وارد کنید.");
                const r=await call("/menu-price",{branchId:ownerBranch,variantId:v.id,priceRial:Number(cost.value)*10});
                await ownerWorkspace();$("ops-status").textContent=r.warning?"قیمت ثبت شد؛ افزایش چشمگیر است.":"نسخهٔ تازهٔ قیمت ثبت شد.";
            }));
        }
        $("owner-menu-list").append(row);
    }
    const all=node("option","همهٔ میزها");all.value="";
    $("calendar-seat").replaceChildren(all);
    const blocks=$("owner-blocks"),list=$("owner-seats");
    blocks.replaceChildren();list.replaceChildren();
    const local=new Intl.DateTimeFormat("fa-IR",{timeZone:"Asia/Tehran",hour:"2-digit",minute:"2-digit"});
    for(const seat of r.seats){
        list.append(node("li",seat.label+" · "+number.format(seat.onlineSeats)+" صندلی آنلاین"));
        const opt=node("option",seat.label);opt.value=seat.id;$("calendar-seat").append(opt);
    }
    for(const [text,items,kind] of [["تعطیلی",r.blocks,"closed"],["اشغال حضوری",r.walkIns,"walkin"]]){
        for(const x of items){
            const row=node("li","");
            row.append(node("strong",text,"ops-state ops-state-"+kind),node("span"," · "+local.format(new Date(x.startsUtc))+
                " تا "+local.format(new Date(x.endsUtc))+(x.seatResourceId?" · میز مشخص":" · همهٔ میزها")));
            blocks.append(row);
        }
    }
    if(current()){
        for(const section of part.querySelectorAll("[data-owner-section]"))section.inert=false;
        document.dispatchEvent(new CustomEvent("kafe:owner-workspace",{detail:{...r,branchName:branchSelect.selectedOptions[0]?.textContent}}));
    }
    if($("ops-status").textContent===loading)$("ops-status").textContent="";
    }catch(error){if(current())activeRevision=clearOwnerWorkspace();throw error;}
    finally{if(activeRevision===ownerWorkspaceRevision&&role==="Owner"&&ownerBranch===requestedBranch){branchSelect.disabled=false;part.setAttribute("aria-busy","false");}}
}
$("owner-hours").addEventListener("submit",e=>{e.preventDefault();run(async()=>{
    await call("/weekly-hours",{branchId:ownerBranch,opens:$("hours-open").value,closes:$("hours-close").value});
    await ownerWorkspace();$("ops-status").textContent="ساعت کاری شعبه به‌روز شد.";
});});
$("owner-calendar").addEventListener("submit",e=>{e.preventDefault();run(async()=>{
    const seatId=$("calendar-seat").value||null, walkIn=$("calendar-kind").value==="walkin";
    if(walkIn&&!seatId)throw new Error("برای اشغال حضوری، یک میز را انتخاب کنید.");
    await call("/owner-calendar",{requestId:crypto.randomUUID(),seatId,walkIn,branchId:ownerBranch,
        starts:$("calendar-from").value,ends:$("calendar-to").value});
    await ownerWorkspace();$("ops-status").textContent="بازه ثبت شد.";
});});
for(const [id,path] of [["owner-new-item","/new-menu-item"],["owner-new-seat","/new-seat"]]){
    $(id).addEventListener("submit",ev=>{ev.preventDefault();const form=ev.currentTarget;run(async()=>{
        if(!ownerBranch)throw new Error("ابتدا شعبه را انتخاب کنید.");
        const bag=new FormData(form), str=k=>String(bag.get(k)??"").trim(), num=k=>Number(str(k));
        const isMenu=id==="owner-new-item", payload=isMenu?
            {branchId:ownerBranch,title:str("title"),size:str("size"),ingredients:str("ingredients"),priceRial:num("price")*10,
                preparation:num("preparation"),stock:str("stock")===""?null:num("stock")}:
            {branchId:ownerBranch,label:str("label"),seats:num("seats"),onlineSeats:num("onlineSeats"),
                minutes:num("minutes"),minimumRial:num("minimum")*10};
        const result=await call(path,payload);
        if(!result)throw new Error("لطفاً دوباره وارد پنل شوید.");
        form.reset();
        await ownerWorkspace();
        $("ops-status").textContent=isMenu?"آیتم به‌صورت پیش‌نویس ذخیره شد و هنوز عمومی نیست.":"میز در شعبهٔ انتخاب‌شده ثبت شد.";
    });});
}
$("owner-branch").addEventListener("change",()=>run(async()=>{ownerBranch=$("owner-branch").value;await ownerWorkspace();}));
const openCafes=new Set(), pinned=new Map();
let cafeMetrics=null;
function parkCafeForms(){
    for(const id of ["offer-draft","commission-workspace"]){
        const form=$(id), list=$("offer-list");
        if(list.contains(form))list.before(form);
        form.removeAttribute("data-cafe-inline");
    }
}
async function cafeTool(host,b,id,selectId,update){
    const select=$(selectId),form=$(id);
    if(!Array.from(select.options).some(o=>o.value===b.id))return;
    if(pinned.get(id)!==b.id){
        form.querySelectorAll("form").forEach(f=>f.reset());
        if(form instanceof HTMLFormElement)form.reset();
    }
    pinned.set(id,b.id);select.value=b.id;form.dataset.cafeInline="";host.append(form);
    if(update)await update();
    form.querySelector("input")?.focus();
}
function updateCafeCards(){
    if(role!=="Marketer")return;
    const metrics=new Map((cafeMetrics?.branchMetrics||[]).map(x=>[x.branchId,x]));
    const venues=new Map((cafeMetrics?.cafes||[]).map(x=>[x.id,x]));
    for(const card of $("offer-list").querySelectorAll("[data-cafe-card]")){
        const id=card.dataset.cafeCard, box=card.querySelector("[data-cafe-finance]");
        const venue=venues.get(id), source=card.querySelector("[data-cafe-source]");
        source.textContent=venue?.introduced===true?"معرفی تو":venue?.introduced===false?"شعبهٔ واگذارشده":"در دسترس تو";
        const r=metrics.get(id);
        if(!r?.enabled){box.replaceChildren(node("p","آمار درآمد برای این شعبه در دسترس نیست."));continue;}
        const grid=node("dl","","cafe-metrics"), price=x=>commissionMoney.format(x/10)+" تومان";
        for(const [name,value] of [
            ["پورسانت "+number.format(cafeMetrics.days)+" روزه",price(r.earnedRial)],
            ["ثبت‌های پورسانت",number.format(r.earnedCount)],
            ["تسویه‌نشده",price(r.pendingRial)],
            ["تسویه بدون واریز بانکی",price(r.simulatedPaidRial)]]){
            const cell=node("div","");cell.append(node("dt",name),node("dd",value));grid.append(cell);
        }
        box.replaceChildren(grid);
    }
}
document.addEventListener("kafe:ops-insights",event=>{cafeMetrics=event.detail;updateCafeCards();});
async function issueCafeOwner(branchId,login,temporary){
    login=login.trim();
    if(!/^[A-Za-z][A-Za-z0-9._-]{3,47}$/.test(login))
        throw new Error("نام کاربری باید ۴ تا ۴۸ نویسه باشد، با حرف انگلیسی شروع شود و فقط از حروف انگلیسی، رقم، نقطه، خط تیره یا زیرخط تشکیل شود.");
    if(temporary.length<12 || temporary.length>128 || !temporary.trim())
        throw new Error("رمز عبور باید ۱۲ تا ۱۲۸ نویسه باشد.");
    const result=await call("/cafe-enrollment/issue",{branchId,login,temporary});
    if(!result?.saved)throw new Error("نشست بازاریاب پایان یافته یا حساب ثبت نشده است.");
}
function cafeOwnerLink(){
    const a=node("a","صفحهٔ ورود مالک برای تکمیل پرونده","dash-jump");
    a.href="/cafe-owner-enrollment.html";a.target="_blank";a.rel="noopener noreferrer";return a;
}
function marketerOwnerForm(b){
    const wrap=node("details","","cafe-owner-credentials");
    wrap.append(node("summary","ساخت حساب مالک کافه"));
    const form=node("form","","ops-form");
    for(const [name,title,min,max,type] of [
        ["login","نام کاربری مالک",4,48,"text"],["temporary","رمز عبور",12,128,"password"]]){
        const field=node("label",title),input=node("input","");
        input.name=name;input.minLength=min;input.maxLength=max;input.type=type;
        input.autocomplete=type==="password"?"new-password":"off";input.dir="ltr";input.required=true;
        field.append(input);form.append(field);
    }
    const note=node("p","نام کاربری با حرف انگلیسی شروع شود (۴ تا ۴۸ نویسه). رمز حداقل ۱۲ نویسه باشد و بعد از ثبت نمایش داده نمی‌شود.");
    const status=node("p","");status.setAttribute("role","status");
    const save=node("button","ساخت حساب مالک");save.type="submit";
    form.append(save,note,status);
    form.addEventListener("submit",async e=>{
        e.preventDefault();if(save.disabled)return;
        save.disabled=true;const temp=form.elements.temporary.value;form.elements.temporary.value="";
        status.textContent="";
        try{
            await issueCafeOwner(b.id,form.elements.login.value,temp);
            wrap.replaceChildren(node("summary","حساب مالک ساخته شد"),cafeOwnerLink());
        }catch(e){status.textContent=e.message||"ساخت حساب انجام نشد.";}
        finally{save.disabled=false;}
    });
    wrap.append(form);return wrap;
}
function marketerCafe(b){
    const card=node("details","","ops-branch marketer-cafe-card");
    card.dataset.cafeCard=b.id;card.open=openCafes.has(b.id);
    card.addEventListener("toggle",()=>{if(card.open)openCafes.add(b.id);else openCafes.delete(b.id);});
    const head=node("summary","","cafe-card-summary"), info=node("div","","cafe-card-title");
    const symbol=node("span","","cafe-card-symbol");symbol.setAttribute("aria-hidden","true");
    const source=node("small","در دسترس تو");source.dataset.cafeSource="";
    info.append(node("strong",b.name),source);
    head.append(symbol,info,node("span",state[b.business]??b.business,"dash-badge "+(b.business==="Accepted"?"dash-ok":b.business==="Rejected"?"dash-stop":"dash-wait")));
    const inside=node("div","","cafe-card-content"), finance=node("div","","cafe-card-finance");
    finance.dataset.cafeFinance="";
    const manage=node("section","","cafe-card-tools");manage.append(node("h3","مدیریت این کافه"),node("p","مالک: "+(state[b.owner]??b.owner)+" · موقعیت: "+(state[b.map]??b.map)));
    if(b.ownerLoginReady)manage.append(node("p","حساب ورود کافه‌دار ثبت شده است."),cafeOwnerLink());else if(b.canIssueOwnerLogin)manage.append(marketerOwnerForm(b)); if(b.canReviewMap&&b.map!=="Accepted")manage.append(btn("تأیید مختصات",async()=>{
        await call("/review-branch",{branchId:b.id,decision:"ApproveMap"});await read();$("ops-status").textContent="وضعیت پرونده ثبت شد.";
    }));
    if(b.business==="Accepted"&&b.canDraft)manage.append(btn("پیشنهاد تخفیف",()=>cafeTool(manage,b,"offer-draft","ops-branch")));
    if(b.business==="Accepted"&&b.canConfigureCommission)manage.append(btn("پلکان پورسانت",()=>cafeTool(manage,b,"commission-workspace","commission-branch",readCommission)));
    const offers=node("details","","cafe-offer-history");
    offers.append(node("summary","پیگیری تخفیف‌های این کافه"));
    if(!b.offers.length) offers.append(node("p","پیشنهادی برای نمایش نیست."));
    for(const v of b.offers)offers.append(node("p",number.format(v.discountBasisPoints/100)+"٪ · مالک: "+(state[v.owner]??v.owner)+" · مدیر: "+(state[v.manager]??v.manager)+(v.stopped?" · متوقف‌شده":"")));
    inside.append(node("h3","آمار این کافه"),finance,manage,offers);card.append(head,inside);return card;
}

async function read(){
    clearOwnerWorkspace();
    const view=await call("/dashboard");
    const expected={owner:"Owner",marketer:"Marketer"}[document.body.dataset.dedicated];
    const visible=!!view&&(!expected||view.role===expected);
    role=visible?view.role:null;
    document.dispatchEvent(new CustomEvent("kafe:ops-session",{detail:role?view:null}));
    $("role-title").textContent=role?label[role]:"یک نقش را انتخاب کنید";
    parkCafeForms();
    $("offer-list").replaceChildren();
    $("ops-logout").hidden=!role;
    $("offer-draft").hidden=!(role==="Owner"||role==="Marketer");
    $("branch-register").hidden=!(role==="Owner"||role==="Marketer");
    $("branch-owner-login").hidden=role!=="Marketer";
    $("branch-owner-login").disabled=role!=="Marketer";
    $("ops-branch").replaceChildren();
    if(role==="Owner"){
        if(!view.branches.some(b=>b.id===ownerBranch))ownerBranch=view.branches[0]?.id??null;
        $("owner-branch").replaceChildren(...view.branches.map(b=>{const x=node("option",b.name);x.value=b.id;return x;}));
        if(ownerBranch)$("owner-branch").value=ownerBranch;
    }
    await ownerWorkspace();await managerWorkspace();
    $("commission-workspace").hidden=!(role==="Manager"||role==="Marketer");
    const commission=$("commission-branch"), before=commission.value;
    commission.replaceChildren();
    if(!$("commission-workspace").hidden){
        for(const site of view.branches.filter(b=>b.business==="Accepted")){
            const option=node("option",site.name);option.value=site.id;commission.append(option);
        }
        if(Array.from(commission.options).some(o=>o.value===before))commission.value=before;
        try{await readCommission();}catch(e){$("commission-current").textContent="پلکان هنوز برای این شعبه قابل‌خواندن نیست.";}
    }
    if(!role){cafeMetrics=null;openCafes.clear();pinned.clear();return;}
    for(const b of view.branches) {
        if(b.business==="Accepted"){const option=node("option",b.name);option.value=b.id;$("ops-branch").append(option);}
        if(role==="Marketer"){$("offer-list").append(marketerCafe(b));continue;}
        const block=node("section","","ops-branch");block.append(node("h2",b.name));
        block.append(node("p","پرونده: تأیید مالک "+(state[b.owner]??b.owner)+" · نقشه "+(state[b.map]??b.map)+
            " · نتیجهٔ مدیر "+(state[b.business]??b.business),"status"));
        const admissions=node("div","","filters owner-branch-management");
        const actions=[];
        if(role==="Owner"&&b.owner!=="Accepted")actions.push(["پذیرش پروندهٔ شعبه","AcceptAsOwner"]);
        if(role==="Manager"&&b.canApproveMap&&b.map!=="Accepted")actions.push(["تأیید مختصات","ApproveMap"]);
        if(role==="Manager"&&b.canReviewAdmission&&b.business!=="Accepted")actions.push(["بررسی نهایی شعبه","ApproveBusiness"],
            ["نیاز به اصلاح پرونده","RequestCorrections"],["رد پرونده","RejectBusiness"]);
        for(const [text,decision] of actions)admissions.append(btn(text,async()=>{
            await call("/review-branch",{branchId:b.id,decision});await read();$("ops-status").textContent="وضعیت پرونده ثبت شد.";
        }));
        if(role==="Owner")admissions.append(btn("افزودن منو و میز از الگو",async()=>{
            await call("/sample-venue",{branchId:b.id});await read();$("ops-status").textContent="میزها و منو از الگو اضافه شدند.";
        }));
        if(role==="Owner"&&b.business!=="Accepted")admissions.append(btn("افزودن مدارک پیش‌نمایش",async()=>{
            const x=await call("/sample-evidence",{branchId:b.id});await read();
            $("ops-status").textContent=number.format(x.count)+" مدرک پیش‌نمایش اضافه شد؛ هیچ مدرک واقعی بارگذاری نشد.";
        }));
        if(role==="Owner"||role==="Manager"&&b.canReviewAdmission){
            const evidence=node("ul","","private-evidence owner-branch-management");
            admissions.append(btn("مشاهدهٔ مدارک خصوصی",async()=>{
                const result=await call("/private-evidence/"+encodeURIComponent(b.id));
                evidence.replaceChildren();
                if(!result.references.length){evidence.append(node("li","مدرکی ثبت نشده."));return;}
                for(const ref of result.references){
                    const item=node("li","");
                    const a=node("a",ref.kind===1?"تصویر کارت ملی":"تصویر جواز کسب");
                    a.href=api+"/private-evidence/"+encodeURIComponent(b.id)+"/"+encodeURIComponent(ref.assetId);
                    a.target="_blank";a.rel="noopener noreferrer";item.append(a);evidence.append(item);
                }
            }));
            block.append(admissions,evidence);
        }else block.append(admissions);
        const offerGroup=node("div","","owner-offers");block.append(offerGroup);if(!b.offers.length)offerGroup.append(node("p","پیشنهادی برای نمایش نیست."));
        for(const v of b.offers){
            const row=node("article","","result");
            row.append(node("strong",number.format(v.discountBasisPoints/100)+"٪ تخفیف کل منو"),
                node("p","مالک: "+(state[v.owner]??v.owner)+" | مدیر: "+(state[v.manager]??v.manager)+(v.stopped?" | متوقف‌شده":"")));
            const controls=node("div","","filters");
            if(role==="Owner"&&!v.stopped&&v.owner==="Pending"){
                for(const [text,approve] of [["تأیید مالک",true],["رد مالک",false]])controls.append(btn(text,async()=>{
                    await call("/owner",{offerId:v.id,approve});await read();$("ops-status").textContent="تصمیم مالک ثبت شد.";
                }));
            }
            if(role==="Manager"&&!v.stopped&&v.owner==="Accepted"){
                const options=v.manager==="Pending"?[["تأیید و انتشار","Approve"],["رد پیشنهاد","Reject"]]:
                    v.manager==="Accepted"?[["توقف فروش جدید","Stop"]]:[];
                for(const [text,decision] of options)controls.append(btn(text,async()=>{
                    await call("/manager",{offerId:v.id,decision});await read();$("ops-status").textContent="تصمیم مدیر ثبت شد.";
                }));
            }
            row.append(controls);offerGroup.append(row);
        }
        $("offer-list").append(block);
    }
    if(role==="Marketer"){
        if(!$("offer-list").children.length)$("offer-list").append(node("p","هنوز کافه‌ای در دسترس نیست."));
        updateCafeCards();
    }
}
for(const button of document.querySelectorAll("button[data-role]"))button.addEventListener("click",()=>run(async()=>{
    await call("/signin",{role:button.dataset.role});await read();$("ops-status").textContent="وارد پنل شدید.";
}));
$("ops-logout").addEventListener("click",()=>run(async()=>{await call("/logout",{});await read();}));
$("offer-draft").addEventListener("submit",e=>{
    e.preventDefault();run(async()=>{await call("/draft",{branchId:$("ops-branch").value,discount:Number($("discount").value),
        starts:$("offer-from").value,ends:$("offer-to").value});await read();$("ops-status").textContent="پیش‌نویس ثبت شد و منتظر تأیید مالک است.";});
});
$("branch-register").addEventListener("submit",e=>{
    e.preventDefault();run(async()=>{
        const lat=$("branch-lat").value,lon=$("branch-lon").value;
        const login=role==="Marketer"?$("branch-owner-username").value.trim():"";
        const temporary=role==="Marketer"?$("branch-owner-temporary").value:"";
        if(!!login!==!!temporary)throw new Error("برای ساخت حساب، نام کاربری و رمز عبور را هر دو وارد کنید.");
        $("branch-owner-temporary").value="";
        const registered=await call("/register-branch",{requestId:crypto.randomUUID(),name:$("branch-name").value,address:$("branch-address").value,
            latitude:lat===""?null:Number(lat),longitude:lon===""?null:Number(lon)});
        if(!registered?.branchId)throw new Error("پرونده ثبت نشد؛ دوباره وارد پنل شوید.");
        let issueError=null;
        if(login){try{await issueCafeOwner(registered.branchId,login,temporary);}catch(e){issueError=e;}}
        $("branch-register").reset();await read();
        if(issueError){
            $("ops-status").textContent="پرونده ثبت شد، اما حساب مالک ساخته نشد. از کارت همان کافه دوباره امتحان کنید. "+issueError.message;
            return;
        }
        if(login){
            $("ops-status").replaceChildren(document.createTextNode("پرونده و حساب مالک ثبت شدند. "),cafeOwnerLink());
            return;
        }
                $("ops-status").textContent=role==="Marketer"
            ?"پرونده ثبت شد؛ هنوز حساب ورود کافه‌دار ندارد. از کارت همان کافه حساب بسازید."
            :"پروندهٔ شعبه ثبت شد و هنوز منتشر نشده است.";
    });
});
window.kafeOpsRead=read;run(read);