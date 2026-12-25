const messages = {
    400: "مقادیر فرم را بررسی کنید.",
    401: "نشست پایان یافته است. دوباره وارد شوید.",
    403: "درخواست مجاز نیست. صفحه را بازخوانی کنید.",
    404: "به این شعبه دسترسی ندارید. شعبه را دوباره انتخاب کنید.",
    409: "این نام در شعبه ثبت شده است. نام دیگری انتخاب کنید."
};

function element(tag, text) {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    return node;
}

function editor(title, action, fields, send, menu) {
    const details = element("details");
    const form = element("form");
    form.setAttribute("aria-label", title);
    form.noValidate = true;
    const notice = element("p");
    notice.setAttribute("role", "status");
    const submit = element("button", action);
    submit.type = "submit";
    details.append(element("summary", title), form);
    if (menu) form.append(element("p", "پیش‌نویس برای مشتری نمایش داده نمی‌شود."));
    const inputs = fields.map(([name, caption, limit, min, unit]) => {
        const input = element("input");
        input.id = "owner-" + name;
        input.name = name;
        input.required = name !== "ingredients";
        const label = element("label", caption);
        label.htmlFor = input.id;
        if (min === undefined) input.maxLength = limit;
        else {
            input.inputMode = unit === "toman" ? "decimal" : "numeric";
            input.dir = "ltr";
            input.maxLength = unit === "toman" ? 16 : 10;
        }
        input.addEventListener("input", () => input.removeAttribute("aria-invalid"));
        form.append(label, input);
        return {input, caption, limit, min, unit};
    });
    form.append(submit, notice);
    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (submit.disabled) return;
        const body = {};
        for (const {input, caption, limit, min, unit} of inputs) {
            let value = input.value.trim();
            if (min !== undefined) {
                value = value.replace(/[۰-۹٠-٩]/g, digit => String(digit.charCodeAt(0) & 15));
                if (unit === "toman") {
                    // UI uses toman; preserve every whole rial exactly and reject excess precision.
                    const match = /^(\d+)(?:[.٫](\d))?$/.exec(value);
                    value = match && match[1].length <= 9
                        ? Number(match[1]) * 10 + Number(match[2] || "0") : NaN;
                } else value = /^\d+$/.test(value) ? Number(value) : NaN;
            }
            const max = input.name === "onlineSeats" ? body.seats : limit;
            if (min === undefined ? input.required && !value : !Number.isInteger(value) || value < min || value > max) {
                input.setAttribute("aria-invalid", "true");
                notice.textContent = min === undefined ? caption + " را وارد کنید." :
                    unit === "toman" ? caption + " باید بین " + (min/10).toLocaleString("fa-IR") + " و " + (max/10).toLocaleString("fa-IR") + " تومان، حداکثر با یک رقم اعشار باشد." :
                    caption + " باید عدد صحیح بین " + min.toLocaleString("fa-IR") + " و " + max.toLocaleString("fa-IR") + " باشد.";
                input.focus();
                return;
            }
            body[input.name] = value;
        }
        submit.disabled = true;
        inputs.forEach(({input}) => input.readOnly = true);
        notice.textContent = "در حال ذخیره…";
        try {
            const response = await send(body);
            if (!response.ok) {
                notice.textContent = messages[response.status] || "ذخیره تأیید نشد. وضعیت را بررسی کنید.";
                return;
            }
            const saved = await response.json();
            if (menu ? !saved.itemId || saved.published !== false : !saved.seatId) throw Error();
            notice.textContent = menu ? "پیش‌نویس «" + body.title + "» ذخیره شد و منتشر نشده است." :
                "میز «" + body.label + "» ثبت شد.";
            form.reset();
        } catch {
            notice.textContent = "نتیجهٔ ذخیره مشخص نیست. پیش از تلاش دوباره وضعیت را بررسی کنید.";
        } finally {
            inputs.forEach(({input}) => input.readOnly = false);
            submit.disabled = false;
        }
    });
    return details;
}

