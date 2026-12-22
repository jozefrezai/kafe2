using System.Numerics;
using System.Security.Cryptography;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;

// Exact staged pure business logic, no network/SQL/real providers.
if(args is not ["--offline"]||Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>new[]{"KAFE2_","ConnectionStrings__","ConnectionStrings:","NormalPortal__","NormalPortal:","IsolatedStage__","IsolatedStage:"}.Any(p=>x.StartsWith(p,StringComparison.OrdinalIgnoreCase))))return 2;
string Digest(Type t)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(t.Assembly.Location))).ToLowerInvariant();
if(Digest(typeof(PriceAndRefundPolicy))!="f3f2d7fafcf92ae0bfeb60b7a533e003bd9c05b69a0ad9055afb5ec1b0823604"||Digest(typeof(CommissionBook))!="e6dfe040ce668556ebbcdb77cfc756310f2520e989fe0237c14ffe31b8eb626d")return 3;
int assertions=0;void Check(bool ok,string label){assertions++;if(!ok)throw new InvalidOperationException(label);}
// Oracle via integer half-up identity; independent of production DivRem branch.
long Round(long value,long part,long total)=>checked((long)(((BigInteger)2*value*part+total)/(2*(BigInteger)total)));
void Throws<T>(Action action,string name) where T:Exception{try{action();}catch(T){assertions++;return;}throw new InvalidOperationException("Invalid input accepted: "+name);}
MoneyBand[] schedule=[new(0,5_000_000,1000),new(5_000_001,10_000_000,800),new(10_000_001,20_000_000,600),new(20_000_001,null,500)];
int ExpectedRate(long amount)=>amount<=5_000_000?1000:amount<=10_000_000?800:amount<=20_000_000?600:500;
long[] amounts=[0,1,2,3,7,9,10,11,99,100,4_999_999,5_000_000,5_000_001,9_999_999,10_000_000,10_000_001,19_999_999,20_000_000,20_000_001,long.MaxValue-1,long.MaxValue];
int[] rates=[0,1,1000,3333,5000,6667,7500,9999,10000];
var random=new Random(1308);
// Rate monotonicity at fixed list amount and exact half-up, including 100% free.
int discountCases=0;foreach(var n in amounts){long previous=n;foreach(int rate in rates){var result=PriceAndRefundPolicy.ApplyDiscount(n,rate);Check(result==Round(n,10000-rate,10000)&&result>=0&&result<=previous,"discount exact/monotonic");previous=result;discountCases++;}}
for(int i=0;i<6000;i++){var n=random.NextInt64(0,long.MaxValue);int rate=random.Next(0,10001);Check(PriceAndRefundPolicy.ApplyDiscount(n,rate)==Round(n,10000-rate,10000),"random discount exact");discountCases++;}
int splitCases=0;
void Split(long nominal,long paid,long consumed){var x=PriceAndRefundPolicy.CompleteUniformRateOrder(nominal,paid,consumed,schedule);var refund=Round(paid,nominal-consumed,nominal);var net=paid-refund;var commission=Round(net,ExpectedRate(net),10000);Check(x.PaidRial==paid&&x.WalletReturnRial==refund&&x.NetRial==net&&x.PlatformRial==commission&&x.BranchRial==net-commission,"split oracle");Check(x.WalletReturnRial>=0&&x.PlatformRial>=0&&x.BranchRial>=0&&((BigInteger)x.WalletReturnRial+x.PlatformRial+x.BranchRial)==paid,"all paid funds conserved");splitCases++;}
foreach(var n in amounts.Where(a=>a>0))foreach(int discount in rates){var paid=Round(n,10000-discount,10000);foreach(var consumed in new[]{0L,n/2,n}.Distinct())Split(n,paid,consumed);}
for(int i=0;i<6000;i++){long n=random.NextInt64(1,long.MaxValue);long paid=Round(n,random.Next(0,10001),10000);long c=random.NextInt64(0,n);Split(n,paid,c);}
int noShowCases=0;
void Show(long paid,int branchRate,int walletRate){var before=PriceAndRefundPolicy.NoShow(paid,branchRate,walletRate,false);var after=PriceAndRefundPolicy.NoShow(paid,branchRate,walletRate,true);var b=Round(paid,branchRate,10000);var refund=Math.Min(paid-b,Round(paid,walletRate,10000));Check(before==new NoShowSplit(b,paid-b,0)&&after==new NoShowSplit(b,paid-b-refund,refund),"no-show exact approval split");Check(after.BranchRial==before.BranchRial&&after.PlatformRial>=0&&after.WalletReturnRial>=0&&((BigInteger)after.BranchRial+after.PlatformRial+after.WalletReturnRial)==paid,"no-show conservation");noShowCases++;}
foreach(var n in amounts)foreach(int b in rates)foreach(int w in rates.Where(w=>b+w<=10000))Show(n,b,w);
for(int i=0;i<6000;i++){int b=random.Next(0,10001),w=random.Next(0,10001-b);Show(random.NextInt64(0,long.MaxValue),b,w);}
// Preserve exact integer budget and full-order commission at a tier boundary, no marginal blending.
Check(PriceAndRefundPolicy.CompleteUniformRateOrder(6_000_000,6_000_000,6_000_000,schedule).PlatformRial==480_000,"400k+200k toman uses 8% once");
Check(PriceAndRefundPolicy.CompleteUniformRateOrder(10_000_000,8_000_000,10_000_000,schedule)==new CompletedOrderSplit(8_000_000,0,8_000_000,640_000,7_360_000),"one million nominal, 20% discount and 8% commission");
Check(PriceAndRefundPolicy.CompleteUniformRateOrder(1,0,1,schedule)==new CompletedOrderSplit(0,0,0,0,0),"free order has no financial distribution");
// Time comparisons on single tick boundaries, including mixed offset representations of the same instant.
var start=new DateTimeOffset(2026,12,22,12,0,0,TimeSpan.FromHours(3.5));
var cancel=new CancellationRates(10000,9000,7000,5000);
(int hours,CancellationWindow before,CancellationWindow at,CancellationWindow after,int br,int ar,int rr)[] boundaries=[(24,CancellationWindow.OverTwentyFourHours,CancellationWindow.SixToTwentyFourHours,CancellationWindow.SixToTwentyFourHours,10000,9000,9000),(6,CancellationWindow.SixToTwentyFourHours,CancellationWindow.SixToTwentyFourHours,CancellationWindow.TwoToSixHours,9000,9000,7000),(2,CancellationWindow.TwoToSixHours,CancellationWindow.TwoToSixHours,CancellationWindow.UnderTwoHours,7000,7000,5000),(0,CancellationWindow.UnderTwoHours,CancellationWindow.UnderTwoHours,CancellationWindow.AfterStart,5000,5000,0)];
int cancellationCases=0;
foreach(var n in amounts)foreach(var b in boundaries){var edge=start.AddHours(-b.hours);for(int offset=-1;offset<=1;offset++){var expected=offset<0?(b.before,b.br):offset==0?(b.at,b.ar):(b.after,b.rr);var actual=PriceAndRefundPolicy.CustomerCancellation(start.ToUniversalTime(),edge.AddTicks(offset),n,cancel);Check(actual==(expected.Item1,Round(n,expected.Item2,10000)),"cancellation tick boundary/offset");cancellationCases++;}}
// Gateway units are never rounded and a match must use exactly the configured unit.
int gatewayCases=0;
foreach(var n in amounts){var rial=GatewayAmount.FromRials(n,GatewayMoneyUnit.Rial);Check(rial.MatchesExactRial(n,GatewayMoneyUnit.Rial)&&!rial.MatchesExactRial(n,GatewayMoneyUnit.Toman),"exact rial and strict units");gatewayCases++;if(n%10==0){var toman=GatewayAmount.FromRials(n,GatewayMoneyUnit.Toman);Check(toman.MatchesExactRial(n,GatewayMoneyUnit.Toman)&&!toman.MatchesExactRial(n,GatewayMoneyUnit.Rial),"exact toman and strict units");gatewayCases++;}else{Throws<InvalidOperationException>(()=>GatewayAmount.FromRials(n,GatewayMoneyUnit.Toman),"nonrepresentable toman");gatewayCases++;}}
Check(!new GatewayAmount(long.MaxValue,GatewayMoneyUnit.Toman).MatchesExactRial(long.MaxValue,GatewayMoneyUnit.Toman),"toman overflow not matched");
Check(!new GatewayAmount(-1,GatewayMoneyUnit.Rial).MatchesExactRial(1,GatewayMoneyUnit.Rial),"negative reply not matched");
int paymentCases=0;
foreach(var state in Enum.GetValues<PaymentState>()){
    var expected=new PaymentExpectation("synthetic-provider","synthetic-request","synthetic-merchant",500000,GatewayMoneyUnit.Toman,state,state==PaymentState.Received?"synthetic-trace":null);
    var reply=new VerifiedBankReply(expected.ProviderCode,expected.RequestReference,expected.MerchantAccount,BankReplyKind.Received,new(50000,GatewayMoneyUnit.Toman),"synthetic-trace");
    void Decision(VerifiedBankReply? input,PaymentVerificationDecision want){Check(PaymentVerificationPolicy.Decide(expected,input)==want,"payment matrix "+state+" expected="+want);paymentCases++;}
    Decision(null,PaymentVerificationDecision.WaitForInquiry);
    foreach(var kind in Enum.GetValues<BankReplyKind>()){
        var want=kind==BankReplyKind.Received?(state==PaymentState.Received?PaymentVerificationDecision.AlreadyConfirmed:state==PaymentState.Reversed?PaymentVerificationDecision.ManualReview:PaymentVerificationDecision.ConfirmOnce):state is PaymentState.Received or PaymentState.Reversed?PaymentVerificationDecision.ManualReview:kind==BankReplyKind.Declined?PaymentVerificationDecision.DeclineAndRelease:PaymentVerificationDecision.WaitForInquiry;
        Decision(reply with {Kind=kind},want);
        Decision(reply with {Kind=kind,ProviderCode="other"},PaymentVerificationDecision.Ignore);
        Decision(reply with {Kind=kind,RequestReference="other"},PaymentVerificationDecision.Ignore);
        Decision(reply with {Kind=kind,MerchantAccount="other"},PaymentVerificationDecision.Ignore);
    }
    foreach(var bad in new[]{reply with{Amount=null},reply with{Amount=new GatewayAmount(500001,GatewayMoneyUnit.Rial)},reply with{Amount=new GatewayAmount(50001,GatewayMoneyUnit.Toman)},reply with{ProviderReference=" "}})Decision(bad,PaymentVerificationDecision.ManualReview);
    if(state==PaymentState.Received)Decision(reply with{ProviderReference="another-trace"},PaymentVerificationDecision.ManualReview);
}
Throws<ArgumentOutOfRangeException>(()=>PriceAndRefundPolicy.ApplyDiscount(-1,1000),"negative discount price");Throws<ArgumentOutOfRangeException>(()=>PriceAndRefundPolicy.ApplyDiscount(1,-1),"negative rate");Throws<ArgumentOutOfRangeException>(()=>PriceAndRefundPolicy.ApplyDiscount(1,10001),"rate above 100%");Throws<ArgumentOutOfRangeException>(()=>PriceAndRefundPolicy.CompleteUniformRateOrder(0,0,0,schedule),"zero nominal");Throws<ArgumentException>(()=>PriceAndRefundPolicy.CompleteUniformRateOrder(10,11,10,schedule),"overpayment");Throws<ArgumentException>(()=>PriceAndRefundPolicy.CompleteUniformRateOrder(10,10,11,schedule),"overconsumption");Throws<ArgumentException>(()=>PriceAndRefundPolicy.NoShow(10,5001,5000,true),"no show allocations exceed total");Throws<ArgumentOutOfRangeException>(()=>PriceAndRefundPolicy.NoShow(10,-1,5000,true),"negative branch rate");Throws<ArgumentOutOfRangeException>(()=>PriceAndRefundPolicy.CustomerCancellation(start,start,1,new(10001,9000,7000,5000)),"bad cancellation rate");Throws<ArgumentException>(()=>CommissionBook.SelectFullOrderBand([new(0,5,1000),new(7,null,800)],1),"gap");Throws<ArgumentException>(()=>CommissionBook.SelectFullOrderBand([new(0,5,1000),new(5,null,800)],1),"overlap");Throws<ArgumentException>(()=>CommissionBook.SelectFullOrderBand([new(0,5,1000)],1),"no endless bracket");Throws<ArgumentOutOfRangeException>(()=>GatewayAmount.FromRials(1,(GatewayMoneyUnit)0),"unknown unit");
Console.WriteLine($"PASS Step08 exact staged pure logic: discount {discountCases}, split {splitCases}, no-show {noShowCases}, cancellation {cancellationCases}, gateway {gatewayCases}, payment {paymentCases} deterministic cases; {assertions} assertions. No SQL, payment provider, wallet persistence, or UI executed.");return 0;
