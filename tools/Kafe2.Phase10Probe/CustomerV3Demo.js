"use strict";
const by=id=>document.getElementById(id);
const rial=new Intl.NumberFormat("fa-IR");
const time=new Intl.DateTimeFormat("fa-IR",{timeZone:"Asia/Tehran",dateStyle:"medium",timeStyle:"short"});
let ticket, consent, invite, orderKey;
async function api(url, method="GET", body, key){
 const headers={};
 if(ticket)headers.Authorization="Bearer "+ticket.token;
 if(body!==undefined)headers["Content-Type"]="application/json";
 if(key)headers["Idempotency-Key"]=key;
 const r=await fetch(url,{method,headers,body:body===undefined?undefined:JSON.stringify(body),cache:"no-store"});
 if(!r.ok){
  const messages={401:"نشست آزمایشی معتبر نیست. صفحه را تازه کنید.",404:"این دعوت برای حساب شما وجود ندارد.",409:"دعوت دیگر قابل پذیرش نیست یا یک سفارش فعال دارد.",422:"درخواست در حال حاضر قابل انجام نیست."};
  throw new Error(messages[r.status]??"ارتباط با دموی محلی برقرار نشد.");
 }
 return r.json();
}
function renderConsent(){
 by("location").textContent=consent.isAllowed?"اجازه ثبت شده است.":"اجازه داده نشده است.";
 by("toggle").textContent=consent.isAllowed?"لغو اجازه":"ثبت اجازه";
}
async function run(){
 ticket=await api("/demo/session","POST");
 const [notices,preference]=await Promise.all([api("/api/v1/me/restaurant-invitations"),api("/api/v1/me/location-consent")]);
 invite=notices[0];consent=preference;
 if(invite){
  by("inviteInfo").textContent=time.format(new Date(invite.startsUtc))+" · میز "+rial.format(invite.partySize)+" نفره · اعتبار بسته: "+rial.format(8000000)+" ریال";
  const name="kafe2-demo-order-"+invite.invitationId;
  orderKey=sessionStorage.getItem(name)??crypto.randomUUID();sessionStorage.setItem(name,orderKey);
  by("accept").disabled=false;
 }else by("inviteInfo").textContent="فعلاً دعوت فعالی برای این حساب نیست.";
 renderConsent();
 by("toggle").disabled=false;
}
by("accept").addEventListener("click",async()=>{
 const b=by("accept");b.disabled=true;by("status").textContent="";
 try{
  const result=await api("/api/v1/me/restaurant-invitations/"+invite.invitationId+"/accept","POST",
   {offerId:ticket.offer,preferredCreditRial:8000000,walletRequestedRial:0},orderKey);
  by("order").textContent="سفارش آزمایشی ایجاد شد. مبلغ نهایی: "+rial.format(result.payableRial)+" ریال. هیچ وجهی پرداخت نشد.";
  by("order").hidden=false;b.textContent="بررسی دوبارهٔ همین سفارش";
 }catch(e){by("status").textContent=e.message;}
 finally{b.disabled=false;}
});
by("toggle").addEventListener("click",async()=>{
 const b=by("toggle");b.disabled=true;by("status").textContent="";
 try{
  consent=await api("/api/v1/me/location-consent","PUT",
   {expectedRevision:consent.revision,shownPolicyRevision:consent.policyRevision,isAllowed:!consent.isAllowed},crypto.randomUUID());
  renderConsent();
 }catch(e){
  by("status").textContent=e.message;
  try{consent=await api("/api/v1/me/location-consent");renderConsent();}catch{}
 }finally{b.disabled=false;}
});
run().catch(e=>{by("status").textContent=e.message;});
