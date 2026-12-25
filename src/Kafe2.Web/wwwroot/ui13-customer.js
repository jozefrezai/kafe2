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
    const phone=by("portal-customer-phone"), proof=by("portal-customer-code"), account=by("portal-customer-account");
    const mobile=by("customer-mobile"), code=by("customer-code"), status=by("customer-status");
    const api="/ui13/customer";
    const digits=s=>s.replace(/[۰-۹٠-٩]/g,c=>String(c.charCodeAt(0)%16));
    const post=(route,data={})=>fetch(api+route,{method:"POST",cache:"no-store",
        headers:{"Content-Type":"application/json"},body:JSON.stringify(data)});
    let challenge=null,challengeMobile=null,pending=false;
    const nav=by("customer-mobile-nav");
    const sessionRequest=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
    let sessionRevision=0, navigationRevision=0, navProof=null, navController=null, navModule=null;
    let navAccountLink=null;const localNavLinks=new Map();
    let pageActive=document.visibilityState!=="hidden", needsSessionRefresh=false;
    const noticesEnabled=document.body.dataset.operationalNotices==="true";
    let noticeProof=null, noticeModule=null, noticeController=null, noticeConfirmedRevision=null;
    function clearNotices(){
        noticeProof=null;noticeConfirmedRevision=null;noticeController?.clear();
    }
    function exposeNotices(){
        const proof=noticeProof;
        const current=()=>noticesEnabled&&proof!==null&&noticeProof===proof&&proof.revision===sessionRevision&&pageActive&&!account.hidden&&!pending;
        if(!current()||noticeConfirmedRevision===proof.revision||proof.processing)return;
        proof.processing=true;
        if(!noticeModule)noticeModule=import("/ui13-operational-notices.js").catch(()=>{noticeModule=null;return null;});
        void noticeModule.then(module=>{
            if(!module||!current())return;
            if(!noticeController)noticeController=module.mountOperationalNotices("customer",account);
            if(noticeController?.confirmSession(proof.payload))noticeConfirmedRevision=proof.revision;
        }).catch(()=>{if(current())noticeController?.clear();}).finally(()=>{proof.processing=false;});
    }
    // Independent imports may finish in any order. Place only the just-mounted
    // card; never move an existing focused card or split the history/notice pair.
    const customerCardOrder=Object.freeze([
        "[data-customer-wallet-panel]", "[data-customer-initial-purchases-panel]",
        "[data-customer-favorites-panel]", "[data-customer-support-panel]"
    ]);
    function placeNewCustomerCard(selector){
        const index=customerCardOrder.indexOf(selector);
        const card=account.querySelector(":scope > "+selector);
        if(index<0||!card)return;
        const following=customerCardOrder.slice(index+1).map(s=>account.querySelector(":scope > "+s)).find(Boolean);
        const anchor=following||account.querySelector(":scope > #customer-reservation-history");
        if(anchor&&card.nextElementSibling!==anchor)account.insertBefore(card,anchor);
    }
    const walletEnabled=document.body.dataset.customerWallet==="true";
    let walletProof=null,walletModule=null,walletController=null,walletConfirmedRevision=null;
    function clearWallet(){walletProof=null;walletConfirmedRevision=null;walletController?.clear();}
    function exposeWallet(){
        const proof=walletProof;
        const current=()=>walletEnabled&&proof!==null&&walletProof===proof&&proof.revision===sessionRevision&&pageActive&&!account.hidden&&!pending;
        if(!current()||walletConfirmedRevision===proof.revision||proof.processing)return;
        proof.processing=true;
        if(!walletModule)walletModule=import("/ui13-customer-wallet.js").catch(()=>{walletModule=null;return null;});
        void walletModule.then(module=>{
            if(!module||!current())return;
            if(!walletController){walletController=module.mountCustomerWallet(account,()=>{walletConfirmedRevision=null;syncLocalNavigation();});if(walletController)placeNewCustomerCard("[data-customer-wallet-panel]");}
            if(walletController?.confirmSession(proof.payload))walletConfirmedRevision=proof.revision;
            syncLocalNavigation();
        }).catch(()=>{if(current())walletController?.clear();}).finally(()=>{proof.processing=false;});
    }
    const favoritesEnabled=document.body.dataset.customerFavorites==="true";
    let favoritesProof=null,favoritesModule=null,favoritesController=null,favoritesConfirmedRevision=null;
    function clearFavorites(){favoritesProof=null;favoritesConfirmedRevision=null;favoritesController?.clear();}
    function exposeFavorites(){
        const proof=favoritesProof;
        const current=()=>favoritesEnabled&&proof!==null&&favoritesProof===proof&&proof.revision===sessionRevision&&pageActive&&!account.hidden&&!pending;
        if(!current()||favoritesConfirmedRevision===proof.revision||proof.processing)return;
        proof.processing=true;
        if(!favoritesModule)favoritesModule=import("/ui13-customer-favorites.js").catch(()=>{favoritesModule=null;return null;});
        void favoritesModule.then(module=>{
            if(!module||!current())return;
            if(!favoritesController){favoritesController=module.mountCustomerFavorites(account);if(favoritesController)placeNewCustomerCard("[data-customer-favorites-panel]");}
            if(favoritesController?.confirmSession(proof.payload))favoritesConfirmedRevision=proof.revision;
        }).catch(()=>{if(current())favoritesController?.clear();}).finally(()=>{proof.processing=false;});
    }
    const initialPurchasesEnabled=document.body.dataset.customerInitialPurchases==="true";
    let initialPurchasesProof=null,initialPurchasesModule=null,initialPurchasesController=null,initialPurchasesConfirmedRevision=null;
    function clearInitialPurchases(){initialPurchasesProof=null;initialPurchasesConfirmedRevision=null;initialPurchasesController?.clear();}
    function exposeInitialPurchases(){
        const proof=initialPurchasesProof;
        const current=()=>initialPurchasesEnabled&&proof!==null&&initialPurchasesProof===proof&&proof.revision===sessionRevision&&pageActive&&!account.hidden&&!pending;
        if(!current()||initialPurchasesConfirmedRevision===proof.revision||proof.processing)return;
        proof.processing=true;
        if(!initialPurchasesModule)initialPurchasesModule=import("/ui13-customer-initial-purchases.js").catch(()=>{initialPurchasesModule=null;return null;});
        void initialPurchasesModule.then(module=>{
            if(!module||!current())return;
            if(!initialPurchasesController){initialPurchasesController=module.mountCustomerInitialPurchases(account);if(initialPurchasesController)placeNewCustomerCard("[data-customer-initial-purchases-panel]");}
            if(initialPurchasesController?.confirmSession(proof.payload))initialPurchasesConfirmedRevision=proof.revision;
        }).catch(()=>{if(current())initialPurchasesController?.clear();}).finally(()=>{proof.processing=false;});
    }
    const supportEnabled=document.body.dataset.customerSupport==="true";
    let supportProof=null,supportModule=null,supportController=null,supportConfirmedRevision=null;
    function clearSupport(){supportProof=null;supportConfirmedRevision=null;supportController?.clear();}
    function exposeSupport(){
        const proof=supportProof;
        const current=()=>supportEnabled&&proof!==null&&supportProof===proof&&proof.revision===sessionRevision&&pageActive&&!account.hidden&&!pending;
        if(!current()||supportConfirmedRevision===proof.revision||proof.processing)return;
        proof.processing=true;
        if(!supportModule)supportModule=import("/ui13-customer-support.js").catch(()=>{supportModule=null;return null;});
        void supportModule.then(module=>{
            if(!module||!current())return;
            if(!supportController){supportController=module.mountCustomerSupport(account);if(supportController)placeNewCustomerCard("[data-customer-support-panel]");}
            if(supportController?.confirmSession(proof.payload))supportConfirmedRevision=proof.revision;
        }).catch(()=>{if(current())supportController?.clear();}).finally(()=>{proof.processing=false;});
    }
    const historyPanel=by("customer-reservation-history"), historyList=by("customer-history-list"), historyStatus=by("customer-history-status"),
        historyReload=by("customer-history-reload"), historyMore=by("customer-history-more"),
        historyPastList=by("customer-history-past-list"), historyCurrentEmpty=by("customer-history-current-empty"), historyPastEmpty=by("customer-history-past-empty");
    const historyCurrentStates=Object.freeze(["held","confirmed","arrived"]);
    const historyEnabled=historyPanel?.dataset.enabled==="true";
    let historyRevision=0, historySessionProof=null, historyBusy=false, historyCursor=null, historySeen=new Set();
    const historyStates=Object.freeze({held:"در انتظار پرداخت",expired:"منقضی",confirmed:"قطعی",arrived:"حضور ثبت شد",completed:"انجام‌شده",no_show:"عدم مراجعه",cancelled:"لغوشده"});
    const historyId=value=>typeof value==="string"&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)&&!/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(value);
    function historyDate(value){
        if(typeof value!=="string")return false;
        const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d{1,7})?Z$/.exec(value);
        if(!m||m[0]!==value)return false;
        const [year,month,day,hour,minute,second]=m.slice(1).map(Number);
        const leap=year%4===0&&(year%100!==0||year%400===0);
        const days=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31];
        return year>0&&month>=1&&month<=12&&day>=1&&day<=days[month-1]&&hour<24&&minute<60&&second<60&&Number.isFinite(Date.parse(value));
    }
    function clearHistoryResults(){
        historyList?.replaceChildren();historyPastList?.replaceChildren();
        if(historyCurrentEmpty)historyCurrentEmpty.hidden=true;if(historyPastEmpty)historyPastEmpty.hidden=true;
        if(historyStatus)historyStatus.textContent="";if(historyMore)historyMore.hidden=true;
        historyCursor=null;historySeen=new Set();
    }
    function clearHistory(){
        historyRevision++;historySessionProof=null;historyBusy=false;clearHistoryResults();
        if(historyPanel){historyPanel.hidden=true;historyPanel.setAttribute("aria-busy","false");historyReload.disabled=true;historyMore.disabled=true;}
    }
    function historyCurrent(){return historyEnabled&&historySessionProof===sessionRevision&&pageActive&&!account.hidden&&!pending;}
    function exposeHistory(){if(historyCurrent()){historyPanel.hidden=false;historyReload.disabled=false;historyMore.disabled=!historyCursor;}syncLocalNavigation();}
    const historyBranchName=value=>value===null||typeof value==="string"&&value.length<=160&&value.length>0&&value===value.trim()&&!/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ufeff]/.test(value);
    function validHistoryPage(payload,seen){
        if(!payload||Object.keys(payload).some(k=>!["items","nextCursor","hasMore"].includes(k))||!Array.isArray(payload.items)||payload.items.length>25||typeof payload.hasMore!=="boolean"||
            !(payload.nextCursor===null||typeof payload.nextCursor==="string"&&/^[0-9a-f]{32}$/i.test(payload.nextCursor))||!payload.hasMore&&payload.nextCursor!==null)return false;
        const ids=new Set(seen);
        for(const row of payload.items){
            if(!row||Object.keys(row).some(k=>!["id","branchId","offerId","startsUtc","party","status","holdExpiresAt","currentBranchName"].includes(k))||
                !historyId(row.id)||!historyId(row.branchId)||!historyId(row.offerId)||ids.has(row.id.toLowerCase())||!historyDate(row.startsUtc)||
                !Object.hasOwn(row,"currentBranchName")||!historyBranchName(row.currentBranchName)||!Number.isSafeInteger(row.party)||row.party<1||!Object.hasOwn(historyStates,row.status)||
                (row.status==="held"?!historyDate(row.holdExpiresAt):row.holdExpiresAt!==null))return false;
            ids.add(row.id.toLowerCase());
        }
        return payload.nextCursor===null||payload.items.length>0&&payload.nextCursor.toLowerCase()===payload.items.at(-1).id.replace(/-/g,"").toLowerCase();
    }
    function historyItem(row){
        const item=document.createElement("li"), state=document.createElement("strong"), date=document.createElement("time"), reference=document.createElement("bdi");
        state.textContent=historyStates[row.status];date.dateTime=row.startsUtc;date.textContent=stamp.format(new Date(row.startsUtc));
        reference.dir="ltr";reference.textContent=row.id;
        const branch=document.createElement("bdi");branch.textContent=row.currentBranchName??"در دسترس نیست";
        item.append(document.createTextNode("نام فعلی شعبه: "),branch,document.createElement("br"),state,document.createTextNode(" · "),date,document.createTextNode(" · "+row.party.toLocaleString("fa-IR")+" نفر"),document.createElement("br"),document.createTextNode("شناسه رزرو: "),reference);
        if(row.status==="held"){const end=document.createElement("time");end.dateTime=row.holdExpiresAt;end.textContent=stamp.format(new Date(row.holdExpiresAt));item.append(document.createElement("br"),document.createTextNode("پایان مهلت نگه‌داشت: "),end);}
        return item;
    }
    async function loadHistory(more=false){
        if(!historyCurrent()||historyBusy||more&&!historyCursor)return;
        if(!more)clearHistoryResults();
        const revision=++historyRevision, proof=historySessionProof, cursor=more?historyCursor:null;
        const current=()=>revision===historyRevision&&proof===historySessionProof&&historyCurrent();
        historyBusy=true;historyPanel.setAttribute("aria-busy","true");historyReload.disabled=true;historyMore.disabled=true;
        historyStatus.textContent="در حال خواندن رزروها…";
        try{
            const params=new URLSearchParams({limit:"25"});if(cursor)params.set("cursor",cursor);
            const response=await fetch(api+"/reservation-history?"+params,sessionRequest);
            if(!current())return;
            if(response.status===401||response.status===403){show(phone);status.textContent="دسترسی به نشست تأیید نشد؛ دوباره وارد شوید.";return;}
            if(response.status!==200)throw Error();
            const page=await response.json();if(!current())return;
            if(!validHistoryPage(page,historySeen))throw Error();
            const entries=page.items.map(row=>({node:historyItem(row),list:historyCurrentStates.includes(row.status)?historyList:historyPastList}));
            for(const entry of entries)entry.list.append(entry.node);
            const currentCount=historyList.children.length,pastCount=historyPastList.children.length,displayedCount=currentCount+pastCount;
            historyCurrentEmpty.hidden=currentCount!==0;historyPastEmpty.hidden=pastCount!==0;
            for(const row of page.items)historySeen.add(row.id.toLowerCase());
            historyCursor=page.nextCursor===null?null:page.nextCursor.toLowerCase();historyMore.hidden=!historyCursor;
            historyStatus.textContent=page.hasMore&&historyCursor===null?"برای ادامه فهرست را تازه‌سازی کنید.":displayedCount?"تعداد رزروهای نمایش‌داده‌شده: "+displayedCount.toLocaleString("fa-IR"):"رزروی برای نمایش ثبت نشده است.";
        }catch{if(current()){clearHistoryResults();historyStatus.textContent="رزروها در دسترس نیستند؛ دوباره تلاش کنید.";}}
        finally{if(current()){historyBusy=false;historyPanel.setAttribute("aria-busy","false");historyReload.disabled=false;historyMore.disabled=!historyCursor;}}
    }
    historyReload?.addEventListener("click",()=>void loadHistory());historyMore?.addEventListener("click",()=>void loadHistory(true));
    // Generic same-origin invalidation only; no account identifier, token or persisted storage.
    let historyChannel=null;
    if((historyEnabled||noticesEnabled||walletEnabled||favoritesEnabled||initialPurchasesEnabled||supportEnabled)&&typeof BroadcastChannel==="function"){
        historyChannel=new BroadcastChannel("kafe2-customer-session-changed");
        historyChannel.addEventListener("message",event=>{if(event.data!=="changed")return;resetSessionData();if(!account.hidden){needsSessionRefresh=true;resumeAccount();}});
    }
    function signalHistorySessionChange(){historyChannel?.postMessage("changed");}
    function clearNavigation(){
        navigationRevision++;
        navProof=null;
        navController?.clear();navController=null;navAccountLink=null;localNavLinks.clear();
        if(nav){nav.replaceChildren();nav.hidden=true;}
    }
    function clearSessionDetails(){
        list.replaceChildren();otherActive=false;revoke.disabled=true;
        const latest=by("customer-last-login");
        latest.removeAttribute("datetime");latest.textContent="";
    }
    function resetSessionData(){
        sessionRevision++;clearNavigation();clearSessionDetails();clearHistory();clearNotices();clearWallet();clearFavorites();clearInitialPurchases();clearSupport();
        return sessionRevision;
    }
    function readNavModule(){
        if(!navModule)navModule=import("/ui13-step09-mobile-nav.mjs").catch(()=>{navModule=null;return null;});
        return navModule;
    }
    // These are local jumps to existing, confirmed normal cards, not permissions or navigation requests.
    const localDestinations=Object.freeze([
        {id:"reservations",label:"رزرو",heading:"customer-history-title"},
        {id:"wallet",label:"کیف پول",heading:"customer-wallet-title"}
    ]);
    function localTarget(entry){
        if(!nav||nav.hidden||!navAccountLink||navAccountLink.parentElement!==nav||!navProof||
           navProof.revision!==sessionRevision||!pageActive||account.hidden)return null;
        let panel=null;
        if(entry.id==="reservations"&&historyEnabled&&historySessionProof===sessionRevision)panel=historyPanel;
        if(entry.id==="wallet"&&walletEnabled&&walletProof?.revision===sessionRevision&&walletConfirmedRevision===sessionRevision)
            panel=account.querySelector(":scope > [data-customer-wallet-panel]");
        const heading=panel&&by(entry.heading);
        return panel&&!panel.hidden&&panel.parentElement===account&&panel.isConnected&&
            heading&&heading.parentElement===panel&&heading.isConnected?heading:null;
    }
    function syncLocalNavigation(){
        if(!nav||!navAccountLink||navAccountLink.parentElement!==nav)return;
        for(const entry of localDestinations){
            const target=localTarget(entry),prior=localNavLinks.get(entry.id);
            if(prior&&(!target||prior.target!==target)){prior.link.remove();localNavLinks.delete(entry.id);}
            if(!target||localNavLinks.has(entry.id))continue;
            const proof=navProof,ticket=navigationRevision,link=document.createElement("a");
            link.href="#"+entry.heading;link.textContent=entry.label;target.setAttribute("tabindex","-1");
            link.addEventListener("click",event=>{
                event.preventDefault();
                if(navProof!==proof||ticket!==navigationRevision||localNavLinks.get(entry.id)?.link!==link||
                    link.parentElement!==nav||localTarget(entry)!==target||pending)return;
                target.focus();
            });
            localNavLinks.set(entry.id,{link,target});
            // Keep stable map/search/account nodes and order reservations before wallet even
            // when the wallet module resolves before the history card is exposed.
            const anchor=entry.id==="reservations"&&localNavLinks.get("wallet")?.link||navAccountLink;
            nav.insertBefore(link,anchor);
        }
    }
    async function renderNavigation(){
        const proof=navProof,ticket=navigationRevision;
        const current=()=>nav&&navProof===proof&&ticket===navigationRevision&&
            proof?.revision===sessionRevision&&pageActive&&!account.hidden;
        if(!current()||proof.rendering)return;
        proof.rendering=true;
        let candidate=null;
        try{
            const module=await readNavModule();
            if(!module||!current())return;
            let used=false;
            // The navigation controller revalidates the SAME successful session reply
            // that the account page just consumed. Never issue a second or stale GET,
            // retain the account data, or infer access from the link destination.
            candidate=module.createMobileNavigation("customer",async(path,options)=>{
                if(used||!current()||path!==api+"/sessions"||
                    options.method!=="GET"||options.cache!=="no-store"||
                    options.credentials!=="same-origin"||options.redirect!=="error")throw Error();
                used=true;
                return {status:200,json:async()=>({sessions:proof.currentFlags.map(isCurrent=>({isCurrent}))})};
            });
            const snapshot=await candidate.refresh();
            if(!current()||!snapshot.entries.length){candidate.clear();return;}
            const links=snapshot.entries.map(entry=>{
                const link=document.createElement("a");
                link.textContent=entry.label;link.href=entry.href;
                if(entry.id==="account")link.setAttribute("aria-current","page");
                link.addEventListener("click",event=>{
                    if(!current()){event.preventDefault();return;}
                    candidate.remember(entry.id);
                    if(entry.id==="account") {event.preventDefault();by("customer-account-title").focus();}
                });
                return link;
            });
            navController?.clear();navController=candidate;localNavLinks.clear();
            nav.replaceChildren(...links);nav.hidden=false;navAccountLink=links[snapshot.entries.findIndex(entry=>entry.id==="account")]??null;syncLocalNavigation();
        }catch{candidate?.clear();if(current())clearNavigation();}
    }
    function show(view){
        phone.hidden=view!==phone;proof.hidden=view!==proof;account.hidden=view!==account;
        if(view!==account){resetSessionData();needsSessionRefresh=false;}
        else if(pageActive&&navProof){void renderNavigation();exposeHistory();exposeNotices();exposeWallet();exposeFavorites();exposeInitialPurchases();exposeSupport();}
        else {clearNavigation();needsSessionRefresh=true;resumeAccount();}
    }
    function activity(form,busy){pending=busy;form.querySelectorAll("button").forEach(button=>button.disabled=busy);if(!busy){resumeAccount();exposeHistory();exposeNotices();exposeWallet();exposeFavorites();exposeInitialPurchases();exposeSupport();}}
    const stamp=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"});
    const revoke=by("customer-revoke"), list=by("customer-sessions");
    let otherActive=false;
    async function readSessions(){
        const revision=resetSessionData(), navTicket=navigationRevision;
        needsSessionRefresh=false;
        try{
            const r=await fetch(api+"/sessions",sessionRequest);
            if(revision!==sessionRevision)return null;
            if(r.status===401||r.status===403)return false;
            if(r.status!==200)throw Error();
            const payload=await r.json();
            if(revision!==sessionRevision)return null;
            const {sessions,lastSuccessfulLoginUtc}=payload??{};
            if(!Array.isArray(sessions)||!sessions.every(s=>s&&typeof s.isCurrent==="boolean"))
                throw Error();
            if(sessions.filter(s=>s.isCurrent).length!==1)return false;
            const validDate=value=>typeof value==="string"&&Number.isFinite(Date.parse(value));
            if(!validDate(lastSuccessfulLoginUtc)||!sessions.every(s=>validDate(s.issuedUtc)))throw Error();
            const latest=by("customer-last-login");
            latest.dateTime=lastSuccessfulLoginUtc;latest.textContent=stamp.format(new Date(lastSuccessfulLoginUtc));
            list.replaceChildren(...sessions.map(s=>{
                const li=document.createElement("li"), time=document.createElement("time");
                li.append((s.isCurrent?"این نشست":"نشست دیگر")+" · ورود ");
                time.dateTime=s.issuedUtc;time.textContent=stamp.format(new Date(s.issuedUtc));li.append(time);
                return li;
            }));
            otherActive=sessions.some(s=>!s.isCurrent);revoke.disabled=!otherActive;
            if(pageActive&&navTicket===navigationRevision){
                navProof={revision,currentFlags:Object.freeze(sessions.map(s=>s.isCurrent)),rendering:false};
                if(historyEnabled)historySessionProof=revision;
                if(noticesEnabled)noticeProof={revision,processing:false,payload:{sessions:sessions.map(s=>({isCurrent:s.isCurrent,issuedUtc:s.issuedUtc,expiresUtc:s.expiresUtc})),lastSuccessfulLoginUtc}};
                if(walletEnabled)walletProof={revision,processing:false,payload:{sessions:sessions.map(s=>({isCurrent:s.isCurrent,issuedUtc:s.issuedUtc,expiresUtc:s.expiresUtc})),lastSuccessfulLoginUtc}};
                if(favoritesEnabled)favoritesProof={revision,processing:false,payload:{sessions:sessions.map(s=>({isCurrent:s.isCurrent,issuedUtc:s.issuedUtc,expiresUtc:s.expiresUtc})),lastSuccessfulLoginUtc}};
                if(initialPurchasesEnabled)initialPurchasesProof={revision,processing:false,payload:{sessions:sessions.map(s=>({isCurrent:s.isCurrent,issuedUtc:s.issuedUtc,expiresUtc:s.expiresUtc})),lastSuccessfulLoginUtc}};
                if(supportEnabled)supportProof={revision,processing:false,payload:{sessions:sessions.map(s=>({isCurrent:s.isCurrent,issuedUtc:s.issuedUtc,expiresUtc:s.expiresUtc})),lastSuccessfulLoginUtc}};
            }else needsSessionRefresh=true;
            return true;
        }catch(e){if(revision!==sessionRevision)return null;clearNavigation();throw e;}
    }
    function suspendAccount(){
        pageActive=false;
        if(!account.hidden){resetSessionData();needsSessionRefresh=true;}
        else {clearNavigation();clearNotices();clearWallet();clearFavorites();clearInitialPurchases();clearSupport();}
    }
    function resumeAccount(){
        if(!pageActive||pending||account.hidden||!needsSessionRefresh)return;
        needsSessionRefresh=false;
        void revalidateAccount();
    }
    async function revalidateAccount(){
        try{
            const result=await readSessions();
            if(result===null)return;
            if(!result){show(phone);status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            show(account);
        }catch{
            showSessionRetry();
        }
    }
    revoke.addEventListener("click",async()=>{
        if(pending||!otherActive)return;
        pending=true;clearNavigation();clearHistory();clearNotices();clearWallet();clearFavorites();clearInitialPurchases();clearSupport();revoke.disabled=true;by("customer-logout").disabled=true;
        try{
            const r=await post("/revoke-others");
            if(r.status===401||r.status===403){show(phone);status.textContent=r.status===401?"نشست پایان یافته؛ دوباره وارد شوید.":"دسترسی به نشست تأیید نشد؛ دوباره وارد شوید.";return;}
            if(!r.ok)throw Error();
            signalHistorySessionChange();
            const result=await readSessions();
            if(result===null)return;
            if(!result){show(phone);status.textContent="نشست پایان یافته؛ دوباره وارد شوید.";return;}
            show(account);status.textContent="نشست‌های دیگر بسته شدند.";
        }catch{status.textContent="خروج از نشست‌های دیگر تأیید نشد.";}
        finally{pending=false;revoke.disabled=!otherActive;by("customer-logout").disabled=false;resumeAccount();exposeHistory();exposeNotices();exposeWallet();exposeFavorites();exposeInitialPurchases();exposeSupport();}
    });
    phone.addEventListener("submit",async e=>{
        e.preventDefault();if(pending)return;
        let value=digits(mobile.value.trim()).replace(/[\s()-]/g,"");
        if(/^09[0-9]{9}$/.test(value))value="+98"+value.slice(1);
        else if(/^00[1-9][0-9]{8,14}$/.test(value))value="+"+value.slice(2);
        if(!/^\+[1-9][0-9]{8,14}$/.test(value)){status.textContent="شمارهٔ همراه را با ۰۹ یا با پیش‌شمارهٔ کشور وارد کنید.";mobile.focus();return;}
        activity(phone,true);status.textContent="در حال درخواست کد…";
        try{
            const r=await post("/challenge",{mobile:value});
            if(r.status===429){status.textContent="برای درخواست دوبارهٔ کد، کمی صبر کنید.";return;}
            if(r.status===422){status.textContent="امکان ورود با این شماره در این محیط وجود ندارد.";return;}
            if(!r.ok)throw Error();
            ({challengeId:challenge}=await r.json());
            challengeMobile=value;
            if(!challenge)throw Error();
            show(proof);status.textContent="کد شش‌رقمی را وارد کنید.";code.focus();
        }catch{status.textContent="درخواست کد کامل نشد. دوباره تلاش کنید.";}
        finally{activity(phone,false);}
    });
    const retrySession=by("customer-session-retry");
    // A failed session read is not proof of logout. Keep the OTP form closed
    // until the ordinary session check returns a definitive answer.
    function showSessionRetry(){
        show(null);
        status.textContent="بررسی نشست کامل نشد. بدون دریافت کد تازه، دوباره تلاش کنید.";
        retrySession.hidden=false;
        retrySession.focus();
    }
    async function finishSignIn(recovered=false){
        retrySession.hidden=true;
        show(null);
        status.textContent="در حال بررسی نشست…";
        try{
            const result=await readSessions();
            if(result===null)return;
            if(!result){
                show(phone);
                status.textContent="نشست پایان یافته است. شمارهٔ همراه را دوباره وارد کنید.";
                mobile.focus();
                return;
            }
            show(account);
            status.textContent=recovered?"نشست مشتری تأیید شد.":"به حساب مشتری وارد شدید.";
            by("customer-account-title").focus();
        }catch{
            showSessionRetry();
        }
    }
    retrySession.addEventListener("click",async()=>{
        if(pending)return;
        pending=true;
        try{await finishSignIn(true);}finally{pending=false;resumeAccount();exposeHistory();exposeNotices();exposeWallet();exposeFavorites();exposeInitialPurchases();exposeSupport();}
    });
    proof.addEventListener("submit",async e=>{
        e.preventDefault();if(pending||!challenge)return;
        const value=digits(code.value.trim());code.value="";
        if(!/^[0-9]{6}$/.test(value)){status.textContent="کد باید شش رقم داشته باشد.";return;}
        activity(proof,true);status.textContent="در حال ورود…";
        try{
            const r=await post("/signin",{challengeId:challenge,mobile:challengeMobile,code:value,rememberBrowser:proof.elements.rememberBrowser.checked});
            if(r.status===401){status.textContent="کد نادرست یا منقضی است.";code.focus();return;}
            if(!r.ok)throw Error();
            signalHistorySessionChange();challenge=null;challengeMobile=null;proof.reset();phone.reset();
            await finishSignIn();
        }catch{status.textContent="ورود کامل نشد. دوباره تلاش کنید.";}
        finally{activity(proof,false);}
    });
    by("customer-edit").addEventListener("click",()=>{challenge=null;proof.reset();show(phone);status.textContent="";mobile.focus();});
    by("customer-logout").addEventListener("click",async()=>{
        if(pending)return;activity(account,true);resetSessionData();
        try{
            const r=await post("/signout");
            if(!r.ok)throw Error();
            signalHistorySessionChange();show(phone);status.textContent="از حساب خارج شدید.";mobile.focus();
        }catch{status.textContent="خروج کامل نشد. دوباره تلاش کنید.";}
        finally{activity(account,false);revoke.disabled=!otherActive;}
    });
    window.addEventListener("pagehide",suspendAccount);
    window.addEventListener("pageshow",event=>{
        if(event.persisted){pageActive=document.visibilityState!=="hidden";resumeAccount();}
    });
    document.addEventListener("visibilitychange",()=>{
        if(document.visibilityState==="hidden")suspendAccount();
        else {pageActive=true;resumeAccount();}
    });
    (async()=>{
        try{
            const result=await readSessions();
            if(result===null)return;
            show(result?account:phone);status.textContent="";
        }catch{showSessionRetry();}
    })();
})();
