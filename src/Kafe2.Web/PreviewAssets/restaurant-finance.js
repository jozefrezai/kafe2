const get=id=>document.getElementById(id);
const form=get('finance-filter'), {year,month,scope}=form.elements;
const months=['فروردین','اردیبهشت','خرداد','تیر','مرداد','شهریور','مهر','آبان','آذر','دی','بهمن','اسفند'];
months.forEach((name,index)=>month.add(new Option(name,String(index+1))));
const number=new Intl.NumberFormat('fa-IR');
function money(value){
  if(value===null)return 'در این دامنه در دسترس نیست';
  const valueInt=BigInt(value), absolute=valueInt<0n?-valueInt:valueInt;
  return (valueInt<0n?'منفی ':'')+number.format(absolute/10n)+' تومان'+(absolute%10n?' و '+number.format(absolute%10n)+' ریال':'');
}
const line=(group,label,value)=>{
  const dt=document.createElement('dt'),dd=document.createElement('dd');
  dt.textContent=label;dd.textContent=value;group.append(dt,dd);
};
function comparison(id,fields,report){
  const element=get(id);element.replaceChildren();
  for(const [key,label] of fields){
    line(element,label+'، ماه انتخابی',money(report.current[key]));
    line(element,label+'، ماه قبل',money(report.previous[key]));
  }
}
let inFlight=false, activeReport=null, detailRevision=0;
const detailButton=get('finance-detail-button'), center=get('finance-center');
const dateFormat=new Intl.DateTimeFormat('fa-IR-u-ca-persian',{dateStyle:'short',timeStyle:'short',timeZone:'UTC'});
detailButton.addEventListener('click',async ()=>{
  if(!activeReport)return;
  const nonce=++detailRevision, report=activeReport;
  const parameters=new URLSearchParams({scope:report.platform?'platform':'branch',year:report.year,month:report.month,view:'documents'});
  if(center.value)parameters.set('center',center.value);
  const status=get('finance-detail-status'), list=get('finance-detail-list');
  detailButton.disabled=true;list.replaceChildren();status.textContent='در حال دریافت ریز سندها…';
  try {
    const response=await fetch('/restaurant-finance/data?'+parameters,{cache:'no-store',credentials:'same-origin'});
    if(!response.ok)throw Error();
    const detail=await response.json();
    if(nonce!==detailRevision)return;
    for(const entry of detail.rows){
      const row=document.createElement('li');
      const reference=document.createElement('bdi');reference.textContent=entry.documentId;
      const itemKind=['','درآمد','هزینه','ردیف بانکی'][entry.kind];
      row.append((entry.source==='manual'?'دستی، ':'دفتر، ')+itemKind+'، '+dateFormat.format(new Date(entry.occurredUtc))+
        '، '+(entry.centerName??'بدون مرکز هزینه')+'، '+(entry.categoryName??'بدون دسته')+'، '+money(entry.signedRial)+'، سند ',
        reference,'، ردیف '+number.format(entry.lineNumber));
      list.append(row);
    }
    status.textContent=detail.rows.length?(detail.truncated?'۸۰ ردیف اخیر نمایش داده شده است.':'ریز سندها آماده‌اند.'):'سندی برای این ماه ثبت نشده است.';
  }catch{if(nonce===detailRevision)status.textContent='ریز سندها دریافت نشد.';}
  finally{if(nonce===detailRevision)detailButton.disabled=false;}
});
async function load(initial=false){
  if(inFlight)return;
  inFlight=true;form.querySelector('button').disabled=true;
  activeReport=null;detailRevision++;detailButton.disabled=false;
  get('finance-detail-status').textContent='';get('finance-detail-list').replaceChildren();
  get('finance-report').hidden=true;get('finance-status').textContent='در حال دریافت گزارش…';
  try {
    const params=new URLSearchParams(initial?{}:{year:year.value,month:month.value,scope:scope.value});
    const response=await fetch('/restaurant-finance/data?'+params,{cache:'no-store',credentials:'same-origin'});
    if(!response.ok)throw Error();
    const report=await response.json();
    year.value=report.year;month.value=report.month;scope.value=report.platform?'platform':'branch';
    get('finance-scope').hidden=!report.canViewPlatform;
    comparison('finance-profit',[['incomeRial','درآمد'],['expenseRial','هزینه'],['profitRial','سود خالص']],report);
    comparison('finance-cash',[['bankInRial','ورودی بانک'],['bankOutRial','خروجی بانک'],['bankNetRial','خالص جریان نقد']],report);
    const platform=get('finance-platform');platform.hidden=!report.platform;
    if(report.platform){
      comparison('finance-liabilities',[['walletLiabilityRial','ماندهٔ کیف پول مشتریان'],['branchLiabilityRial','بدهی به شعبه‌ها'],['orderPrepaymentLiabilityRial','پیش‌دریافت سفارش‌ها']],report);
      const bank=get('finance-reconciliation');bank.replaceChildren();
      line(bank,'ردیف‌های واردشده',number.format(report.reconciliation.importedLines));
      line(bank,'ردیف‌های تطبیق‌شده',number.format(report.reconciliation.matchedLines));
      line(bank,'خالص مبلغ تطبیق‌نیافته',money(report.reconciliation.unmatchedNetRial));
    }else{
      get('finance-liabilities').replaceChildren();get('finance-reconciliation').replaceChildren();
    }
    const list=get('finance-categories');list.replaceChildren();
    for(const category of report.categories){
      const row=document.createElement('li');
      row.textContent=(category.categoryName??'بدون دسته')+'، '+(category.kind===1?'درآمد':'هزینه')+': '+money(category.amountRial);
      list.append(row);
    }
    if(!list.children.length){const empty=document.createElement('li');empty.textContent='حرکت مالی ثبت‌شده‌ای برای این ماه نیست.';list.append(empty);}
    get('finance-status').textContent='گزارش '+months[report.month-1]+' '+number.format(report.year)+' آماده است.';
    center.replaceChildren(new Option('همهٔ مراکز',''));
    for(const entry of report.centers)center.add(new Option(entry.name,entry.id));
    get('finance-center-limit').hidden=!report.centersTruncated;
    const exportParams=new URLSearchParams({scope:report.platform?'platform':'branch',year:report.year,month:report.month});
    get('finance-xlsx').href='/restaurant-finance/data?'+exportParams+'&format=xlsx';
    get('finance-print').href='/restaurant-finance/data?'+exportParams+'&format=print';
    activeReport=report;get('finance-report').hidden=false;
  }catch{get('finance-status').textContent='گزارش دریافت نشد. دوباره تلاش کنید یا وارد حساب مجاز شوید.';}
  finally{inFlight=false;form.querySelector('button').disabled=false;}
}
form.addEventListener('submit',e=>{e.preventDefault();load();});
load(true);
