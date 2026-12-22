"use strict";
(() => {
    const by=id=>document.getElementById(id);
    document.querySelectorAll(".role-auth input[required]").forEach(field=>{
        field.addEventListener("invalid",()=>{
            const label=field.labels[0]?.textContent.trim()||"این فیلد";
            field.setCustomValidity(field.validity.valueMissing ? label+" را وارد کنید." :
                field.validity.tooShort ? label+" باید دست‌کم "+field.minLength.toLocaleString("fa-IR")+" نویسه باشد." :
                label+" را بررسی کنید.");
        });
        field.addEventListener("input",()=>field.setCustomValidity(""));
    });
    const form=by("portal-form"),account=by("portal-account"),status=by("portal-status"),
        recovery=by("portal-recovery"),list=by("portal-sessions"),password=by("portal-password"),reveal=by("portal-reveal"),
        revoke=by("portal-revoke"),signout=by("portal-logout"),submit=by("portal-submit");
    const api="/ui13/organization/"+document.body.dataset.role;
    const time=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
    let pending=false;
    const post=(path,input={})=>fetch(api+path,{method:"POST",cache:"no-store",
        headers:{"Content-Type":"application/json"},body:JSON.stringify(input)});
    function showSecret(visible){
        password.type=visible?"text":"password";
        reveal.setAttribute("aria-pressed",String(visible));
        reveal.textContent=visible?"پنهان کردن رمز":"نمایش رمز";
    }
    function hideSecret(){showSecret(false);}
    reveal.addEventListener("click",()=>showSecret(password.type==="password"));
    const branches=by("portal-branches"),branchLinks=by("portal-branch-links"),branchInfo=by("portal-branch-info");
    let branchGeneration=0;
    async function readOwnerBranches(){
        if(document.body.dataset.role!=="owner")return;
        const generation=++branchGeneration;
        const response=await fetch(api+"/branches",{cache:"no-store"});
        if(generation!==branchGeneration||account.hidden)return;
        if(!response.ok){branches.hidden=true;return;}
        const items=await response.json();
        if(generation!==branchGeneration||account.hidden)return;
        branchLinks.replaceChildren(...items.map(item=>{
            const li=document.createElement("li"),button=document.createElement("button");
            button.type="button";button.className="secondary";button.textContent=item.name;
            button.addEventListener("click",async()=>{
                const selection=++branchGeneration;
                branchInfo.textContent="در حال دریافت اطلاعات…";
                try{
                    const detail=await fetch(api+"/branches/"+encodeURIComponent(item.id),{cache:"no-store"});
                    if(!detail.ok)throw Error();
                    const data=await detail.json();
                    if(selection===branchGeneration&&!account.hidden)
                        branchInfo.textContent=data.name+" · "+(data.isPublic?"منتشر شده":"هنوز منتشر نشده");
                    if(selection===branchGeneration&&!account.hidden) {
                        try {
                            const operations=await import("/ui13-owner-operations.js");
                            if(selection===branchGeneration&&!account.hidden)operations.mount(branchInfo,item.id,post);
                        } catch {
                            if(selection===branchGeneration&&!account.hidden)branchInfo.append(" · فرم‌های شعبه بارگیری نشدند.");
                        }
                    }
                }catch{
                    if(selection===branchGeneration&&!account.hidden)branchInfo.textContent="دریافت اطلاعات شعبه ممکن نیست.";
                }
            });
            li.append(button);return li;
        }));
        branchInfo.textContent=items.length?"":"شعبه‌ای برای این حساب ثبت نشده است.";
        branches.hidden=false;
    }
    const alternate=by("portal-alternate-roles"),rolesList=by("portal-role-links");
    let roleGeneration=0;
    async function readAlternateRoles(){
        const generation=++roleGeneration;
        alternate.hidden=true;rolesList.replaceChildren();
        const response=await fetch(api+"/alternate-roles",{cache:"no-store"});
        if(!response.ok)return;
        const paths=await response.json();
        if(generation!==roleGeneration||account.hidden)return;
        const title={ "/admin/login":"مدیر", "/marketer/login":"بازاریاب", "/owner/login":"کافه‌دار" };
        rolesList.replaceChildren(...paths.filter(p=>Object.hasOwn(title,p)).map(p=>{
            const li=document.createElement("li"),a=document.createElement("a");
            a.href=p;a.textContent="ورود "+title[p];li.append(a);return li;
        }));
        alternate.hidden=!rolesList.childElementCount;
    }
    const reportNav=by("manager-report-nav"),reportOpen=by("manager-report-open"),reportPanel=by("manager-report-panel"),
        reportFilter=by("manager-report-filter"),reportFrom=by("manager-report-from"),reportThrough=by("manager-report-through"),
        reportBranch=by("manager-report-branch"),reportButton=by("manager-report-apply"),reportStatus=by("manager-report-status"),reportRows=by("manager-report-rows");
    const reportXlsx=by("manager-report-xlsx"),reportPrint=by("manager-report-print");
    const reportFinance=by("manager-report-finance"),reportFinanceValue=by("manager-report-finance-value"),reportFinanceStatus=by("manager-report-finance-status");
    const reportComparison=by("manager-report-comparison");
    const reportNumber=new Intl.NumberFormat("fa-IR");
    const reportDate=new Intl.DateTimeFormat("en",{timeZone:"Asia/Tehran",year:"numeric",month:"2-digit",day:"2-digit",calendar:"gregory"});
    let reportGeneration=0,reportRequest=0;
    const financeTrend=by("manager-finance-trend"),financeTrendRows=by("manager-finance-trend-rows");
    const financeDate=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{timeZone:"UTC",month:"long",day:"numeric"});
    const rialPattern=/^-?\d{1,38}$/;
    const reportFinanceXlsx=by("manager-report-finance-xlsx"),reportFinancePrint=by("manager-report-finance-print"),settlementPrint=by("manager-settlement-print"),settlementXlsx=by("manager-settlement-xlsx");
    const invoiceXlsx=by("manager-invoice-xlsx"),invoicePrint=by("manager-invoice-print");
    const financeDayBack=by("manager-finance-day-back");
    let financeDayOrigin=null;
    const persianReportDate=new Intl.DateTimeFormat("fa-IR-u-ca-persian",
        {timeZone:"UTC",year:"numeric",month:"2-digit",day:"2-digit",numberingSystem:"latn"});
    const reportDayMs=86400000,firstReportDay=Date.UTC(1900,0,1)/reportDayMs,lastReportDay=Date.UTC(9998,11,31)/reportDayMs;
    const dateDraftCache=new WeakMap();
    function persianReportParts(date){
        const parts=Object.fromEntries(persianReportDate.formatToParts(date).map(({type,value})=>[type,value]));
        return [Number(parts.year),Number(parts.month),Number(parts.day)];
    }
    const persianReportDayKey=([year,month,day])=>year*10000+month*100+day;
    function parseReportDate(input){
        const text=input.value;
        const cached=dateDraftCache.get(input);
        if(cached?.text===text)return cached.iso;
        const ascii=text.trim().replace(/[۰-۹٠-٩]/gu,c=>String(c.charCodeAt(0)-(c<"۰"?0x660:0x6f0)));
        const fields=/^(\d{4})\/(\d{1,2})\/(\d{1,2})$/.exec(ascii)??/^(\d{4})(\d{2})(\d{2})$/.exec(ascii);
        let iso=null;
        if(fields){
            const parts=fields.slice(1).map(Number);
            if(parts[1]>=1&&parts[1]<=12&&parts[2]>=1&&parts[2]<=31){
                const target=persianReportDayKey(parts);
                let lo=firstReportDay,hi=lastReportDay;
                // Intl provides a forward conversion. Find the exact civil day without rounding or local time.
                while(lo<=hi){
                    const mid=Math.floor((lo+hi)/2),date=new Date(mid*reportDayMs);
                    const candidate=persianReportDayKey(persianReportParts(date));
                    if(candidate===target){iso=date.toISOString().slice(0,10);break;}
                    if(candidate<target)lo=mid+1;else hi=mid-1;
                }
            }
        }
        dateDraftCache.set(input,{text,iso});
        return iso;
    }
    function writeReportDate(input,iso){
        const date=new Date(iso+"T00:00:00Z");
        const text=persianReportParts(date).map((part,i)=>String(part).padStart(i===0?4:2,"0")).join("/")
            .replace(/\d/g,c=>"۰۱۲۳۴۵۶۷۸۹"[Number(c)]);
        input.value=text;dateDraftCache.set(input,{text,iso});
        input.removeAttribute("aria-invalid");
    }
    const currentFinanceSelection=()=>({from:parseReportDate(reportFrom),through:parseReportDate(reportThrough),branch:reportBranch.value});
    const sameFinanceSelection=(a,b)=>a.from===b.from&&a.through===b.through&&a.branch===b.branch;
    const canNavigateFinance=()=>!reportButton.disabled&&!reportPanel.hidden&&!account.hidden;
    function clearFinanceDayOrigin(){
        financeDayOrigin=null;financeDayBack.hidden=true;
    }
    function submitFinanceDate(from,through){
        writeReportDate(reportFrom,from);writeReportDate(reportThrough,through);
        reportFilter.requestSubmit();
        by("manager-report-title").focus();
    }
    financeDayBack.addEventListener("click",()=>{
        const current=currentFinanceSelection(),origin=financeDayOrigin;
        if(!canNavigateFinance()||!origin||current.from!==origin.day||current.through!==origin.day||current.branch!==origin.branch)return;
        clearFinanceDayOrigin();
        submitFinanceDate(origin.from,origin.through);
    });
    function financeToman(rial){
        const magnitude=rial<0n?-rial:rial;
        const whole=reportNumber.format(magnitude/10n);
        const fraction=magnitude%10n;
        return (rial<0n?"−":"")+whole+(fraction?"٫"+reportNumber.format(fraction):"")+" تومان";
    }
    function renderFinanceTrend(data,total,selection){
        if(!Array.isArray(data.daily)||data.daily.length<2||data.daily.length>31)return;
        let next=Date.parse(data.from+"T00:00:00Z");
        if(!Number.isFinite(next))return;
        const days=[];
        let peak=0n,sum=0n;
        for(const row of data.daily){
            const date=new Date(next);
            if(!row||row.date!==date.toISOString().slice(0,10)||typeof row.platformRevenueNetRial!=="string"||
                !rialPattern.test(row.platformRevenueNetRial))return;
            next+=86400000;
            const rial=BigInt(row.platformRevenueNetRial),size=rial<0n?-rial:rial;
            if(size>peak)peak=size;
            sum+=rial;days.push({date,rial,size});
        }
        if(days.at(-1).date.toISOString().slice(0,10)!==data.through||sum!==total)return;
        const fragment=document.createDocumentFragment();
        for(const day of days){
            const item=document.createElement("li"),label=document.createElement("time"),amount=document.createElement("bdi");
            label.dateTime=day.date.toISOString().slice(0,10);label.textContent=financeDate.format(day.date);
            amount.textContent=financeToman(day.rial);
            const choose=document.createElement("button");
            choose.type="button";choose.className="manager-finance-day-filter";
            choose.setAttribute("aria-label","فیلتر کل گزارش به "+new Intl.DateTimeFormat("fa-IR-u-ca-persian",
                {timeZone:"UTC",dateStyle:"long"}).format(day.date));
            choose.append(label);item.append(choose,amount);
            choose.addEventListener("click",()=>{
                if(!canNavigateFinance()||financeTrend.hidden||!sameFinanceSelection(selection,currentFinanceSelection()))return;
                financeDayOrigin={...selection,day:label.dateTime};
                submitFinanceDate(label.dateTime,label.dateTime);
            });
            if(peak>0n){
                const bar=document.createElement("meter");
                bar.max=1000;bar.value=Number(day.size*1000n/peak);
                bar.setAttribute("aria-hidden","true");bar.classList.toggle("finance-negative",day.rial<0n);
                item.append(bar);
            }
            fragment.append(item);
        }
        financeTrendRows.replaceChildren(fragment);financeTrend.hidden=false;
    }

    const checkoutSales=by("manager-checkout-sales"),checkoutTotal=by("manager-checkout-sales-total"),
        checkoutPrevious=by("manager-checkout-sales-previous"),
        checkoutPeak=by("manager-checkout-sales-peak"),checkoutDays=by("manager-checkout-sales-days"),
        checkoutBranches=by("manager-checkout-sales-branches"),checkoutBranchNote=by("manager-checkout-sales-branch-note");
    function renderCheckoutSales(data){
        const model=data.sales;
        const count=value=>Number.isSafeInteger(value)&&value>=0;
        const amount=value=>typeof value==="string"&&/^\d{1,38}$/.test(value);
        if(model?.dateBasis!=="checkoutPosted"||!amount(model.grossRial)||!count(model.transactions)||
           !Array.isArray(model.daily)||model.daily.length<1||model.daily.length>31||
           !Array.isArray(model.hourly)||model.hourly.length!==24)return;
        let next=Date.parse(data.from+"T00:00:00Z");
        if(!Number.isFinite(next))return;
        let total=0n,dayCount=0,last=null;
        const rows=document.createDocumentFragment();
        for(const row of model.daily){
            const date=new Date(next);last=date.toISOString().slice(0,10);next+=86400000;
            if(row?.date!==last||!amount(row.grossRial)||!count(row.transactions))return;
            const gross=BigInt(row.grossRial);
            total+=gross;dayCount+=row.transactions;
            const li=document.createElement("li"),when=document.createElement("time");
            when.dateTime=row.date;when.textContent=financeDate.format(date);
            li.append(when," : "+financeToman(gross)+" از "+reportNumber.format(row.transactions)+" تراکنش");
            rows.append(li);
        }
        if(last!==data.through||total!==BigInt(model.grossRial)||dayCount!==model.transactions||
           !model.hourly.every((item,i)=>item?.hour===i&&count(item.transactions))||
           model.hourly.reduce((n,item)=>n+item.transactions,0)!==model.transactions)return;
        const highest=Math.max(...model.hourly.map(x=>x.transactions));
        const hours=model.hourly.filter(x=>x.transactions===highest).map(x=>reportNumber.format(x.hour));
        checkoutTotal.textContent=financeToman(total)+" از "+reportNumber.format(model.transactions)+" تراکنش";
        const prior=model.previous;
        const priorEnd=Date.parse(prior?.through+"T00:00:00Z");
        const priorStart=Date.parse(prior?.from+"T00:00:00Z");
        const currentStart=Date.parse(data.from+"T00:00:00Z");
        if(prior?.from&&prior?.through&&amount(prior.grossRial)&&
            priorEnd+86400000===currentStart&&priorEnd-priorStart===(model.daily.length-1)*86400000){
            const dateFormat=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{dateStyle:"medium",timeZone:"UTC"});
            const before=BigInt(prior.grossRial),delta=total-before;
            checkoutPrevious.textContent="فروش ناخالص ثبت‌شده در دورهٔ قبل ("+dateFormat.format(priorStart)+" تا "+
                dateFormat.format(priorEnd)+"): "+financeToman(before)+"؛ اختلاف این دوره: "+(delta>0n?"+":"")+financeToman(delta)+".";
            checkoutPrevious.hidden=false;
        }
        checkoutPeak.textContent=highest>0 ? "ساعات شروعِ پرتراکنش به وقت بوشهر: "+hours.join("، ")+"؛ "+reportNumber.format(highest)+" تراکنش در هر ساعت." :
            "در این بازه فروش ثبت‌شده‌ای نیست.";
        checkoutDays.replaceChildren(rows);checkoutSales.hidden=false;
        if(!Array.isArray(model.branches)||model.branches.length>100||typeof model.branchesTruncated!=="boolean")return;
        const ranking=document.createDocumentFragment(),seen=new Set();
        let branchTotal=0n,branchTransactions=0,lastAmount=total;
        for(const row of model.branches){
            if(typeof row?.id!=="string"||seen.has(row.id)||typeof row.name!=="string"||
               !amount(row.grossRial)||!count(row.transactions)||row.transactions<1)return;
            const gross=BigInt(row.grossRial);
            if(gross>lastAmount)return;
            seen.add(row.id);lastAmount=gross;branchTotal+=gross;branchTransactions+=row.transactions;
            const li=document.createElement("li"),name=document.createElement("bdi");
            name.textContent=row.name;
            li.append(name," : "+financeToman(gross)+" در "+reportNumber.format(row.transactions)+" تراکنش");
            ranking.append(li);
        }
        if(model.branchesTruncated ? model.branches.length!==100||branchTotal>total||branchTransactions>=model.transactions :
           branchTotal!==total||branchTransactions!==model.transactions)return;
        checkoutBranches.replaceChildren(ranking);
        checkoutBranchNote.textContent=model.branchesTruncated?"فقط ۱۰۰ شعبهٔ اول نمایش داده شده‌اند. عدد کل شامل همهٔ شعبه‌های مجاز است.":
            model.branches.length?"فقط شعبه‌های مجازِ دارای تراکنش، به ترتیب بیشترین مبلغ.":"در این بازه فروش ثبت‌شده‌ای برای مقایسه نیست.";
    }

    function clearManagerFinance(){
        checkoutPrevious.hidden=true;checkoutPrevious.textContent="";
        checkoutSales.hidden=true;checkoutSales.open=false;checkoutTotal.textContent="";checkoutPeak.textContent="";checkoutDays.replaceChildren();checkoutBranches.replaceChildren();checkoutBranchNote.textContent="";
        financeTrend.hidden=true;financeTrendRows.replaceChildren();financeDayBack.hidden=true;
        for(const link of [reportFinanceXlsx,reportFinancePrint,settlementPrint,settlementXlsx,invoiceXlsx,invoicePrint]){link.hidden=true;link.removeAttribute("href");}
        reportFinance.hidden=true;reportFinanceValue.textContent="";reportFinanceStatus.textContent="";
    }
    async function readManagerFinance(params,current,selectedBranch,draft){
        try{
            const r=await fetch(api+"/reports/finance?"+params,{cache:"no-store"});
            if(current!==reportRequest||account.hidden)return;
            if(r.status===403)window.dispatchEvent(new CustomEvent("manager-report-denied",{detail:"finance"}));
            if(r.status===401){closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            if(r.status===403||r.status===404)return;
            const selection={from:params.get("from"),through:params.get("through"),branch:selectedBranch};
            if(draft!==reportDraftRevision||!sameFinanceSelection(selection,currentFinanceSelection()))return;
            reportFinance.hidden=false;
            if(r.status===400&&selectedBranch){reportFinanceStatus.textContent="گزارش مالی برای شعبهٔ انتخاب‌شده در دسترس نیست.";return;}
            if(!r.ok)throw Error();
            const data=await r.json();
            if(current!==reportRequest||account.hidden)return;
            if(draft!==reportDraftRevision||!sameFinanceSelection(selection,currentFinanceSelection()))return;
            if(data.from!==selection.from||data.through!==selection.through||data.dateBasis!=="ledgerPosted"||
                typeof data.platformRevenueNetRial!=="string"||
                !/^-?\d{1,38}$/.test(data.platformRevenueNetRial))throw Error();
            reportFinanceValue.textContent=financeToman(BigInt(data.platformRevenueNetRial));
            const exportParams=new URLSearchParams(params);
            for(const [format,link] of [["xlsx",reportFinanceXlsx],["print",reportFinancePrint]]){
                exportParams.set("format",format);link.href=api+"/reports/finance?"+exportParams;link.hidden=false;
            }
            renderFinanceTrend(data,BigInt(data.platformRevenueNetRial),selection);
            if(financeDayOrigin&&financeDayOrigin.day===selection.from&&selection.from===selection.through&&financeDayOrigin.branch===selection.branch)
                financeDayBack.hidden=false;
            renderCheckoutSales(data);
            reportFinanceStatus.textContent=selectedBranch?"بر اساس تاریخ ثبت مالی شعبهٔ انتخاب‌شده؛ این رقم سود نیست.":
                "بر اساس تاریخ ثبت مالی همهٔ شعبه‌های مجاز مالی؛ این رقم سود نیست.";
            const settlement=data.settlements;
            if(settlement?.dateBasis==="eligible"){
                const states=[["در صف",settlement.queued],["ارسال‌شده",settlement.sent],
                    ["نامشخص",settlement.unknown],["پرداخت‌شده",settlement.paid],["ناموفق",settlement.failed]];
                if(Number.isSafeInteger(settlement.total)&&states.every(([,value])=>Number.isSafeInteger(value)&&value>=0)&&
                    states.reduce((sum,[,value])=>sum+value,0)===settlement.total){
                    const summary=document.createElement("span");summary.className="manager-settlement-summary";
                    summary.textContent="وضعیت فعلی تسویه‌های واجد شرایط در این بازه: "+reportNumber.format(settlement.total)+
                        " · "+states.map(([label,value])=>label+": "+reportNumber.format(value)).join(" · ");
                    reportFinanceStatus.append(document.createElement("br"),summary);
                    exportParams.set("format","settlement-print");
                    settlementPrint.href=api+"/reports/finance?"+exportParams;settlementPrint.hidden=false;
                    exportParams.set("format","settlement-xlsx");
                    settlementXlsx.href=api+"/reports/finance?"+exportParams;settlementXlsx.hidden=false;
                }
            }
            const attempts=data.gatewayAttempts;
            if(attempts?.dateBasis==="gatewayStarted"){
                const states=[["ایجادشده",attempts.created],["در حال بررسی",attempts.verifying],
                    ["دریافت‌شده",attempts.received],["ردشده",attempts.declined],
                    ["نامشخص",attempts.uncertain],["برگشت‌خورده",attempts.reversed]];
                if(Number.isSafeInteger(attempts.total)&&states.every(([,value])=>Number.isSafeInteger(value)&&value>=0)&&
                    states.reduce((sum,[,value])=>sum+value,0)===attempts.total){
                    const summary=document.createElement("span");summary.className="manager-gateway-attempt-summary";
                    summary.textContent="وضعیت فعلی تلاش‌های آغازشده در درگاه در این بازه (نه تعداد سفارش یا پرداخت فقط با کیف پول): "+
                        reportNumber.format(attempts.total)+" · "+states.map(([label,value])=>label+": "+reportNumber.format(value)).join(" · ");
                    reportFinanceStatus.append(document.createElement("br"),summary);
                }
            }
            const orders=data.orders;
            if(orders?.dateBasis==="purchaseRecorded"){
                const states=[["موقت",orders.held],["قطعی",orders.confirmed],["مراجعه‌کرده",orders.arrived],
                    ["لغوشده",orders.cancelled],["عدم مراجعه",orders.noShow],["منقضی",orders.expired],["منتقل‌شده",orders.transferred]];
                if(Number.isSafeInteger(orders.total)&&states.every(([,value])=>Number.isSafeInteger(value)&&value>=0)&&
                    states.reduce((sum,[,value])=>sum+value,0)===orders.total){
                    const summary=document.createElement("span");summary.className="manager-registered-orders-summary";
                    summary.textContent="سفارش‌های ثبت‌شده در این بازه، بر اساس وضعیت فعلی رزرو مرتبط: "+
                        reportNumber.format(orders.total)+" · "+states.map(([label,value])=>label+": "+reportNumber.format(value)).join(" · ");
                    reportFinanceStatus.append(document.createElement("br"),summary);
                }
            }
            const invoices=data.latestInvoiceStates;
            if(invoices?.dateBasis==="purchaseRecorded"){
                const states=[["بدون فاکتور",invoices.notIssued],["صادرشده",invoices.issued],
                    ["پذیرفته‌شده",invoices.accepted],["مورد اعتراض",invoices.disputed],
                    ["جایگزین‌شده بدون نسخهٔ بعدی",invoices.supersededWithoutReplacement]];
                if(Number.isSafeInteger(invoices.total)&&states.every(([,value])=>Number.isSafeInteger(value)&&value>=0)&&
                    states.reduce((sum,[,value])=>sum+value,0)===invoices.total){
                    const summary=document.createElement("span");summary.className="manager-latest-invoice-summary";
                    summary.textContent="وضعیت فعلی آخرین فاکتور سفارش‌های ثبت‌شده در این بازه (هر سفارش یک‌بار؛ نه وضعیت پرداخت): "+
                        reportNumber.format(invoices.total)+" · "+states.map(([label,value])=>label+": "+reportNumber.format(value)).join(" · ");
                    reportFinanceStatus.append(document.createElement("br"),summary);
                    for(const [format,link] of [["invoice-xlsx",invoiceXlsx],["invoice-print",invoicePrint]]){
                        exportParams.set("format",format);link.href=api+"/reports/finance?"+exportParams;link.hidden=false;
                    }
                }
            }
        }catch{if(current===reportRequest&&draft===reportDraftRevision&&!account.hidden){reportFinanceValue.textContent="";reportFinanceStatus.textContent="گزارش مالی دریافت نشد؛ دوباره تلاش کنید.";}}
    }

    const reportActivity=by("manager-report-activity"),activityRows=by("manager-report-activity-rows"),activityStatus=by("manager-report-activity-status");
    const activityLabels=Object.freeze({
        branchRegistered:"ثبت شعبه توسط بازاریاب",branchApproved:"تأیید شعبه",branchRejected:"رد پروندهٔ شعبه",branchCorrectionsRequested:"درخواست اصلاح پرونده",
        branchSuspended:"تعلیق شعبه",branchResumed:"بازگشایی شعبه",branchMapApproved:"تأیید موقعیت شعبه",
        offerRejected:"رد پیشنهاد تخفیف",offerStopped:"توقف پیشنهاد تخفیف",
        noShowRefundApproved:"تأیید بازگشت وجه عدم مراجعه",noShowRefundRejected:"رد بازگشت وجه عدم مراجعه",invoiceCorrected:"اصلاح فاکتور",
        marketerDelegationSubmitted:"ثبت درخواست واگذاری بازاریاب",marketerRevocationSubmitted:"ثبت درخواست لغو واگذاری بازاریاب"
    });
    function clearManagerActivity(){
        reportActivity.hidden=true;activityRows.replaceChildren();activityStatus.textContent="";
    }
    function renderManagerActivity(model){
        if(!Array.isArray(model?.items)||model.items.length>20||
            typeof model.truncated!=="boolean"||(model.truncated&&model.items.length!==20))return;
        const fragment=document.createDocumentFragment();
        let latest=Infinity;
        for(const entry of model.items){
            if(!entry||!Object.hasOwn(activityLabels,entry.action)||typeof entry.branchName!=="string"||
                typeof entry.recordedUtc!=="string"||
                !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|\+00:00)$/.test(entry.recordedUtc))return;
            const millis=Date.parse(entry.recordedUtc);
            if(!Number.isFinite(millis)||millis>latest)return;
            latest=millis;
            const li=document.createElement("li"),when=document.createElement("time"),branch=document.createElement("bdi");
            when.dateTime=entry.recordedUtc;when.textContent=time.format(new Date(millis));
            branch.textContent=entry.branchName;
            li.append(when," · "+activityLabels[entry.action]+" · ",branch);
            fragment.append(li);
        }
        activityRows.replaceChildren(fragment);
        activityStatus.textContent=model.truncated?"فقط ۲۰ مورد تازه‌تر در این بازه نشان داده می‌شوند.":
            model.items.length?"زمان ثبت به وقت بوشهر است.":"در این بازه فعالیتی برای شعبه‌های مجاز ثبت نشده است.";
        reportActivity.hidden=false;
    }
    const reportMarketers=by("manager-report-marketers"),marketerRows=by("manager-report-marketers-rows"),marketerStatus=by("manager-report-marketers-status");
    function clearManagerMarketers(){
        reportMarketers.hidden=true;marketerRows.replaceChildren();marketerStatus.textContent="";
    }
    function renderManagerMarketers(model){
        if(model?.introducedDateBasis!=="branchRegistration"||model.assignmentBasis!=="currentBranchGrant"||
            !Array.isArray(model.items)||model.items.length>50||typeof model.truncated!=="boolean"||
            (model.truncated&&model.items.length!==50))return;
        const fragment=document.createDocumentFragment();
        for(const [index,row] of model.items.entries()){
            if(row?.ordinal!==index+1||!Number.isSafeInteger(row.introduced)||row.introduced<0||
                !Number.isSafeInteger(row.assigned)||row.assigned<0||(row.introduced===0&&row.assigned===0))return;
            const li=document.createElement("li"),label=document.createElement("strong");
            label.textContent="بازاریاب "+reportNumber.format(row.ordinal);
            li.append(label,"؛ معرفی در بازه: "+reportNumber.format(row.introduced)+
                " · واگذاری فعلی: "+reportNumber.format(row.assigned));fragment.append(li);
        }
        marketerRows.replaceChildren(fragment);
        marketerStatus.textContent=model.truncated?"فقط ۵۰ بازاریاب اول نمایش داده شده‌اند.":
            model.items.length?"":"برای شعبه‌های مجاز، معرفی در بازه یا واگذاری فعلی یافت نشد.";
        reportMarketers.hidden=false;
    }
    const reportGrowth=by("manager-report-growth"),growthRows=by("manager-report-growth-rows"),growthStatus=by("manager-report-growth-status");
    const growthXlsx=by("manager-report-growth-xlsx"),growthPrint=by("manager-report-growth-print");
    const growthDate=new Intl.DateTimeFormat("fa-IR",{dateStyle:"medium",timeZone:"UTC"});
    function clearManagerGrowth(){
        for(const link of [growthXlsx,growthPrint]){link.hidden=true;link.removeAttribute("href");}
        reportGrowth.hidden=true;growthRows.replaceChildren();growthStatus.textContent="";
    }
    function renderManagerGrowth(model,params){
        if(model?.coverage!=="recordedEventsOnly"||model.from!==params.get("from")||model.through!==params.get("through")||
           !Array.isArray(model.daily)||model.daily.length>31)return;
        let priorText="";
        if(model.previous!=null){
            const prior=model.previous;
            const start=new Date(model.from+"T00:00:00Z"),end=new Date(model.through+"T00:00:00Z");
            if(!Number.isFinite(start.getTime())||!Number.isFinite(end.getTime()))return;
            const expectedEnd=new Date(start.getTime()-86400000);
            const expectedStart=new Date(expectedEnd.getTime()-(end.getTime()-start.getTime()));
            if(prior.from!==expectedStart.toISOString().slice(0,10)||prior.through!==expectedEnd.toISOString().slice(0,10)||
               (prior.recordedTotal!==null&&(!Number.isSafeInteger(prior.recordedTotal)||prior.recordedTotal<1)))return;
            const dateRange=growthDate.format(expectedStart)+" تا "+growthDate.format(expectedEnd);
            priorText="؛ دورهٔ قبل ("+dateRange+"): "+(prior.recordedTotal===null?
                "رویداد ثبت حساب در دست نیست":reportNumber.format(prior.recordedTotal)+" حساب ثبت‌شده");
        }
        function enableGrowthPrint(){
            growthPrint.href=api+"/reports/customer-growth?"+params+"&format=print";
            growthPrint.hidden=false;
        }
        if(!model.daily.length){
            if(model.recordedTotal!==null)return;
            growthStatus.textContent="برای این بازه رویداد ثبت حساب در دست نیست"+priorText+".";
            enableGrowthPrint();reportGrowth.hidden=false;return;
        }
        let total=0,last="";
        const fragment=document.createDocumentFragment();
        for(const row of model.daily){
            if(typeof row?.date!=="string"||!/^\d{4}-\d{2}-\d{2}$/.test(row.date)||row.date<model.from||row.date>model.through||
                row.date<=last||!Number.isSafeInteger(row.recorded)||row.recorded<1)return;
            const date=new Date(row.date+"T00:00:00Z");
            if(!Number.isFinite(date.getTime()))return;
            last=row.date;total+=row.recorded;
            const li=document.createElement("li"),when=document.createElement("time");
            when.dateTime=row.date;when.textContent=growthDate.format(date);
            li.append(when,"؛ "+reportNumber.format(row.recorded)+" حساب ثبت‌شده");fragment.append(li);
        }
        if(!Number.isSafeInteger(total)||model.recordedTotal!==total)return;
        growthRows.replaceChildren(fragment);
        growthXlsx.href=api+"/reports/customer-growth?"+params+"&format=xlsx";
        growthXlsx.hidden=false;
        enableGrowthPrint();
        growthStatus.textContent=reportNumber.format(total)+" حساب ثبت‌شده در روزهای دارای رویداد"+priorText+".";
        reportGrowth.hidden=false;
    }
    async function readManagerGrowth(params,current,branchAtStart,draft){
        if(branchAtStart)return;
        try{
            const r=await fetch(api+"/reports/customer-growth?"+params,{cache:"no-store"});
            if(current!==reportRequest||account.hidden)return;
            if(r.status===403)window.dispatchEvent(new CustomEvent("manager-report-denied",{detail:"growth"}));
            if(r.status===401){closed();return;}
            if(!r.ok||!reportDraftIsCurrent(params,branchAtStart,draft))return;
            const model=await r.json();
            if(current===reportRequest&&!account.hidden&&reportDraftIsCurrent(params,branchAtStart,draft))renderManagerGrowth(model,params);
        }catch{/* Hide this restricted report if its authorization or payload cannot be verified. */}
    }
    function clearManagerReportExports(){
        for(const link of [growthXlsx,growthPrint,reportXlsx,reportPrint,reportFinanceXlsx,reportFinancePrint,settlementPrint,settlementXlsx,invoiceXlsx,invoicePrint]){link.hidden=true;link.removeAttribute("href");}
    }
    let reportDraftRevision=0;
    function reportDraftIsCurrent(params,branch,draft){
        return draft===reportDraftRevision&&sameFinanceSelection({from:params.get("from"),through:params.get("through"),branch},currentFinanceSelection());
    }
    function clearManagerReportResults(){
        clearManagerReportExports();
        clearManagerActivity();
        clearManagerMarketers();
        clearManagerGrowth();
        clearManagerFinance();
        reportRows.replaceChildren();reportComparison.hidden=true;
    }
    function editManagerReportDraft(){
        reportDraftRevision++;
        reportFrom.removeAttribute("aria-invalid");reportThrough.removeAttribute("aria-invalid");
        clearFinanceDayOrigin();
        clearManagerReportResults();
        if(!reportPanel.hidden&&!account.hidden)
            reportStatus.textContent="فیلترها تغییر کرده‌اند؛ برای گزارش تازه «نمایش گزارش» را بزنید.";
    }
    reportFilter.addEventListener("input",editManagerReportDraft);
    reportFilter.addEventListener("change",editManagerReportDraft);
    function closeManagerReport(){
        clearFinanceDayOrigin();
        clearManagerReportExports();
        clearManagerActivity();
        clearManagerMarketers();
        clearManagerGrowth();
        clearManagerFinance();
        reportGeneration++;reportRequest++;reportNav.hidden=true;reportPanel.hidden=true;reportOpen.setAttribute("aria-expanded","false");
        reportFilter.reset();dateDraftCache.delete(reportFrom);dateDraftCache.delete(reportThrough);
        reportFrom.removeAttribute("aria-invalid");reportThrough.removeAttribute("aria-invalid");
        reportBranch.options.length=1;reportBranch.disabled=true;reportRows.replaceChildren();reportComparison.hidden=true;reportStatus.textContent="";reportButton.disabled=false;
    }
    async function readManagerReportAccess(){
        if(document.body.dataset.role!=="manager")return;
        const generation=reportGeneration;
        try{
            const r=await fetch(api+"/reports/access",{cache:"no-store"});
            if(generation!==reportGeneration||account.hidden)return;
            if(r.status===403||r.status===401)window.dispatchEvent(new CustomEvent("manager-report-denied",{detail:"all"}));
            if(r.status===204)reportNav.hidden=false;else closeManagerReport();
        }catch{if(generation===reportGeneration)closeManagerReport();}
    }
    reportOpen.addEventListener("click",()=>{
        if(reportNav.hidden||account.hidden)return;
        if(!reportPanel.hidden){
            reportPanel.hidden=true;reportOpen.setAttribute("aria-expanded","false");return;
        }
        const parts=Object.fromEntries(reportDate.formatToParts(new Date()).map(({type,value})=>[type,value]));
        if(!reportFrom.value&&!reportThrough.value){
            const today=parts.year+"-"+parts.month+"-"+parts.day;
            writeReportDate(reportFrom,today);writeReportDate(reportThrough,today);
        }
        reportPanel.hidden=false;reportOpen.setAttribute("aria-expanded","true");by("manager-report-title").focus();
    });
    reportFilter.addEventListener("submit",async e=>{
        e.preventDefault();
        if(reportNav.hidden||reportPanel.hidden||account.hidden||reportButton.disabled)return;
        const {from,through,branch:selectedBranch}=currentFinanceSelection();
        reportFrom.removeAttribute("aria-invalid");reportThrough.removeAttribute("aria-invalid");
        clearManagerReportResults();
        const failDate=(input,message)=>{
            clearFinanceDayOrigin();input.setAttribute("aria-invalid","true");
            reportStatus.textContent=message;input.focus();
        };
        if(!from||!through){
            failDate(!from?reportFrom:reportThrough,"یک تاریخ شمسی معتبر به ترتیب سال/ماه/روز وارد کنید.");
            return;
        }
        if(through<from||Date.parse(through+"T00:00:00Z")-Date.parse(from+"T00:00:00Z")>=31*reportDayMs){
            failDate(reportThrough,"تاریخ پایان نباید پیش از شروع باشد؛ بازه حداکثر ۳۱ روز است.");
            return;
        }
        writeReportDate(reportFrom,from);writeReportDate(reportThrough,through);
        const current=++reportRequest,draft=reportDraftRevision;
        reportStatus.textContent="در حال دریافت گزارش…";reportButton.disabled=true;
        const params=new URLSearchParams({from,through});
        if(selectedBranch)params.set("branchId",selectedBranch);
        try{
            const r=await fetch(api+"/reports?"+params,{cache:"no-store"});
            if(current!==reportRequest||account.hidden)return;
            if(r.status===403)window.dispatchEvent(new CustomEvent("manager-report-denied",{detail:"activity"}));
            if(r.status===401){closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            if(!reportDraftIsCurrent(params,selectedBranch,draft))return;
            if(r.status===400){reportStatus.textContent="بازهٔ تاریخ یا شعبه را بررسی کنید؛ حداکثر ۳۱ روز.";return;}
            if(!r.ok)throw Error();
            const {branches:rows,truncated,previousFrom,previousThrough,recentActivity,marketerComparison}=await r.json();
            if(current!==reportRequest||account.hidden||!reportDraftIsCurrent(params,selectedBranch,draft))return;
            if(!selectedBranch){
                reportBranch.options.length=1;
                for(const row of rows){
                    const option=document.createElement("option");option.value=row.id;option.textContent=row.name;reportBranch.append(option);
                }
                reportBranch.disabled=!rows.length;
            }
            const peak=rows.reduce((max,row)=>Math.max(max,row.bookingRecords),0);
            const compare=!selectedBranch&&rows.length>1&&peak>0;
            reportRows.replaceChildren(...rows.map(row=>{
                const li=document.createElement("li"),label=document.createElement("strong"),details=document.createElement("p");
                label.textContent=row.name;
                details.textContent="رکورد رزرو: "+reportNumber.format(row.bookingRecords)+" · مراجعه: "+reportNumber.format(row.arrived)+
                    " · لغو: "+reportNumber.format(row.cancelled)+" · عدم مراجعه: "+reportNumber.format(row.noShow);
                li.append(label,details);
                const remaining=[['در انتظار تأیید',row.held],['قطعی',row.confirmed],['منقضی',row.expired],['منتقل‌شده',row.transferred]];
                if(remaining.every(([,value])=>Number.isSafeInteger(value)&&value>=0)){
                    const detail=document.createElement('p');detail.className='manager-booking-more';
                    detail.textContent=remaining.map(([name,value])=>name+': '+reportNumber.format(value)).join(' · ');
                    li.append(detail);
                }
                if(previousFrom&&previousThrough&&Number.isSafeInteger(row.previousBookingRecords)&&row.previousBookingRecords>=0){
                    const period=document.createElement('p');period.className='manager-booking-period';
                    const old=row.previousBookingRecords,diff=row.bookingRecords-old;
                    const formatDate=value=>new Intl.DateTimeFormat('fa-IR',{dateStyle:'short',timeZone:'UTC'}).format(new Date(value+'T00:00:00Z'));
                    const change=diff===0?'بدون تغییر':(diff>0?'افزایش ':'کاهش ')+reportNumber.format(Math.abs(diff));
                    period.textContent='بازهٔ قبل ('+formatDate(previousFrom)+' تا '+formatDate(previousThrough)+'): '+reportNumber.format(old)+' رزرو · '+change;
                    li.append(period);
                }
                if(compare){
                    const button=document.createElement("button"),bar=document.createElement("meter");
                    button.type="button";button.className="secondary manager-branch-drilldown";
                    button.setAttribute("aria-label","جزئیات گزارش: "+row.name);
                    button.textContent="جزئیات شعبه";
                    bar.className="manager-branch-meter";bar.min=0;bar.max=peak;bar.value=row.bookingRecords;
                    bar.setAttribute("aria-hidden","true");button.append(bar);li.append(button);
                    button.addEventListener("click",()=>{
                        if(!canNavigateFinance()||reportNav.hidden||current!==reportRequest||
                            !reportDraftIsCurrent(params,selectedBranch,draft)||
                            !Array.from(reportBranch.options).some(option=>option.value===row.id))return;
                        reportBranch.value=row.id;
                        editManagerReportDraft();
                        reportFilter.requestSubmit();
                        by("manager-report-title").focus();
                    });
                }
                return li;
            }));
            reportComparison.hidden=!compare;
            if(rows.length){
                renderManagerActivity(recentActivity);renderManagerMarketers(marketerComparison);
                if(reportDraftIsCurrent(params,selectedBranch,draft)){
                    const downloadParams=new URLSearchParams(params);
                    for(const [format,link] of [["xlsx",reportXlsx],["print",reportPrint]]){
                        downloadParams.set("format",format);
                        link.href=api+"/reports?"+downloadParams;
                        link.hidden=false;
                    }
                }
            }
            reportStatus.textContent=rows.length?(truncated?"فقط ۱۰۰ شعبهٔ اول در گزارش و فهرست انتخاب نمایش داده شده‌اند. ":"")+
                "سود در این گزارش محاسبه نمی‌شود.":"شعبه‌ای در محدودهٔ مجاز گزارش یافت نشد.";
            await Promise.all([readManagerFinance(params,current,selectedBranch,draft),readManagerGrowth(params,current,selectedBranch,draft)]);
        }catch{if(current===reportRequest&&draft===reportDraftRevision&&!account.hidden)reportStatus.textContent="گزارش دریافت نشد؛ دوباره تلاش کنید.";}
        finally{if(current===reportRequest)reportButton.disabled=false;}
    });
    const regionNav=by("manager-region-nav"), regionToggle=by("manager-region-toggle"),
        regionList=by("manager-region-list"), regionMessage=by("manager-region-status"), regionPanel=by("manager-region-panel");
    const regionForm=by("manager-region-create"), regionCity=by("manager-region-city"),
        regionSave=by("manager-region-save"), regionSaveStatus=by("manager-region-create-status");
    const renameForm=by("manager-region-rename"), renameSelect=by("manager-region-existing"),
        renameName=by("manager-region-name"), renameButton=by("manager-region-update"), renameStatus=by("manager-region-rename-status");
    const neighborhoodPanel=by("manager-neighborhoods"), neighborhoodCity=by("manager-neighborhood-city"),
        neighborhoodList=by("manager-neighborhood-list"), neighborhoodStatus=by("manager-neighborhood-status");
    const neighborhoodPages=by("manager-neighborhood-pages"),neighborhoodPrev=by("manager-neighborhood-prev"),
        neighborhoodNext=by("manager-neighborhood-next");
    let neighborhoodFetch, neighborhoodTrail=[null], neighborhoodPage=0, neighborhoodAfter=null;
    function resetNeighborhoodPages(){
        neighborhoodFetch?.abort();neighborhoodFetch=undefined;
        neighborhoodTrail=[null];neighborhoodPage=0;neighborhoodAfter=null;
        refreshNeighborhoodPages();
    }
    function refreshNeighborhoodPages(){
        neighborhoodPages.hidden=neighborhoodPage===0&&!neighborhoodAfter;
        neighborhoodPrev.disabled=Boolean(neighborhoodFetch)||neighborhoodPage===0;
        neighborhoodNext.disabled=Boolean(neighborhoodFetch)||!neighborhoodAfter;
    }
    const regionPath="/ui13/organization/manager/regions", guidPattern=/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
    const neighborhoodForm=by("manager-neighborhood-create"), neighborhoodHint=by("manager-neighborhood-map-hint"),
        neighborhoodName=by("manager-neighborhood-name"), neighborhoodSlug=by("manager-neighborhood-slug"),
        mapDialog=by("manager-neighborhood-dialog"), mapHost=by("manager-neighborhood-map"),
        mapPick=by("manager-neighborhood-pick"), mapPreview=by("manager-neighborhood-preview"),
        mapCancel=by("manager-neighborhood-cancel"), mapApply=by("manager-neighborhood-apply"),
        savedPoint=by("manager-neighborhood-point"), areaSave=by("manager-neighborhood-save"),
        areaStatus=by("manager-neighborhood-write-status"), manualArea=by("manager-neighborhood-manual"),
        manualLatitude=by("manager-neighborhood-lat"), manualLongitude=by("manager-neighborhood-lon");
    let regionVersion=0, neighborhoodVersion=0, mapRequest, areaPoint, draftPoint, areaPost;
    const describePoint=p=>"عرض "+p.latitude.toFixed(6)+"، طول "+p.longitude.toFixed(6);
    function readAreaCoordinate(raw, limit){
        const value=raw.trim().replace(/[۰-۹٠-٩]/g,d=>String(d.charCodeAt(0)&15))
            .replace(/٫/g,".").replace(/−/g,"-");
        if(!/^-?[0-9]{1,3}(?:\.[0-9]{1,6})?$/.test(value))return undefined;
        const coordinate=Number(value);
        return Math.abs(coordinate)<=limit?coordinate:undefined;
    }
    function refreshManualArea(){
        if(manualArea.disabled||neighborhoodForm.hidden||areaPost)return;
        const latitude=readAreaCoordinate(manualLatitude.value,90);
        const longitude=readAreaCoordinate(manualLongitude.value,180);
        areaPoint=latitude===undefined||longitude===undefined?undefined:{latitude,longitude};
        areaSave.disabled=!areaPoint;
        savedPoint.textContent=areaPoint?describePoint(areaPoint):
            manualLatitude.value&&manualLongitude.value?"مختصات معتبر نیست؛ حداکثر شش رقم اعشار وارد کنید.":"";
    }
    manualArea.addEventListener("input",refreshManualArea);
    function closeAreaMap(){
        mapRequest?.abort();mapRequest=undefined;
        draftPoint=undefined;
        if(mapDialog.open)mapDialog.close();
        mapHost.replaceChildren();
        mapPreview.textContent="";
        mapApply.disabled=true;
    }
    function setAreaPending(value){
        for(const input of [neighborhoodName,neighborhoodSlug,manualLatitude,manualLongitude])input.readOnly=value;
        mapPick.disabled=value;
    }
    function resetAreaWrite(){
        areaPost?.abort();areaPost=undefined;setAreaPending(false);
        closeAreaMap();areaPoint=undefined;
        neighborhoodForm.hidden=true;neighborhoodForm.reset();
        manualArea.hidden=true;manualArea.disabled=true;mapPick.hidden=true;
        neighborhoodHint.hidden=true;areaSave.disabled=true;
        savedPoint.textContent="";areaStatus.textContent="";
    }
    let regionTogglePending=false;
    function clearRegions(keepLauncher=false){
        regionVersion++;
        regionTogglePending=false;
        if(!keepLauncher)regionNav.hidden=true;
        regionPanel.hidden=true;regionPanel.removeAttribute("aria-busy");
        regionToggle.setAttribute("aria-expanded","false");
        regionList.replaceChildren();
        regionMessage.textContent="";
        regionForm.hidden=true;
        regionForm.reset();
        regionSaveStatus.textContent="";
        renameForm.hidden=true;
        renameForm.reset();
        renameSelect.replaceChildren();
        renameStatus.textContent="";
        neighborhoodVersion++;resetAreaWrite();resetNeighborhoodPages();
        neighborhoodPanel.hidden=true;
        neighborhoodCity.replaceChildren();
        neighborhoodList.replaceChildren();
        neighborhoodStatus.textContent="";
    }
    async function loadRegions(show=false, saved=false, renamed=false, fromLauncher=false){
        const keepLauncher=fromLauncher&&!regionNav.hidden&&document.body.dataset.role==="manager"&&!account.hidden&&!document.hidden;
        clearRegions(keepLauncher);
        if(document.body.dataset.role!=="manager"||account.hidden||document.hidden)return;
        if(keepLauncher){
            regionTogglePending=true;
            regionPanel.setAttribute("aria-busy","true");
            regionMessage.textContent="در حال بررسی دسترسی شهرها…";
        }
        const version=regionVersion;
        try{
            const result=await fetch("/ui13/organization/manager/regions"+(show?"":"?access"),{
                cache:"no-store",credentials:"same-origin",redirect:"error"
            });
            if(version!==regionVersion||account.hidden)return;
            if(result.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
            if(result.status===403){clearRegions();return;}
            if(result.status!==(show?200:204))throw Error();
            if(show){
                const {cities}=await result.json();
                if(version!==regionVersion||account.hidden)return;
                if(!Array.isArray(cities)||!cities.every(name=>typeof name==="string"))throw Error();
                regionList.replaceChildren(...cities.map(name=>{
                    const item=document.createElement("li");
                    item.textContent=name;
                    return item;
                }));
                regionForm.hidden=result.headers.get("X-Kafe2-City-Create")!=="1";
                if(saved)regionSaveStatus.textContent="شهر ثبت شد.";
            }
            if(show){
                const directory=await fetch(regionPath+"?directory",{cache:"no-store",credentials:"same-origin",redirect:"error"});
                if(version!==regionVersion||account.hidden)return;
                if(directory.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
                if(directory.status===403){clearRegions();return;}
                if(directory.ok){
                    const {cities}=await directory.json();
                    if(version!==regionVersion||account.hidden)return;
                    if(!Array.isArray(cities)||!cities.every(c=>c&&typeof c.name==="string"&&
                        typeof c.id==="string"&&guidPattern.test(c.id)))throw Error();
                    neighborhoodCity.replaceChildren(new Option("شهر را انتخاب کنید",""),
                        ...cities.map(c=>new Option(c.name,c.id)));
                    neighborhoodPanel.hidden=!cities.length;
                }
            }
            if(show&&!regionForm.hidden){
                const editable=await fetch("/ui13/organization/manager/regions?edit",{
                    cache:"no-store",credentials:"same-origin",redirect:"error"
                });
                if(version!==regionVersion||account.hidden)return;
                if(editable.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
                if(editable.status===403)regionForm.hidden=true;
                else if(!editable.ok)renameStatus.textContent="فهرست ویرایش دریافت نشد.";
                else{
                    const {cities}=await editable.json();
                    if(version!==regionVersion||account.hidden)return;
                    if(!Array.isArray(cities)||!cities.every(c=>c&&typeof c.name==="string"&&
                        typeof c.id==="string"&&/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(c.id)))throw Error();
                    renameSelect.replaceChildren(new Option("شهر را انتخاب کنید",""),
                        ...cities.map(c=>new Option(c.name,c.id)));
                    renameForm.hidden=!cities.length;
                    if(renamed)renameStatus.textContent="نام شهر ذخیره شد.";
                }
            }
            regionNav.hidden=false;
            regionPanel.hidden=!show;
            regionToggle.setAttribute("aria-expanded",String(show));
            regionMessage.textContent=show?(regionList.childElementCount?"شهرهای مجاز":"شهری ثبت نشده است."):"";
        }catch{
            if(version===regionVersion&&!account.hidden&&(show||keepLauncher)){
                clearRegions(keepLauncher);
                regionMessage.textContent="دریافت فهرست ممکن نشد. دوباره تلاش کنید.";
            }
        }finally{
            if(version===regionVersion){
                regionTogglePending=false;regionPanel.removeAttribute("aria-busy");
            }
        }
    }
    regionForm.addEventListener("submit",async event=>{
        event.preventDefault();
        if(regionForm.hidden||regionSave.disabled||renameButton.disabled||!regionForm.reportValidity())return;
        const version=regionVersion;
        regionSave.disabled=true;
        regionSaveStatus.textContent="";
        try{
            const r=await fetch("/ui13/organization/manager/regions/cities",{
                method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",
                headers:{"Content-Type":"application/json"},body:JSON.stringify({name:regionCity.value})
            });
            if(version!==regionVersion||account.hidden)return;
            if(r.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
            if(r.status===403){await loadRegions(true);return;}
            if(r.status===204){await loadRegions(true,true);return;}
            regionSaveStatus.textContent=r.status===400?"نام شهر معتبر نیست.":
                r.status===409?"ثبت شهر به علت تداخل انجام نشد. دوباره بررسی کنید.":"ثبت شهر انجام نشد.";
        }catch{
            if(version===regionVersion&&!account.hidden)regionSaveStatus.textContent="ارتباط برقرار نشد.";
        }finally{regionSave.disabled=false;}
    });
    renameSelect.addEventListener("change",()=>{
        renameName.value=renameSelect.value?renameSelect.selectedOptions[0].textContent:"";
        renameStatus.textContent="";
    });
    renameForm.addEventListener("submit",async event=>{
        event.preventDefault();
        if(renameForm.hidden||renameButton.disabled||regionSave.disabled||!renameForm.reportValidity())return;
        const version=regionVersion, id=renameSelect.value, expectedName=renameSelect.selectedOptions[0].textContent;
        renameButton.disabled=true;
        renameStatus.textContent="";
        try{
            const r=await fetch("/ui13/organization/manager/regions/cities/"+encodeURIComponent(id)+"/rename",{
                method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",
                headers:{"Content-Type":"application/json"},body:JSON.stringify({expectedName,name:renameName.value})
            });
            if(version!==regionVersion||account.hidden)return;
            if(r.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
            if(r.status===403){await loadRegions(true);return;}
            if(r.status===204){await loadRegions(true,false,true);return;}
            renameStatus.textContent=r.status===400?"نام شهر معتبر نیست.":
                r.status===409||r.status===404?"نام تکراری است یا فهرست تغییر کرده؛ دوباره فهرست را باز کنید.":"ویرایش انجام نشد.";
        }catch{
            if(version===regionVersion&&!account.hidden)renameStatus.textContent="ارتباط برقرار نشد.";
        }finally{renameButton.disabled=false;}
    });
    async function readNeighborhoodPage(cursor,index,fromButton=false){
        const version=neighborhoodVersion,id=neighborhoodCity.value;
        if(neighborhoodFetch||neighborhoodPanel.hidden||account.hidden||!guidPattern.test(id))return;
        const request=new AbortController();neighborhoodFetch=request;refreshNeighborhoodPages();
        const current=()=>request===neighborhoodFetch&&version===neighborhoodVersion&&!neighborhoodPanel.hidden&&!account.hidden;
        neighborhoodStatus.textContent="در حال دریافت محله‌ها…";
        try{
            const suffix=cursor?"?after="+encodeURIComponent(cursor):"";
            const r=await fetch(regionPath+"/cities/"+encodeURIComponent(id)+"/neighborhoods"+suffix,{
                cache:"no-store",credentials:"same-origin",redirect:"error",signal:request.signal
            });
            if(!current())return;
            if(r.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
            if(r.status===403||r.status===404){await loadRegions(true);return;}
            if(r.status===400&&cursor){
                resetNeighborhoodPages();neighborhoodList.replaceChildren();
                await readNeighborhoodPage(null,0,true);return;
            }
            if(r.status===503){neighborhoodStatus.textContent="فهرست محله‌ها در این نسخه از پایگاه داده در دسترس نیست.";return;}
            if(!r.ok)throw Error();
            const {neighborhoods,truncated,nextAfter,offlineMapMode}=await r.json();
            if(!current())return;
            if(typeof truncated!=="boolean"||!Array.isArray(neighborhoods)||neighborhoods.length>100||
                !neighborhoods.every(n=>n&&typeof n.id==="string"&&guidPattern.test(n.id)&&
                    typeof n.name==="string"&&typeof n.enabled==="boolean")||
                new Set(neighborhoods.map(n=>n.id)).size!==neighborhoods.length||
                (truncated?typeof nextAfter!=="string"||neighborhoods.length!==100||
                    nextAfter!==neighborhoods.at(-1)?.id||nextAfter===cursor:nextAfter!=null))throw Error();
            neighborhoodList.replaceChildren(...neighborhoods.map(n=>{
                const item=document.createElement("li");
                item.textContent=n.name+(n.enabled?"":" (غیرفعال)");
                return item;
            }));
            // A missing field is compatible with older servers. An explicit manual or unknown
            // mode must never fall back to the city display name.
            const legacy=offlineMapMode==="legacyName"||(offlineMapMode===undefined&&
                neighborhoodCity.selectedOptions[0]?.textContent.trim()==="بوشهر");
            const hasBundledMap=offlineMapMode==="configuredCity"||legacy;
            neighborhoodForm.hidden=false;
            neighborhoodHint.hidden=hasBundledMap&&!legacy;
            neighborhoodHint.textContent=legacy
                ?"نقشهٔ محلی بوشهر در حالت قدیمی بر اساس نام شهر نمایش داده می‌شود. درستی نقطه را از منبع معتبر بررسی کنید."
                :"برای این شهر نقشهٔ محلی موجود نیست. عرض و طول جغرافیایی را از منبع معتبر وارد کنید؛ برنامه مرز شهر را بررسی نمی‌کند.";
            mapPick.hidden=!hasBundledMap;
            manualArea.hidden=hasBundledMap;manualArea.disabled=hasBundledMap;
            neighborhoodPage=index;neighborhoodTrail=neighborhoodTrail.slice(0,index);
            neighborhoodTrail[index]=cursor;neighborhoodAfter=truncated?nextAfter:null;
            neighborhoodStatus.textContent=index>0||truncated?
                "صفحهٔ "+reportNumber.format(index+1)+"، "+reportNumber.format(neighborhoods.length)+" محله":
                neighborhoods.length?"":"محله‌ای برای این شهر ثبت نشده است.";
            if(fromButton)neighborhoodStatus.focus();
        }catch{if(current())neighborhoodStatus.textContent="دریافت محله‌ها ممکن نشد. دوباره تلاش کنید.";}
        finally{if(request===neighborhoodFetch){neighborhoodFetch=undefined;refreshNeighborhoodPages();}}
    }
    neighborhoodCity.addEventListener("change",()=>{
        neighborhoodVersion++;resetAreaWrite();resetNeighborhoodPages();
        neighborhoodList.replaceChildren();neighborhoodStatus.textContent="";
        void readNeighborhoodPage(null,0);
    });
    neighborhoodPrev.addEventListener("click",()=>{
        if(neighborhoodPage>0)void readNeighborhoodPage(neighborhoodTrail[neighborhoodPage-1],neighborhoodPage-1,true);
    });
    neighborhoodNext.addEventListener("click",()=>{
        if(neighborhoodAfter)void readNeighborhoodPage(neighborhoodAfter,neighborhoodPage+1,true);
    });
    mapPick.addEventListener("click",async()=>{
        if(neighborhoodForm.hidden||mapPick.hidden||mapDialog.open||areaPost)return;
        const request=new AbortController();mapRequest=request;
        mapApply.disabled=true;
        mapPreview.textContent="در حال بارگیری نقشهٔ محلی…";
        mapDialog.showModal();
        try{
            await window.KafeNeighborhoodMap.render(mapHost,request.signal,point=>{
                if(mapRequest!==request||!mapDialog.open)return;
                draftPoint=point;mapApply.disabled=false;mapPreview.textContent=describePoint(point);
            });
            if(mapRequest===request&&!draftPoint)mapPreview.textContent="هنوز نقطه‌ای انتخاب نشده است.";
        }catch{
            if(mapRequest===request)mapPreview.textContent="نقشه بارگیری نشد؛ نقطه‌ای ثبت نمی‌شود.";
        }
    });
    mapApply.addEventListener("click",()=>{
        if(!draftPoint||!mapDialog.open||neighborhoodForm.hidden)return;
        areaPoint=draftPoint;
        savedPoint.textContent=describePoint(areaPoint);
        areaSave.disabled=false;
        closeAreaMap();mapPick.focus();
    });
    mapCancel.addEventListener("click",()=>{closeAreaMap();if(!neighborhoodForm.hidden)mapPick.focus();});
    mapDialog.addEventListener("cancel",event=>{
        event.preventDefault();closeAreaMap();if(!neighborhoodForm.hidden)mapPick.focus();
    });
    neighborhoodForm.addEventListener("submit",async event=>{
        event.preventDefault();
        refreshManualArea();
        if(neighborhoodForm.hidden||!areaPoint||areaPost||!neighborhoodForm.reportValidity())return;
        const version=neighborhoodVersion,id=neighborhoodCity.value;
        const request=new AbortController();areaPost=request;areaSave.disabled=true;setAreaPending(true);
        areaStatus.textContent="در حال ثبت محله…";
        try{
            const r=await fetch(regionPath+"/cities/"+encodeURIComponent(id)+"/neighborhoods",{
                method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",signal:request.signal,
                headers:{"Content-Type":"application/json"},
                body:JSON.stringify({name:neighborhoodName.value,slug:neighborhoodSlug.value,...areaPoint})
            });
            if(version!==neighborhoodVersion||account.hidden)return;
            if(r.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
            if(r.status===403||r.status===404){await loadRegions(true);return;}
            if(r.status===204){
                neighborhoodCity.dispatchEvent(new Event("change"));
                areaStatus.textContent="محله ثبت شد.";
            }else{
                areaStatus.textContent=r.status===400?"نام، نامک یا نقطه را بررسی کنید.":
                    r.status===409?"همین نامک با اطلاعات متفاوت ثبت شده یا درخواست دیگری در جریان است.":
                    r.status===503?"ساختار لازم برای ثبت محله در دسترس نیست.":"ثبت محله انجام نشد.";
            }
        }catch{
            if(version===neighborhoodVersion&&!account.hidden)areaStatus.textContent="ارتباط برقرار نشد. پیش از تلاش دوباره، فهرست را بررسی کنید.";
        }finally{
            if(areaPost===request){areaPost=undefined;setAreaPending(false);areaSave.disabled=!areaPoint;refreshManualArea();}
        }
    });
    const gatewayNav=by("manager-gateway-nav"), gatewayToggle=by("manager-gateway-toggle"),
        gatewayList=by("manager-gateway-list"), gatewayStatus=by("manager-gateway-status");
    let gatewayRead;
    function clearGateway(){
        gatewayRead?.abort();gatewayRead=undefined;
        gatewayNav.hidden=true;gatewayToggle.setAttribute("aria-expanded","false");
        gatewayList.replaceChildren();gatewayStatus.textContent="";
    }
    async function readGateway(expanded=false){
        clearGateway();
        if(account.hidden||document.body.dataset.role!=="manager"||document.hidden)return;
        const request=new AbortController();gatewayRead=request;
        if(expanded){gatewayNav.hidden=false;gatewayToggle.setAttribute("aria-expanded","true");
            gatewayStatus.textContent="در حال دریافت پیکربندی…";}
        const current=()=>gatewayRead===request&&!account.hidden;
        try{
            const r=await fetch(api+"/gateway-configuration"+(expanded?"":"?access"),{
                cache:"no-store",credentials:"same-origin",redirect:"error",signal:request.signal
            });
            if(!current())return;
            if(r.status===401||r.status===403){clearGateway();return;}
            if(!expanded){gatewayNav.hidden=r.status!==204;return;}
            if(!r.ok)throw Error();
            const {entries,truncated}=await r.json();
            if(!current())return;
            const scopes={global:"سراسری",city:"شهری",branch:"شعبه‌ای"};
            if(typeof truncated!=="boolean"||!Array.isArray(entries)||entries.length>100||
                !entries.every(e=>e&&Object.hasOwn(scopes,e.scope)&&(e.area===null||typeof e.area==="string")&&
                    typeof e.enabled==="boolean"&&typeof e.sandbox==="boolean"&&Number.isSafeInteger(e.revision)&&e.revision>0))
                throw Error();
            gatewayList.replaceChildren(...entries.map(e=>{
                const li=document.createElement("li");
                const range=scopes[e.scope]+(e.area?"، "+e.area:"");
                li.textContent=range+"؛ "+(e.sandbox?"آزمایشی":"عملیاتی")+"؛ نسخهٔ "+e.revision.toLocaleString("fa-IR")+
                    "؛ "+(e.enabled?"فعال در تنظیمات":"غیرفعال در تنظیمات");
                return li;
            }));
            gatewayStatus.textContent=entries.length?"این فهرست فقط پیکربندی ذخیره‌شده را نشان می‌دهد، نه سلامت یا اتصال درگاه."+
                (truncated?" ۱۰۰ مورد اول نمایش داده شده‌اند.":""):"پیکربندی درگاه در محدودهٔ شما ثبت نشده است.";
        }catch{if(current())gatewayStatus.textContent="دریافت پیکربندی ممکن نشد. دوباره تلاش کنید.";}
    }
    gatewayToggle.addEventListener("click",()=>{
        const expanded=gatewayToggle.getAttribute("aria-expanded")!=="true";
        void readGateway(expanded);
    });
    window.addEventListener("pagehide",clearGateway);
    window.addEventListener("pageshow",e=>{if(e.persisted)void readGateway();});
    document.addEventListener("visibilitychange",()=>void readGateway());
    regionToggle.addEventListener("click",()=>{
        if(!regionTogglePending&&!regionNav.hidden)
            void loadRegions(regionToggle.getAttribute("aria-expanded")!=="true",false,false,true);
    });
    window.addEventListener("pagehide",clearRegions);
    window.addEventListener("pageshow",e=>{if(e.persisted)void loadRegions();});
    document.addEventListener("visibilitychange",()=>void loadRegions());
    function closed(){window.KafeManagerAssignments?.clear();clearGateway();clearRegions();closeManagerReport();roleGeneration++;alternate.hidden=true;rolesList.replaceChildren();branchGeneration++;branches.hidden=true;branchLinks.replaceChildren();branchInfo.textContent="";account.hidden=true;form.hidden=false;recovery.hidden=false;list.replaceChildren();revoke.disabled=true;}
    async function read(){
        const r=await fetch(api+"/sessions",{cache:"no-store"});
        if(r.status===401){closed();return false;}
        if(!r.ok)throw Error();
        const {sessions,lastSuccessfulLoginUtc}=await r.json();
        if(!sessions.some(x=>x.isCurrent)){closed();return false;}
        const latest=by("portal-last-login");
        latest.dateTime=lastSuccessfulLoginUtc;latest.textContent=time.format(new Date(lastSuccessfulLoginUtc));
        list.replaceChildren(...sessions.map(s=>{
            const li=document.createElement("li");
            li.textContent=(s.isCurrent?"این نشست":"نشست دیگر")+" · ورود "+time.format(new Date(s.issuedUtc))+
                " · پایان "+time.format(new Date(s.expiresUtc));
            return li;
        }));
        revoke.disabled=!sessions.some(x=>!x.isCurrent);
        account.hidden=false;void loadRegions();void readGateway();void window.KafeManagerAssignments?.refresh();form.hidden=true;recovery.open=false;recovery.hidden=true;void readOwnerBranches().catch(()=>{branches.hidden=true;});
        void readAlternateRoles().catch(()=>{});void readManagerReportAccess();return true;
    }
    form.addEventListener("submit",async e=>{
        e.preventDefault();if(pending)return;
        pending=true;submit.disabled=true;
        const code=by("portal-code");
        const body={login:by("portal-login").value.trim(),password:password.value,
            code:code.value.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)),rememberBrowser:form.elements.rememberBrowser.checked};
        password.value="";code.value="";hideSecret();
        status.textContent="در حال ورود…";
        try{
            const r=await post("/signin",body);
            if(r.status===401){status.textContent="ورود انجام نشد. اطلاعات حساب و کد را بررسی کنید.";return;}
            if(r.status===429){status.textContent="تلاش‌های زیادی انجام شد. چند لحظه بعد دوباره امتحان کنید.";return;}
            if(!r.ok||!await read())throw Error();
            status.textContent="وارد حساب شدید.";by("portal-account-title").focus();
        }catch{status.textContent="ورود تأیید نشد. دوباره تلاش کنید.";}
        finally{body.password="";body.code="";submit.disabled=false;pending=false;}
    });
    recovery.addEventListener("toggle",()=>{
        if(!recovery.open)return;
        hideSecret();
        const login=by("recovery-login");
        if(!login.value){
            login.value=by("portal-login").value;
            login.setCustomValidity("");
        }
    });
    by("portal-recovery-form").addEventListener("submit",async e=>{
        e.preventDefault();if(pending)return;
        pending=true;
        const button=by("recovery-submit"), backup=by("recovery-backup"),
            code=by("recovery-otp"), newPassword=by("recovery-password");
        const body={login:by("recovery-login").value.trim(),backupCode:backup.value.trim(),
            code:code.value.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)),newPassword:newPassword.value};
        button.disabled=true;submit.disabled=true;
        backup.value="";code.value="";newPassword.value="";
        status.textContent="در حال بررسی بازیابی…";
        try {
            const r=await post("/recover",body);
            if(r.status===429){status.textContent="تلاش‌های زیادی انجام شد. بعداً دوباره امتحان کنید.";return;}
            if(r.status===401){status.textContent="بازیابی تأیید نشد. اطلاعات حساب و هر دو کد را بررسی کنید.";return;}
            if(r.status!==204)throw Error();
            recovery.open=false;by("portal-login").value=body.login;by("portal-login").setCustomValidity("");
            status.textContent="رمز جدید ثبت شد. با رمز تازه و کد بعدی وارد شوید.";
            by("portal-password").focus();
        }catch{status.textContent="بازیابی تأیید نشد. دوباره تلاش کنید.";}
        finally{body.backupCode="";body.code="";body.newPassword="";button.disabled=false;submit.disabled=false;pending=false;}
    });
    revoke.addEventListener("click",async()=>{
        if(pending)return;
        pending=true;revoke.disabled=true;signout.disabled=true;
        try{
            const r=await post("/revoke-others");
            if(r.status===401){closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            if(!r.ok||!await read())throw Error();
            status.textContent="نشست‌های دیگر بسته شدند.";
        }catch{status.textContent="خروج از نشست‌های دیگر تأیید نشد. صفحه را بازخوانی کنید.";}
        finally{pending=false;signout.disabled=false;}
    });
    signout.addEventListener("click",async()=>{
        if(pending)return;
        pending=true;signout.disabled=true;
        try{
            if(!(await post("/signout")).ok)throw Error();
            closed();form.reset();hideSecret();status.textContent="از حساب خارج شدید.";by("portal-login").focus();
        }catch{status.textContent="خروج تأیید نشد؛ دوباره تلاش کنید.";}
        finally{pending=false;signout.disabled=false;}
    });
    if(document.body.dataset.role==="manager")void import("/ui13-manager-admission.js").then(m=>m.mount(account,()=>{closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";})).catch(()=>{});
    if(document.body.dataset.role==="manager")void import("/ui13-manager-appearance.js").then(m=>m.mount(account,()=>{closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";})).catch(()=>{});
    if(document.body.dataset.role==="manager")void import("/ui13-manager-offer-floor.js").then(m=>m.mount(account,()=>{closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";})).catch(()=>{});
    read().catch(()=>{status.textContent="وضعیت ورود دریافت نشد."});
})();
