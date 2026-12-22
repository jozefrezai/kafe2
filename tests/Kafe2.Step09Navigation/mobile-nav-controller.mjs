// Phase 13 Step 09 controller contract, independent of SQL, browser and hosting.
// Runs the actual module with strictly ordered synthetic same-origin responses.
// These tests cover controller isolation only; they do not prove portal mounting,
// rendered navigation, keyboard accessibility or real server authorization.
import { test } from "node:test";
import assert from "node:assert/strict";
import {createMobileNavigation} from "../../src/Kafe2.Web/wwwroot/ui13-step09-mobile-nav.mjs";

const SESSION = Object.freeze({ sessions:[{id:"synthetic-current",isCurrent:true},{id:"synthetic-other",isCurrent:false}] });
const REQUEST = {method:"GET",cache:"no-store",credentials:"same-origin",redirect:"error"};
const expected = {
  customer: {
    session:"/ui13/customer/sessions",
    entries:[
      {id:"map",label:"نقشه",href:"/"},
      {id:"search",label:"جست‌وجو",href:"/#query"},
      {id:"account",label:"حساب",href:"/login#portal-customer-account"}
    ]
  },
  owner: {
    session:"/ui13/organization/owner/sessions",
    probe:"/ui13/organization/owner/branches",
    probeResponse: reply(200,[{id:"synthetic-branch",href:"https://outside.invalid/",secret:"synthetic-hidden"}]),
    entries:[
      {id:"branches",label:"شعبه‌های من",href:"/owner/login#portal-branches"},
      {id:"account",label:"حساب",href:"/owner/login#portal-account"}
    ]
  },
  marketer: {
    session:"/ui13/organization/marketer/sessions",
    entries:[{id:"account",label:"حساب",href:"/marketer/login#portal-account"}]
  },
  manager: {
    session:"/ui13/organization/manager/sessions",
    probe:"/ui13/organization/manager/reports/access",
    probeResponse: {status:204,json:()=>{throw Error("204 body must not be read");}},
    entries:[
      {id:"reports",label:"گزارش‌ها",href:"/admin/login#manager-report-open",button:"manager-report-open"},
      {id:"account",label:"حساب",href:"/admin/login#portal-account"}
    ]
  }
};

function reply(status,body) { return {status,json: async()=>body}; }
function invalidJson(status) { return {status,json:async()=>{throw new SyntaxError("synthetic invalid JSON");}}; }
function deferred() {
  let resolve,reject;
  const promise=new Promise((yes,no)=>{resolve=yes;reject=no;});
  return {promise,resolve,reject};
}
function pendingStep(path) {
  const started=deferred(), response=deferred();
  return {path,started:started.promise,response,run:()=>{started.resolve();return response.promise;}};
}
// refresh deliberately catches network errors, including test assertion exceptions.
// Record and check mismatches separately to prevent an unexpected request silently
// appearing as a correct fail-closed response.
function scripted(...initial) {
  const steps=[...initial], seen=[], mismatches=[];
  return {
    add(...more){steps.push(...more);},
    fetch:async(path,options)=>{
      seen.push(path);
      let step=steps.shift();
      if(!step||step.path!==path) {
        mismatches.push("unexpected request "+path+" (expected "+(step?.path??"none")+")");
        throw Error(mismatches.at(-1));
      }
      try {
        assert.deepEqual(options,REQUEST);
        assert.equal(Object.isFrozen(options),true);
      } catch(e) {mismatches.push(e.message);throw e;}
      return typeof step.run==="function" ? step.run() : step.response;
    },
    done(){assert.deepEqual(mismatches,[]);assert.equal(steps.length,0,"not all scripted requests occurred");},
    seen
  };
}
const respond=(path,response)=>({path,response});
const session=role=>respond(expected[role].session,reply(200,SESSION));
const account=role=>[expected[role].entries.find(e=>e.id==="account")];
const empty={entries:[],pins:[],history:[]};
function assertEmpty(nav) {assert.deepEqual(nav.snapshot(),empty);}
function makeApproved(role) {
  const spec=expected[role];
  const steps=[session(role)];
  if(spec.probe) steps.push(respond(spec.probe,spec.probeResponse));
  return steps;
}

