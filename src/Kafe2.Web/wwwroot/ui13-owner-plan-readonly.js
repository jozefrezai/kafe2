// Read-only rendering for the owner's private plan snapshot. This module does not mount itself.
const svgNamespace = "http://www.w3.org/2000/svg";
const idPattern = /^(?!0{8}-0{4}-0{4}-0{4}-0{12}$)[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const isId = x => typeof x === "string" && idPattern.test(x);
const int = (x, min, max) => Number.isInteger(x) && min <= x && x <= max;
const label = x => typeof x === "string" && x.trim().length > 0 && x.length <= 240;
const format = new Intl.NumberFormat("fa-IR");
const active = new WeakMap();

function node(tag, value) {
    const element = document.createElement(tag);
    if (value !== undefined) element.textContent = value;
    return element;
}
function svg(tag, attributes = {}) {
    const element = document.createElementNS(svgNamespace, tag);
    for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, String(value));
    return element;
}
function indexed(items, key, valid) {
    const map = new Map();
    for (const item of items) {
        if (!item || !isId(item[key]) || !valid(item)) throw Error("Invalid plan record");
        const id = item[key].toLowerCase();
        if (map.has(id)) throw Error("Duplicate plan record");
        map.set(id, item);
    }
    return map;
}
function normalize(plan) {
    if (!plan || !label(plan.hallLabel) || !int(plan.latestRevision, 0, 2147483647) ||
        (plan.publishedRevision !== null && !int(plan.publishedRevision, 1, plan.latestRevision)) ||
        (plan.viewingRevision !== null && !int(plan.viewingRevision, 1, plan.latestRevision)) ||
        (plan.viewingRevision === null && plan.placements?.length > 0) ||
        !Array.isArray(plan.floors) || plan.floors.length > 12 ||
        !Array.isArray(plan.inventory) || plan.inventory.length > 200 ||
        !Array.isArray(plan.placements) || plan.placements.length > 200)
        throw Error("Invalid plan structure");
    const floors = indexed(plan.floors, "floorId", f => label(f.label) && int(f.level, -32768, 32767) &&
        (f.widthMm === null && f.heightMm === null ||
            int(f.widthMm, 500, 1000000) && int(f.heightMm, 500, 1000000)));
    const seats = indexed(plan.inventory, "seatId", s => label(s.label) && int(s.capacity, 1, 32767) &&
        int(s.widthMm, 100, 30000) && int(s.depthMm, 100, 30000));
    const placements = new Map();
    const seen = new Set();
    for (const p of plan.placements) {
        if (!p || !isId(p.floorId) || !isId(p.seatId)) throw Error("Invalid placement");
        const floorId = p.floorId.toLowerCase(), seatId = p.seatId.toLowerCase();
        const floor = floors.get(floorId), seat = seats.get(seatId);
        if (!floor || !seat || seen.has(seatId) || !int(p.xMm, 0, floor.widthMm ?? -1) ||
            !int(p.yMm, 0, floor.heightMm ?? -1) || !int(p.rotationDegrees, 0, 359))
            throw Error("Invalid geometry");
        const rad = p.rotationDegrees * Math.PI / 180;
        const dx = (Math.abs(Math.cos(rad)) * seat.widthMm + Math.abs(Math.sin(rad)) * seat.depthMm) / 2;
        const dy = (Math.abs(Math.sin(rad)) * seat.widthMm + Math.abs(Math.cos(rad)) * seat.depthMm) / 2;
        const epsilon = 1e-7;
        if (p.xMm - dx < -epsilon || p.yMm - dy < -epsilon ||
            p.xMm + dx > floor.widthMm + epsilon || p.yMm + dy > floor.heightMm + epsilon)
            throw Error("Out-of-bounds geometry");
        seen.add(seatId);
        if (!placements.has(floorId)) placements.set(floorId, []);
        placements.get(floorId).push({ ...p, seat });
    }
    return { floors, placements };
}
function wrapping(element) {
    element.style.overflowWrap = "anywhere";
    return element;
}
function drawFloor(content, floor, tables) {
    content.replaceChildren();
    if (floor.widthMm === null) {
        content.append(node("p", "ابعاد این طبقه هنوز ثبت نشده است."));
        return;
    }
    const drawing = svg("svg", { viewBox: "0 0 " + floor.widthMm + " " + floor.heightMm, width: "100%", height: 236,
        role: "img", "aria-label": "پلان " + floor.label, preserveAspectRatio: "xMidYMid meet" });
    drawing.dataset.planMap = "";
    drawing.append(svg("rect", { width: floor.widthMm, height: floor.heightMm, fill: "#f0f9ff", stroke: "#0369a1",
        "stroke-width": 2, "vector-effect": "non-scaling-stroke" }));
    const list = node("ul");
    for (const [i, p] of tables.entries()) {
        const description = "میز " + format.format(i + 1) + "، " + p.seat.label + "، " +
            format.format(p.seat.capacity) + " نفر";
        const group = svg("g", { transform: "translate(" + p.xMm + " " + p.yMm + ") rotate(" + p.rotationDegrees + ")" });
        group.dataset.planSeat = "";
        const tooltip = svg("title");
        tooltip.textContent = description;
        group.append(tooltip, svg("rect", { x: -p.seat.widthMm / 2, y: -p.seat.depthMm / 2,
            width: p.seat.widthMm, height: p.seat.depthMm, fill: "#e0f2fe", stroke: "#075985",
            "stroke-width": 1.5, "vector-effect": "non-scaling-stroke" }));
        const number = svg("text", { x: p.xMm, y: p.yMm, "text-anchor": "middle",
            "dominant-baseline": "central", "font-size": Math.max(100, Math.min(p.seat.widthMm, p.seat.depthMm) / 3),
            fill: "#082f49", "aria-hidden": "true" });
        number.textContent = format.format(i + 1);
        drawing.append(group, number);
        list.append(wrapping(node("li", description)));
    }
    content.append(drawing, node("p", "ابعاد طبقه: " + format.format(floor.widthMm / 1000) + " × " +
        format.format(floor.heightMm / 1000) + " متر"));
    if (tables.length) content.append(list);
    else content.append(node("p", "هنوز میزی روی پلان این طبقه قرار نگرفته است."));
}
function render(section, data) {
    const { floors, placements } = normalize(data);
    section.append(wrapping(node("h3", data.hallLabel)));
    section.append(node("p", "این نمایش فقط برای مشاهده است."),
        node("p", "آخرین نسخهٔ ثبت‌شده: " + (data.latestRevision > 0 ? format.format(data.latestRevision) : "ندارد") +
            " | نسخهٔ منتشرشده: " + (data.publishedRevision === null ? "ندارد" : format.format(data.publishedRevision))));
    const version = node("p", data.viewingRevision === null ? "هنوز پلانی برای نمایش ثبت نشده است." :
        data.viewingRevision === data.publishedRevision ? "در حال نمایش نسخهٔ منتشرشده: " + format.format(data.viewingRevision) :
            "در حال نمایش پیش‌نویسِ منتشرنشده: " + format.format(data.viewingRevision));
    version.dataset.planRevision = data.viewingRevision === null ? "empty" :
        data.viewingRevision === data.publishedRevision ? "published" : "draft";
    section.append(version);
    if (!floors.size) {
        section.append(node("p", "برای این سالن هنوز طبقه‌ای ثبت نشده است."));
        return;
    }
    const picker = node("select");
    picker.style.maxWidth = "100%";
    picker.setAttribute("aria-label", "انتخاب طبقه");
    const content = node("div");
    content.dataset.planFloor = "";
    for (const [id, floor] of floors) {
        const option = node("option", floor.label + "، طبقهٔ " + format.format(floor.level));
        option.value = id;
        picker.append(option);
    }
    const floorView = () => drawFloor(content, floors.get(picker.value), placements.get(picker.value) ?? []);
    picker.addEventListener("change", floorView);
    section.append(picker, content);
    floorView();
}
export async function mountOwnerRestaurantPlan(host, { branchId, hallId } = {}) {
    if (!(host instanceof HTMLElement)) throw TypeError("Expected owner-plan host");
    active.get(host)?.abort();
    const controller = new AbortController();
    active.set(host, controller);
    const section = node("section");
    section.lang = "fa";
    section.dir = "rtl";
    section.style.minWidth = "0";
    section.dataset.ownerPlan = "";
    section.setAttribute("aria-label", "پلان سالن رستوران");
    const status = node("p", "در حال دریافت پلان سالن…");
    status.setAttribute("role", "status");
    section.append(status);
    section.setAttribute("aria-busy", "true");
    host.replaceChildren(section);
    try {
        if (!isId(branchId) || !isId(hallId)) throw Error("Explicit branch and hall required");
        const route = "/ui13/organization/owner/branches/" + branchId.toLowerCase() +
            "/halls/" + hallId.toLowerCase() + "/restaurant-plan";
        const response = await fetch(route, { method: "GET", credentials: "same-origin", cache: "no-store",
            redirect: "error", signal: controller.signal, headers: { Accept: "application/json" } });
        if (!response.ok) throw Error("Plan unavailable");
        const data = await response.json();
        if (active.get(host) !== controller) return;
        render(section, data);
        status.textContent = "";
        section.dataset.planState = "ready";
    } catch {
        if (active.get(host) !== controller) return;
        status.textContent = "پلان سالن در دسترس نیست.";
        section.dataset.planState = "error";
    } finally {
        if (active.get(host) === controller) section.setAttribute("aria-busy", "false");
    }
}