function restaurantPlan(branchId) {
    const details = element("details");
    const host = element("div");
    let dispose, loading = false;
    details.append(element("summary", "پلان سالن‌های رستوران"), host);
    details.addEventListener("toggle", async () => {
        if (!details.open) {
            dispose?.();
            return;
        }
        if (loading) return;
        loading = true;
        host.textContent = "در حال آماده‌سازی پلان…";
        try {
            const module = await import("/ui13-owner-plan-readonly.js");
            if (!details.isConnected || !details.open) return;
            dispose = () => module.unmountOwnerRestaurantPlan(host);
            void module.mountOwnerRestaurantHallPicker(host, {branchId});
        } catch {
            if (details.isConnected && details.open) host.textContent = "بارگذاری پلان ممکن نشد. دوباره این بخش را باز کنید.";
        } finally {
            loading = false;
        }
    });
    return {details, dispose: () => dispose?.()};
}

function settlementView(info,branchId){
    const details=element("details"),button=element("button","نمایش یا تازه‌سازی تسویه‌ها"),status=element("p"),list=element("ul");
    button.type="button";button.className="secondary";status.setAttribute("role","status");status.setAttribute("aria-live","polite");
    details.dataset.ownerSettlementView="true";list.setAttribute("aria-label","سوابق تسویه ثبت‌شده این شعبه");
    details.append(element("summary","وضعیت تسویه‌های شعبه"),element("p","وضعیت و مبلغ ثبت‌شده در سامانه؛ این فهرست تأیید انتقال بانکی یا زمان قطعی پرداخت نیست."),button,status,list);
    const branchText=info.textContent,states=Object.freeze({queued:"در صف",sent:"ارسال‌شده (ثبت سامانه)",unknown:"نامشخص",paid:"پرداخت‌شده (ثبت سامانه)",failed:"ناموفق"});
    const dates=new Intl.DateTimeFormat("fa-IR",{dateStyle:"short",timeStyle:"short",timeZone:"Asia/Tehran"}),numbers=new Intl.NumberFormat("fa-IR");
    const options=Object.freeze({method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"});
    const api="/ui13/organization/owner",endpoint=api+"/branches/"+encodeURIComponent(branchId)+"/settlements";
    let revision=0,controller=null,disposed=false,invalidated=false;
    const validDate=value=>{
        if(typeof value!=="string")return false;
        const m=/^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d{1,7})?Z$/.exec(value);
        if(!m||m[0]!==value)return false;
        const [year,month,day,hour,minute,second]=m.slice(1).map(Number),leap=year%4===0&&(year%100!==0||year%400===0);
        const days=[31,leap?29:28,31,30,31,30,31,31,30,31,30,31];
        return year>0&&month>=1&&month<=12&&day>=1&&day<=days[month-1]&&hour<24&&minute<60&&second<60&&Number.isFinite(Date.parse(value));
    };
    // Session summaries use DateTimeOffset with explicit UTC offset. Normalize only +00:00 for validation.
    const sessionDate=value=>typeof value==="string"&&validDate(value.replace(/\+00:00$/,"Z"));
    function sessionStamp(value){
        if(!value||!sessionDate(value.lastSuccessfulLoginUtc)||!Array.isArray(value.sessions)||!value.sessions.every(x=>x&&typeof x.isCurrent==="boolean"))return null;
        const current=value.sessions.filter(x=>x.isCurrent);
        return current.length===1&&sessionDate(current[0].issuedUtc)&&sessionDate(current[0].expiresUtc)&&Date.parse(current[0].expiresUtc)>Date.parse(current[0].issuedUtc)
            ?JSON.stringify([current[0].issuedUtc,current[0].expiresUtc,value.lastSuccessfulLoginUtc]):null;
    }
    const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&Object.keys(value).length===keys.length&&keys.every(k=>Object.hasOwn(value,k));
    function validPage(value){
        if(!exact(value,["branchId","items","hasMore"])||typeof value.branchId!=="string"||value.branchId.toLowerCase()!==branchId.toLowerCase()||
            !Array.isArray(value.items)||value.items.length>25||typeof value.hasMore!=="boolean"||value.hasMore&&value.items.length!==25)return false;
        let previous=Infinity;
        for(const row of value.items){
            if(!exact(row,["state","amountRial","eligibleUtc","confirmedUtc"])||!Object.hasOwn(states,row.state)||typeof row.amountRial!=="string"||
                !/^[1-9]\d{0,18}$/.test(row.amountRial)||BigInt(row.amountRial)>9223372036854775807n||!validDate(row.eligibleUtc)||
                (row.state==="paid"?(!validDate(row.confirmedUtc)||Date.parse(row.confirmedUtc)<Date.parse(row.eligibleUtc)):row.confirmedUtc!==null)||
                Date.parse(row.eligibleUtc)>previous)return false;
            previous=Date.parse(row.eligibleUtc);
        }
        return true;
    }
    function toman(rial){const amount=BigInt(rial),fraction=amount%10n;return numbers.format(amount/10n)+(fraction?"٫"+numbers.format(fraction):"")+" تومان";}
    function clear(){revision++;controller?.abort();controller=null;list.replaceChildren();status.textContent="";button.disabled=invalidated;}
    function block(message){clear();invalidated=true;button.disabled=true;status.textContent=message;}
    const validContext=()=>!disposed&&!invalidated&&details.isConnected&&details.open&&!document.hidden&&document.body.dataset.role==="owner"&&document.body.dataset.ownerSettlements==="true"&&info.textContent===branchText&&document.getElementById("portal-account")?.hidden===false;
    async function load(){
        if(!validContext()||button.disabled)return;
        clear();const ticket=revision,abort=new AbortController();controller=abort;button.disabled=true;status.textContent="در حال خواندن تسویه‌ها…";
        const current=()=>ticket===revision&&controller===abort&&validContext();
        const get=path=>fetch(path,{...options,signal:abort.signal});
        async function stamp(){const r=await get(api+"/sessions");if(!current()||r.status!==200||r.redirected)return null;return sessionStamp(await r.json());}
        try{
            const before=await stamp();if(!current())return;if(before===null){block("نشست تأیید نشد؛ شعبه را دوباره انتخاب کنید.");return;}
            const r=await get(endpoint);if(!current())return;
            if(r.status===401||r.status===403||r.status===404){block("دسترسی به تسویه‌های این شعبه تأیید نشد؛ شعبه را دوباره انتخاب کنید.");return;}
            if(r.status===503){status.textContent="تسویه‌ها فعلاً در دسترس نیستند.";return;}
            if(r.status!==200||r.redirected)throw Error();
            const value=await r.json();if(!current())return;if(!validPage(value))throw Error();
            if(await stamp()!==before){if(current())block("نشست تغییر کرد؛ شعبه را دوباره انتخاب کنید.");return;}
            if(!current())return;
            const showDate=value=>{const time=element("time",dates.format(new Date(value)));time.dateTime=value;return time;};
            list.replaceChildren(...value.items.map(row=>{
                const li=element("li"),amount=element("strong",toman(row.amountRial));
                li.append(amount," · "+states[row.state],element("br"),"واجد شرایط از: ",showDate(row.eligibleUtc));
                if(row.confirmedUtc)li.append(element("br"),"زمان مشاهدهٔ تأیید (ثبت سامانه): ",showDate(row.confirmedUtc));
                return li;
            }));
            status.textContent=value.items.length?"تعداد موارد نمایش‌داده‌شده: "+numbers.format(value.items.length)+(value.hasMore?"؛ فقط ۲۵ مورد اخیر.":""):"تسویه‌ای برای نمایش ثبت نشده است.";
        }catch(e){if(current()&&e?.name!=="AbortError")status.textContent="دریافت تسویه‌ها ممکن نشد؛ دوباره تلاش کنید.";}
        finally{if(current()){controller=null;button.disabled=false;}}
    }
    button.addEventListener("click",()=>void load());details.addEventListener("toggle",()=>{if(!details.open)clear();});
    const hidden=()=>{if(document.hidden)clear();};
    const invalidate=()=>{clear();invalidated=true;button.disabled=true;};
    const sessionButtons=[document.getElementById("portal-logout"),document.getElementById("portal-revoke")].filter(Boolean);
    sessionButtons.forEach(node=>node.addEventListener("click",invalidate,{capture:true}));
    window.addEventListener("pagehide",clear);document.addEventListener("visibilitychange",hidden);
    return {details,dispose(){disposed=true;clear();sessionButtons.forEach(node=>node.removeEventListener("click",invalidate,{capture:true}));window.removeEventListener("pagehide",clear);document.removeEventListener("visibilitychange",hidden);}};
}

export function mount(info, id, post) {
    const panel = element("div");
    panel.dir = "rtl";
    const path = "/branches/" + encodeURIComponent(id);
    panel.append(editor("افزودن میز", "ثبت میز", [
        ["label", "نام میز", 80], ["seats", "ظرفیت کل", 100, 1], ["onlineSeats", "ظرفیت رزرو آنلاین", 100, 0],
        ["minutes", "مدت حضور (دقیقه)", 240, 15], ["minimumRial", "حداقل خرید (تومان)", 1000000000, 0, "toman"]
    ], body => post(path + "/seats", body), false),
    editor("افزودن آیتم منو", "ذخیره پیش‌نویس", [
        ["category", "دسته", 120], ["title", "نام آیتم", 100], ["size", "اندازه", 60],
        ["priceRial", "قیمت (تومان)", 1000000000, 10, "toman"], ["preparation", "زمان آماده‌سازی (دقیقه)", 180, 0],
        ["stock", "موجودی", 100000, 0], ["ingredients", "مواد اولیه (اختیاری)", 300]
    ], body => post(path + "/menu-drafts", body), true));
    panel.append(menuPublication(path + '/menu-publication', post));
    panel.append(tableBlocks(path + '/table-blocks', post));
    panel.append(ownerOffer(path + "/offers", post));
    const plan = restaurantPlan(id);
    panel.append(plan.details);
    const settlement=document.body.dataset.role==="owner"&&document.body.dataset.ownerSettlements==="true"?settlementView(info,id):null;
    if(settlement)panel.append(settlement.details);
    info.after(panel);
    let today,calendar;
    const branchText=info.textContent;
    if(document.body.dataset.role==="owner"&&document.body.dataset.ownerTodayReservations==="true")
        void import("/ui13-owner-today-reservations.js").then(module=>{
            if(panel.isConnected&&info.textContent===branchText&&document.getElementById("portal-account")?.hidden===false){
                today=module.makeOwnerTodayReservations(info,id);
                panel.append(today.details);
            }
        }).catch(()=>{});
    if(document.body.dataset.role==="owner"&&document.body.dataset.ownerReservationCalendar==="true")
        void import("/ui13-owner-reservation-calendar.js").then(module=>{
            if(panel.isConnected&&info.textContent===branchText&&document.body.dataset.role==="owner"&&document.body.dataset.ownerReservationCalendar==="true"&&document.getElementById("portal-account")?.hidden===false){
                calendar=module.makeOwnerReservationCalendar(info,id);
                panel.append(calendar.details);
            }
        }).catch(()=>{});
    // The portal replaces the status text on branch changes and logout.
    const cleanup = new MutationObserver(() => { plan.dispose(); settlement?.dispose(); today?.dispose(); calendar?.dispose(); panel.remove(); cleanup.disconnect(); });
    cleanup.observe(info, {childList:true});
}

function ownerOffer(path, post) {
    const panel = element("details"), form = element("form"), status = element("p");
    const hint = element("p"), send = element("button", "ثبت و ارسال برای بررسی مدیر");
    send.disabled = true;
    status.setAttribute("role", "status");
    panel.append(element("summary", "ارسال تخفیف"), hint, form, status);
    const fields = {};
    for (const [name, label, type] of [
        ["percent","درصد تخفیف","number"], ["first","از تاریخ (میلادی)","date"],
        ["last","تا تاریخ (میلادی)","date"], ["start","ساعت شروع محلی","time"],
        ["end","ساعت پایان محلی","time"], ["quota","ظرفیت هر بازه","number"]]) {
        const input = fields[name] = element("input");
        input.id = "owner-offer-" + name;
        input.type = type;
        input.required = true;
        const caption = element("label", label);
        caption.htmlFor = input.id;
        form.append(caption, input);
    }
    fields.percent.max = "100";
    fields.percent.step = "0.01";
    fields.quota.min = "1";
    form.append(send);
    let loading = false;
    const validMinimum = value => typeof value === "number" && Number.isFinite(value) && value >= 0.01 && value <= 100 && Math.round(value * 100) / 100 === value;
    const validReceipt = value => value && typeof value === "object" && Object.keys(value).length === 1 &&
        typeof value.id === "string" && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value.id) &&
        value.id !== "00000000-0000-0000-0000-000000000000";
    function applyMinimum(minimumPercent) {
        if (!validMinimum(minimumPercent)) throw Error();
        fields.percent.min = String(minimumPercent);
        hint.textContent = "حداقل تخفیف " + minimumPercent.toLocaleString("fa-IR") + "٪ است. ثبت تخفیف تا ۱۰۰٪ مجاز است؛ پیشنهاد ۱۰۰٪ تا آماده شدن رزرو رایگان منتشر نمی‌شود.";
    }
    panel.addEventListener("toggle", async () => {
        if (!panel.open || loading || fields.percent.min) return;
        loading = true;
        hint.textContent = "در حال دریافت حداقل تخفیف…";
        try {
            const r = await fetch("/ui13/organization/owner" + path, {cache:"no-store"});
            if (!r.ok) throw Error();
            const {minimumPercent} = await r.json();
            if (!panel.isConnected) return;
            applyMinimum(minimumPercent);
            send.disabled = false;
        } catch { hint.textContent = "حداقل تخفیف دریافت نشد. بخش را ببندید و دوباره باز کنید."; }
        finally { loading = false; }
    });
    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (send.disabled || !panel.isConnected || !panel.open || !fields.percent.min || !form.checkValidity()) return;
        send.disabled = true;
        status.textContent = "در حال ارسال…";
        const body = Object.fromEntries(Object.entries(fields).map(([k,v]) =>
            [k, v.type === "number" ? v.valueAsNumber : v.type === "time" ? v.value + ":00" : v.value]));
        for (const field of Object.values(fields)) field.disabled = true;
        try {
            const r = await post(path, body);
            if (!panel.isConnected) return;
            if (r.status === 400) {
                // The authoritative locked floor may have changed since GET. Keep entered values.
                try {
                    const prior = fields.percent.min;
                    const change = await r.json();
                    if (!panel.isConnected) return;
                    if (!change || Object.keys(change).length !== 1) throw Error();
                    applyMinimum(change.minimumPercent);
                    status.textContent = prior !== fields.percent.min ? "کف تخفیف تغییر کرده است. مقدار تازه را بررسی و دوباره ارسال کنید." : messages[400];
                } catch {
                    if (!panel.isConnected) return;
                    fields.percent.removeAttribute("min");
                    hint.textContent = "کف تخفیف تأیید نشد. بخش را ببندید و دوباره باز کنید.";
                    status.textContent = "ارسال تأیید نشد؛ مقادیر فرم حفظ شد.";
                }
                return;
            }
            if (!r.ok) { status.textContent = messages[r.status] || "ارسال تأیید نشد."; return; }
            if (r.status !== 200 || !validReceipt(await r.json())) throw Error();
            if (!panel.isConnected) return;
            form.reset();
            status.textContent = body.percent === 100
                ? "تخفیف ۱۰۰٪ ثبت شد و در انتظار بررسی مدیر است؛ هنوز منتشر نشده و تا آماده شدن رزرو رایگان قابل انتشار نیست."
                : "تخفیف در انتظار بررسی مدیر است.";
        } catch { if (panel.isConnected) status.textContent = "نتیجهٔ ارسال مشخص نیست. پیش از ارسال دوباره پیگیری کنید."; }
        finally {
            if (panel.isConnected) {
                for (const field of Object.values(fields)) field.disabled = false;
                send.disabled = !fields.percent.min;
            }
        }
    });
    return panel;
}

