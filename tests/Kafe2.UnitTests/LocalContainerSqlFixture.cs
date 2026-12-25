using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Kafe2.UnitTests;
public sealed class ContainerSqlFactAttribute:FactAttribute
{
    public ContainerSqlFactAttribute(){if(Environment.GetEnvironmentVariable("KAFE2_LOCAL_CONTAINER_TESTS")!="V36")Skip="Explicit disposable V36 local SQL container opt-in required.";}
}
internal sealed class LocalContainerSqlFixture:IAsyncDisposable
{
    private const string Server="127.0.0.1,1433";
    private readonly string name="Kafe2_Test_Phase01_"+Guid.NewGuid().ToString("N")[..12];
    private bool owned;
    internal static void RequireEnabled(){if(Environment.GetEnvironmentVariable("KAFE2_LOCAL_CONTAINER_TESTS")!="V36")throw new InvalidOperationException("Local container opt-in required.");}
    internal static string Connection(string catalog)
    {
        RequireEnabled();
        if(!System.Text.RegularExpressions.Regex.IsMatch(catalog,@"\AKafe2_Test_Phase01_[a-f0-9]{12}\z"))throw new InvalidOperationException("Unexpected synthetic database name.");
        var password=Environment.GetEnvironmentVariable("KAFE2_SQL_TEST_PASSWORD");
        if(string.IsNullOrEmpty(password))throw new InvalidOperationException("Missing isolated local container password.");
        return new SqlConnectionStringBuilder{DataSource=Server,InitialCatalog=catalog,UserID="sa",Password=password,Encrypt=SqlConnectionEncryptOption.Mandatory,TrustServerCertificate=true,IntegratedSecurity=false,PersistSecurityInfo=false,Pooling=false,ConnectTimeout=10,ConnectRetryCount=0,ApplicationName="Kafe2.V36.OwnerCatalog.ContainerTest"}.ConnectionString;
    }
    internal KafeDbContext Context()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(Connection(name)).Options);
    internal static async Task<LocalContainerSqlFixture> CreateAsync()
    {
        var fixture=new LocalContainerSqlFixture();
        await using var seed=fixture.Context();
        if(await seed.Database.CanConnectAsync())throw new InvalidOperationException("Unexpected pre-existing database.");
        await seed.Database.MigrateAsync();
        fixture.owned=true;
        return fixture;
    }
    public async ValueTask DisposeAsync(){if(!owned)return;owned=false;await using var db=Context();await db.Database.EnsureDeletedAsync();}
}
