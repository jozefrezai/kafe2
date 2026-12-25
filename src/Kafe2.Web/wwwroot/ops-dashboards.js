"use strict";
(() => {
    const fa = new Intl.NumberFormat("fa-IR");
    const dayLabel = new Intl.DateTimeFormat("fa-IR", { month:"short",day:"numeric",timeZone:"Asia/Tehran" });
    const dates = new Intl.DateTimeFormat("fa-IR", { dateStyle:"medium",timeZone:"Asia/Tehran" });
    const number = n => fa.format(Number(n)||0);
    const money = n => number(Number(n)/10)+" تومان";
    const iconPaths={shops:"M3 9h18l-2-5H5L3 9Zm0 0v3a3 3 0 0 0 6 0 3 3 0 0 0 6 0 3 3 0 0 0 6 0V9M5 15v5h14v-5M10 20v-4h4v4",ok:"M20 6 9 17l-5-5",clock:"M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20Zm0-15v5l3 2",money:"M3 8a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Zm8 4h2m4 0h1m-12 0h1",chart:"M4 20V4m0 16h16M9 16v-4m5 4V8m5 8v-6",tag:"M3 4h8l10 10-7 7L3 10V4Zm4 4h1"};
    const svgNS="http://www.w3.org/2000/svg";
    function el(tag,cls,txt){const e=document.createElement(tag);if(cls)e.className=cls;if(txt!==undefined)e.textContent=txt;return e;}
    function vector(tag,attr){const e=document.createElementNS(svgNS,tag);for(const [k,v] of Object.entries(attr))e.setAttribute(k,String(v));return e;}
    function icon(k){
        const s=vector("svg",{viewBox:"0 0 24 24","aria-hidden":"true",class:"dashboard-icon"});
        s.append(vector("path",{d:iconPaths[k],fill:"none",stroke:"currentColor","stroke-width":1.7,"stroke-linecap":"round","stroke-linejoin":"round"}));return s;
    }
    function card(key,title,value,sub){
        const e=el("article","dash-kpi");const medal=el("span","dash-medal dash-icon-"+key);medal.append(icon(key));
        e.append(medal,el("span","dash-kpi-label",title),el("strong","dash-value",value),el("small",null,sub));return e;
    }
    function jump(id,title){const a=el("a","dash-jump",title);a.href="#"+id;return a;}
    function panel(title,sub){const p=el("section","dash-panel");p.append(el("h3",null,title),el("p","dash-caption",sub));return p;}
    const head=document.getElementById("role-title");
    if(!head) return;
    const mount=el("section","kafe-dashboard");mount.setAttribute("aria-label","خلاصه عملکرد");mount.hidden=true;
    const status=document.getElementById("ops-status");
    status.after(mount);

    const work=document.querySelector(".ops");
    const views={
        home:["کارهای بازاریابی","",null],
        register:["ثبت کافه","معرفی یک شعبهٔ جدید","shops"],
        cafes:["کافه‌های معرفی‌شده","آمار و مدیریت هر کافه","shops"],
        earnings:["درآمد و تسویه","نمودار و ریز پورسانت","chart"],
    };
    const mobile=el("section","marketer-mobile");mobile.setAttribute("aria-label","منوی بازاریاب");
    const home=el("div","marketer-mobile-home"), heading=el("h2",null,"کارهای بازاریابی"), grid=el("nav","marketer-mobile-grid");
    grid.setAttribute("aria-label","کارهای بازاریاب");heading.tabIndex=-1;
    home.append(heading,el("p",null,"امروز چه کاری می‌خواهی انجام بدهی؟"),grid);
    const top=el("div","marketer-mobile-top"), back=el("button","secondary","بازگشت به خانه"), viewTitle=el("h2");
    back.type="button";viewTitle.tabIndex=-1;top.append(back,viewTitle);mobile.append(home,top);status.before(mobile);
    let activeView="home", lastMobileButton=null;
    function openMobile(name,focus=false){
        activeView=Object.hasOwn(views,name)?name:"home";
        work.dataset.marketerView=activeView;viewTitle.textContent=views[activeView][0];
        if(focus){
            (activeView==="home"?(lastMobileButton||heading):viewTitle).focus({preventScroll:true});
            window.scrollTo(0,0);
        }
    }
    for(const [name,[title,description,glyph]] of Object.entries(views)){
        if(name==="home")continue;
        const b=el("button","marketer-action"+(name==="register"?" marketer-action-primary":""));b.type="button";b.dataset.marketerAction=name;
        const copy=el("span");copy.append(el("strong",null,title),el("small",null,description));
        const medal=el("span","dash-medal");medal.append(icon(glyph));b.append(medal,copy);
        b.addEventListener("click",()=>{lastMobileButton=b;openMobile(name,true);});grid.append(b);
    }
    back.addEventListener("click",()=>openMobile("home",true));
    const dedication=document.body.dataset.dedicated;
    const nav=el("nav","role-local-nav");nav.hidden=true;
    nav.setAttribute("aria-label","بخش‌های پنل");
    status.before(nav);
    const ownerPages={home:"داشبورد",bookings:"رزروها و فاکتور",menu:"مدیریت منو",tables:"میزها و ساعت‌کاری",
        discounts:"تخفیف‌ها",branches:"پرونده‌های شعبه",settlements:"تسویه و اعلان"};
    const marketerPages={home:"داشبورد",register:"ثبت کافه",cafes:"کافه‌های معرفی‌شده",earnings:"درآمد و تسویه"};
    let navRole=null;
    const readView=()=>location.hash.slice(1);
    function navigate(){
        if(!navRole)return;
        const pages=navRole==="Owner"?ownerPages:marketerPages;
        const view=Object.hasOwn(pages,readView())?readView():"home";
        for(const a of nav.querySelectorAll("a[data-view]")){
            if(a.dataset.view===view)a.setAttribute("aria-current","page");else a.removeAttribute("aria-current");
        }
        if(navRole==="Marketer"){openMobile(view);return;}
        work.dataset.ownerView=view;
        for(const section of work.querySelectorAll("[data-owner-section]"))
            section.hidden=section.dataset.ownerSection!==view;
    }
    function navigation(v){
        navRole=dedication&&(v?.role==="Owner"||v?.role==="Marketer")?v.role:null;
        nav.hidden=!navRole;
        if(!navRole){nav.replaceChildren();delete work.dataset.ownerView;return;}
        const pages=navRole==="Owner"?ownerPages:marketerPages;
        const links=Object.entries(pages).map(([key,title])=>{
            const a=el("a",null,title);a.href="#"+key;a.dataset.view=key;
            a.addEventListener("click",()=>window.scrollTo(0,0));return a;
        });
        if(v.growthEnabled){
            const growth=el("a",null,navRole==="Owner"?"باشگاه، تبلیغ و گزارش":"پاداش و گزارش تکمیلی");
            growth.href="/growth-v2.html?panel="+dedication;links.push(growth);
        }
        nav.replaceChildren(...links);navigate();
    }
    window.addEventListener("hashchange",navigate);
    function barPanel(title,description,entries,format=number){
        const p=panel(title,description), box=el("div","dash-bars");
        const values=entries.map(x=>Math.max(0,Number(x[1])||0));
        const max=Math.max(1,...values);
        entries.forEach(([label,,tone],i)=>{
            const r=el("div","dash-bar-entry");
            const svg=vector("svg",{viewBox:"0 0 100 8",preserveAspectRatio:"none","aria-hidden":"true"});
            svg.append(vector("rect",{x:0,y:0,width:100,height:8,rx:2,class:"dash-bar-track"}));
            if(values[i])svg.append(vector("rect",{x:100-values[i]/max*100,y:0,width:values[i]/max*100,height:8,rx:2,class:"dash-bar-fill "+(tone||"")}));
            r.append(el("span",null,label),el("strong",null,format(values[i])),svg);box.append(r);
        });
        p.append(box);return p;
    }
    const ownerOverview=el("div","dash-results");
    document.addEventListener("kafe:owner-workspace",e=>{
        if(!e.detail){ownerOverview.replaceChildren();return;}
        if(navRole!=="Owner")return;
        const d=e.detail, b=d.bookings||[], seats=d.seats||[], menu=d.menu||[], ss=d.settlements||[];
        const count=(arr,test)=>arr.filter(test).length;
        const arrival=count(b,x=>x.state==="Arrived"), confirmed=count(b,x=>x.state==="Confirmed");
        const totalSeats=seats.reduce((n,x)=>n+(Number(x.seats)||0),0), online=seats.reduce((n,x)=>n+(Number(x.onlineSeats)||0),0);
        const pending=ss.filter(x=>["Queued","Sent","Unknown"].includes(x.state)).reduce((n,x)=>n+(Number(x.amountRial)||0),0);
        const paid=ss.filter(x=>x.state==="Paid").reduce((n,x)=>n+(Number(x.amountRial)||0),0);
        const failed=ss.filter(x=>x.state==="Failed").reduce((n,x)=>n+(Number(x.amountRial)||0),0);
        const shown=d.branchName||"شعبهٔ انتخاب‌شده";
        const kpis=el("div","dash-kpis"), graph=el("div","dash-grid");
        kpis.append(card("clock","رزروهای قطعی",number(confirmed),"در فهرست همین شعبه"),card("ok","حضور ثبت‌شده",number(arrival),"در فهرست همین شعبه"),
            card("shops","صندلی آنلاین",number(online),"از "+number(totalSeats)+" صندلی"),card("money","تسویه‌های در جریان",money(pending),"از ۲۵ رکورد اخیر؛ نه واریزی بانکی"));
        graph.append(barPanel("وضعیت رزرو و فاکتور","تا ۳۰ رزرو یا مراجعه در "+shown,[["رزرو قطعی",confirmed],["حضور ثبت‌شده",arrival,"alt"],["فاکتور صادرشده",count(b,x=>!!x.invoiceState),"wait"]]),
            barPanel("تسویه‌های شعبه","تا ۲۵ رکورد اخیر · بدون واریز بانکی",[["در جریان",pending,"wait"],["تأییدشده",paid,"alt"],["ناموفق",failed,"issue"]],money),
            barPanel("آمادگی منو و میز","براساس فهرست فعلی شعبه",[["آیتم منتشرشده",count(menu,x=>x.published),"alt"],["آیتم پنهان",count(menu,x=>!x.published),"wait"],["میزهای ثبت‌شده",seats.length]]));
        ownerOverview.replaceChildren(kpis,graph);
    });

    let current=null, days=30, request=0;
    const titles={Marketer:["داشبورد بازاریابی","کافه‌های معرفی‌شده، وضعیت تأیید و درآمدت را یکجا ببین."],Owner:["مدیریت کافه","شعبه‌ها و تخفیف‌هایت را مرور کن و سریع به کارهای امروز برس."],Manager:["مرکز مدیریت","درخواست‌های تایید و پیشنهادهای منتظر بررسی را سریع پیدا کن."]};
    const progress={Accepted:["تأیید شده","ok"],Pending:["در انتظار","wait"],Rejected:["رد شده","stop"],NeedsCorrection:["نیازمند اصلاح","stop"],ChangesRequested:["نیازمند اصلاح","stop"]};
    const statusFor=s=>progress[s]||["در حال بررسی","wait"];
    function badge(value){const [label,cls]=statusFor(value);return el("span","dash-badge dash-"+cls,label);}
    function hero(role){
        const area=el("header","dash-hero"), left=el("div","dash-hero-text"), mark=el("span","dash-hero-badge","پنل کافه‌یاب");
        left.append(mark,el("h2",null,titles[role][0]),el("p",null,titles[role][1]));
        const quick=el("nav","dash-jumps");quick.setAttribute("aria-label","دسترسی سریع");
        if(role==="Marketer")quick.append(jump("branch-register","ثبت کافه"),jump("offer-draft","پیشنهاد تخفیف"),jump("commission-workspace","پورسانت شعبه"));
        if(role==="Owner")quick.append(jump("owner-menu-list","منو"),jump("owner-seats","میزها"),jump("owner-settlements","تسویه‌ها"));
        if(role==="Manager")quick.append(jump("offer-list","درخواست‌ها"),jump("manager-report","گزارش‌ها"),jump("manager-offer-rules","سقف تخفیف"));
        area.append(left,quick);return area;
    }
    function operational(view){
        const branches=view.branches||[], offers=branches.flatMap(b=>b.offers||[]);
        const stats=el("div","dash-kpis");
        stats.append(card("shops","شعبه‌ها",number(branches.length),"در محدودهٔ دسترسی تو"),
            card("ok","تأییدشده‌ها",number(branches.filter(b=>b.business==="Accepted").length),"تأیید کسب‌وکار"),
            card("clock","نیازمند پیگیری",number(branches.filter(b=>b.business!=="Accepted"&&b.business!=="Rejected").length),"شعبه‌های در حال بررسی"),
            card("tag",view.role==="Manager"?"تخفیف‌های آمادهٔ بررسی":"تخفیف‌های تأییدشده",
                number(offers.filter(o=>!o.stopped && (view.role==="Manager" ? o.owner==="Accepted"&&o.manager==="Pending":o.manager==="Accepted")).length),"تعداد پیشنهادها"));
        return stats;
    }
    function revenueChart(data,items){
        const p=panel("روند درآمد","پورسانت ثبت‌شده به تفکیک زمان؛ نه واریزی بانکی.");
        if(!data.financial?.enabled){
            p.append(el("p","dash-empty","گزارش مالی در این نسخه فعال نیست."));return p;
        }
        if(!data.financial?.earnedRial){p.append(el("p","dash-empty","در این بازه هنوز درآمدی ثبت نشده."));return p;}
        const points=Array.isArray(data.series)?data.series.filter(x=>Number.isFinite(Date.parse(x.fromUtc))&&Number.isFinite(x.earnedRial)):[];
        if(!points.length){p.append(el("p","dash-empty","ریز نمودار برای این بازه در دسترس نیست."));return p;}
        const n=points.length,buckets=points.map(x=>Math.max(0,x.earnedRial));
        const max=Math.max(1,...buckets), width=620,height=170, unit=(width-22)/n;
        const g=vector("svg",{viewBox:"0 0 620 170",class:"dash-revenue-svg","aria-hidden":"true"});
        for(const y of [15,48,82,115,148])g.append(vector("path",{d:"M10 "+y+" H610",class:"dash-gridline"}));
        buckets.forEach((v,i)=>{
            const h=Math.max(1,Math.round(v/max*131)), x=11+i*unit+unit*.25;
            const r=vector("rect",{x,y:148-h,width:unit*.5,height:h,rx:Math.min(7,h/2),class:i%2?"dash-bar dash-bar-alt":"dash-bar"});
            const tip=vector("title",{});tip.textContent=dayLabel.format(new Date(points[i].fromUtc))+"، "+money(v);r.append(tip);g.append(r);
        });
        const legend=el("ol","dash-chart-labels");
        buckets.forEach((v,i)=>{const li=el("li");li.append(el("span",null,dayLabel.format(new Date(points[i].fromUtc))),el("strong",null,money(v)));legend.append(li);});
        p.append(g,legend);return p;
    }
    function settlementsPanel(items){
        const p=panel("جزئیات پورسانت","تاریخ‌ها بر اساس وقت ایران هستند. پرداخت شبیه‌سازی‌شده، واریز واقعی نیست.");
        if(!items.length){p.append(el("p","dash-empty","تراکنشی برای این بازه ثبت نشده."));return p;}
        const region=el("div","dash-settlement-scroll");
        region.tabIndex=0;
        region.setAttribute("role","region");
        region.setAttribute("aria-label","جدول پورسانت، قابل پیمایش");
        const table=el("table","dash-settlement-table");
        table.append(el("caption","sr-only","ریز پورسانت بازاریاب"));
        const columns=table.createTHead().insertRow();
        for(const label of ["شعبه","زمان ثبت","مبلغ","وضعیت"]){
            const th=el("th",null,label);th.scope="col";columns.append(th);
        }
        const body=table.createTBody();
        const kinds={pending:"در انتظار",under_review:"در حال بررسی",failed:"ناموفق",simulated_paid:"تسویه بدون واریز بانکی"};
        for(const row of items){
            const r=body.insertRow(), name=el("th",null,row.branchName), at=Date.parse(row.earnedAtUtc);
            name.scope="row";r.append(name,el("td",null,Number.isFinite(at)?dates.format(new Date(at)):"تاریخ ثبت نشده"),
                el("td","dash-settle-value",money(row.amountRial)),el("td",null,kinds[row.status]||"در حال بررسی"));
        }
        region.append(table);p.append(region);return p;
    }
    async function stats(host, view, serial){
        const range=el("div","dash-range"), select=el("select","dash-select");
        select.setAttribute("aria-label","بازهٔ زمانی درآمد");
        for(const v of [7,30,90]){const opt=el("option",null,number(v)+" روز گذشته");opt.value=v;opt.selected=v===days;select.append(opt);}
        const results=el("div","dash-results");results.setAttribute("aria-live","polite");range.append(el("strong",null,"گزارش عملکرد"),select);host.append(range,results);
        const load=async()=>{
            const gen=++request;
            results.setAttribute("aria-busy","true");
            results.replaceChildren(el("p","dash-empty","در حال خواندن گزارش…"));
            try {
                const r=await fetch("/api/discovery/ops/marketer-insights?days="+days,{cache:"no-store"});
                if(!r.ok)throw Error();
                const data=await r.json();if(gen!==request||serial!==current)return;
                const f=data.financial||{}, entries=Array.isArray(data.settlements)?data.settlements:[];
                const kpis=el("div","dash-kpis"), visual=el("div","dash-grid");
                kpis.append(card("shops","کافه‌های معرفی‌شده",number(data.introducedCount),"همهٔ معرفی‌های تو"),card("ok","کافه‌های تأییدشده",number(data.approvedIntroducedCount),"از میان معرفی‌های تو"),
                    card("money","پورسانت ثبت‌شده",f.enabled?money(f.earnedRial):"—","در بازهٔ انتخابی"),
                    card("clock","تسویه‌نشده",f.enabled?money(f.pendingRial):"—","با واریزی واقعی یکی نیست"));
                const chart=revenueChart(data,entries);chart.classList.add("dash-earnings-pane");visual.append(chart,barPanel("وضعیت معرفی‌ها","از همهٔ کافه‌هایی که معرفی کرده‌ای",[["همهٔ معرفی‌ها",data.introducedCount],["تأییدشده",data.approvedIntroducedCount,"alt"],["تأییدنشده",Math.max(0,(data.introducedCount||0)-(data.approvedIntroducedCount||0)),"wait"]]));
                const summary=settlementsPanel(entries);summary.classList.add("dash-earnings-pane","dash-detail-only");
                if(f.enabled)summary.append(el("p","dash-caption","تسویه بدون واریز بانکی: "+money(f.simulatedPaidRial)+" · واریز بانکی: غیرفعال"));
                results.setAttribute("aria-busy","false");results.replaceChildren(kpis,visual,summary);document.dispatchEvent(new CustomEvent("kafe:ops-insights",{detail:data}));
            } catch {
                if(gen!==request||serial!==current)return;
                const failure=el("div","dash-load-error"), retry=el("button","secondary","تلاش دوباره");
                retry.type="button";retry.addEventListener("click",()=>{select.focus();load();});
                failure.append(el("p","dash-empty","گزارش درآمد دریافت نشد. آمار شعبه‌ها از پنل فعلی خوانده شده است."),retry);
                results.setAttribute("aria-busy","false");results.replaceChildren(operational(view),failure);document.dispatchEvent(new CustomEvent("kafe:ops-insights",{detail:null}));
            }
        };
        select.addEventListener("change",()=>{days=Number(select.value);load();});
        await load();
    }
    document.addEventListener("kafe:ops-session",event=>{
        const v=event.detail;current={};++request;ownerOverview.replaceChildren();navigation(v);
        const role=v?.role;if(!Object.hasOwn(titles,role)){delete work.dataset.marketerView;activeView="home";lastMobileButton=null;mount.hidden=true;mount.replaceChildren();return;}
        mount.hidden=false;mount.dataset.role=role;mount.replaceChildren(hero(role));
        if(role==="Marketer"){openMobile(activeView);stats(mount,v,current);}else{delete work.dataset.marketerView;activeView="home";lastMobileButton=null;mount.append(role==="Owner"&&dedication?ownerOverview:operational(v));}
    });
})();