function tableBlocks(path, post) {
    const section = element("details");
    const form = element("form");
    form.setAttribute("aria-label", "مسدود کردن میز");
    const notice = element("p"), list = element("ul");
    notice.setAttribute("role", "status");
    section.append(element("summary", "زمان‌های غیرفعال میز"),
        element("p", "ساعت محلی شعبه را انتخاب کنید. در این بازه رزرو جدید ممکن نیست. رزروهای قبلی تغییر نمی‌کنند."),
        list, form, notice);
    function field(tag, key, text) {
        const input = element(tag), label = element("label", text);
        input.id = label.htmlFor = "block-" + key;
        input.required = true;
        if (tag === "input") input.type = "time";
        form.append(label, input);
        return input;
    }
    const seat = field("select", "seat", "میز");
    const day = field("select", "day", "روز");
    const start = field("input", "start", "شروع");
    const end = field("input", "end", "پایان");
    const save = element("button", "ثبت زمان غیرفعال");
    save.type = "submit";
    form.append(save);
    const date = value => new Date(value.slice(0,10)+"T00:00:00Z").toLocaleDateString("fa-IR",
        {weekday:"long", month:"long", day:"numeric", timeZone:"UTC"});
    let busy = false;
    async function load(saved = false) {
        busy = true;
        form.hidden = true;
        list.replaceChildren();
        notice.textContent = "در حال دریافت برنامه…";
        try {
            const response = await fetch("/ui13/organization/owner"+path, {cache:"no-store"});
            if (!response.ok) throw Error(messages[response.status]);
            const data = await response.json();
            seat.replaceChildren(...data.seats.map(x => new Option(x.label, x.id)));
            day.replaceChildren(...data.days.map(x => new Option(date(x), x)));
            for (const x of data.closures) {
                const name = data.seats.find(s => s.id === x.seatResourceId)?.label ?? "همهٔ میزها";
                list.append(element("li", name+" · "+date(x.start)+" "+x.start.slice(11,16)+" تا "+date(x.end)+" "+x.end.slice(11,16)));
            }
            if (data.truncated) list.append(element("li", "فقط ۱۰۰ بازهٔ اول نمایش داده شده است."));
            form.hidden = !data.seats.length;
            notice.textContent = form.hidden ? "ابتدا یک میز ثبت کنید و این بخش را دوباره باز کنید." :
                saved ? "زمان غیرفعال ثبت شد." : "";
        } catch (e) {
            notice.textContent = (saved ? "ثبت شد. " : "") + (Object.values(messages).includes(e.message) ? e.message :
                "برنامه دریافت نشد. این بخش را دوباره باز کنید.");
        } finally { busy = false; }
    }
    section.addEventListener("toggle", () => { if (section.open && !busy) load(); });
    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (busy) return;
        if (end.value <= start.value) {
            notice.textContent = "پایان باید پس از شروع و در همان روز باشد.";
            end.focus();
            return;
        }
        busy = true;
        save.disabled = true;
        notice.textContent = "در حال ثبت…";
        try {
            const r = await post(path, {seatId:seat.value, day:day.value, start:start.value+":00", end:end.value+":00"});
            if (r.ok) { form.reset(); await load(true); }
            else notice.textContent = r.status === 409 ? "این زمان با رزرو، آماده‌سازی یا بازهٔ دیگری تداخل دارد." :
                r.status === 400 ? "یک بازهٔ آینده در همان روز انتخاب کنید." : messages[r.status] || "ثبت تأیید نشد.";
        } catch { notice.textContent = "نتیجه مشخص نیست. برنامه را دوباره بررسی کنید."; }
        finally { busy = false; save.disabled = false; }
    });
    return section;
}

