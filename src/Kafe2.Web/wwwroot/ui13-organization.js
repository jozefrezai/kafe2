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
        revoke=by("portal-revoke"),signout=by("portal-logout"),submit=by("portal-submit"),retrySession=by("portal-session-retry");
    const initialOrganizationOnly=document.body.dataset.initialOrganizationOnly==="true";
    const api="/ui13/organization/"+document.body.dataset.role;
    const time=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
    let pending=false;
    // NORMAL_ORGANIZATION_NAV_BEGIN: only reuse the existing successful session/probe receipts.
    const orgNavRole=document.body.dataset.role;
    const orgNavEnabled=!initialOrganizationOnly&&["manager","owner","marketer"].includes(orgNavRole);
    let orgNavRevision=0,orgNavNode=null,orgNavController=null,orgNavModule=null,orgNavResume=false;
    let orgNavReadActive=0,normalSessionEpoch=0,orgNavOwnProbeDenial=null;
    function invalidateNormalSessionRead(){
        if(initialOrganizationOnly)return normalSessionEpoch;
        normalSessionEpoch++;branchGeneration++;reportAccessGeneration++;
        return normalSessionEpoch;
    }
    function clearOrganizationNavigation(){
        if(!orgNavEnabled)return 0;
        orgNavRevision++;orgNavController?.clear();orgNavController=null;
        if(orgNavNode){orgNavNode.replaceChildren();orgNavNode.hidden=true;}
        return orgNavRevision;
    }
    function orgNavCurrent(ticket){
        return orgNavEnabled&&ticket===orgNavRevision&&!document.hidden&&!account.hidden&&document.body.dataset.role===orgNavRole;
    }
    function orgNavProbeVisible(){
        return orgNavRole==="owner"?!branches.hidden:orgNavRole==="manager"?!reportNav.hidden&&!reportOpen.disabled:false;
    }
    function onOrganizationReportDenied(event){
        if(orgNavEnabled&&orgNavRole==="manager"&&event?.detail==="all"&&event!==orgNavOwnProbeDenial)clearOrganizationNavigation();
    }
    async function renderOrganizationNavigation(ticket,sessionPayload,allowed){
        if(!orgNavCurrent(ticket))return;
        const flags=sessionPayload?.sessions;
        if(!Array.isArray(flags)||flags.length<1||flags.length>50||
            !flags.every(s=>s&&typeof s.isCurrent==="boolean")||flags.filter(s=>s.isCurrent).length!==1)return;
        // Project minimal flags; no credentials, account identifiers or branch names retained.
        const currentFlags=flags.map(s=>({isCurrent:s.isCurrent}));
        let candidate=null;
        try{
            if(!orgNavModule)orgNavModule=import("/ui13-step09-mobile-nav.mjs").catch(()=>{orgNavModule=null;return null;});
            const module=await orgNavModule;if(!module||!orgNavCurrent(ticket))return;
            const session=api+"/sessions",probe=orgNavRole==="owner"?api+"/branches":orgNavRole==="manager"?api+"/reports/access":null;
            const used=new Set();
            candidate=module.createMobileNavigation(orgNavRole,async(path,options)=>{
                if(!orgNavCurrent(ticket)||used.has(path)||options.method!=="GET"||
                    options.cache!=="no-store"||options.credentials!=="same-origin"||options.redirect!=="error")throw Error();
                used.add(path);
                if(path===session)return {status:200,json:async()=>({sessions:currentFlags})};
                if(path===probe&&allowed===true&&orgNavProbeVisible())return orgNavRole==="owner"?{status:200,json:async()=>[]}:{status:204};
                return {status:403};
            });
            const snapshot=await candidate.refresh();
            if(!orgNavCurrent(ticket)||!snapshot.entries.length){candidate.clear();return;}
            const links=snapshot.entries.filter(entry=>entry.id==="account"||orgNavProbeVisible()).map(entry=>{
                const link=document.createElement("a");link.textContent=entry.label;link.href=entry.href;
                if(entry.id==="account")link.setAttribute("aria-current","page");
                link.addEventListener("click",event=>{
                    event.preventDefault();
                    if(!orgNavCurrent(ticket)||orgNavController!==candidate)return;
                    if(entry.id==="account"){candidate.remember(entry.id);by("portal-account-title").focus();return;}
                    if(entry.id==="branches"&&!branches.hidden){
                        const target=by("portal-branches-title");if(!target)return;
                        candidate.remember(entry.id);target.setAttribute("tabindex","-1");target.focus();return;
                    }
                    if(entry.id==="reports"&&!reportNav.hidden&&!reportOpen.disabled){
                        candidate.remember(entry.id);
                        if(reportPanel.hidden)reportOpen.click();else by("manager-report-title").focus();
                    }
                });
                return link;
            });
            if(!orgNavNode){
                orgNavNode=document.createElement("nav");orgNavNode.id="organization-mobile-nav";
                orgNavNode.className="role-local-nav";orgNavNode.setAttribute("aria-label","ناوبری حساب");
                account.insertBefore(orgNavNode,by("portal-account-title").nextSibling);
            }
            orgNavController?.clear();orgNavController=candidate;orgNavNode.replaceChildren(...links);orgNavNode.hidden=false;
        }catch{candidate?.clear();if(orgNavCurrent(ticket))clearOrganizationNavigation();}
    }
    // NORMAL_ORGANIZATION_NAV_END
    // Initial-stage auth-only UI: private rows must not survive navigation/tab suspension.
    let initialReadRevision=0,initialSuspended=false,initialNeedsRefresh=false,initialActionEvidence=null;
    const post=(path,input={})=>fetch(api+path,{method:"POST",cache:"no-store",
        ...(initialOrganizationOnly?{credentials:"same-origin",redirect:"error"}:{}),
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
    // Initial-stage owner branch metadata is read-only and has a deliberately tiny server DTO.
    const initialBranchGuid=/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
    const initialBranchName=name=>typeof name==="string"&&name.length>0&&name.length<=160&&name.trim().length>0&&
        !/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufeff]/u.test(name);
    const initialBranchExact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&
        Object.keys(value).length===keys.length&&keys.every(key=>Object.hasOwn(value,key));
    async function initialBranchJson(response,keys,count,maxLength){
        if(response.status!==200||response.redirected||
            response.headers.get("content-type")?.split(";",1)[0].trim().toLowerCase()!=="application/json")throw Error();
        const raw=await response.text();
        if(raw.length===0||raw.length>maxLength)throw Error();
        const parsed=JSON.parse(raw);
        // JSON.parse alone tolerates duplicate and escaped key aliases. Match complete JSON
        // string tokens (including escaped quotes); count only tokens followed by a colon.
        const propertyTokens=[...raw.matchAll(/("(?:[^"\\\u0000-\u001f]|\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4}))*")[ \t\r\n]*(:)?/g)]
            .filter(token=>token[2]).map(token=>token[1]);
        const expectedCount=count===null?(Array.isArray(parsed)?parsed.length:-1):count;
        if(expectedCount<0||propertyTokens.length!==expectedCount*keys.length||
            keys.some(key=>propertyTokens.filter(token=>token===JSON.stringify(key)).length!==expectedCount))throw Error();
        return parsed;
    }
    function initialBranchSessionEnded(){
        closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";by("portal-login").focus();
    }
    function initialBranchMessage(text,clearList=false){
        if(clearList)branchLinks.replaceChildren();
        branchInfo.textContent=text;branches.hidden=false;
    }
    async function readInitialOwnerBranches(){
        const generation=++branchGeneration;
        initialBranchMessage("در حال دریافت فهرست شعبه‌ها…",true);
        try{
            const response=await fetch(api+"/branches",{cache:"no-store",credentials:"same-origin",redirect:"error"});
            if(generation!==branchGeneration||account.hidden)return;
            if(response.status===401){initialBranchSessionEnded();return;}
            const items=await initialBranchJson(response,["id","name"],null,131072);
            if(generation!==branchGeneration||account.hidden)return;
            if(!Array.isArray(items)||items.length>100||items.some(item=>!initialBranchExact(item,["id","name"])||
                typeof item.id!=="string"||item.id.length!==36||!initialBranchGuid.test(item.id)||item.id==="00000000-0000-0000-0000-000000000000"||
                !initialBranchName(item.name))||new Set(items.map(item=>item.id)).size!==items.length)throw Error();
            branchLinks.replaceChildren(...items.map(item=>{
                const li=document.createElement("li"),button=document.createElement("button"),label=document.createElement("bdi");
                button.type="button";button.className="secondary";label.dir="auto";label.textContent=item.name;button.append(label);
                button.addEventListener("click",async()=>{
                    if(!button.isConnected||account.hidden||branches.hidden)return;
                    const selection=++branchGeneration;
                    initialBranchMessage("در حال دریافت اطلاعات…");
                    try{
                        const detail=await fetch(api+"/branches/"+item.id,{cache:"no-store",credentials:"same-origin",redirect:"error"});
                        if(selection!==branchGeneration||account.hidden)return;
                        if(detail.status===401){initialBranchSessionEnded();return;}
                        const data=await initialBranchJson(detail,["name","isPublic"],1,2048);
                        if(selection!==branchGeneration||account.hidden)return;
                        if(!initialBranchExact(data,["name","isPublic"])||!initialBranchName(data.name)||typeof data.isPublic!=="boolean")throw Error();
                        // The current detail DTO has no echoed ID. Refuse a mismatched label
                        // instead of attributing another observation to the selected branch.
                        if(data.name!==item.name){
                            initialBranchMessage("اطلاعات شعبه با فهرست همخوان نیست؛ صفحه را بازخوانی کنید.");return;
                        }
                        const selected=document.createElement("bdi"),state=document.createElement("span");
                        selected.dir="auto";selected.textContent=data.name;
                        state.textContent=data.isPublic?" · شرایط ثبت‌شدهٔ انتشار برقرار است؛ نمایش عمومی در این محیط غیرفعال است.":
                            " · شرایط اولیهٔ انتشار کامل نیست.";
                        branchInfo.replaceChildren(selected,state);
                    }catch{
                        if(selection===branchGeneration&&!account.hidden)
                            initialBranchMessage("دریافت اطلاعات شعبه ممکن نیست.");
                    }
                });
                li.append(button);return li;
            }));
            initialBranchMessage(items.length?"":"شعبه‌ای برای این حساب ثبت نشده است.");
        }catch{
            if(generation===branchGeneration&&!account.hidden)
                initialBranchMessage("دریافت فهرست شعبه‌ها ممکن نیست. صفحه را بازخوانی کنید.",true);
        }
    }
    async function readOwnerBranches(){
        if(document.body.dataset.role!=="owner")return;
        if(initialOrganizationOnly)return readInitialOwnerBranches();
        const generation=++branchGeneration;
        const response=await fetch(api+"/branches",{cache:"no-store"});
        if(generation!==branchGeneration||account.hidden)return;
        if(!response.ok){branches.hidden=true;if(response.status===401)clearOrganizationNavigation();return;}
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
                    if(!initialOrganizationOnly&&selection===branchGeneration&&!account.hidden) {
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
        return response.status===200&&!response.redirected&&Array.isArray(items);
    }
    const alternate=by("portal-alternate-roles"),rolesList=by("portal-role-links");
    let roleGeneration=0;
    async function initialReceiptText(response,maxLength){
        if(response.status!==200||response.redirected||
            response.headers.get("content-type")?.split(";",1)[0].trim().toLowerCase()!=="application/json")throw Error();
        const raw=await response.text();
        if(raw.length===0||raw.length>maxLength)throw Error();
        return raw;
    }
    async function readInitialAlternateRoles(generation){
        const currentPath=new Map([["manager","/admin/login"],["marketer","/marketer/login"],["owner","/owner/login"]]).get(document.body.dataset.role);
        const title={ "/admin/login":"مدیر", "/marketer/login":"بازاریاب", "/owner/login":"کافه‌دار" };
        alternate.querySelector("p").textContent="ورودی مخصوص نقش دیگر را باز کنید. اگر نشست معتبری برای آن نقش ندارید، رمز و کد ورود لازم است.";
        const current=()=>generation===roleGeneration&&!account.hidden;
        try{
            const response=await fetch(api+"/alternate-roles",{cache:"no-store",credentials:"same-origin",redirect:"error"});
            if(!current())return;
            if(response.status===401){initialBranchSessionEnded();return;}
            const raw=await initialReceiptText(response,128);
            if(!current())return;
            // Only the actual endpoint's fixed, canonical array of up to two different other roles.
            if(!/^[ \t\r\n]*\[[ \t\r\n]*(?:"\/(?:admin|marketer|owner)\/login"[ \t\r\n]*(?:,[ \t\r\n]*"\/(?:admin|marketer|owner)\/login"[ \t\r\n]*)?)?\][ \t\r\n]*$/.test(raw))throw Error();
            const paths=JSON.parse(raw);
            if(!currentPath||paths.includes(currentPath)||new Set(paths).size!==paths.length)throw Error();
            rolesList.replaceChildren(...paths.map(p=>{
                const li=document.createElement("li"),a=document.createElement("a");
                a.href=p;a.textContent="ورود "+title[p];
                a.addEventListener("click",event=>{
                    if(!current()||!a.isConnected)event.preventDefault();
                });
                li.append(a);return li;
            }));
            alternate.hidden=paths.length===0;
        }catch{
            if(!current())return;
            const li=document.createElement("li");
            li.textContent="دریافت نقش‌های دیگر ممکن نیست. صفحه را بازخوانی کنید.";
            rolesList.replaceChildren(li);alternate.hidden=false;
        }
    }
    async function readAlternateRoles(){
        const generation=++roleGeneration;
        alternate.hidden=true;rolesList.replaceChildren();
        if(initialOrganizationOnly)return readInitialAlternateRoles(generation);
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
    // DISPLAYED_BOOKING_SUBTOTAL_BEGIN: only the returned capped branch rows are summarized.
    function displayedBookingSubtotal(rows,truncated){
        if(!Array.isArray(rows)||rows.length>100||typeof truncated!=="boolean"||
            (truncated&&rows.length!==100))return "شمار شعبه‌ها و جمع رزروهای ردیف‌های نمایش‌داده‌شده در دسترس نیست.";
        let total=0;
        for(const row of rows){
            const n=row?.bookingRecords;
            if(!Number.isSafeInteger(n)||n<0||!Number.isSafeInteger(total+n))
                return "شعبه‌های نمایش‌داده‌شده: "+reportNumber.format(rows.length)+"؛ جمع رزروهای همین ردیف‌ها در دسترس نیست.";
            total+=n;
        }
        return "شعبه‌های نمایش‌داده‌شده: "+reportNumber.format(rows.length)+
            "؛ جمع رکوردهای رزرو همین ردیف‌ها: "+reportNumber.format(total)+"."+
            (truncated?" این جمع فقط برای ردیف‌های نمایش‌داده‌شده است، نه کل محدودهٔ انتخاب‌شده.":"");
    }
    // DISPLAYED_BOOKING_SUBTOTAL_END
    const reportDate=new Intl.DateTimeFormat("en",{timeZone:"Asia/Tehran",year:"numeric",month:"2-digit",day:"2-digit",calendar:"gregory"});
    let reportGeneration=0,reportRequest=0,reportAccessGeneration=0;
    const financeTrend=by("manager-finance-trend"),financeTrendRows=by("manager-finance-trend-rows");
    const financeDate=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{timeZone:"UTC",month:"long",day:"numeric"});
    const rialPattern=/^-?\d{1,38}$/;
    const reportFinanceXlsx=by("manager-report-finance-xlsx"),reportFinancePrint=by("manager-report-finance-print"),settlementPrint=by("manager-settlement-print"),settlementXlsx=by("manager-settlement-xlsx");
    const invoiceXlsx=by("manager-invoice-xlsx"),invoicePrint=by("manager-invoice-print");
    const salesXlsx=by("manager-sales-xlsx"),salesPrint=by("manager-sales-print");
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
    function clearCheckoutSalesDisplay(){
        checkoutPrevious.hidden=true;checkoutPrevious.textContent="";
        checkoutSales.hidden=true;checkoutSales.open=false;checkoutTotal.textContent="";checkoutPeak.textContent="";checkoutDays.replaceChildren();checkoutBranches.replaceChildren();checkoutBranchNote.textContent="";
    }
    function renderCheckoutSales(data){
        clearCheckoutSalesDisplay();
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
        const totalText=financeToman(total)+" از "+reportNumber.format(model.transactions)+" تراکنش";
        let previousText=null;
        const prior=model.previous;
        const priorEnd=Date.parse(prior?.through+"T00:00:00Z");
        const priorStart=Date.parse(prior?.from+"T00:00:00Z");
        const currentStart=Date.parse(data.from+"T00:00:00Z");
        if(prior?.from&&prior?.through&&amount(prior.grossRial)&&
            priorEnd+86400000===currentStart&&priorEnd-priorStart===(model.daily.length-1)*86400000){
            const dateFormat=new Intl.DateTimeFormat("fa-IR-u-ca-persian",{dateStyle:"medium",timeZone:"UTC"});
            const before=BigInt(prior.grossRial),delta=total-before;
            previousText="فروش ناخالص ثبت‌شده در دورهٔ قبل ("+dateFormat.format(priorStart)+" تا "+
                dateFormat.format(priorEnd)+"): "+financeToman(before)+"؛ اختلاف این دوره: "+(delta>0n?"+":"")+financeToman(delta)+".";
        }else if(prior!==null)return;
        const peakText=highest>0 ? "ساعات شروعِ پرتراکنش به وقت بوشهر: "+hours.join("، ")+"؛ "+reportNumber.format(highest)+" تراکنش در هر ساعت." :
            "در این بازه فروش ثبت‌شده‌ای نیست.";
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
        checkoutTotal.textContent=totalText;
        checkoutPrevious.textContent=previousText??"";checkoutPrevious.hidden=previousText===null;
        checkoutPeak.textContent=peakText;checkoutDays.replaceChildren(rows);
        checkoutBranches.replaceChildren(ranking);
        checkoutBranchNote.textContent=model.branchesTruncated?"فقط ۱۰۰ شعبهٔ اول نمایش داده شده‌اند. عدد کل شامل همهٔ شعبه‌های مجاز است.":
            model.branches.length?"فقط شعبه‌های مجازِ دارای تراکنش، به ترتیب بیشترین مبلغ.":"در این بازه فروش ثبت‌شده‌ای برای مقایسه نیست.";
        checkoutSales.hidden=false;
        return true;
    }

    function clearManagerFinance(){
        clearCheckoutSalesDisplay();
        financeTrend.hidden=true;financeTrendRows.replaceChildren();financeDayBack.hidden=true;
        for(const link of [reportFinanceXlsx,reportFinancePrint,settlementPrint,settlementXlsx,invoiceXlsx,invoicePrint,salesXlsx,salesPrint]){link.hidden=true;link.removeAttribute("href");}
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
            const salesVerified=renderCheckoutSales(data);
            if(salesVerified){
                for(const [format,link] of [["sales-xlsx",salesXlsx],["sales-print",salesPrint]]){
                    exportParams.set("format",format);link.href=api+"/reports/finance?"+exportParams;link.hidden=false;
                }
            }
            reportFinanceStatus.textContent=selectedBranch?"بر اساس تاریخ ثبت مالی شعبهٔ انتخاب‌شده؛ این رقم سود نیست.":
                "بر اساس تاریخ ثبت مالی همهٔ شعبه‌های مجاز مالی؛ این رقم سود نیست.";
            if(!salesVerified)reportFinanceStatus.textContent+=" بخش فروش ناخالص تأیید نشد و نمایش داده نمی‌شود.";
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
        offerApproved:"تأیید پیشنهاد تخفیف",offerRejected:"رد پیشنهاد تخفیف",offerStopped:"توقف پیشنهاد تخفیف",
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
        if(model?.coverage!=="recordedEventsOnly"||model.timeZone!=="Asia/Tehran"||!Object.hasOwn(model,"previous")||
           model.from!==params.get("from")||model.through!==params.get("through")||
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
            growthXlsx.href=api+"/reports/customer-growth?"+params+"&format=xlsx";
            growthXlsx.hidden=false;
            enableGrowthPrint();reportGrowth.hidden=false;return true;
        }
        let total=0,last="";
        const fragment=document.createDocumentFragment();
        for(const row of model.daily){
            if(typeof row?.date!=="string"||!/^\d{4}-\d{2}-\d{2}$/.test(row.date)||row.date<model.from||row.date>model.through||
                row.date<=last||!Number.isSafeInteger(row.recorded)||row.recorded<1)return;
            const date=new Date(row.date+"T00:00:00Z");
            if(!Number.isFinite(date.getTime())||date.toISOString().slice(0,10)!==row.date)return;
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
        return true;
    }
    async function readManagerGrowth(params,current,branchAtStart,draft){
        if(branchAtStart)return;
        let successfulResponse=false;
        const stillCurrent=()=>current===reportRequest&&!account.hidden&&reportDraftIsCurrent(params,branchAtStart,draft);
        const unverifiedPayload=()=>{
            if(!stillCurrent())return;
            clearManagerGrowth();
            reportStatus.textContent+=" بخشی از داده‌های گزارش تأیید نشد و نمایش داده نمی‌شود.";
        };
        try{
            const r=await fetch(api+"/reports/customer-growth?"+params,{cache:"no-store"});
            if(current!==reportRequest||account.hidden)return;
            if(r.status===403)window.dispatchEvent(new CustomEvent("manager-report-denied",{detail:"growth"}));
            if(r.status===401){closed();return;}
            if(!r.ok||!reportDraftIsCurrent(params,branchAtStart,draft))return;
            successfulResponse=true;
            const model=await r.json();
            if(stillCurrent()&&!renderManagerGrowth(model,params))unverifiedPayload();
        }catch{
            if(successfulResponse)unverifiedPayload();
            // Transport or authorization failure behavior is unchanged.
        }
    }
    function clearManagerReportExports(){
        for(const link of [growthXlsx,growthPrint,reportXlsx,reportPrint,reportFinanceXlsx,reportFinancePrint,settlementPrint,settlementXlsx,invoiceXlsx,invoicePrint,salesXlsx,salesPrint]){link.hidden=true;link.removeAttribute("href");}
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
        reportGeneration++;reportRequest++;reportAccessGeneration++;reportNav.hidden=true;reportPanel.hidden=true;reportOpen.setAttribute("aria-expanded","false");
        reportFilter.reset();dateDraftCache.delete(reportFrom);dateDraftCache.delete(reportThrough);
        reportFrom.removeAttribute("aria-invalid");reportThrough.removeAttribute("aria-invalid");
        reportBranch.options.length=1;reportBranch.disabled=true;reportRows.replaceChildren();reportComparison.hidden=true;reportStatus.textContent="";reportButton.disabled=false;
    }
    async function readManagerReportAccess(){
        if(initialOrganizationOnly||document.body.dataset.role!=="manager")return;
        const generation=reportGeneration,accessGeneration=++reportAccessGeneration;
        const current=()=>generation===reportGeneration&&accessGeneration===reportAccessGeneration&&!account.hidden;
        try{
            const r=await fetch(api+"/reports/access",{cache:"no-store",credentials:"same-origin",redirect:"error"});
            if(!current())return false;
            if(r.status===403){
                const event=new CustomEvent("manager-report-denied",{detail:"all"});
                const previous=orgNavOwnProbeDenial;orgNavOwnProbeDenial=event;
                try{window.dispatchEvent(event);}finally{orgNavOwnProbeDenial=previous;}
            }else if(r.status===401)window.dispatchEvent(new CustomEvent("manager-report-denied",{detail:"all"}));
            if(r.status===204&&!r.redirected)reportNav.hidden=false;else closeManagerReport();
            return r.status===204&&!r.redirected;
        }catch{if(current())closeManagerReport();return false;}
    }
    if(orgNavEnabled&&orgNavRole==="manager")window.addEventListener("manager-report-denied",onOrganizationReportDenied);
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
            // Global growth is independently authorized even when branch reports are denied.
            // Never fabricate branch rows or request global growth for a selected branch.
            if(r.status===403&&!selectedBranch){
                reportBranch.options.length=1;reportBranch.disabled=true;
                reportStatus.textContent="گزارش شعبه‌ها برای این حساب در دسترس نیست.";
                await readManagerGrowth(params,current,selectedBranch,draft);
                return;
            }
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
            reportStatus.textContent+=" "+displayedBookingSubtotal(rows,truncated);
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
    let regionTogglePending=false,cityWrite;
    function setCityWritePending(value){
        regionSave.disabled=value;renameButton.disabled=value;
        regionCity.readOnly=value;renameName.readOnly=value;renameSelect.disabled=value;
    }
    function clearCityWrite(){
        cityWrite?.abort();cityWrite=undefined;setCityWritePending(false);
    }
    function clearRegions(keepLauncher=false){
        regionVersion++;clearCityWrite();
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
        if(initialOrganizationOnly||document.body.dataset.role!=="manager"||account.hidden||document.hidden)return;
        if(keepLauncher){
            regionTogglePending=true;
            regionPanel.setAttribute("aria-busy","true");
            regionMessage.textContent="در حال بررسی دسترسی شهرها…";
        }
        const version=regionVersion;
        let directoryUnavailable=false;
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
                }else directoryUnavailable=true;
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
            regionMessage.textContent=show?(regionList.childElementCount?"شهرهای مجاز":"شهری ثبت نشده است.")+
                (directoryUnavailable?"؛ فهرست شهرها برای مدیریت محله‌ها دریافت نشد. برای تلاش دوباره پنل مدیریت شهرها را ببندید و دوباره باز کنید.":""):"";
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
        if(cityWrite||regionForm.hidden||regionPanel.hidden||account.hidden||document.hidden||
            document.body.dataset.role!=="manager"||!regionForm.reportValidity())return;
        const version=regionVersion,body={name:regionCity.value},request=new AbortController();
        cityWrite=request;setCityWritePending(true);
        const current=()=>request===cityWrite&&version===regionVersion&&!account.hidden&&!document.hidden&&
            document.body.dataset.role==="manager"&&!regionForm.hidden&&!regionPanel.hidden;
        regionSaveStatus.textContent="در حال ثبت شهر…";
        try{
            const r=await fetch("/ui13/organization/manager/regions/cities",{
                method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",
                headers:{"Content-Type":"application/json"},body:JSON.stringify(body),signal:request.signal
            });
            if(!current())return;
            if(r.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
            if(r.status===403){await loadRegions(true);return;}
            if(r.status===204){await loadRegions(true,true);return;}
            regionSaveStatus.textContent=r.status===400?"نام شهر معتبر نیست.":
                r.status===409?"ثبت شهر به علت تداخل انجام نشد. دوباره بررسی کنید.":"ثبت شهر انجام نشد.";
        }catch{
            if(current())regionSaveStatus.textContent="ارتباط برقرار نشد.";
        }finally{if(cityWrite===request){cityWrite=undefined;setCityWritePending(false);}}
    });
    renameSelect.addEventListener("change",()=>{
        if(cityWrite)return;
        renameName.value=renameSelect.value?renameSelect.selectedOptions[0].textContent:"";
        renameStatus.textContent="";
    });
    renameForm.addEventListener("submit",async event=>{
        event.preventDefault();
        if(cityWrite||renameForm.hidden||regionPanel.hidden||account.hidden||document.hidden||
            document.body.dataset.role!=="manager"||!renameForm.reportValidity())return;
        const version=regionVersion,id=renameSelect.value,selected=renameSelect.selectedOptions[0];
        if(!guidPattern.test(id)||!selected)return;
        const body={expectedName:selected.textContent,name:renameName.value},request=new AbortController();
        cityWrite=request;setCityWritePending(true);
        const current=()=>request===cityWrite&&version===regionVersion&&!account.hidden&&!document.hidden&&
            document.body.dataset.role==="manager"&&!renameForm.hidden&&!regionPanel.hidden;
        renameStatus.textContent="در حال ذخیره نام شهر…";
        try{
            const r=await fetch("/ui13/organization/manager/regions/cities/"+encodeURIComponent(id)+"/rename",{
                method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",
                headers:{"Content-Type":"application/json"},body:JSON.stringify(body),signal:request.signal
            });
            if(!current())return;
            if(r.status===401){closed();status.textContent="نشست پایان یافته است. دوباره وارد شوید.";return;}
            if(r.status===403){await loadRegions(true);return;}
            if(r.status===204){await loadRegions(true,false,true);return;}
            renameStatus.textContent=r.status===400?"نام شهر معتبر نیست.":
                r.status===409||r.status===404?"نام تکراری است یا فهرست تغییر کرده؛ دوباره فهرست را باز کنید.":"ویرایش انجام نشد.";
        }catch{
            if(current())renameStatus.textContent="ارتباط برقرار نشد.";
        }finally{if(cityWrite===request){cityWrite=undefined;setCityWritePending(false);}}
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
        if(initialOrganizationOnly||account.hidden||document.body.dataset.role!=="manager"||document.hidden)return;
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
    window.addEventListener("pagehide",()=>clearRegions());
    window.addEventListener("pageshow",e=>{if(e.persisted)void loadRegions();});
    document.addEventListener("visibilitychange",()=>void loadRegions());
    const ownerNoticeEnabled=document.body.dataset.role==="owner"&&document.body.dataset.operationalNotices==="true";
    let ownerNotice=null,ownerNoticeProof=null,ownerNoticeRevision=0,ownerNoticeResume=false;
    function clearOwnerNotices(){ownerNoticeRevision++;ownerNoticeProof=null;ownerNotice?.clear();return ownerNoticeRevision;}
    function confirmOwnerNotices(payload,revision){
        if(!ownerNoticeEnabled||revision!==ownerNoticeRevision||account.hidden)return;
        if(document.hidden){ownerNoticeResume=true;return;}
        ownerNoticeResume=false;ownerNoticeProof={lastSuccessfulLoginUtc:payload.lastSuccessfulLoginUtc,sessions:payload.sessions.filter(s=>s.isCurrent).map(s=>({isCurrent:s.isCurrent,issuedUtc:s.issuedUtc,expiresUtc:s.expiresUtc}))};ownerNotice?.confirmSession(ownerNoticeProof);
    }
    if(ownerNoticeEnabled)void import("/ui13-operational-notices.js").then(module=>{
        ownerNotice=module.mountOperationalNotices("owner",account);
        if(ownerNoticeProof&&!account.hidden&&!document.hidden)ownerNotice?.confirmSession(ownerNoticeProof);
    }).catch(()=>{});
    function suspendOwnerNotices(){
        if(orgNavEnabled){orgNavResume=!account.hidden;clearOrganizationNavigation();}
        if(!ownerNoticeEnabled)return;ownerNoticeResume=!account.hidden;clearOwnerNotices();
    }
    function resumeOwnerNotices(){
        if(!(ownerNoticeEnabled&&ownerNoticeResume)&&!(orgNavEnabled&&orgNavResume))return;
        if(pending||account.hidden||document.hidden||(orgNavEnabled&&orgNavReadActive!==0))return;
        ownerNoticeResume=false;orgNavResume=false;void read(true).catch(()=>{clearOwnerNotices();status.textContent="بررسی دوبارهٔ نشست کامل نشد. صفحه را بازخوانی کنید.";});
    }
    window.addEventListener("pagehide",suspendOwnerNotices);
    window.addEventListener("pageshow",e=>{if(e.persisted)resumeOwnerNotices();});
    document.addEventListener("visibilitychange",()=>{if(document.hidden)suspendOwnerNotices();else resumeOwnerNotices();});
    function closed(){invalidateNormalSessionRead();clearOrganizationNavigation();orgNavResume=false;if(initialOrganizationOnly){initialActionEvidence=null;initialReadRevision++;const last=by("portal-last-login");last.removeAttribute("datetime");last.textContent="";}clearOwnerNotices();ownerNoticeResume=false;window.KafeManagerAssignments?.clear();clearGateway();clearRegions();closeManagerReport();roleGeneration++;alternate.hidden=true;rolesList.replaceChildren();branchGeneration++;branches.hidden=true;branchLinks.replaceChildren();branchInfo.textContent="";account.hidden=true;form.hidden=false;recovery.hidden=initialOrganizationOnly;retrySession.hidden=true;list.replaceChildren();revoke.disabled=true;}
    async function read(resumeOnly=false){
        if(orgNavEnabled)orgNavReadActive++;
        const normalEpoch=invalidateNormalSessionRead();
        const normalCurrent=()=>initialOrganizationOnly||normalEpoch===normalSessionEpoch;
        try{
        const readRevision=initialReadRevision;
        if(initialOrganizationOnly)initialActionEvidence=null;
        const ensureCurrent=()=>{
            if(initialOrganizationOnly&&(initialSuspended||readRevision!==initialReadRevision))throw Error();
        };
        ensureCurrent();
        const noticeRevision=clearOwnerNotices(),orgNavTicket=clearOrganizationNavigation();
        const r=await fetch(api+"/sessions",{cache:"no-store",...(initialOrganizationOnly?{credentials:"same-origin",redirect:"error"}:{})});
        ensureCurrent();
        if(!normalCurrent())return false;
        if(r.status===401||((ownerNoticeEnabled||initialOrganizationOnly)&&r.status===403)){closed();return false;}
        if(!r.ok)throw Error();
        const sessionPayload=initialOrganizationOnly?await readInitialSessionReceipt(r):await r.json();
        ensureCurrent();
        if(!normalCurrent())return false;
        const {sessions,lastSuccessfulLoginUtc}=sessionPayload;
        if(!sessions.some(x=>x.isCurrent)){closed();return false;}
        if(initialOrganizationOnly)initialActionEvidence=Object.freeze({
            signout:sessionPayload.actionEvidence.signout,revokeOthers:sessionPayload.actionEvidence.revokeOthers
        });
        const latest=by("portal-last-login");
        latest.dateTime=lastSuccessfulLoginUtc;latest.textContent=time.format(new Date(lastSuccessfulLoginUtc));
        list.replaceChildren(...sessions.map(s=>{
            const li=document.createElement("li");
            li.textContent=(s.isCurrent?"این نشست":"نشست دیگر")+" · ورود "+time.format(new Date(s.issuedUtc))+
                " · پایان "+time.format(new Date(s.expiresUtc));
            return li;
        }));
        revoke.disabled=!sessions.some(x=>!x.isCurrent);
        account.hidden=false;retrySession.hidden=true;if(!initialOrganizationOnly&&!resumeOnly){void loadRegions();void readGateway();void window.KafeManagerAssignments?.refresh();}form.hidden=true;recovery.open=false;recovery.hidden=true;if(initialOrganizationOnly){
            const branchRead=readOwnerBranches(),generation=branchGeneration;
            void branchRead.catch(()=>{if(generation===branchGeneration)branches.hidden=true;});
        }else if(!orgNavEnabled||orgNavTicket===orgNavRevision&&!document.hidden) {
            const pendingBranchRead=readOwnerBranches(),ownerGeneration=branchGeneration;
            const branchRead=pendingBranchRead.catch(()=>{if(ownerGeneration===branchGeneration&&!account.hidden)branches.hidden=true;return false;});
            const reportRead=readManagerReportAccess().catch(()=>false);
            if(orgNavEnabled&&r.status===200&&!r.redirected){
                const probe=orgNavRole==="owner"?branchRead:orgNavRole==="manager"?reportRead:Promise.resolve(false);
                void probe.then(allowed=>renderOrganizationNavigation(orgNavTicket,sessionPayload,allowed));
            }
        }
        if(orgNavEnabled&&(orgNavTicket!==orgNavRevision||document.hidden))orgNavResume=true;
        if(!resumeOnly||initialOrganizationOnly)void readAlternateRoles().catch(()=>{});if(!initialOrganizationOnly)confirmOwnerNotices(sessionPayload,noticeRevision);return true;
        }catch(e){if(!normalCurrent())return false;throw e;}finally{if(orgNavEnabled){orgNavReadActive--;if(orgNavResume&&orgNavReadActive===0)queueMicrotask(resumeOwnerNotices);}}
    }
    // Actual ASP.NET DateTimeOffset serializer: ISO date/time, optional 1–7
    // fractional digits and a valid explicit offset. Reject JS Date's normalization.
    function validInitialSessionDate(value){
        if(typeof value!=="string"||value.length>40)return false;
        const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d{1,7})?(Z|[+-](\d{2}):(\d{2}))$/.exec(value);
        if(!m||m[0]!==value)return false;
        const [year,month,day,hour,minute,second]=m.slice(1,7).map(Number);
        if(year<1||month<1||month>12||day<1||hour>23||minute>59||second>59)return false;
        if(m[7]!=="Z"&&(Number(m[8])>14||Number(m[9])>59||(Number(m[8])===14&&Number(m[9])!==0)))return false;
        const local=new Date(0);local.setUTCFullYear(year,month-1,day);local.setUTCHours(hour,minute,second,0);
        return local.getUTCFullYear()===year&&local.getUTCMonth()===month-1&&local.getUTCDate()===day&&
            local.getUTCHours()===hour&&local.getUTCMinutes()===minute&&local.getUTCSeconds()===second&&
            Date.parse(value)>=-62135596800000&&Date.parse(value)<=253402300799999;
    }
    // The endpoint returns at most 50 account-wide sessions and exactly one caller.
    async function readInitialSessionReceipt(response){
        const raw=await initialReceiptText(response,16384);
        const payload=JSON.parse(raw),date=validInitialSessionDate;
        const proof=value=>typeof value==="string"&&value.length>0&&value.length<=512&&value.length%4!==1&&/^[A-Za-z0-9_-]+$/.test(value)&&!/\s/u.test(value);
        if(!initialBranchExact(payload,["sessions","lastSuccessfulLoginUtc","actionEvidence"])||
            !initialBranchExact(payload.actionEvidence,["signout","revokeOthers"])||
            !proof(payload.actionEvidence.signout)||!proof(payload.actionEvidence.revokeOthers)||
            payload.actionEvidence.signout===payload.actionEvidence.revokeOthers||!Array.isArray(payload.sessions)||
            payload.sessions.length===0||payload.sessions.length>50||!date(payload.lastSuccessfulLoginUtc)||
            payload.sessions.filter(s=>s?.isCurrent===true).length!==1||!payload.sessions.every(s=>
                initialBranchExact(s,["isCurrent","issuedUtc","expiresUtc"])&&typeof s.isCurrent==="boolean"&&date(s.issuedUtc)&&date(s.expiresUtc)&&
                Date.parse(s.issuedUtc)<Date.parse(s.expiresUtc)&&Date.parse(s.issuedUtc)<=Date.parse(payload.lastSuccessfulLoginUtc)))throw Error();
        const tokens=[...raw.matchAll(/("(?:[^"\\\u0000-\u001f]|\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4}))*")[ \t\r\n]*(:)?/g)]
            .filter(token=>token[2]).map(token=>token[1]);
        const count=payload.sessions.length;
        if(tokens.length!==5+3*count||["sessions","lastSuccessfulLoginUtc","actionEvidence","signout","revokeOthers"].some(key=>tokens.filter(t=>t===JSON.stringify(key)).length!==1)||
            ["isCurrent","issuedUtc","expiresUtc"].some(key=>tokens.filter(t=>t===JSON.stringify(key)).length!==count))throw Error();
        return payload;
    }
    async function readInitialRevokeReceipt(response){
        const raw=await initialReceiptText(response,64);
        const m=/^[ \t\r\n]*\{[ \t\r\n]*"revoked"[ \t\r\n]*:[ \t\r\n]*(0|[1-9]\d*)[ \t\r\n]*\}[ \t\r\n]*$/.exec(raw);
        if(!m||!Number.isSafeInteger(Number(m[1]))||Number(m[1])>2147483647)throw Error();
    }
    function hideEntryWhileChecking(){
        form.hidden=true;recovery.hidden=true;retrySession.hidden=true;
    }
    function showSessionRetry(){
        closed();
        password.value="";by("portal-code").value="";hideSecret();
        hideEntryWhileChecking();
        status.textContent="بررسی نشست کامل نشد. بدون ارسال دوبارهٔ اطلاعات ورود، دوباره تلاش کنید.";
        retrySession.hidden=false;retrySession.focus();
    }
    function suspendInitialSession(pageLeaving=false){
        if(!initialOrganizationOnly)return;
        // Switching to an authenticator app while entering credentials must not force a new login.
        if(!pageLeaving&&account.hidden&&!pending&&!form.hidden){hideSecret();return;}
        initialSuspended=true;initialNeedsRefresh=true;
        closed();password.value="";by("portal-code").value="";hideSecret();
        hideEntryWhileChecking();
        status.textContent="برای نمایش اطلاعات حساب، نشست دوباره بررسی می‌شود.";
    }
    function resumeInitialSession(){
        if(!initialOrganizationOnly||!initialNeedsRefresh||pending||document.hidden)return;
        initialSuspended=false;initialNeedsRefresh=false;pending=true;
        hideEntryWhileChecking();status.textContent="در حال بررسی نشست…";
        void read().then(active=>{
            status.textContent=active?"نشست حساب تأیید شد.":"نشست فعالی وجود ندارد. دوباره وارد شوید.";
        }).catch(showSessionRetry).finally(()=>{
            pending=false;resumeInitialSession();
        });
    }
    if(initialOrganizationOnly){
        window.addEventListener("pagehide",()=>suspendInitialSession(true));
        window.addEventListener("pageshow",e=>{if(e.persisted)resumeInitialSession();});
        document.addEventListener("visibilitychange",()=>{
            if(document.hidden)suspendInitialSession();else resumeInitialSession();
        });
    }
    retrySession.addEventListener("click",async()=>{
        if(pending)return;
        pending=true;hideEntryWhileChecking();status.textContent="در حال بررسی نشست…";
        try{
            if(await read()){
                status.textContent="نشست حساب تأیید شد.";by("portal-account-title").focus();
            }else{
                status.textContent="نشست فعالی وجود ندارد. دوباره وارد شوید.";by("portal-login").focus();
            }
        }catch{showSessionRetry();}
        finally{pending=false;resumeOwnerNotices();resumeInitialSession();}
    });
    form.addEventListener("submit",async e=>{
        e.preventDefault();if(pending)return;
        pending=true;invalidateNormalSessionRead();clearOrganizationNavigation();clearOwnerNotices();submit.disabled=true;
        const code=by("portal-code");
        const body={login:by("portal-login").value.trim(),password:password.value,
            code:code.value.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)),rememberBrowser:form.elements.rememberBrowser.checked};
        password.value="";code.value="";hideSecret();
        status.textContent="در حال ورود…";
        try{
            const r=await post("/signin",body);
            if(r.status===401){status.textContent="ورود انجام نشد. اطلاعات حساب و کد را بررسی کنید.";password.focus();return;}
            if(r.status===429){status.textContent="تلاش‌های زیادی انجام شد. چند لحظه بعد دوباره امتحان کنید.";status.focus();return;}
            if(initialOrganizationOnly?r.status!==204:!r.ok)throw Error();
            if(!await read()){status.textContent="نشست ورود تأیید نشد. دوباره وارد شوید.";by("portal-login").focus();return;}
            status.textContent="وارد حساب شدید.";by("portal-account-title").focus();
        }catch{showSessionRetry();}
        finally{body.password="";body.code="";submit.disabled=false;pending=false;resumeOwnerNotices();resumeInitialSession();}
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
        e.preventDefault();if(initialOrganizationOnly||pending)return;
        pending=true;invalidateNormalSessionRead();clearOrganizationNavigation();clearOwnerNotices();
        const button=by("recovery-submit"), backup=by("recovery-backup"),
            code=by("recovery-otp"), newPassword=by("recovery-password");
        const body={login:by("recovery-login").value.trim(),backupCode:backup.value.trim(),
            code:code.value.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16)),newPassword:newPassword.value};
        button.disabled=true;submit.disabled=true;
        backup.value="";code.value="";newPassword.value="";
        status.textContent="در حال بررسی بازیابی…";
        try {
            const r=await post("/recover",body);
            if(r.status===429){status.textContent="تلاش‌های زیادی انجام شد. بعداً دوباره امتحان کنید.";status.focus();return;}
            if(r.status===401){status.textContent="بازیابی تأیید نشد. اطلاعات حساب و هر دو کد را بررسی کنید.";backup.focus();return;}
            if(r.status!==204)throw Error();
            recovery.open=false;by("portal-login").value=body.login;by("portal-login").setCustomValidity("");
            status.textContent="رمز جدید ثبت شد. با رمز تازه و کد بعدی وارد شوید.";
            by("portal-password").focus();
        }catch{status.textContent="بازیابی تأیید نشد. دوباره تلاش کنید.";status.focus();}
        finally{body.backupCode="";body.code="";body.newPassword="";button.disabled=false;submit.disabled=false;pending=false;resumeOwnerNotices();resumeInitialSession();}
    });
    revoke.addEventListener("click",async()=>{
        if(pending)return;
        const evidence=initialOrganizationOnly?initialActionEvidence?.revokeOthers:null;
        if(initialOrganizationOnly&&!evidence){showSessionRetry();return;}
        pending=true;invalidateNormalSessionRead();clearOrganizationNavigation();clearOwnerNotices();revoke.disabled=true;signout.disabled=true;
        if(initialOrganizationOnly){closed();hideEntryWhileChecking();}
        try{
            const r=await post("/revoke-others",initialOrganizationOnly?{actionEvidence:evidence}:{});
            if(r.status===401){closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            if(initialOrganizationOnly)await readInitialRevokeReceipt(r);
            if(!r.ok||!await read())throw Error();
            status.textContent="نشست‌های دیگر بسته شدند.";
        }catch{
            if(initialOrganizationOnly){showSessionRetry();status.textContent="خروج از نشست‌های دیگر تأیید نشد. بدون ارسال دوبارهٔ درخواست خروج، نشست را بررسی کنید.";}
            else status.textContent="خروج از نشست‌های دیگر تأیید نشد. صفحه را بازخوانی کنید.";
        }
        finally{pending=false;signout.disabled=false;resumeOwnerNotices();resumeInitialSession();}
    });
    signout.addEventListener("click",async()=>{
        if(pending)return;
        const evidence=initialOrganizationOnly?initialActionEvidence?.signout:null;
        if(initialOrganizationOnly&&!evidence){showSessionRetry();return;}
        pending=true;invalidateNormalSessionRead();clearOrganizationNavigation();clearOwnerNotices();signout.disabled=true;
        if(initialOrganizationOnly){closed();hideEntryWhileChecking();}
        try{
            const r=await post("/signout",initialOrganizationOnly?{actionEvidence:evidence}:{});
            if(initialOrganizationOnly?r.status!==204:!r.ok)throw Error();
            closed();form.reset();hideSecret();status.textContent="از حساب خارج شدید.";by("portal-login").focus();
        }catch{
            if(initialOrganizationOnly){showSessionRetry();status.textContent="خروج تأیید نشد. بدون ارسال دوبارهٔ درخواست خروج، نشست را بررسی کنید.";}
            else status.textContent="خروج تأیید نشد؛ دوباره تلاش کنید.";
        }
        finally{pending=false;signout.disabled=false;resumeOwnerNotices();resumeInitialSession();}
    });
    if(!initialOrganizationOnly&&document.body.dataset.role==="manager")void import("/ui13-manager-admission.js").then(m=>m.mount(account,()=>{closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";})).catch(()=>{});
    if(!initialOrganizationOnly&&document.body.dataset.role==="manager")void import("/ui13-manager-appearance.js").then(m=>m.mount(account,()=>{closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";})).catch(()=>{});
    if(!initialOrganizationOnly&&document.body.dataset.role==="manager")void import("/ui13-manager-offer-floor.js").then(m=>m.mount(account,()=>{closed();status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";})).catch(()=>{});
    hideEntryWhileChecking();
    status.textContent="در حال بررسی نشست…";
    if(initialOrganizationOnly)pending=true;
    read().then(()=>{status.textContent="";}).catch(showSessionRetry).finally(()=>{
        if(initialOrganizationOnly){pending=false;resumeInitialSession();}
    });
})();
