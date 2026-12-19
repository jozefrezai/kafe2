import {makeInvitationClock} from '/restaurant-wait-invitation-clock.mjs';

const panel = document.querySelector('#wait-panel');
const form = document.querySelector('#wait-form');
const status = document.querySelector('#wait-status');
const submit = document.querySelector('#wait-submit');
const party = document.querySelector('#wait-party');
const endpoint = '/customer-plan/wait';
let attempt;
let busy = false;
let current;
const view = document.querySelector('#wait-current');
const withdraw = document.querySelector('#wait-withdraw');
const confirm = document.querySelector('#wait-confirm');
const integer = new Intl.NumberFormat('fa-IR');
const messages = {
    invalid: 'بازهٔ زمانی یا تعداد نفرات را بررسی کنید.',
    not_available: 'این بازه برای ورود به صف در دسترس نیست.',
    already_waiting: 'شما از قبل در صف این رستوران هستید.',
    full: 'صف این رستوران پر است. بعداً دوباره بررسی کنید.',
    changed_request: 'اطلاعات درخواست تغییر کرده است. دوباره ثبت کنید.'
};
const invitationPanel = document.querySelector('#wait-invitation');
const invitationVisit = document.querySelector('#wait-invitation-visit');
const invitationStatus = document.querySelector('#wait-invitation-status');
const invitationTimer = document.querySelector('#wait-invitation-timer');
const refresh = document.querySelector('#wait-invitation-refresh');
const twoDigits = new Intl.NumberFormat('fa-IR',{minimumIntegerDigits:2,useGrouping:false});
let timer;
let initSequence = 0;
function showInvitation(invitation,zone,sent,arrived) {
    clearInterval(timer);
    invitationTimer.hidden = true;
    invitationPanel.hidden = !invitation;
    if (!invitation) return;
    const date = new Intl.DateTimeFormat('fa-IR',{dateStyle:'medium',timeStyle:'short',timeZone:zone});
    invitationVisit.textContent = 'زمان مراجعه: ' + date.format(new Date(invitation.startsUtc));
    const deadline = makeInvitationClock(invitation.serverUtc,invitation.expiresUtc,sent,arrived);
    if (!deadline) {
        invitationStatus.textContent = 'مهلت دعوت تأیید نشد. وضعیت را دوباره بررسی کنید.';
        return;
    }
    function render() {
        const left = invitation.mayStartPayment ? deadline.remainingSeconds(performance.now()) : 0;
        invitationTimer.hidden = left <= 0;
        if (left <= 0) {
            clearInterval(timer);
            invitationStatus.textContent = 'مهلت شروع پرداخت گذشته است. اگر پرداخت را آغاز کرده‌اید، وضعیت آن را در سفارش‌ها بررسی کنید.';
            return false;
        }
        invitationTimer.textContent = 'زمان باقی‌مانده: '+integer.format(Math.floor(left/60))+' دقیقه و '+twoDigits.format(left%60)+' ثانیه';
        return true;
    }
    invitationStatus.textContent = 'برای تکمیل رزرو، پرداخت باید تأیید شود. دعوت به‌تنهایی رزرو قطعی نیست.';
    if(render()) timer = setInterval(render,250);
}
refresh.addEventListener('click',()=> { if(!busy) void init(); });
document.addEventListener('visibilitychange',()=> {
    if(!document.hidden && !panel.hidden && !busy) void init();
});
async function init() {
    const sequence = ++initSequence;
    const sent = performance.now();
    try {
        const response = await fetch(endpoint, {cache:'no-store'});
        if (sequence !== initSequence) return;
        if (!response.ok) {
            showInvitation(null);
            if(response.status === 404) panel.hidden = true;
            return;
        }
        const options = await response.json();
        if (sequence !== initSequence) return;
        const arrived = performance.now();
        if (!Number.isInteger(options.maximumParty) || options.maximumParty < 1) return;
        party.max = String(options.maximumParty);
        party.value = String(Math.min(2,options.maximumParty));
        panel.hidden = false;
        current = options.waiting;
        view.hidden = !current;
        form.hidden = !options.signedIn || !!current;
        if (!options.signedIn) status.textContent = 'برای ورود به صف ابتدا وارد حساب مشتری شوید.';
        if (current) {
            document.querySelector('#wait-position').textContent = current.position == null ? 'در انتظار تکمیل دعوت' : integer.format(current.position);
            document.querySelector('#wait-current-party').textContent = integer.format(current.partySize);
            const date = new Intl.DateTimeFormat('fa-IR',{dateStyle:'medium',timeStyle:'short',timeZone:options.timeZoneId});
            document.querySelector('#wait-window').textContent = date.formatRange(new Date(current.windowStartUtc),new Date(current.windowEndUtc));
            withdraw.hidden = current.position == null;
        }
        showInvitation(options.invitation,options.timeZoneId,sent,arrived);
    } catch {
        if(sequence === initSequence && !invitationPanel.hidden)
            invitationStatus.textContent = 'بررسی دوباره ممکن نشد. زمان اعلام‌شده تمدید نشده است.';
    }
}
form.addEventListener('submit',async event => {
    event.preventDefault();
    if (busy) return;
    const fields = Object.fromEntries(new FormData(form));
    const data = {partySize:Number(fields.partySize),fromLocal:fields.fromLocal,toLocal:fields.toLocal};
    if (data.fromLocal >= data.toLocal) {
        status.textContent = messages.invalid;
        return;
    }
    const key = JSON.stringify(data);
    if (attempt?.key !== key) attempt = {key,id:crypto.randomUUID()};
    busy = true;
    submit.disabled = true;
    status.textContent = 'در حال ثبت…';
    try {
        const response = await fetch(endpoint,{
            method:'POST',headers:{'Content-Type':'application/json'},
            body:JSON.stringify({...data,requestKey:attempt.id})
        });
        if (response.status === 401) {
            form.hidden = true;
            status.textContent = 'نشست شما پایان یافته است. دوباره وارد حساب مشتری شوید.';
            return;
        }
        if (response.status === 404) {
            form.hidden = true;
            status.textContent = 'صف این رستوران در دسترس نیست.';
            return;
        }
        const body = await response.json();
        if (response.ok && (body.status === 'joined' || body.status === 'replayed')) {
            form.hidden = true;
            status.textContent = 'درخواست ورود به صف ثبت شد. هنوز رزروی انجام نشده و هزینه‌ای پرداخت نکرده‌اید.';
            await init();
            if (body.status === 'replayed' && !current) status.textContent = 'این درخواست قبلاً ثبت شده، اما دیگر در صف فعال نیست.';
            return;
        }
        if (body.code === 'changed_request') attempt = undefined;
        status.textContent = Object.hasOwn(messages,body.code) ? messages[body.code] : 'ثبت تأیید نشد. دوباره تلاش کنید.';
    } catch {
        status.textContent = 'ثبت تأیید نشد. دوباره تلاش کنید.';
    } finally {
        busy = false;
        submit.disabled = false;
    }
});
withdraw.addEventListener('click',() => {
    if (busy || !current?.position) return;
    confirm.returnValue = 'keep';
    confirm.showModal();
});
confirm.addEventListener('close',async () => {
    if (confirm.returnValue !== 'withdraw' || busy || !current) return;
    busy = true;
    withdraw.disabled = true;
    try {
        const response = await fetch(endpoint+'/withdraw',{
            method:'POST',headers:{'Content-Type':'application/json'},
            body:JSON.stringify({entryId:current.entryId})
        });
        if (response.status === 204) {
            attempt = undefined;
            current = undefined;
            view.hidden = true;
            status.textContent = 'از صف خارج شدید.';
        } else if (response.status === 409) {
            status.textContent = 'وضعیت صف تغییر کرده است. اطلاعات تازه را بررسی کنید.';
        } else if (response.status !== 401) {
            status.textContent = 'خروج از صف تأیید نشد. دوباره تلاش کنید.';
        }
        await init();
    } catch {
        status.textContent = 'خروج از صف تأیید نشد. دوباره تلاش کنید.';
    } finally {
        busy = false;
        withdraw.disabled = false;
    }
});
void init();
