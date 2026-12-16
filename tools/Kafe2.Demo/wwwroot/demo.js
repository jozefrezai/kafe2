"use strict";
const by = id => document.getElementById(id);
const fa = new Intl.NumberFormat("fa-IR");
const money = rial => fa.format(rial / 10) + " تومان";
let choices = null, selected = null, held = null, pin = null, latest = 0;
async function api(url, data) {
  const response = await fetch(url, data ? { method:"POST", headers:{"Content-Type":"application/json"}, body:JSON.stringify(data) } : {});
  const payload = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(payload.status || "network");
  return payload;
}
function say(s) { by("status").textContent = s; }
function msg(e) {
  const keep = { CapacityUnavailable:"ظرفیت این زمان پر شده. زمان دیگری انتخاب کن.", OfferUnavailable:"پیشنهاد برای این زمان فعال نیست.",
    Awaiting:"پاسخ پرداخت نرسیده است.", network:"رابط آزمایشی پاسخ نداد." };
  return keep[e.message] || "این درخواست در دمو کامل نشد. وضعیت: " + e.message;
}
function text(tag, value) { const el = document.createElement(tag); el.textContent = value; return el; }
async function load() {
  const order = ++latest;
  try {
    const list = await api("/demo/catalog?q=" + encodeURIComponent(by("q").value) + "&near=" + (by("sort").value === "near"));
    if (order !== latest) return;
    choices = list; by("offers").replaceChildren();
    say(list.offers.length ? "کافهٔ نمونه‌ای برای رزرو انتخاب کن." : "کافه‌ای با این نام پیدا نشد.");
    for (const offer of list.offers) {
      const tile = document.createElement("article"); tile.className = "card";
      const reduction = text("span", fa.format(offer.discountBasisPoints / 100) + "٪ تخفیف"); reduction.className = "tag";
      const total = text("p", money(Math.floor(list.nominal * (10000 - offer.discountBasisPoints) / 10000))); total.className = "amount";
      const button = text("button", "انتخاب کافه");
      button.onclick = () => select(offer);
      tile.append(reduction, text("h2", offer.branchName), text("p", offer.address), total, button);
      by("offers").append(tile);
    }
  } catch (e) { if (order === latest) say(msg(e)); }
}
function select(offer) {
  if (held) { say("رزرو آزمایشیِ جاری را تا پایان ادامه بده."); return; }
  selected = offer; by("chosen").textContent = "رزرو " + offer.branchName;
  by("booking").hidden = false; by("slot").replaceChildren();
  choices.slots.filter(s => s.available).forEach(s => {const option = text("option", s.label);option.value = s.id;by("slot").append(option);});
  by("hold").disabled = !by("slot").options.length;
  by("receipt").textContent = "کل بسته را آنلاین می‌پردازی. هیچ پول واقعی جابه‌جا نمی‌شود.";
  by("booking").scrollIntoView({block:"nearest"});
}
by("q").addEventListener("input", load);
by("sort").addEventListener("change", load);
by("hold").onclick = async function () {
  if (!selected || held) return;
  this.disabled = true;
  try {
    held = await api("/demo/checkout", {startKey:crypto.randomUUID(),branchId:selected.branchId,
      offerId:selected.offerId,slot:Number(by("slot").value),guests:Number(by("guests").value)});
    by("receipt").textContent = "نوبت " + held.label + " موقتاً نگه داشته شد. هزینه: " + money(held.totalRial);
    by("pay").hidden = false; by("slot").disabled = true; by("guests").disabled = true;
  } catch (e) { say(msg(e)); this.disabled = false; }
};
by("pay").onclick = async function () {
  if (!held) return; this.disabled = true;
  try {
    const result = await api("/demo/pay", {bookingId:held.bookingId,attemptId:held.attemptId});
    pin = result.pin; by("receipt").textContent = "پرداخت آزمایشی تأیید شد. رزرو قطعی است." + (pin ? " کد حضور: " + pin : "");
    by("arrive").hidden = !pin; say("هیچ پولی از حساب واقعی برداشت نشد.");
  } catch (e) { say(msg(e)); this.disabled = false; }
};
by("arrive").onclick = async function () {
  if (!pin) return; this.disabled = true;
  try {
    const result = await api("/demo/arrive",{bookingId:held.bookingId,pin});
    if (result.status !== "Recorded") throw new Error(result.status);
    by("receipt").textContent = "حضور ثبت شد و کد ورود مصرف شد.";
    say("مسیر رزرو آزمایشی از ابتدا تا حضور کامل شد.");
  } catch (e) { say(msg(e)); this.disabled = false; }
};
load();
