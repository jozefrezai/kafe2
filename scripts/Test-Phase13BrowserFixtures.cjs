"use strict";
// Runs only synthetic browser/RTL fixtures; never contacts a real backend or deploys.
const fs=require("node:fs"),path=require("node:path"),{spawnSync}=require("node:child_process");
const root=path.resolve(__dirname,"..");
const modules=path.join(root,"tests","Kafe2.Step04Reports.Browser","node_modules");
if(!process.env.CHROMIUM_PATH || !path.isAbsolute(process.env.CHROMIUM_PATH) || !fs.existsSync(process.env.CHROMIUM_PATH))
    throw new Error("Provide CHROMIUM_PATH as the absolute path to an installed Chromium/Chrome executable.");
if(!fs.existsSync(path.join(modules,"playwright-core","package.json")))
    throw new Error("Install the project's pinned playwright-core using its existing lockfile first.");
const suites=[
    "tests/Kafe2.MapRtl/persian-labels.cjs",
    "tests/Kafe2.MapRtl/discovery-output-safety.cjs",
    "tests/Kafe2.MapRtl/hosted-entry.cjs",
    "tests/Kafe2.Step03A/entry.cjs",
    "tests/Kafe2.Step04AppearanceHttp/appearance-refresh-order-browser.cjs",
    "tests/Kafe2.Step04AppearanceHttp/appearance-tab-icon-browser.cjs",
    "tests/Kafe2.Step04AppearanceHttp/appearance-theme-browser.cjs",
    "tests/Kafe2.Step04Reports/report-ui.cjs",
    "tests/Kafe2.Step04AdmissionHttp/floor-settings-browser.cjs",
    "tests/Kafe2.Step04Reports.Browser/finance-revocation.cjs",
    "tests/Kafe2.Step04Reports.Browser/gateway-metadata-fixture.cjs",
    "tests/Kafe2.Step05View/assignment-retry.cjs",
    "tests/Kafe2.Step05View/operations-period-fixture.cjs",
    "tests/Kafe2.Step05View/offline-map-edge.cjs",
    "tests/Kafe2.Step05View/coordinates-denied.cjs",
    "tests/Kafe2.Step06Owner/offer-retry.cjs",
    "tests/Kafe2.Step06Owner/plan-readonly-fixture.cjs",
    "tests/Kafe2.Step06Owner/invitation-profile-fixture.cjs",
    "tests/Kafe2.Step05View/pending-registration-fixture.cjs",
    "tests/Kafe2.Step06Owner/owner-identity-fixture.cjs",
    "tests/Kafe2.Step04AppearanceHttp/appearance-revocation.cjs",
    "tests/Kafe2.Step04AppearanceHttp/preview-surfaces-browser.cjs",
    "tests/Kafe2.Step04Reports.Browser/manager-delegation-fixture.cjs",
    "tests/Kafe2.Step04AdmissionHttp/admission-confirmation-fixture.cjs",
    "tests/Kafe2.Step04Reports.Browser/commission-policy-fixture.cjs",
    "tests/Kafe2.Step05View/registration-lifecycle-fixture.cjs",
    "tests/Kafe2.Step06Owner/owner-menu-publication-receipts.cjs",
    "tests/Kafe2.MapRtl/discovery-stale-selection-fixture.cjs"
];
const env={...process.env,NODE_PATH:modules+(process.env.NODE_PATH?path.delimiter+process.env.NODE_PATH:"")};
let passed=0;
for(const suite of suites){
    console.log("RUN "+suite);
    const child=spawnSync(process.execPath,[path.join(root,suite)],{cwd:root,env,stdio:"inherit",timeout:60000});
    if(child.error || child.status!==0)throw new Error(suite+" failed (exit="+child.status+")");
    passed++;
}
console.log("PASS "+passed+"/"+suites.length+" independent synthetic suites; SQL/real deployment not tested.");
