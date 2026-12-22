"use strict";
const {chromium}=require("../Kafe2.Step04Reports.Browser/node_modules/playwright-core");
const fs=require("node:fs"),path=require("node:path"),assert=require("node:assert/strict");
const output=process.argv[2];
assert.match(output,/^artifacts\/ui13-step03-b-[a-f0-9]{8}$/);
const root=path.resolve("src/Kafe2.Web/wwwroot");
const origin="http://127.0.0.1:5198";
(async()=>{
const browser=await chromium.launch(process.env.CHROMIUM_PATH ? {executablePath:process.env.CHROMIUM_PATH,headless:true} : {channel:"chrome",headless:true});
let failures=0;
try{
for(const width of [390,1366]){
for(const role of ["customer","admin","marketer","owner"]){
const ctx=await browser.newContext({viewport:{width,height:844},locale:"en-US",serviceWorkers:"block"});
try{
const customer=role==="customer",login=customer?"/login":"/"+role+"/login";
const p=await ctx.newPage();p.setDefaultTimeout(3500);
let recoveryPath;
await ctx.route("**/*",r=>{
 const u=new URL(r.request().url());
 if(u.origin!==origin)return r.abort();
 if(u.pathname===login)return r.fulfill({path:path.join(output,role+".html")});
 if(u.pathname.endsWith("/recover"))recoveryPath=u.pathname;
 if(u.pathname.startsWith("/ui13/"))return r.fulfill({status:401,body:""});
 const file=path.resolve(root,"."+u.pathname);
 if(!file.startsWith(root+path.sep)||!fs.existsSync(file))return r.abort();
 return r.fulfill({path:file});
});
await p.goto(origin+login);await p.locator("form:visible").first().waitFor();
await p.evaluate(()=>document.fonts.ready);
const metrics=await p.evaluate(()=>{
 const story=document.querySelector(".role-story"),auth=document.querySelector(".role-auth");
 const visible=[...document.querySelectorAll("form input:not([type=checkbox]),form button,form label")].filter(x=>x.offsetWidth);
 return {rtl:getComputedStyle(auth).direction,cols:getComputedStyle(story.parentNode).gridTemplateColumns.split(" ").length,
 icon:story.querySelector("img").naturalWidth>0,story:story.innerText.length>10,overflow:document.documentElement.scrollWidth>innerWidth,
 minFont:Math.min(...visible.map(x=>parseFloat(getComputedStyle(x).fontSize))),minHeight:Math.min(...visible.filter(x=>!x.matches("label")).map(x=>x.offsetHeight))};
});
console.log(width,role,JSON.stringify(metrics));
await p.screenshot({path:path.join(output,width+"-"+role+".png"),fullPage:true});
assert.ok(metrics.rtl==="rtl"&&metrics.cols===(width===390?1:2)&&metrics.icon&&metrics.story&&!metrics.overflow&&metrics.minFont>=14&&metrics.minHeight>=40,"layout");
const first=p.locator(customer?"#customer-mobile":"#portal-login");
await p.locator("form:visible button[type=submit]").first().click();
const message=await first.evaluate(x=>x.validationMessage);
assert.match(message,/[\u0600-\u06ff]/,"empty field message not Persian");
if(customer){
 await first.fill("۱۲");await p.locator("#portal-customer-phone button").click();
 await p.locator("#customer-status").filter({hasText:"شماره"}).waitFor();
 assert.match(await p.locator("#portal-customer-phone").innerText(),/پشتیبانی/);
 console.log("PASS UI fixture",width,role,"Persian errors and guidance only");continue;
}
const pwd=p.locator("#portal-password"),toggle=p.locator("#portal-reveal");
await pwd.fill("ui-only");
for(const show of [true,false,true]){
 await toggle.press("Space");
 assert.equal(await pwd.getAttribute("type"),show?"text":"password");
 assert.equal(await toggle.getAttribute("aria-pressed"),String(show));
 assert.equal(await toggle.innerText(),show?"پنهان کردن رمز":"نمایش رمز");
}
await p.locator("#portal-recovery summary").click();
await p.waitForFunction(()=>document.querySelector("#portal-password").type==="password");
assert.ok(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
await p.screenshot({path:path.join(output,width+"-"+role+"-recovery.png"),fullPage:true});
await p.fill("#recovery-login","synthetic");
await p.fill("#recovery-backup","a".repeat(64));await p.fill("#recovery-otp","۱۲۳۴۵۶");await p.fill("#recovery-password","synthetic-ui-only");
await p.click("#recovery-submit");
await p.locator("#portal-status").filter({hasText:"هر دو کد"}).waitFor();
assert.equal(recoveryPath,"/ui13/organization/"+(role==="admin"?"manager":role)+"/recover");
console.log("PASS UI fixture",width,role,"keyboard reveal, hide, recovery role and Persian 401");
}catch(e){failures++;console.log("FAIL",width,role,e.message.slice(0,180))}
finally{await ctx.close()}
}}
}finally{await browser.close()}
if(failures)process.exitCode=1;
})()
