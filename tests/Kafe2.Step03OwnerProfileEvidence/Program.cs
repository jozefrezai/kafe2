using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;

var dp=new EphemeralDataProtectionProvider();
var protector=dp.CreateProtector("Kafe2.OwnerInvitation.ProfileAction.v1");
var otherPurpose=dp.CreateProtector("Kafe2.OwnerInvitation.v1");
var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var other=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var a=Guid.NewGuid();var b=Guid.NewGuid();
var evidence=OwnerInvitationProfileEvidence.Issue(protector,token,a);
var checks=0;
void Need(bool valid,string label){if(!valid)throw new InvalidOperationException(label);checks++;Console.WriteLine("PASS "+label);}
Need(evidence is {Length:>0 and <=512},"bounded proof");
Need(OwnerInvitationProfileEvidence.Matches(protector,evidence,token,a),"same displayed token and branch");
Need(!OwnerInvitationProfileEvidence.Matches(protector,evidence,other,a),"same branch, different session rejected");
Need(!OwnerInvitationProfileEvidence.Matches(protector,evidence,token,b),"same session, different branch rejected");
Need(!OwnerInvitationProfileEvidence.Matches(protector,evidence,other,b),"different session and branch rejected");
Need(!OwnerInvitationProfileEvidence.Matches(protector,null,token,a),"missing proof rejected");
Need(!OwnerInvitationProfileEvidence.Matches(protector,evidence+"\n",token,a),"malformed suffix rejected");
Need(!OwnerInvitationProfileEvidence.Matches(protector,new string('X',513),token,a),"oversize rejected");
var tampered=(evidence![0]=='A'?"B":"A")+evidence[1..];
Need(!OwnerInvitationProfileEvidence.Matches(protector,tampered,token,a),"tampered proof rejected");
Need(!OwnerInvitationProfileEvidence.Matches(otherPurpose,evidence,token,a),"cross-purpose proof rejected");
Need(!OwnerInvitationProfileEvidence.Matches(new EphemeralDataProtectionProvider().CreateProtector("Kafe2.OwnerInvitation.ProfileAction.v1"),evidence,token,a),"new host proof rejected");
Need(OwnerInvitationProfileEvidence.Issue(protector,"invalid",a) is null,"malformed token cannot issue");
Need(OwnerInvitationProfileEvidence.Issue(protector,token,Guid.Empty) is null,"empty branch cannot issue");
Console.WriteLine($"TOTAL {checks} pure evidence controls");
