using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

if (args.Length != 1 || args[0] is not ("--once" or "--watch"))
{
    Console.Error.WriteLine("Choose --once or --watch; set KAFE2_JOB_DATABASE to an existing isolated demo/test name.");
    return 2;
}
var name = Environment.GetEnvironmentVariable("KAFE2_JOB_DATABASE");
if (name is null || !Regex.IsMatch(name, @"\AKafe2_(Test_Phase01|Demo)_[a-f0-9]{12}\z", RegexOptions.CultureInvariant))
{
    Console.Error.WriteLine("Refusing to start without an isolated Kafe2 LocalDB name.");
    return 2;
}
var sql = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = name,
    IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 5 };
var options = new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(sql.ConnectionString).Options;
var clock = TimeProvider.System;
var worker = new SandboxScheduledJobSweep(new JobContextFactory(options), clock);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
try
{
    do
    {
        try
        {
            var r = await worker.RunOnceAsync(stop.Token);
            if (args[0] == "--once") Console.WriteLine($"Checkout: {r.CheckoutExpiry}; move: {r.MoveExpiry}; visit: {r.VisitDeadline}; invoice: {r.Invoice}; settlement: {r.Settlement}; notice: {r.Notice}; receipt: {r.GatewayReceipt}.");
        }
        catch (SqlException)
        {
            Console.Error.WriteLine("Sandbox job storage unavailable; no external request sent.");
            if (args[0] == "--once") return 3;
        }
    }
    while (args[0] == "--watch" && await timer.WaitForNextTickAsync(stop.Token));
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
return 0;

sealed class JobContextFactory(DbContextOptions<KafeDbContext> options) : IDbContextFactory<KafeDbContext>
{
    public KafeDbContext CreateDbContext() => new(options);
}