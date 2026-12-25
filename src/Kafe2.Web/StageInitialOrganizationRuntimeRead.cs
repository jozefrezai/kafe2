using System.Data;
using Microsoft.Data.SqlClient;
namespace Kafe2.Web;

// Read-only live startup verification extracted from independently reviewed marker-aware diagnostic.
// This helper cannot open connections, set grants, read private credentials or write a provider receipt.
internal static class StageInitialOrganizationRuntimeRead
{
    private const string Catalog="db89674",Server="db89674.databaseasp.net";
    private static readonly Guid Deployment=StageInitialOrganizationActivation.Deployment;
    internal sealed record ObjectRights(string Name,int? Select,int? Insert,int? Update,int? Delete,int? Execute,int? Alter,int? Control,int? References,int? TakeOwnership,int? ViewDefinition);
    internal sealed record Snapshot(string Catalog,string Login,string User,string Schema,string Authentication,int TranCount,bool NormalPrincipal,bool NoFixedRoles,bool NoBroadSchemaRights,bool MarkerVisible,bool MarkerExact,bool AuditExact,
        string[] Direct,ObjectRights[] Effective,string[] DatabasePermissions,int ExplicitRoles,string[] HistoryV1,string[] HistoryV2,string[] HistoryV3,bool IntegrationSafe,string ServerEncryptionFlag,PermissionError[] OptionalDmvErrors);
    internal enum Checkpoint { None, Open, Identity, Direct, Database, Effective, HistoryExecute, HistoryV1, HistoryV2, HistoryV3, Marker, Audit, Integration, Encryption, Validation, Finished }
    internal sealed class Trace {
        public Checkpoint Current {get;private set;} public Checkpoint LastCompleted {get;private set;}
        public PermissionError[] OptionalDmvErrors {get;private set;}=[];
        // Only the optional own-session DMV read may record an unavailable permission receipt.
        // No mixed/unknown error or mismatched severity is swallowed. Actual required metadata and TLS predicates still run.
        public bool TryRecordOptionalDmvDenial(PermissionError[] errors){if(Current!=Checkpoint.Encryption||LastCompleted!=Checkpoint.Integration||OptionalDmvErrors.Length!=0||errors.Length!=1||errors.Any(x=>!IsOptionalDmvPermission(x)))return false;OptionalDmvErrors=errors.ToArray();return true;}
        public void Begin(Checkpoint next){if((int)next!=(int)Current+1||Current!=LastCompleted)throw new InvalidOperationException();Current=next;}
        public void Complete(){if(Current==Checkpoint.None||Current==LastCompleted)throw new InvalidOperationException();LastCompleted=Current;}
    }
    internal sealed record PermissionError(int Number,int Class);
    internal static bool IsOptionalDmvPermission(PermissionError e)=>e is {Number:371,Class:14};
    internal static string[] Rights(string mode)=>mode=="runtime"?StageInitialOrganizationExpected.RuntimeRights:throw new ArgumentException("Invalid proof mode.");
    internal static bool ValidEncryption(string flag,PermissionError[] errors)=>flag=="Encrypted"&&errors.Length==0||flag=="Unavailable"&&errors.Length==1&&IsOptionalDmvPermission(errors[0]);
    internal static string DmvScalarFlag(object? value)=>value is string text&&text.Equals("TRUE",StringComparison.OrdinalIgnoreCase)?"Encrypted":"Refused";
    internal static bool Validate(string mode,Snapshot s)=>ValidateReason(mode,s)=="Passed";
    internal static string ValidateReason(string mode,Snapshot s)
    {
        if(mode!="runtime"||s.Catalog!=Catalog||s.Login!=Catalog+"_"+mode||s.User!=s.Login||s.Schema!="dbo"||s.Authentication!="SQL"||s.TranCount!=0||!s.NormalPrincipal||!s.NoFixedRoles||!s.NoBroadSchemaRights||!s.MarkerVisible||!s.MarkerExact||!s.AuditExact||s.ExplicitRoles!=0||!s.IntegrationSafe||!ValidEncryption(s.ServerEncryptionFlag,s.OptionalDmvErrors))return "IdentityOrTransport";
        var expected=Rights(mode);if(!s.Direct.Order(StringComparer.Ordinal).SequenceEqual(expected.Append("DATABASE:CONNECT").Order(StringComparer.Ordinal),StringComparer.Ordinal))return "DirectRights";
        if(!s.DatabasePermissions.Contains("CONNECT",StringComparer.Ordinal)||s.DatabasePermissions.Distinct(StringComparer.Ordinal).Count()!=s.DatabasePermissions.Length||s.DatabasePermissions.Any(x=>x is not ("CONNECT" or "VIEW ANY COLUMN ENCRYPTION KEY DEFINITION" or "VIEW ANY COLUMN MASTER KEY DEFINITION")))return "DatabaseRights";
        if(!s.HistoryV1.Order(StringComparer.Ordinal).SequenceEqual(StageInitialOrganizationExpected.HistoryV1.Order(StringComparer.Ordinal),StringComparer.Ordinal)||!s.HistoryV2.Order(StringComparer.Ordinal).SequenceEqual(StageInitialOrganizationExpected.HistoryV2.Order(StringComparer.Ordinal),StringComparer.Ordinal)||!s.HistoryV3.Order(StringComparer.Ordinal).SequenceEqual(StageInitialOrganizationExpected.HistoryV3.Order(StringComparer.Ordinal),StringComparer.Ordinal))return "History";
        if(s.Effective.Length!=172||!s.Effective.Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(StageInitialOrganizationExpected.Objects.Order(StringComparer.Ordinal),StringComparer.Ordinal))return "ObjectInventory";
        // Actual owner postverify previously showed all 171 object permissions visible. New proof requires
        // known expected flags and exact outside zeros on applicable table S/I/U; no NULL=zero success.
        foreach(var o in s.Effective){
            foreach(var (perm,flag) in new (string,int?)[]{("SELECT",o.Select),("INSERT",o.Insert),("UPDATE",o.Update)})if(flag!=(expected.Contains(o.Name+":"+perm,StringComparer.Ordinal)?1:0))return "ObjectExpectedRights";
            foreach(var flag in new[]{o.Delete,o.Execute,o.Alter,o.Control,o.References,o.TakeOwnership,o.ViewDefinition})if(flag==1||flag is <0 or >1)return "ObjectUnexpectedRights"; // unsupported flags may be NULL, not a proof of absence
        }
        return "Passed";
    }
    // Static owner-known object names are not caller inputs. Read-only SQL per command.
    internal const string IdentitySql="""
      SELECT DB_NAME(),ORIGINAL_LOGIN(),USER_NAME(),SCHEMA_NAME(),CONVERT(nvarchar(32),CONNECTIONPROPERTY('auth_scheme')),
      @@TRANCOUNT,CONVERT(int,CASE WHEN EXISTS(SELECT 1 FROM sys.database_principals WHERE principal_id=USER_ID() AND type='S' AND authentication_type_desc='INSTANCE' AND default_schema_name=N'dbo' AND is_fixed_role=0) THEN 1 ELSE 0 END),
      CONVERT(int,CASE WHEN EXISTS(SELECT 1 FROM (VALUES(N'db_owner'),(N'db_ddladmin'),(N'db_securityadmin'),(N'db_accessadmin'),(N'db_backupoperator'),(N'db_datareader'),(N'db_datawriter'),(N'db_denydatareader'),(N'db_denydatawriter')) r(n) WHERE ISNULL(IS_MEMBER(n),-1)<>0) THEN 0 ELSE 1 END),
      CONVERT(int,CASE WHEN EXISTS(SELECT 1 FROM (VALUES(N'dbo'),(N'v2'),(N'v3')) s(n) CROSS APPLY(VALUES(N'SELECT'),(N'INSERT'),(N'UPDATE'),(N'DELETE'),(N'EXECUTE'),(N'CONTROL'),(N'ALTER'),(N'VIEW DEFINITION')) p(n) WHERE HAS_PERMS_BY_NAME(s.n,'SCHEMA',p.n)=1) THEN 0 ELSE 1 END),
      CONVERT(bit,CASE WHEN OBJECT_ID(N'dbo.Kafe2StageMarker') IS NOT NULL THEN 1 ELSE 0 END),
      (SELECT COUNT(*) FROM sys.database_role_members WHERE member_principal_id=USER_ID());
      """;
    internal const string DirectSql="""
      SELECT d.class,d.major_id,d.minor_id,d.state,d.permission_name,OBJECT_SCHEMA_NAME(d.major_id),OBJECT_NAME(d.major_id)
      FROM sys.database_permissions d WHERE d.grantee_principal_id=USER_ID();
      """;
    internal const string DatabaseSql="SELECT permission_name FROM sys.fn_my_permissions(NULL,'DATABASE');";
    internal const string HistorySql="SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory;\nSELECT MigrationId,ProductVersion FROM v2.__GrowthMigrationsHistory;\nSELECT MigrationId,ProductVersion FROM dbo.__KafeV3WebMigrationsHistory;";
    internal const string MarkerSql="SELECT CONVERT(int,CASE WHEN (SELECT COUNT_BIG(*) FROM dbo.Kafe2StageMarker)=1 AND EXISTS(SELECT 1 FROM dbo.Kafe2StageMarker WHERE DeploymentId=@deployment AND SchemaVersion=3 AND SyntheticOnly=1 AND OutboundIntegrationsEnabled=0) THEN 1 ELSE 0 END);";
    internal const string AuditSql="SELECT CONVERT(int,CASE WHEN (SELECT COUNT_BIG(*) FROM dbo.AuditRecords)=1 AND EXISTS(SELECT 1 FROM dbo.AuditRecords WHERE Id='efaff042-e71e-81c0-a55e-88d3c488f07f' AND ActorId IS NULL AND BranchId IS NULL AND CorrelationId='ebe8d574-ad20-4fcb-9cea-e518522b4790' AND TargetId=@deployment AND CONVERT(varbinary(192),Action)=CONVERT(varbinary(192),N'StageFixtureSeedCommitted') AND CONVERT(varbinary(192),TargetKind)=CONVERT(varbinary(192),N'StageSyntheticDeployment') AND CONVERT(varbinary(192),ReasonCode)=CONVERT(varbinary(192),@digest) AND RecordedUtc=@seeded) THEN 1 ELSE 0 END);";
    internal const string IntegrationSql="SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.IntegrationRevisions) THEN 0 ELSE 1 END AS int);";
    internal const string EncryptionSql="SELECT encrypt_option FROM sys.dm_exec_connections WHERE session_id=@@SPID;";
    internal static string EffectiveSql()=>"SELECT o.Name,"+string.Join(',',new[]{"SELECT","INSERT","UPDATE","DELETE","EXECUTE","ALTER","CONTROL","REFERENCES","TAKE OWNERSHIP","VIEW DEFINITION"}.Select(p=>"HAS_PERMS_BY_NAME(o.Name,'OBJECT','"+p+"')"))+" FROM (VALUES "+string.Join(',',StageInitialOrganizationExpected.Objects.Select(x=>"(N'"+x.Replace("'","''")+"')"))+") o(Name);";
    internal static async Task<bool> VerifyAsync(SqlConnection connection,StageInitialOrganizationActivation.Verified activation,CancellationToken ct)
    {
        if(!activation.Actual||!activation.IsFresh(DateTimeOffset.UtcNow)||connection.State!=ConnectionState.Open||connection.Database!=Catalog||connection.DataSource!=Server)return false;
        var trace=new Trace();trace.Begin(Checkpoint.Open);trace.Complete();
        var snapshot=await ReadAsync(connection,trace,activation,ct);
        trace.Begin(Checkpoint.Validation);var accepted=Validate("runtime",snapshot);trace.Complete();
        return accepted&&activation.IsFresh(DateTimeOffset.UtcNow);
    }
    private static async Task<Snapshot> ReadAsync(SqlConnection connection,Trace trace,StageInitialOrganizationActivation.Verified activation,CancellationToken ct)
    {
        SqlCommand Command(string sql)=>new(sql,connection){CommandTimeout=5};
        string db,login,user,schema,auth;int tran,roles;bool principal,fixedRoles,noSchema,marker;
        trace.Begin(Checkpoint.Identity);await using(var cmd=Command(IdentitySql))await using(var r=await cmd.ExecuteReaderAsync(ct)){
            if(!await r.ReadAsync(ct))throw new InvalidOperationException();db=r.GetString(0);login=r.GetString(1);user=r.GetString(2);schema=r.GetString(3);auth=r.GetString(4);tran=r.GetInt32(5);principal=r.GetInt32(6)==1;fixedRoles=r.GetInt32(7)==1;noSchema=r.GetInt32(8)==1;marker=r.GetBoolean(9);roles=r.GetInt32(10);if(await r.ReadAsync(ct))throw new InvalidOperationException();}
        trace.Complete();trace.Begin(Checkpoint.Direct);var direct=new List<string>();await using(var cmd=Command(DirectSql))await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct)){
            if(direct.Count>=64||r.GetString(3)!="G"||r.GetInt32(2)!=0)throw new InvalidOperationException();var kind=r.GetByte(0);var perm=r.GetString(4);if(kind==0&&r.GetInt32(1)==0&&perm=="CONNECT")direct.Add("DATABASE:CONNECT");else if(kind==1&&!r.IsDBNull(5)&&!r.IsDBNull(6))direct.Add(r.GetString(5)+"."+r.GetString(6)+":"+perm);else throw new InvalidOperationException();}
        trace.Complete();trace.Begin(Checkpoint.Database);var database=new List<string>();await using(var cmd=Command(DatabaseSql))await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct)){if(database.Count>=32)throw new InvalidOperationException();database.Add(r.GetString(0));}
        trace.Complete();trace.Begin(Checkpoint.Effective);var objects=new List<ObjectRights>();await using(var cmd=Command(EffectiveSql()))await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct)){
            if(objects.Count>=172)throw new InvalidOperationException();int? F(int i)=>r.IsDBNull(i)?null:r.GetInt32(i);objects.Add(new(r.GetString(0),F(1),F(2),F(3),F(4),F(5),F(6),F(7),F(8),F(9),F(10)));}
        trace.Complete();trace.Begin(Checkpoint.HistoryExecute);var histories=new List<string[]>();await using(var cmd=Command(HistorySql))await using(var r=await cmd.ExecuteReaderAsync(ct)){
            trace.Complete();for(int i=0;i<3;i++){trace.Begin((Checkpoint)((int)Checkpoint.HistoryV1+i));var h=new List<string>();while(await r.ReadAsync(ct)){if(h.Count>=70||r.GetString(1)!="10.0.16")throw new InvalidOperationException();h.Add(r.GetString(0));}histories.Add(h.ToArray());if((i<2)!=await r.NextResultAsync(ct))throw new InvalidOperationException();trace.Complete();}}
        trace.Begin(Checkpoint.Marker);bool markerExact;await using(var cmd=Command(MarkerSql)){cmd.Parameters.Add("@deployment",SqlDbType.UniqueIdentifier).Value=Deployment;markerExact=await cmd.ExecuteScalarAsync(ct) is int v&&v==1;}trace.Complete();
        trace.Begin(Checkpoint.Audit);bool auditExact;await using(var cmd=Command(AuditSql)){cmd.Parameters.Add("@deployment",SqlDbType.UniqueIdentifier).Value=Deployment;cmd.Parameters.Add("@digest",SqlDbType.NVarChar,64).Value=activation.Evidence.Plan;var seeded=cmd.Parameters.Add("@seeded",SqlDbType.DateTimeOffset);seeded.Scale=7;seeded.Value=activation.Evidence.SeededUtc;auditExact=await cmd.ExecuteScalarAsync(ct) is int v&&v==1;}trace.Complete();
        trace.Begin(Checkpoint.Integration);bool safe;await using(var cmd=Command(IntegrationSql))safe=await cmd.ExecuteScalarAsync(ct) is int v&&v==1;
        trace.Complete();trace.Begin(Checkpoint.Encryption);var flag="Unavailable";try{await using var cmd=Command(EncryptionSql);var value=await cmd.ExecuteScalarAsync(ct);flag=DmvScalarFlag(value);}catch(SqlException e){if(!trace.TryRecordOptionalDmvDenial(e.Errors.Cast<SqlError>().Select(x=>new PermissionError(x.Number,x.Class)).ToArray()))throw; /* own-session metadata permission unavailable; successful mandatory validated TLS open remains required */}
        trace.Complete();return new(db,login,user,schema,auth,tran,principal,fixedRoles,noSchema,marker,markerExact,auditExact,direct.ToArray(),objects.ToArray(),database.ToArray(),roles,histories[0],histories[1],histories[2],safe,flag,trace.OptionalDmvErrors);
    }
}
