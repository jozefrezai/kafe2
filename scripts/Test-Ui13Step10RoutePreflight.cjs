#!/usr/bin/env node
// Snapshot-scoped dependency review, not an E2E or product acceptance test.
// Run: node Test-Ui13Step10RoutePreflight.cjs /path/to/checkout [--require-ready]
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const root = path.resolve(process.argv[2] || '.');
const pins = {
  "src/Kafe2.Web/Program.cs": "a287344fe602d2efab2dedb93fe5e1ec5bb9ed95",
  "src/Kafe2.Web/Ui13OrganizationPortal.cs": "8ca6e39dcd6f8aedc0a3ea6de5237f15e8fdab18",
  "src/Kafe2.Web/Ui13ManagerMarketerAssignments.cs": "d38d48e1e4bb149f9c76f7cea9eb8e4996e76342",
  "src/Kafe2.Web/Ui13ManagerMarketerDelegation.cs": "d87cc9725e2f0000d810fc052d2d3367e17d21fe",
  "src/Kafe2.Web/PendingOwnerOnboardingGate.cs": "95b446f1dc0db773efbeef1c6e166a3145a0ff19",
  "src/Kafe2.Web/Ui13MarketerOperations.cs": "e308e54f89f745cabc4be51a51a60642317c6e9b",
  "src/Kafe2.Web/CafeOwnerInvitations.cs": "d5ddebc4ac293fe67ecc8dbeef1e791722fe1d2a",
  "src/Kafe2.Web/Ui13OwnerOperations.cs": "40baebf98660c7f71acb6f5626f1b1ec5fc69921",
  "src/Kafe2.Web/Ui13ManagerMapReadiness.cs": "53189e068316389dc7e58f91791c428fade67457",
  "src/Kafe2.Web/Ui13ManagerAdmission.cs": "64ffc2e8a9a69796274ab00257cf7c27c43de401",
  "src/Kafe2.Infrastructure/Persistence/BranchAdmission.cs": "2ce57937125be4033f17f9c40df7ee85fe4fa99a",
  "src/Kafe2.Web/NormalPublicDiscovery.cs": "8df1fe0b33de41ea680c05e9939ca3e72444b4cc",
  "src/Kafe2.Web/wwwroot/discovery.js": "13550604d66df94092e112f9426026ad59fb8b6a",
  "src/Kafe2.Web/Ui13CustomerPortal.cs": "98ef50796cf9bee4d9e89b3a1f6e5ed98732a6b5",
  "src/Kafe2.Web/NormalPortalBootstrap.cs": "26cbcbcdd2d35045c157813028ae0cfec8fa4591",
  "src/Kafe2.Web/Ui13CommissionPolicyEditor.cs": "e669615914452bf75098328e433a9a724d4af27c",
  "src/Kafe2.Web/OrganizationSandboxPortal.cs": "55fc5ed9d6cea6a77ea9af9287974a6e902455f1",
  "src/Kafe2.Web/DiscoverySandboxFlow.cs": "311f2a9de34b2ec96e24173c369e8917fa74329c",
  "src/Kafe2.Web/Phase10AuthorizedClientProfile.cs": "7926d93ffb96cbbc572d1210fbbcbb3f521238a4",
  "tools/Kafe2.Ui13RoleProof/Program.cs": "5c32bf8eece29c1196d18547f1159ca6158d928a",
  "src/Kafe2.Web/RestaurantPrivateV1.AuthorizedClient.cs": "63840b49b178fe7f333daa48bbfb667e814b8f06"
};
const blobs = new Map();
for (const [file, pin] of Object.entries(pins)) {
  const b = fs.readFileSync(path.join(root,file));
  const sha = crypto.createHash('sha1').update('blob '+b.length+'\0').update(b).digest('hex');
  if (sha !== pin) {
    console.error('STALE_REVIEW: '+file+' expected '+pin+' got '+sha);
    process.exit(3);
  }
  blobs.set(file,b.toString('utf8'));
}
const web = name => blobs.get('src/Kafe2.Web/'+name);
const program = web('Program.cs');
const auth = web('Phase10AuthorizedClientProfile.cs');
assert.ok(program.includes('staging && (anonymousPreview || sandbox || authorized is not null)'));
assert.ok(program.includes('anonymousPreview && (sandbox || authorized is not null)'));
assert.ok(program.includes('ui13BrowserRequested != "1" || authorized is null'));
assert.ok(program.includes('var normalPortals = !anonymousPreview && !sandbox && authorized is null;'));
assert.ok(auth.includes('sandbox || get("KAFE2_PHASE10_WEB_ACCEPTANCE") is not null'));
assert.ok(web('PendingOwnerOnboardingGate.cs').includes('private static bool Accepted => false;'));
assert.ok(web('Ui13OrganizationPortal.cs').includes('ready && !acceptance && PendingOwnerOnboardingGate.IsEnabled(services)'));
assert.ok(web('Ui13MarketerOperations.cs').includes('marketer.MapPost("/registration", () => PortalAvailability.Unavailable());'));
assert.ok(!web('Ui13ManagerMapReadiness.cs').includes('.MapPost('));
assert.ok(web('NormalPublicDiscovery.cs').includes('catalogOnly = true'));
assert.ok(web('NormalPublicDiscovery.cs').includes('slots = Array.Empty<object>()'));
// Truth-table model of the exact reviewed profile predicates. No host starts.
let valid=0, rejected=0, both=0;
for(let mask=0;mask<32;mask++){
 const [staging,anon,sandbox,authorized,browser]=Array.from({length:5},(_,i)=>!!(mask&(1<<i)));
 const invalid=(sandbox&&authorized)||(staging&&(anon||sandbox||authorized))||(anon&&(sandbox||authorized))||(browser&&!authorized);
 if(invalid){rejected++; continue;}
 valid++;
 const normal=!anon&&!sandbox&&!authorized;
 if(normal&&authorized)both++;
 assert.ok(!(normal&&browser));
}
assert.equal(valid,6);
assert.equal(rejected,26);
assert.equal(both,0);
console.log('REVIEW_BASELINE_MATCHED: '+blobs.size+' exact Git source blobs; profile truth-table model: '+valid+' valid, '+rejected+' rejected; no normal plus authorized combination.');
console.log('E2E_BLOCKED: manager new-marketer provisioning absent from reviewed normal route graph; marketer registration gate closed; map readiness is read-only; normal discovery catalog-only.');
console.log('NOT_SQL_NOT_E2E: no route execution, no real authentication, no DB, no browser/visual acceptance.');
if(process.argv.includes('--require-ready'))process.exitCode=2;
