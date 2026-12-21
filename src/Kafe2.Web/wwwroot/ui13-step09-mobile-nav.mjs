// Phase 13 Step 09: ordinary portal-only navigation. Destinations are not permissions.
const registry = Object.freeze({
  customer: Object.freeze({ session:"/ui13/customer/sessions", entries:[
    { id:"map", label:"نقشه", href:"/" },
    { id:"search", label:"جست‌وجو", href:"/#query" },
    { id:"account", label:"حساب", href:"/login#portal-customer-account" }
  ] }),
  owner: Object.freeze({ session:"/ui13/organization/owner/sessions", entries:[
    { id:"branches", label:"شعبه‌های من", href:"/owner/login#portal-branches", probe:"/ui13/organization/owner/branches", status:200, array:true },
    { id:"account", label:"حساب", href:"/owner/login#portal-account" }
  ] }),
  marketer: Object.freeze({ session:"/ui13/organization/marketer/sessions", entries:[
    { id:"account", label:"حساب", href:"/marketer/login#portal-account" }
  ] }),
  manager: Object.freeze({ session:"/ui13/organization/manager/sessions", entries:[
    { id:"reports", label:"گزارش‌ها", href:"/admin/login#manager-report-open", button:"manager-report-open", probe:"/ui13/organization/manager/reports/access", status:204 },
    { id:"account", label:"حساب", href:"/admin/login#portal-account" }
  ] })
});

const request = Object.freeze({ method:"GET", cache:"no-store", credentials:"same-origin", redirect:"error" });
const publicEntry = ({id,label,href,button}) => Object.freeze(button ? {id,label,href,button} : {id,label,href});

export function createMobileNavigation(role, fetchImpl = globalThis.fetch.bind(globalThis)) {
  if (typeof role !== "string" || !Object.hasOwn(registry, role))
    throw new TypeError("Known portal role required");
  const config=registry[role];
  let revision=0, entries=[], pins=[], history=[];
  function clear(){
    revision++;
    entries=[];pins=[];history=[];
  }
  function snapshot(){
    return Object.freeze({entries:Object.freeze(entries.slice()),pins:Object.freeze(pins.slice()),history:Object.freeze(history.slice())});
  }
  // No localStorage/sessionStorage: the current read endpoint does not expose a safe per-user namespace.
  // Mount one controller per portal. Clear it on logout, role/account change, or non-200 session response.
  async function refresh(){
    clear();
    const ticket=revision;
    try {
      const session=await fetchImpl(config.session,request);
      if (ticket!==revision || session.status!==200) return snapshot();
      const payload=await session.json();
      if (!Array.isArray(payload?.sessions) || payload.sessions.filter(x=>x?.isCurrent===true).length!==1)
        return snapshot();
      const visible=[];
      for(const entry of config.entries){
        if(ticket!==revision)return snapshot();
        if(entry.probe) {
          try {
            const response=await fetchImpl(entry.probe,request);
            if(response.status!==entry.status || (entry.array && !Array.isArray(await response.json())))continue;
          } catch { continue; }
        }
        visible.push(publicEntry(entry));
      }
      if(ticket===revision)entries=visible;
    } catch { /* fail closed; an existing live portal remains authoritative */ }
    return snapshot();
  }
  function remember(id){ if(entries.some(entry=>entry.id===id))history=[id,...history.filter(x=>x!==id)].slice(0,8);return snapshot(); }
  function togglePin(id){ if(entries.some(entry=>entry.id===id))pins=pins.includes(id)?pins.filter(x=>x!==id):[...pins,id];return snapshot(); }
  return Object.freeze({refresh,clear,snapshot,remember,togglePin});
}

