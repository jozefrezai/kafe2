const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const root=path.resolve(__dirname,'../../src/Kafe2.Web/wwwroot');
const js=fs.readFileSync(path.join(root,'discovery.js'),'utf8');
const html=fs.readFileSync(path.join(root,'index.html'),'utf8');
const css=fs.readFileSync(path.join(root,'discovery.css'),'utf8');
function node(){return {hidden:false,value:'',textContent:'',attrs:new Map(),events:{},setAttribute(k,v){this.attrs.set(k,v)},removeAttribute(k){this.attrs.delete(k)},addEventListener(k,fn){this.events[k]=fn},replaceChildren(){}};}
const filter=node(),query=node(),status=node(),menu=node(),categories=node(),elements={'catalog-menu-filter':filter,'catalog-menu-query':query,'catalog-menu-status':status,'branch-menu':menu,'catalog-menu-categories':categories};
const start=js.indexOf('// Filter only the public menu rows'),end=js.indexOf('async function branchDetail(offer)',start);
assert.ok(start>=0&&end>start);
const context=vm.createContext({by:id=>elements[id],fa:new Intl.NumberFormat('fa-IR'),makeRow:()=>({hidden:false})});
vm.runInContext(js.slice(start,end),context);
const evalCode=s=>vm.runInContext(s,context);
const arm=()=>{evalCode('catalogMenuRows=[{row:makeRow(),text:catalogSearchText("کاپوچینو بزرگ")},{row:makeRow(),text:catalogSearchText("قهوه کوچک")}]');filter.hidden=false;query.value='';query.events.input();};
let checks=0,failed=0;
function check(name,fn){try{fn();console.log('PASS',name);checks++;}catch(e){console.log('FAIL',name);failed++;}}
const hasFocus=()=>menu.attrs.get('tabindex')==='0'&&menu.attrs.get('aria-label')==='اقلام منوی نمایش‌داده‌شده';
const unarmed=()=>!menu.attrs.has('tabindex')&&!menu.attrs.has('aria-label');
check('query control association',()=>assert.match(html,/<input id="catalog-menu-query"[^>]*aria-controls="branch-menu"/));
check('focus ring stays inside scrollable list',()=>assert.match(css,/#branch-menu\[tabindex="0"\]:focus-visible\{[^}]*outline-offset:-[2-9]px/));
check('initial markup does not affect preview/empty list',()=>assert.match(html,/<ul id="branch-menu"><\/ul>/));
check('non-empty active catalog receives explicit named focus stop',()=>{arm();assert.ok(hasFocus());});
check('query still filters local rows without changing focus target',()=>{query.value='كاپوچينو';query.events.input();assert.ok(hasFocus());assert.equal(evalCode('catalogMenuRows.map(x=>x.row.hidden).join(",")'),'false,true');});
check('no results remove focus semantics',()=>{query.value='هیچ';query.events.input();assert.ok(unarmed());assert.equal(evalCode('catalogMenuRows.every(x=>x.row.hidden)'),true);});
check('clear restores focus target',()=>{query.value='';query.events.input();assert.ok(hasFocus());});
check('reset removes focus semantics and query',()=>{arm();evalCode('resetCatalogMenuFilter()');assert.ok(unarmed()&&filter.hidden&&query.value===''&&!status.textContent);});
check('hidden filter never rearms stale menu',()=>{query.events.input();assert.ok(unarmed());});
check('only normal catalog receives activation call',()=>assert.match(js,/if\(normalCatalog&&catalogMenuRows\.length\)\{catalogMenuFilter\.hidden=false;paintCatalogMenuCategories\(\);applyCatalogMenuFilter\(\);\}/));
console.log(JSON.stringify({checks,failed}));
process.exitCode=failed?1:0;