export async function mountOwnerRestaurantHallPicker(host, { branchId } = {}) {
    if (!(host instanceof HTMLElement)) throw TypeError("Expected owner-plan host");
    active.get(host)?.abort();
    const controller = new AbortController();
    active.set(host, controller);

    const section = node("section");
    section.lang = "fa";
    section.dir = "rtl";
    section.dataset.ownerHalls = "";
    section.setAttribute("aria-label", "انتخاب سالن رستوران");
    section.setAttribute("aria-busy", "true");
    const status = node("p", "در حال دریافت سالن‌ها…");
    status.setAttribute("role", "status");
    section.append(status);
    host.replaceChildren(section);

    try {
        if (!isId(branchId)) throw Error("Explicit branch required");
        const branch = branchId.toLowerCase();
        const response = await fetch("/ui13/organization/owner/branches/" + branch + "/restaurant-halls", {
            method: "GET", credentials: "same-origin", cache: "no-store", redirect: "error",
            signal: controller.signal, headers: { Accept: "application/json" }
        });
        if (active.get(host) !== controller) return;
        if (response.status === 401) {
            status.textContent = "برای دیدن سالن‌ها دوباره وارد پنل کافه‌دار شوید.";
            section.dataset.hallsState = "unauthorized";
            return;
        }
        if (!response.ok) throw Error("Hall list unavailable");
        const data = await response.json();
        if (active.get(host) !== controller) return;
        if (!Array.isArray(data?.halls) || data.halls.length > 100) throw Error("Invalid hall list");
        const halls = indexed(data.halls, "hallId", h => label(h.label));
        if (!halls.size) {
            status.textContent = "برای این شعبه هنوز سالنی ثبت نشده است.";
            section.dataset.hallsState = "empty";
            return;
        }
        const picker = node("select");
        picker.style.maxWidth = "100%";
        picker.setAttribute("aria-label", "انتخاب سالن");
        const placeholder = node("option", "یک سالن را انتخاب کنید");
        placeholder.value = "";
        picker.append(placeholder);
        for (const [id, hall] of halls) {
            const option = node("option", hall.label);
            option.value = id;
            picker.append(option);
        }
        const plan = node("div");
        controller.signal.addEventListener("abort", () => active.get(plan)?.abort(), { once: true });
        picker.addEventListener("change", () => {
            if (controller.signal.aborted) return;
            if (halls.has(picker.value)) void mountOwnerRestaurantPlan(plan, { branchId: branch, hallId: picker.value });
            else {
                active.get(plan)?.abort();
                active.delete(plan);
                plan.replaceChildren();
            }
        });
        status.textContent = "";
        section.append(picker, plan);
        section.dataset.hallsState = "ready";
    } catch {
        if (active.get(host) !== controller) return;
        status.textContent = "دریافت سالن‌های این شعبه ممکن نشد.";
        section.dataset.hallsState = "error";
    } finally {
        if (active.get(host) === controller) section.setAttribute("aria-busy", "false");
    }
}

export function unmountOwnerRestaurantPlan(host) {
    const controller = active.get(host);
    active.delete(host);
    controller?.abort();
    host.replaceChildren();
}
