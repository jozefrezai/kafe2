using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var name = Environment.GetEnvironmentVariable("KAFE2_TRIGGER_DATABASE");
var full = args.Length == 2 && args[0] == "--phase12-payout";
var settlement = full || (args.Length == 2 && args[0] == "--settlement");
if (name is null || !Regex.IsMatch(name, @"\AKafe2_Demo_[a-f0-9]{12}\z", RegexOptions.CultureInvariant) ||
    args.Length != (settlement ? 2 : 1) || !Guid.TryParse(args[settlement ? 1 : 0], out var booking) || booking == Guid.Empty)
{
    Console.Error.WriteLine("Refusing to run without an isolated demo name and a booking ID.");
    return 2;
}
var sql = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = name,
    IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 5 };
var options = new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(sql.ConnectionString).Options;
await using var db = new KafeDbContext(options);
if(settlement)
{
    var status=await SettlementFixture.RunAsync(db,booking);
    if(status==0&&full)await Phase12PayoutWitness.Run(options,booking);
    return status;
}
var start = await db.Bookings.AsNoTracking().Where(b => b.Id == booking).Select(b => (DateTimeOffset?)b.StartsUtc).SingleOrDefaultAsync();
if (start is null) return 3;
var service = new ReservationTerminalWriter(db, new TriggerClock(start.Value.AddMinutes(61)), new(new(10_000,9000,7000,5000),new()));
var r = await service.ApplyNoShowAsync(booking);
Console.WriteLine($"Sandbox-only triggered no show: {r.Outcome}");
return r.Outcome is ReservationTerminalOutcome.Recorded or ReservationTerminalOutcome.Replayed ? 0 : 4;
file sealed class TriggerClock(DateTimeOffset t) : TimeProvider { public override DateTimeOffset GetUtcNow() => t; }