for(const role of Object.keys(expected)) {
  test("fixed same-origin routes and minimal allowed entries: "+role,async()=>{
    const h=scripted(...makeApproved(role));
    const nav=createMobileNavigation(role,h.fetch);
    assertEmpty(nav);
    const result=await nav.refresh();
    assert.deepEqual(result,{entries:expected[role].entries,pins:[],history:[]});
    for(const entry of result.entries) {
      assert.equal(new URL(entry.href,"https://fixture.invalid").origin,"https://fixture.invalid");
      assert.deepEqual(Object.keys(entry).sort(),
        ["button","href","id","label"].filter(k=>k!=="button"||entry.id==="reports").sort());
    }
    assert.equal(JSON.stringify(result).includes("synthetic-hidden"),false);
    assert.equal(JSON.stringify(result).includes("outside.invalid"),false);
    h.done();
  });
}

test("unrecognized and inherited-property roles cannot construct a controller",()=>{
  for(const role of ["","__proto__","constructor","toString","Manager","admin",null,undefined,{},42]) {
    assert.throws(()=>createMobileNavigation(role,async()=>assert.fail("no request allowed")),TypeError);
  }
});

for(const status of [301,401,403,503]) {
  test("session "+status+" hides all entries and never probes",async()=>{
    for(const role of ["owner","manager"]) {
      const h=scripted(respond(expected[role].session,reply(status,SESSION)));
      const nav=createMobileNavigation(role,h.fetch);
      assert.deepEqual(await nav.refresh(),empty);
      assert.deepEqual(h.seen,[expected[role].session]);
      h.done();
    }
  });
}

const malformedCases=[
  ["undefined",undefined],
  ["null",null],
  ["missing sessions",{}],
  ["nonarray sessions",{sessions:{isCurrent:true}}],
  ["zero current",{sessions:[null,{isCurrent:false}]}],
  ["duplicate current",{sessions:[{isCurrent:true},{isCurrent:true}]}],
  ["nonboolean current",{sessions:[{isCurrent:"true"}]}]
];
for(const [description,payload] of malformedCases) {
  test("ambiguous or malformed session fails closed: "+description,async()=>{
    const h=scripted(respond(expected.owner.session,reply(200,payload)));
    const nav=createMobileNavigation("owner",h.fetch);
    assert.deepEqual(await nav.refresh(),empty);
    h.done();
  });
}

test("session invalid JSON or transport error fails closed, no probe",async()=>{
  for(const step of [
    respond(expected.manager.session,invalidJson(200)),
    {path:expected.manager.session,run:()=>Promise.reject(Error("synthetic network"))}
  ]) {
    const h=scripted(step);
    const nav=createMobileNavigation("manager",h.fetch);
    assert.deepEqual(await nav.refresh(),empty);
    h.done();
  }
});

for(const role of ["owner","manager"]) {
  const spec=expected[role];
  const cases=[
    ["denied",reply(403,[])],
    ["unavailable",reply(503,[])],
    ["unexpected success status",reply(role==="owner"?204:200,[])],
    ["transport error",null]
  ];
  if(role==="owner") {
    cases.push(["malformed JSON",invalidJson(200)],["nonarray payload",reply(200,{items:[]})]);
  }
  for(const [name,response] of cases) {
    test(role+" probe "+name+" removes scoped entry, retains account only",async()=>{
      const step=response ? respond(spec.probe,response) :
          {path:spec.probe,run:()=>Promise.reject(Error("synthetic network"))};
      const h=scripted(session(role),step);
      const nav=createMobileNavigation(role,h.fetch);
      assert.deepEqual(await nav.refresh(),{entries:account(role),pins:[],history:[]});
      assert.deepEqual(nav.togglePin(spec.entries[0].id).pins,[]);
      assert.deepEqual(nav.remember(spec.entries[0].id).history,[]);
      h.done();
    });
  }
}