function menuPublication(path, post) {
    const panel = element("details"), list = element("ul"), notice = element("p");
    notice.setAttribute("role", "status");
    const refresh = element("button", "بازخوانی منو");
    refresh.type = "button";
    panel.append(element("summary", "مدیریت انتشار منو"), notice, list, refresh);
    const pending = "انتشار پس از تأیید شعبه و موقعیت آن ممکن است.";
    let busy = false;
    async function load() {
        if (busy) return;
        busy = refresh.disabled = true;
        list.replaceChildren();
        notice.textContent = "در حال دریافت منو…";
        try {
            const response = await fetch("/ui13/organization/owner" + path, {cache:"no-store"});
            if (!response.ok) {
                notice.textContent = messages[response.status] || "دریافت منو ممکن نیست.";
                return;
            }
            const data = await response.json();
            const menuReadiness=data.items.length&&data.items.every(item=>item.isActive===false)
                ? (data.truncated===true
                    ?"در آیتم‌های نمایش‌داده‌شده مورد فعالی نیست؛ دربارهٔ سایر آیتم‌ها نمی‌توان نتیجه گرفت."
                    :data.truncated===false?"در فهرست ثبت‌شدهٔ این شعبه هیچ آیتم فعالی گزارش نشده است.":"")
                : data.items.some(item=>item.isActive===true)?"فعال بودن آیتم به‌تنهایی موجودی یا امکان خرید را تأیید نمی‌کند.":"";
            notice.textContent = [data.isPublic ? "" : pending,
                data.items.length ? "" : "ابتدا یک آیتم منو ثبت کنید.",
                data.truncated ? "۱۰۰ آیتم اول نمایش داده شده است." : "",menuReadiness].filter(Boolean).join(" ");
            for (const item of data.items) {
                const row = element("li"), state = element("p"), button = element("button");
                button.type = "button";
                function render() {
                    state.textContent = item.name + " · " + (item.isActive ?
                        (data.isPublic ? "فعال در منو" : "فعال در شعبهٔ غیرعمومی") : "پیش‌نویس");
                    button.textContent = (item.isActive ? "توقف انتشار " : "انتشار ") + item.name;
                    button.disabled = !item.isActive && !data.isPublic;
                }
                render();
                button.addEventListener("click", async () => {
                    if (busy) return;
                    busy = refresh.disabled = true;
                    button.setAttribute("aria-disabled", "true");
                    notice.textContent = "در حال ثبت…";
                    const publish = !item.isActive;
                    try {
                        const r = await post(path + "/" + encodeURIComponent(item.id), {publish});
                        if (r.status === 409) {
                            notice.textContent = (await r.json()).reason === "branch" ? pending :
                                "نام، دسته، اندازه و قیمت معتبر آیتم را بررسی کنید.";
                        } else if (!r.ok) {
                            notice.textContent = messages[r.status] || "تغییر تأیید نشد.";
                        } else {
                            if ((await r.json()).active !== publish) throw Error();
                            item.isActive = publish;
                            render();
                            notice.textContent = publish ? "آیتم در منو فعال شد." : "انتشار آیتم متوقف شد.";
                        }
                    } catch { notice.textContent = "نتیجه مشخص نیست. منو را بازخوانی کنید."; }
                    finally {
                        button.removeAttribute("aria-disabled");
                        busy = refresh.disabled = false;
                    }
                });
                row.append(state, button);
                list.append(row);
            }
        } catch { notice.textContent = "دریافت منو ممکن نیست. دوباره تلاش کنید."; }
        finally { busy = refresh.disabled = false; }
    }
    refresh.addEventListener("click", load);
    panel.addEventListener("toggle", () => { if (panel.open) load(); });
    return panel;
}
