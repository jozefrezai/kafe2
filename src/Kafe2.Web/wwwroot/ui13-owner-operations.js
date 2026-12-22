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
    info.after(panel);
    // The portal replaces the status text on branch changes and logout.
    const cleanup = new MutationObserver(() => { plan.dispose(); panel.remove(); cleanup.disconnect(); });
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
    panel.addEventListener("toggle", async () => {
        if (!panel.open || loading || fields.percent.min) return;
        loading = true;
        hint.textContent = "در حال دریافت حداقل تخفیف…";
        try {
            const r = await fetch("/ui13/organization/owner" + path, {cache:"no-store"});
            if (!r.ok) throw Error();
            const {minimumPercent} = await r.json();
            if (!Number.isFinite(minimumPercent) || minimumPercent <= 0 || minimumPercent > 100) throw Error();
            fields.percent.min = String(minimumPercent);
            hint.textContent = "حداقل تخفیف " + minimumPercent.toLocaleString("fa-IR") + "٪ است. خرید با تخفیف ۱۰۰٪ هنوز پشتیبانی نمی‌شود.";
            send.disabled = false;
        } catch { hint.textContent = "حداقل تخفیف دریافت نشد. بخش را ببندید و دوباره باز کنید."; }
        finally { loading = false; }
    });
    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (send.disabled) return;
        send.disabled = true;
        status.textContent = "در حال ارسال…";
        const body = Object.fromEntries(Object.entries(fields).map(([k,v]) =>
            [k, v.type === "number" ? v.valueAsNumber : v.type === "time" ? v.value + ":00" : v.value]));
        for (const field of Object.values(fields)) field.disabled = true;
        try {
            const r = await post(path, body);
            if (!r.ok) { status.textContent = messages[r.status] || "ارسال تأیید نشد."; return; }
            form.reset();
            status.textContent = "تخفیف در انتظار بررسی مدیر است.";
        } catch { status.textContent = "نتیجهٔ ارسال مشخص نیست. پیش از ارسال دوباره پیگیری کنید."; }
        finally {
            for (const field of Object.values(fields)) field.disabled = false;
            send.disabled = false;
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
            notice.textContent = [data.isPublic ? "" : pending,
                data.items.length ? "" : "ابتدا یک آیتم منو ثبت کنید.",
                data.truncated ? "۱۰۰ آیتم اول نمایش داده شده است." : ""].join(" ").trim();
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