test("immutable snapshots, id allowlist, pin toggle and recency",async()=>{
  const h=scripted(...makeApproved("customer"));
  const nav=createMobileNavigation("customer",h.fetch);
  const initial=await nav.refresh();
  assert.ok(Object.isFrozen(initial)&&Object.isFrozen(initial.entries)&&Object.isFrozen(initial.pins)&&Object.isFrozen(initial.history));
  assert.ok(initial.entries.every(Object.isFrozen));
  assert.throws(()=>initial.entries.push({id:"forged"}),TypeError);
  assert.throws(()=>initial.entries[0].href="https://outside.invalid/",TypeError);
  assert.deepEqual(nav.togglePin("reports").pins,[]);
  assert.deepEqual(nav.remember({id:"map"}).history,[]);
  assert.deepEqual(nav.togglePin("map").pins,["map"]);
  assert.deepEqual(nav.togglePin("account").pins,["map","account"]);
  const before=nav.snapshot();
  assert.deepEqual(nav.togglePin("map").pins,["account"]);
  assert.deepEqual(before.pins,["map","account"]);
  assert.deepEqual(nav.remember("map").history,["map"]);
  assert.deepEqual(nav.remember("account").history,["account","map"]);
  assert.deepEqual(nav.remember("map").history,["map","account"]);
  assert.deepEqual(nav.remember("unknown").history,["map","account"]);
  nav.clear();
  assertEmpty(nav);
  h.done();
});

test("revalidation clears prior permitted entry, pins and history before any reply",{
  timeout:3000
},async()=>{
  const wait=pendingStep(expected.manager.session);
  const h=scripted(...makeApproved("manager"),wait);
  const nav=createMobileNavigation("manager",h.fetch);
  await nav.refresh();nav.togglePin("reports");nav.remember("reports");
  const pending=nav.refresh();
  await wait.started;assertEmpty(nav);
  wait.response.resolve(reply(401,SESSION));
  assert.deepEqual(await pending,empty);
  h.done();
});

test("old session cannot start a permission probe after newer denial",{
  timeout:3000
},async()=>{
  const old=pendingStep(expected.owner.session);
  const h=scripted(old,respond(expected.owner.session,reply(403,SESSION)));
  const nav=createMobileNavigation("owner",h.fetch);
  const older=nav.refresh();await old.started;
  assert.deepEqual(await nav.refresh(),empty);
  old.response.resolve(reply(200,SESSION));
  await older;
  assertEmpty(nav);
  assert.deepEqual(h.seen,[expected.owner.session,expected.owner.session]);
  h.done();
});

test("stale manager permission success cannot resurrect reports after refresh denial",{
  timeout:3000
},async()=>{
  const stale=pendingStep(expected.manager.probe);
  const h=scripted(session("manager"),stale,respond(expected.manager.session,reply(401,SESSION)));
  const nav=createMobileNavigation("manager",h.fetch);
  const previous=nav.refresh();await stale.started;
  assert.deepEqual(await nav.refresh(),empty);
  stale.response.resolve(reply(204));
  await previous;
  assertEmpty(nav);
  h.done();
});

test("stale owner probe body after clear cannot restore branch navigation",{
  timeout:3000
},async()=>{
  const body=deferred(),started=deferred();
  const h=scripted(session("owner"),respond(expected.owner.probe,{status:200,json:()=>{
    started.resolve();return body.promise;
  }}));
  const nav=createMobileNavigation("owner",h.fetch);
  const older=nav.refresh();await started.promise;
  nav.clear();body.resolve([{id:"synthetic-branch"}]);await older;
  assertEmpty(nav);
  h.done();
});

test("separately mounted role controllers never share pins or session state",async()=>{
  const ownerHarness=scripted(...makeApproved("owner"));
  const managerHarness=scripted(...makeApproved("manager"));
  const owner=createMobileNavigation("owner",ownerHarness.fetch);
  const manager=createMobileNavigation("manager",managerHarness.fetch);
  await Promise.all([owner.refresh(),manager.refresh()]);
  owner.togglePin("branches");owner.remember("account");
  manager.togglePin("reports");manager.remember("reports");
  assert.deepEqual(owner.snapshot().pins,["branches"]);
  assert.deepEqual(manager.snapshot().pins,["reports"]);
  assert.deepEqual(owner.snapshot().history,["account"]);
  assert.deepEqual(manager.snapshot().history,["reports"]);
  owner.clear();
  assertEmpty(owner);
  assert.deepEqual(manager.snapshot().entries,expected.manager.entries);
  ownerHarness.done();managerHarness.done();
});
