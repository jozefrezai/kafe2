'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),test=require('node:test');
const root=path.resolve(__dirname,'../../');
const read=p=>fs.readFileSync(path.join(root,p),'utf8');
const infra=n=>read('src/Kafe2.Infrastructure/Persistence/'+n+'.cs');
test('four exact writers acquire common transaction-owned reservation before actor or branch locks',()=>{
 for(const [file,lock] of [['CafeOwnerEnrollmentStore','WITH(UPDLOCK,HOLDLOCK)'],['PendingCafeRegistrationWriter','BookingAllocation.Lock'],['PendingOwnerMfaWriter','BookingAllocation.Lock'],['OrganizationEnrollmentWriter','BookingAllocation.Lock']]){
  const s=infra(file),fence=s.indexOf('OrganizationUsernameNamespace.TryAcquireAsync');
  assert.ok(fence>=0,file);
  assert.ok(s.lastIndexOf('IsolationLevel.Serializable',fence)>=0,file);
  assert.ok(s.indexOf(lock,fence)>fence,file);
 }
 const helper=infra('OrganizationUsernameNamespace');
 for(const check of ['KAFE2.OrganizationUsernameNamespace.v1',"@LockOwner='Transaction'",'APPLOCK_MODE','mode!="Exclusive"','COLLATE DATABASE_DEFAULT','db.Users.AnyAsync','CafeOwnerEnrollmentDrafts'])assert.ok(helper.includes(check),check);
});
test('legacy normal invite authorizes exact grant before namespace lookup and insert',()=>{
 const s=infra('CafeOwnerEnrollmentStore');
 const authority=s.indexOf("p.PermissionKey COLLATE Latin1_General_100_BIN2=N'Branch.RegisterMarketer'");
 const collision=s.indexOf('FROM dbo.AspNetUsers WHERE NormalizedUserName');
 const insert=s.indexOf('INSERT dbo.CafeOwnerEnrollmentDrafts');
 assert.ok(authority>=0&&authority<collision&&collision<insert);
 assert.match(s,/DATALENGTH\(p.PermissionKey\)=DATALENGTH\(N'Branch.RegisterMarketer'\)/);
});
test('collision exemptions only exact existing proven draft or account',()=>{
 assert.match(infra('PendingCafeRegistrationWriter'),/IsTakenAsync\(db,login,null,previous.BranchId,ct\)/);
 assert.match(infra('PendingCafeRegistrationWriter'),/IsTakenAsync\(db,login,null,null,ct\)/);
 assert.match(infra('PendingOwnerMfaWriter'),/IsTakenAsync\(db,normalized,ownerId,branchId,ct\)/);
 assert.match(infra('OrganizationEnrollmentWriter'),/IsTakenAsync\(db,name,user,null,ct\)/);
});
test('pending gates closed, no new route, customer namespace separate',()=>{
 assert.match(read('src/Kafe2.Web/PendingOwnerOnboardingGate.cs'),/Accepted => false/);
 assert.match(infra('PendingMarketerProvisionContract'),/Accepted => false/);
 assert.match(infra('CustomerSessions'),/normalizedName = "CUSTOMER:"/);
 assert.match(read('src/Kafe2.Web/CafeOwnerInvitations.cs'),/store.IssueAsync\(actor.UserId/);
 assert.doesNotMatch(infra('OrganizationUsernameNamespace'),/INSERT |UPDATE |DELETE /);
});
