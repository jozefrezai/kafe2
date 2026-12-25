'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const read=p=>fs.readFileSync(path.resolve(__dirname,'../../',p),'utf8');
const s=read('src/Kafe2.Web/CafeOwnerInvitations.cs');
test('every gated identity handler reads exact captured displayed profile context before writer',()=>{
 for(const action of ['phone/challenge','phone/verify','mfa/begin','mfa/complete']){
  const i=s.indexOf('routes.MapPost("/'+action+'"');const j=s.indexOf('});',i);const part=s.slice(i,j);
  assert.ok(i>=0&&j>i,action);
  assert.ok(part.includes('var token=Token(http);'),action);
  const gate=part.indexOf('ValidateIdentityContextAsync(profileProtector,token,input.ProfileEvidence,store.ReadAsync,ct)');
  const writer=part.indexOf('var result=await new PendingOwner');
  assert.ok(gate>=0&&writer>gate&&part.includes('return denied;'),action);
  assert.ok(!part.slice(writer).includes('Token(http)'),action);
 }
 assert.match(s,/if\(await read\(token,ct\) is not \{\} profile\)return Results\.Unauthorized\(\);/);
 assert.match(s,/OwnerInvitationProfileEvidence\.Matches\(profileProtector,evidence,token,profile\.BranchId\)/);
 assert.match(s,/Results\.Conflict\(new \{ error="profile_context_changed" \}\)/);
});
test('feature gate remains false, closed fallback and exact UI scope remain',()=>{
 const gate=read('src/Kafe2.Web/PendingOwnerOnboardingGate.cs');
 assert.match(gate,/Accepted => false/);
 assert.match(s,/if\(PendingOwnerOnboardingGate\.IsEnabled\(services\)\)/);
 assert.match(s,/foreach\(var path in new\[\]\{"\/phone\/challenge","\/phone\/verify","\/mfa\/begin","\/mfa\/complete"\}\)/);
 const ui=read('src/Kafe2.Web/wwwroot/ui13-owner-invitation.js');
 assert.match(ui,/displayedBranch=branch, displayedEvidence=profileEvidence/);
 assert.match(ui,/branch===displayedBranch&&profileEvidence===displayedEvidence/);
 assert.match(ui,/profileEvidence:displayedEvidence,isCurrent:sameDisplayed/);
});
