"use strict";
(() => {
    if(document.body.dataset.role!=="manager")return;
    const by=id=>document.getElementById(id);
    const account=by("portal-account"), settings=by("manager-report-layout"),
        area=by("manager-report-widgets"), options=by("manager-report-layout-options"),
        status=by("manager-report-layout-status"), resetButton=by("manager-report-layout-reset");
    const defaults=["activity","marketers","growth","finance"];
    const widgets=new Map(defaults.map(key=>[key,by("manager-report-"+key)]));
    let order=[...defaults];
    const compact=new Set(), hidden=new Set();
    function reset(){
        order=[...defaults];compact.clear();hidden.clear();
        settings.open=false;status.textContent="";render();
    }
    function render(focus){
        const allowed=order.filter(key=>canShow(key)&&!widgets.get(key).hidden);
        settings.hidden=allowed.length===0;
        const buttons=new Map();
        const previous=document.activeElement;
        const oldAction=previous?.dataset.layoutAction, oldKey=previous?.dataset.layoutKey;
        for(const [index,key] of order.entries()){
            const widget=widgets.get(key);
            const blocked=!canShow(key);widget.classList.toggle("layout-policy-suppressed",blocked);widget.inert=blocked;
            widget.classList.toggle("layout-compact",compact.has(key));
            widget.classList.toggle("layout-hidden",hidden.has(key));
            if(area.children[index]!==widget)area.insertBefore(widget,area.children[index]||null);
        }
        options.replaceChildren(...allowed.map((key,index)=>{
            const widget=widgets.get(key), row=document.createElement("li"), group=document.createElement("div");
            const title=by(widget.getAttribute("aria-labelledby")).textContent.trim();
            row.textContent=title;
            group.className="layout-buttons";
            function control(action, text, disabled, pressed){
                const button=document.createElement("button");
                button.type="button";button.className="secondary";button.textContent=text;
                button.disabled=disabled;button.dataset.layoutAction=action;button.dataset.layoutKey=key;
                button.setAttribute("aria-label",text+"، "+title);
                if(pressed!==undefined)button.setAttribute("aria-pressed",String(pressed));
                button.addEventListener("click",()=>{
                    if(pending||!canShow(key)||widget.hidden)return;
                    if(action==="hide"||action==="size"){
                        const set=action==="hide"?hidden:compact;
                        if(set.has(key))set.delete(key);else set.add(key);
                    }else{
                        const other=allowed[index+(action==="up"?-1:1)];
                        if(!other)return;
                        const a=order.indexOf(key),b=order.indexOf(other);
                        [order[a],order[b]]=[order[b],order[a]];
                    }
                    status.textContent=tag?"تغییرات هنوز در حساب ذخیره نشده است.":"این تغییر فقط در همین صفحه است.";
                    render([key,action]);
                });
                buttons.set(key+":"+action,button);group.append(button);
            }
            control("up","بالاتر",index===0);
            control("down","پایین‌تر",index===allowed.length-1);
            control("size","عرض کمتر",false,compact.has(key));
            control("hide","پنهان",false,hidden.has(key));
            row.append(group);return row;
        }));
        const [key,action]=focus||(oldKey&&oldAction?[oldKey,oldAction]:[]);
        if(key){
            const button=buttons.get(key+":"+action);
            if(button&&!button.disabled)button.focus();
            else if(settings.open&&!settings.hidden)(buttons.get(key+":hide")||resetButton).focus();
        }
    }
    const endpoint="/ui13/organization/manager/reports/layout";
    const save=by("manager-report-layout-save");
    let controller=null;
    const denied=new Set();
    let epoch=0, tag=null, permitted=new Set(), pending=false, queuedPolicyRefresh=false;
    function canShow(key){return !account.hidden&&!!tag&&permitted.has(key);}
    function refreshPolicy(){if(account.hidden)return;tag=null;render();if(pending){queuedPolicyRefresh=true;return;}void sync();}
    function lock(value){
        resetButton.textContent=tag?"بازنشانی چیدمان ابزارهای مجاز فعلی":"بازنشانی موقت این صفحه";
        pending=value;options.inert=value;resetButton.disabled=value;save.disabled=value||!tag;
    }
    function clear(){
        ++epoch;controller?.abort();controller=null;denied.clear();tag=null;permitted.clear();queuedPolicyRefresh=false;lock(false);reset();
    }
    async function sync(method="GET"){
        if(account.hidden||pending)return;
        const generation=epoch;
        const active=()=>generation===epoch&&!account.hidden;
        controller=new AbortController();
        const signal=controller.signal;
        function revoked(r){
            if(r.status!==401&&r.status!==403)return false;
            const requested=queuedPolicyRefresh;clear();status.textContent="دسترسی تغییر کرده است. صفحه را دوباره بارگذاری کنید.";
            if(requested&&!account.hidden){const nextEpoch=epoch;queueMicrotask(()=>{if(nextEpoch===epoch&&!account.hidden)refreshPolicy();});}
            return true;
        }
        lock(true);if(method==="GET"){tag=null;render();}
        try{
            if(method!=="GET"){
                if(!tag)return;
                // A write may commit even if the response or subsequent GET is lost.
                // Never re-enable a write using its pre-mutation ETag on ambiguous outcome.
                const writeTag=tag;tag=null;render();
                const request={signal,method,headers:{"If-Match":writeTag},cache:"no-store"};
                if(method==="PUT"){
                    request.headers["Content-Type"]="application/json";
                    const items=order.filter(k=>permitted.has(k)).map(key=>({
                        key,hidden:hidden.has(key),compact:compact.has(key)
                    }));
                    request.body=JSON.stringify({version:1,items});
                }
                const result=await fetch(endpoint,request);
                if(!active())return;
                if(revoked(result))return;
                if(result.status===412){
                    clear();status.textContent="چیدمان تغییر کرده است. صفحه را دوباره بارگذاری کنید.";return;
                }
                if(result.status!==204)throw Error();
            }
            const result=await fetch(endpoint,{signal,cache:"no-store"});
            if(!active())return;
            if(revoked(result))return;
            if(!result.ok)throw Error();
            const data=await result.json();
            if(!active())return;
            const keys=data.items.map(x=>x.key);
            const next=result.headers.get("ETag");
            if(!next||data.version!==1||!keys.length||keys.some(k=>!widgets.has(k))||
                new Set(keys).size!==keys.length)throw Error();
            if(keys.some(k=>denied.has(k))){clear();return;}
            tag=next;
            permitted=new Set(keys);
            order=keys.concat(defaults.filter(k=>!permitted.has(k)));
            hidden.clear();compact.clear();
            for(const item of data.items){
                if(item.hidden)hidden.add(item.key);
                if(item.compact)compact.add(item.key);
            }
            status.textContent=method==="GET"?"":method==="PUT"?"چیدمان در حساب شما ذخیره شد.":"چیدمان ابزارهای مجاز فعلی حساب بازنشانی شد.";
            render();
        }catch{
            if(active()){
                tag=null;render();
                status.textContent=method==="GET"?"ارتباط با حساب تأیید نشد. انتخاب‌ها در این صفحه باقی ماندند.":
                    "نتیجه یا نسخهٔ تازهٔ چیدمان تأیید نشد. انتخاب‌ها باقی مانده‌اند؛ پیش از ثبت دوباره، صفحه را بازخوانی کنید.";
            }
        }finally{if(active()){lock(false);if(queuedPolicyRefresh){queuedPolicyRefresh=false;queueMicrotask(refreshPolicy);}}}
    }
    save.addEventListener("click",()=>void sync("PUT"));
    resetButton.addEventListener("click",()=>{
        if(pending||account.hidden)return;
        if(!tag){reset();return;}
        if(window.confirm("چیدمان ابزارهای مجاز فعلی حساب شما در همهٔ دستگاه‌ها بازنشانی شود؟"))void sync("DELETE");
    });
    window.addEventListener("manager-report-denied",e=>{
        if(e.detail==="all"||permitted.has(e.detail)){clear();return;}
        denied.add(e.detail);
    });
    const observer=new MutationObserver(records=>{
        if(records.some(r=>r.target===account)){
            clear();if(!account.hidden)void sync();
        }else render();
    });
    for(const element of [account,...widgets.values()])observer.observe(element,{attributes:true,attributeFilter:["hidden"]});
    by("manager-report-open").addEventListener("click",()=>{if(by("manager-report-open").getAttribute("aria-expanded")!=="true")refreshPolicy();},true);
    by("manager-report-filter").addEventListener("submit",refreshPolicy,true);
    window.addEventListener("manager-chart-policy-changed",refreshPolicy);
    window.addEventListener("pagehide",clear);
    window.addEventListener("pageshow",e=>{if(e.persisted&&!account.hidden)void sync();});
    clear();if(!account.hidden)void sync();
})();
