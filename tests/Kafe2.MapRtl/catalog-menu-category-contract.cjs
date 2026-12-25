const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot');
const js=fs.readFileSync(path.join(root,'discovery.js'),'utf8'),html=fs.readFileSync(path.join(root,'index.html'),'utf8'),css=fs.readFileSync(path.join(root,'discovery.css'),'utf8');
function node(text=''){return {hidden:false,value:'',textContent:text,scrollTop:30,attrs:new Map(),events:{},children:[],setAttribute(k,v){this.attrs.set(k,v)},removeAttribute(k){this.attrs.delete(k)},addEventListener(k,fn){this.events[k]=fn},append(child){this.children.push(child)},replaceChildren(...children){this.children=children}};}
const filter=node(),query=node(),status=node(),menu=node(),categories=node(),elements={'catalog-menu-filter':filter,'catalog-menu-query':query,'catalog-menu-status':status,'branch-menu':menu,'catalog-menu-categories':categories};
const start=js.indexOf('// Filter only the public menu rows'),end=js.indexOf('async function branchDetail(offer)',start);
assert.ok(start>=0&&end>start);
const context=vm.createContext({by:id=>elements[id],fa:new Intl.NumberFormat('fa-IR'),el:(tag,text)=>node(text),makeRow:()=>({hidden:false})});
vm.runInContext(js.slice(start,end),context);
const ev=s=>vm.runInContext(s,context);
const has=(name)=>ev('typeof '+name)==='function';
const val=value=>{assert.ok(has('validCatalogCategory'));return ev('validCatalogCategory('+JSON.stringify(value)+')')};
const rows=[{text:'کاپوچینو بزرگ',category:'گرم'},{text:'چای گرم',category:'گرم'},{text:'کاپوچینو سرد',category:'سرد'},{text:'قدیمی',category:undefined},{text:'نوشیدنی',category:''},{text:'تازه',category:'  گرم  '},{text:'لفظی',category:'<img onerror=alert(1)>'}];
function arm(data=rows){ev('resetCatalogMenuFilter()');context.mockRows=data;ev('catalogMenuRows=mockRows.map(x=>({row:makeRow(),text:catalogSearchText(x.text),category:typeof validCatalogCategory==="function"?validCatalogCategory(x.category):null}))');filter.hidden=false;if(has('paintCatalogMenuCategories'))ev('paintCatalogMenuCategories()');query.events.input();}
function names(){return categories.children.map(b=>b.textContent)}
function click(i){assert.ok(categories.children[i]);categories.children[i].events.click()}
function selected(){return categories.children.map(b=>b.attrs.get('aria-pressed'))}
function visible(){return ev('catalogMenuRows.map(x=>x.row.hidden?0:1).join("")')}
function assertNoStorageOrRequests(){const code=js.slice(start,end);assert.ok(!/\bfetch\(|\brequest\(|\b(?:localStorage|sessionStorage)\b/.test(code))}
let passed=0,failed=0;
function check(label,fn){try{fn();passed++;console.log('PASS',label)}catch(e){failed++;console.log('FAIL',label)}}
check('hidden labelled category group precedes the search input',()=>assert.match(html,/<div id="catalog-menu-categories"[^>]*role="group"[^>]*aria-label="[^"]+"[^>]*hidden[^>]*><\/div>\s*<label for="catalog-menu-query"/));
check('strip is horizontally scrollable and min-size bounded',()=>assert.match(css,/#catalog-menu-categories\{[^}]*overflow-x:auto[^}]*min-inline-size:0/));
check('touch target and long labels wrap within strip',()=>{assert.match(css,/#catalog-menu-categories button\{[^}]*min-height:44px[^}]*overflow-wrap:anywhere/)});
check('category validator accepts exact valid UTF-16 length and Persian joiner',()=>{assert.equal(val('ک'.repeat(120)),'ک'.repeat(120));assert.equal(val('نوشیدنی\u200cگرم'),'نوشیدنی\u200cگرم');assert.equal(val('  گرم  '),'  گرم  ')});
check('reject blank, zero-width-only, malformed and oversize values',()=>{for(const v of ['', ' \u200c\u200d ', 4, null, {}, [], 'ک'.repeat(121)])assert.equal(val(v),null)});
check('reject control/bidi overrides while literal markup stays literal',()=>{for(const v of ['گرم\u0000','گرم\u202e','گرم\u2066','گرم\u0085'])assert.equal(val(v),null);assert.equal(val('<img onerror=alert(1)>'),'<img onerror=alert(1)>')});
check('first seen exact keys; one duplicate, one distinct whitespace key, and no fabricated category',()=>{arm();assert.deepEqual(names(),['همه اقلام','گرم','سرد','  گرم  ','<img onerror=alert(1)>']);assert.equal(categories.hidden,false);assert.equal(visible(),'1111111')});
check('aria pressed All and all chips control the current list',()=>{arm();assert.deepEqual(selected(),['true','false','false','false','false']);assert.ok(categories.children.every(b=>b.type==='button'&&b.attrs.get('aria-controls')==='branch-menu'))});
check('select category preserves original relative order and excludes uncategorized rows only while filtered',()=>{arm();click(1);assert.equal(visible(),'1100000');assert.deepEqual(selected(),['false','true','false','false','false']);click(2);assert.equal(visible(),'0010000');click(0);assert.equal(visible(),'1111111')});
check('combined category and old normalized name/size search',()=>{arm();query.value='كاپوچينو';query.events.input();click(1);assert.equal(visible(),'1000000');assert.equal(query.value,'كاپوچينو');click(2);assert.equal(visible(),'0010000');click(0);assert.equal(visible(),'1010000')});
check('category name alone does not change existing item search semantics',()=>{arm([{text:'قهوه بزرگ',category:'دسته جدا'}]);query.value='دسته جدا';query.events.input();assert.equal(visible(),'0')});
check('zero matches disarm menu focus, clear search restores filtered focus',()=>{arm();click(1);query.value='یافت نمی‌شود';query.events.input();assert.equal(visible(),'0000000');assert.ok(!menu.attrs.has('tabindex'));assert.equal(categories.hidden,false);query.value='';query.events.input();assert.equal(visible(),'1100000');assert.equal(menu.attrs.get('tabindex'),'0')});
check('new category scrolls same list to its beginning',()=>{arm();menu.scrollTop=50;click(1);assert.equal(menu.scrollTop,0)});
check('single valid category has truthful choice and uncategorized row in All',()=>{arm([{text:'اول',category:'گرم'},{text:'دوم',category:undefined}]);assert.deepEqual(names(),['همه اقلام','گرم']);click(1);assert.equal(visible(),'10');click(0);assert.equal(visible(),'11')});
check('legacy five-field rows and invalid category data hide strip but retain rows and original text search',()=>{arm([{text:'اول'},{text:'دوم',category:4},{text:'سوم',category:' '}]);assert.equal(categories.hidden,true);assert.equal(names().length,0);assert.equal(visible(),'111');query.value='دوم';query.events.input();assert.equal(visible(),'010')});
check('empty result hides all choices',()=>{arm([]);assert.equal(categories.hidden,true);assert.deepEqual(names(),[])});
check('reset drops stale selection, rows and chips; detached button cannot select new branch',()=>{arm();click(2);const old=categories.children[2];ev('resetCatalogMenuFilter()');assert.equal(categories.hidden,true);assert.equal(names().length,0);assert.equal(query.value,'');arm([{text:'جدید',category:'غذا'},{text:'بدون دسته'}]);old.events.click();assert.deepEqual(names(),['همه اقلام','غذا']);assert.deepEqual(selected(),['true','false']);assert.equal(visible(),'11')});
check('normal category only; preview row iteration unchanged',()=>{assert.match(js,/if\(normalCatalog\)catalogMenuRows\.push\(\{row,text:catalogSearchText\(x\.name\+" "\+\(x\.size\?\?""\)\),category:validCatalogCategory\(x\.categoryName\)\}\);/);assert.match(js,/if\(normalCatalog&&catalogMenuRows\.length\)\{catalogMenuFilter\.hidden=false;paintCatalogMenuCategories\(\);applyCatalogMenuFilter\(\);\}/)});
check('filter code uses existing rendered rows only; no endpoint or storage',assertNoStorageOrRequests);
console.log(JSON.stringify({passed,failed}));process.exitCode=failed?1:0;
