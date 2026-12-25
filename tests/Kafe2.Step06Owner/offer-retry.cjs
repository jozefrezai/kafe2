const fs=require('node:fs'),assert=require('node:assert/strict'),{chromium}=require('playwright-core');
const path=require("node:path"), root=path.resolve("src/Kafe2.Web/wwwroot");
(async()=>{
const browser=await chromium.launch(process.env.CHROMIUM_PATH?{executablePath:process.env.CHROMIUM_PATH,headless:true,args:['--disable-gpu']}:{channel:'chrome',headless:true});
try {
console.log(browser.version(),process.version,require('playwright-core/package.json').version);
const origin='https://localhost',api='/ui13/organization/owner',branch={id:'11111111-1111-4111-8111-111111111111',name:'Test Cafe'},base=api+'/branches/'+branch.id;
const page=await browser.newPage({serviceWorkers:'block'}),errors=[],posts=[],codes=[503,200,401,403];
let gets=0;
page.on('pageerror',e=>errors.push(e.message));page.setDefaultTimeout(3500);
await page.route('**/*',route=>{
const req=route.request(),u=new URL(req.url()),p=u.pathname;
if(u.origin!==origin)return route.abort();
const reply=o=>route.fulfill(o);
if(req.method()!=='GET'){
 if(req.method()!=='POST'||p!==base+'/offers'){errors.push(p);return reply({status:403})}
 posts.push(req.postDataJSON());
 const status=codes[posts.length-1]||500;
 return reply(status===200?{json:{id:'22222222-2222-4222-8222-222222222222'}}:{status});
}
if(p==='/owner/login')return reply({contentType:'text/html; charset=utf-8',body:fs.readFileSync(path.join(root,'ui13-organization.html'),'utf8').replaceAll('{{roleKey}}','owner').replaceAll('{{role}}','کافه‌دار')});
if(/^\/[\w-]+\.(js|css|svg)$/.test(p)&&fs.existsSync(path.join(root,p.slice(1))))return reply({path:path.join(root,p.slice(1))});
if(p===api+'/sessions')return reply({json:{sessions:[{isCurrent:true,issuedUtc:'2026-01-01',expiresUtc:'2027-01-01'}],lastSuccessfulLoginUtc:'2026-01-01'}});
if(p===api+'/branches')return reply({json:[branch]});
if(p===base)return reply({json:branch});
if(p===base+'/offers')return reply(++gets===1?{status:503}:{json:{minimumPercent:12.75}});
return reply({status:403});
});
await page.goto(origin+'/owner/login');
await page.getByRole('button',{name:branch.name}).click();
const toggle=page.getByText('ارسال تخفیف',{exact:true}),send=page.getByRole('button',{name:'ثبت و ارسال برای بررسی مدیر'}),field=k=>page.locator('#owner-offer-'+k);
await toggle.click();
await page.getByText('حداقل تخفیف دریافت نشد.',{exact:false}).waitFor();
assert(await send.isDisabled());assert.equal(gets,1);
await toggle.click();await toggle.click();
await page.getByText('حداقل تخفیف ۱۲٫۷۵٪ است. ثبت تخفیف تا ۱۰۰٪ مجاز است؛ پیشنهاد ۱۰۰٪ تا آماده شدن رزرو رایگان منتشر نمی‌شود.',{exact:true}).waitFor();
assert.equal(await field('percent').getAttribute('min'),'12.75');assert.equal(gets,2);
const values={percent:'100',first:'2035-01-01',last:'2035-01-02',start:'10:00',end:'11:00',quota:'3'};
async function fill(){for(const [key,v] of Object.entries(values))await field(key).fill(v)}
await fill();await field('percent').fill('12.74');await send.click();
assert(await field('percent').evaluate(e=>e.validity.rangeUnderflow));assert.equal(posts.length,0);
console.log('PASS GET 503 reopen, 12.75 floor visible, 12.74 blocked');
await field('percent').fill('100');
for(const [i,msg] of ['ارسال تأیید نشد.','تخفیف ۱۰۰٪ ثبت شد و در انتظار بررسی مدیر است؛ هنوز منتشر نشده و تا آماده شدن رزرو رایگان قابل انتشار نیست.','نشست پایان یافته است. دوباره وارد شوید.','درخواست مجاز نیست. صفحه را بازخوانی کنید.'].entries()){
 if(i===2)await fill();
 await send.click();await page.getByText(msg,{exact:true}).waitFor();
 await page.waitForTimeout(1000);
 assert.equal(posts.length,i+1);
 assert.deepEqual(posts[i],{...values,percent:100,quota:3,start:'10:00:00',end:'11:00:00'});
 for(const [key,v] of Object.entries(values))assert.equal(await field(key).inputValue(),i===1?'':v);
 assert(await send.isEnabled());console.log('PASS manual POST',codes[i],msg);
}
assert.equal(gets,2);assert.deepEqual(errors,[]);
}finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
