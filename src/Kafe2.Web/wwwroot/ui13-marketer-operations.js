// Mount only after the portal verifies the current session. Dispose on close.
export function mountMarketerOperations(account) {
    if (document.body.dataset.role !== "marketer" || account.hidden) return () => {};
    const create = (tag, text = "") => {
        const node = document.createElement(tag);
        node.textContent = text;
        return node;
    };
    const panel = create("section"), label = create("label", "بازهٔ معرفی شعبه‌ها "),
        period = create("select"), status = create("p"), results = create("ul"),
        caseStates = create("div"), retry = create("button", "تلاش دوباره");
    panel.id = "marketer-operations";
    panel.dir = "rtl";
    panel.lang = "fa";
    status.role = "status";
    retry.type = "button";
    caseStates.id = "marketer-operation-case-states";
    const stateLabels = Object.freeze({
        pending: "در انتظار بررسی", approved: "دارای تأیید مدیر، بدون تعلیق",
        rejected: "رد شده", needsChanges: "نیازمند اصلاح", suspended: "تعلیق شده", unknown: "نامشخص"
    });
    const stateKeys = Object.keys(stateLabels);
    const stateFollowUp = Object.freeze({
        pending: "در انتظار بررسی: نتیجهٔ بررسی پرونده‌ها را پیگیری کنید.",
        approved: "دارای تأیید مدیر: وضعیت فعلی پرونده‌ها را بررسی کنید؛ تأیید به‌تنهایی به معنای انتشار عمومی نیست.",
        rejected: "رد شده: برای اطلاع از علت رد، پیگیری پرونده لازم است.",
        needsChanges: "نیازمند اصلاح: موارد اعلام‌شده برای اصلاح پرونده را پیگیری کنید.",
        suspended: "تعلیق شده: وضعیت تعلیق را پیگیری کنید.",
        unknown: "نامشخص: وضعیت پرونده‌ها نیاز به بررسی دارد؛ گام بعد قطعی نیست."
    });
    const isCount = n => Number.isSafeInteger(n) && n >= 0;
    function validStates(value,total) {
        return value && Object.keys(value).length === stateKeys.length &&
            stateKeys.every(key => Object.hasOwn(value,key) && isCount(value[key])) &&
            stateKeys.reduce((sum,key) => sum + value[key],0) === total;
    }
    function renderStates(group,title,counts) {
        const card=create("section"), heading=create("h4",title), list=create("dl");
        card.dataset.caseScope=group;
        for(const key of stateKeys){
            if(key==="unknown" && counts[key]===0)continue;
            const name=create("dt",stateLabels[key]), value=create("dd",format(counts[key]));
            value.dataset.caseState=key;
            list.append(name,value);
        }
        const guidance=stateKeys.filter(key=>counts[key]>0).map(key=>stateFollowUp[key]);
        const followUp=create("p",guidance.length?"پیگیری این گروه: "+guidance.join(" "):"در این گروه پرونده‌ای برای پیگیری گزارش نشده است.");
        followUp.dataset.caseFollowUp=group;
        card.append(heading,list,followUp);
        return card;
    }
    const days = ["7", "30", "90"];
    const format = n => n.toLocaleString("fa-IR");
    for (const day of days) period.add(new Option(format(Number(day)) + " روز اخیر", day));
    period.value = "30";
    label.append(period);
    panel.append(create("h3", "گزارش فعالیت من"), label, status, results, caseStates, retry,
        create("p", "اطلاعات درآمد و تسویه‌حساب فعلاً در دسترس نیست."));
    account.append(panel);

    let active;
    async function load() {
        active?.abort();
        const request = active = new AbortController();
        results.replaceChildren();caseStates.replaceChildren();
        retry.hidden = true;
        const day = period.value;
        if (!days.includes(day)) {
            status.textContent = "یک بازهٔ معتبر انتخاب کنید.";
            return;
        }
        status.textContent = "در حال دریافت گزارش…";
        try {
            const response = await fetch("/ui13/organization/marketer/operations?days=" + day, {
                signal: request.signal, cache: "no-store", mode: "same-origin", redirect: "error"
            });
            if (request.signal.aborted || account.hidden) return;
            if ([401, 403].includes(response.status)) {
                status.textContent = "به گزارش دسترسی ندارید. دوباره وارد حساب بازاریاب شوید.";
                return;
            }
            if (!response.ok) throw Error();
            const data = await response.json();
            if (request.signal.aborted || account.hidden) return;
            const { introducedCount: total, currentlyApprovedCount: approved } = data.registrations;
            const {assignedCount:assigned,byCaseState:assignments}=data.currentAssignments;
            const introduced=data.registrations.byCaseState;
            if (data.days !== Number(day) || approved > total || ![total, approved, assigned].every(isCount) ||
                !validStates(introduced,total) || !validStates(assignments,assigned) ||
                approved < introduced.approved || approved > introduced.approved + introduced.suspended) throw Error();
            results.append(
                create("li", "شعبه‌هایی که در این بازه معرفی کردم: " + format(total)),
                create("li", "از این تعداد، دارای تأیید مدیر (شامل تعلیق‌شده‌ها): " + format(approved)),
                create("li", "سایر شعبه‌های واگذارشده به من در حال حاضر (مستقل از بازه): " + format(assigned))
            );
            caseStates.append(
                renderStates("introduced","وضعیت فعلی شعبه‌های معرفی‌شده در این بازه",introduced),
                renderStates("assigned","وضعیت فعلی شعبه‌های واگذارشده، مستقل از بازه",assignments),
                create("p","تأیید مدیر به‌تنهایی به معنای نمایش عمومی نیست.")
            );
            status.textContent = total ? "گزارش به‌روز شد." : "در این بازه شعبه‌ای معرفی نکرده‌اید.";
        } catch {
            if (request.signal.aborted || account.hidden) return;
            status.textContent = "دریافت گزارش ممکن نشد.";
            retry.hidden = false;
        }
    }
    period.onchange = retry.onclick = load;
    void load();
    return () => {
        active?.abort();
        panel.remove();
    };
}

// The ordinary portal shows this section only after verifying the marketer's
// session. Keep the widget outside shared portal code and clear it on sign-out.
const marketerAccount = document.getElementById("portal-account");
if (document.body.dataset.role === "marketer" && marketerAccount) {
    let dispose;
    function clear() {
        dispose?.();
        dispose = undefined;
    }
    function sync() {
        if (marketerAccount.hidden) clear();
        else dispose ??= mountMarketerOperations(marketerAccount);
    }
    // hidden can change in either order with module initialization.
    const visibility = new MutationObserver(sync);
    visibility.observe(marketerAccount, { attributes: true, attributeFilter: ["hidden"] });
    window.addEventListener("pagehide", clear);
    window.addEventListener("pageshow", sync);
    sync();
}
