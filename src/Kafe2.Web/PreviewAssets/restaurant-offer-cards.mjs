const guid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const utc = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|\+00:00)$/;
const digits = new Intl.NumberFormat('fa-IR');
const percent = new Intl.NumberFormat('fa-IR',{maximumFractionDigits:2});
const nonzero = /^[0-9a-f-]*[1-9a-f]/i;
const cleanLabel = /^[^\p{Cc}\u202A-\u202E\u2066-\u2069]{1,160}$/u;
const integerBetween = (i,min,max) => Number.isSafeInteger(i) && i>=min && i<=max;
export function makeOfferCards(payload, timeZone) {
    if (!payload || !['options','nothing_verified','clarify'].includes(payload.state) ||
        typeof payload.checkedAtUtc !== 'string' || !utc.test(payload.checkedAtUtc) ||
        !Array.isArray(payload.offers) || payload.offers.length>6 ||
        (payload.state==='options') !== (payload.offers.length>0)) return null;
    const checked = Date.parse(payload.checkedAtUtc);
    if (!Number.isFinite(checked) || typeof timeZone !== 'string' || !timeZone) return null;
    let date;
    try {
        date = new Intl.DateTimeFormat('fa-IR',{dateStyle:'medium',timeStyle:'short',timeZone});
    } catch { return null; }
    const seen = new Set();
    const cards=[];
    for(const fact of payload.offers) {
        if (!fact || typeof fact.branchId !== 'string' || typeof fact.offerId !== 'string' ||
            !guid.test(fact.branchId) || !nonzero.test(fact.branchId) || !guid.test(fact.offerId) || !nonzero.test(fact.offerId) ||
            typeof fact.branchName !== 'string' || !cleanLabel.test(fact.branchName) || !fact.branchName.trim() ||
            !integerBetween(fact.discountBasisPoints,1000,9999) ||
            !integerBetween(fact.indicativeRial,1,1_000_000_000) ||
            typeof fact.startsUtc !== 'string' || !utc.test(fact.startsUtc)) return null;
        const id=fact.offerId.toLowerCase();
        if(seen.has(id)) return null;
        seen.add(id);
        const starts=Date.parse(fact.startsUtc);
        if (!Number.isFinite(starts) || starts<=checked) return null;
        const toman=Math.floor(fact.indicativeRial/10), remainder=fact.indicativeRial%10;
        const price=(toman?digits.format(toman)+' تومان':'')+
            (remainder?(toman?' و ':'')+digits.format(remainder)+' ریال':'');
        cards.push(Object.freeze({
            offerId:id, branchId:fact.branchId.toLowerCase(), title:fact.branchName,
            startsLabel:date.format(starts), indicativePrice:price.trim(),
            discountLabel:percent.format(fact.discountBasisPoints/100)+'٪',
            capacityLabel:'در زمان بررسی، برای تعداد نفرات درخواستی میز پیدا شد.',
            disclaimer:'قیمت برآوردی است. ظرفیت و مبلغ نهایی را قبل از پرداخت دوباره بررسی کنید.'
        }));
    }
    return Object.freeze({state:payload.state, checkedLabel:date.format(checked), cards:Object.freeze(cards)});
}
