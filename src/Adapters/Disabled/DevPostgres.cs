using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using AI.SQG.Adapters.Abstractions;
using AI.SQG.SharedKernel;

namespace AI.SQG.Adapters.Disabled;

// Windows local DEV only. No administrator credential is loaded by the application.
public sealed class DevPostgres : IDataSessions
{
    private readonly Dictionary<string, Login> logins;
    private readonly Login? roleAdminLogin;
    private readonly string wizardMigration;
    private readonly string finalReturnMigration;
    private readonly string uniqueBasisMigration;
    private readonly string withdrawMigration;
    private readonly string rlsIsolationMigration;
    public sealed record Login(string Role, string Password);
    public DevPostgres(string root, bool isDevelopment)
    {
        if (!isDevelopment || !OperatingSystem.IsWindows()) throw new InvalidOperationException("DEV Windows only.");
        var dll = Path.Combine(root, "artifacts/tools/postgresql18/pgsql/bin/libpq.dll");
        Native.Initialize(dll);
        wizardMigration="AI-SQG DEV wizard005 "+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            File.ReadAllText(Path.Combine(root,"database/wizard-dev-005.sql")).Replace("\r\n","\n"))));
        finalReturnMigration="AI-SQG DEV wizard006 "+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            File.ReadAllText(Path.Combine(root,"database/wizard-dev-006.sql")).Replace("\r\n","\n"))));
        uniqueBasisMigration="AI-SQG DEV wizard007 "+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            File.ReadAllText(Path.Combine(root,"database/wizard-dev-007.sql")).Replace("\r\n","\n"))));
        withdrawMigration="AI-SQG DEV wizard008 "+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            File.ReadAllText(Path.Combine(root,"database/wizard-dev-008.sql")).Replace("\r\n","\n"))))+"|009 "+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            File.ReadAllText(Path.Combine(root,"database/wizard-dev-009.sql")).Replace("\r\n","\n"))));
        rlsIsolationMigration="AI-SQG DEV identity011 "+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            File.ReadAllText(Path.Combine(root,"database/identity-dev-011.sql")).Replace("\r\n","\n"))));
        logins = JsonSerializer.Deserialize<Dictionary<string, Login>>(Unprotect(File.ReadAllBytes(
            Path.Combine(root,"artifacts/local-secrets/postgres-dev/phase1-logins.dpapi"))))
            ?? throw new InvalidOperationException("DEV credentials unavailable.");
        if (logins.Count != 5 || logins.Any(x => x.Key switch {
            "dev-engineer" => x.Value.Role != "ai_sqg_p1_engineer",
            "dev-reviewer" => x.Value.Role != "ai_sqg_p1_reviewer",
            "dev-observer" => x.Value.Role != "ai_sqg_p1_observer",
            "dev-acceptance" => x.Value.Role != "ai_sqg_p1_acceptance",
            "dev-release" => x.Value.Role != "ai_sqg_p1_release", _ => true }))
            throw new InvalidOperationException("Unexpected DEV identities.");
        var roleAdminPath = Path.Combine(root, "artifacts/local-secrets/postgres-dev/identity-role-admin.dpapi");
        if (File.Exists(roleAdminPath))
        {
            roleAdminLogin = JsonSerializer.Deserialize<Login>(Unprotect(File.ReadAllBytes(roleAdminPath)));
            if (roleAdminLogin is not null && roleAdminLogin.Role != "ai_sqg_p1_role_admin")
                throw new InvalidOperationException("Unexpected role admin DB identity.");
        }
    }
    public IDataSession Open(string verifiedSubject)
    {
        if (verifiedSubject == "role-admin")
        {
            if (roleAdminLogin is null) throw new InvalidOperationException("identity-role-admin DPAPI 憑證尚未就緒。");
            return new Session(roleAdminLogin, wizardMigration, finalReturnMigration, uniqueBasisMigration, withdrawMigration, rlsIsolationMigration, null, checkMigrations: false);
        }
        if (logins.TryGetValue(verifiedSubject, out var login))
            return new Session(login, wizardMigration, finalReturnMigration, uniqueBasisMigration, withdrawMigration, rlsIsolationMigration, null, checkMigrations: true);
        if (verifiedSubject.StartsWith("csit:", StringComparison.Ordinal) && verifiedSubject.Length <= 125)
        {
            var opKey = WorkspaceOperationContext.Current switch
            {
                WorkspaceAction.AuthorDraft => "dev-engineer",
                WorkspaceAction.ReviewGate1 => "dev-reviewer",
                WorkspaceAction.AcceptUse => "dev-acceptance",
                WorkspaceAction.CloseCase => "dev-release",
                _ => "dev-observer"
            };
            return new Session(logins[opKey], wizardMigration, finalReturnMigration, uniqueBasisMigration, withdrawMigration, rlsIsolationMigration, verifiedSubject, checkMigrations: true);
        }
        throw new UnauthorizedAccessException("請先登入系統。");
    }
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public nint Data; }
    [DllImport("crypt32.dll", SetLastError=true)] private static extern bool CryptUnprotectData(ref Blob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint value);
    private static byte[] Unprotect(byte[] data)
    {
        var pointer=Marshal.AllocHGlobal(data.Length);
        try {
            Marshal.Copy(data,0,pointer,data.Length); var input=new Blob { Length=data.Length,Data=pointer };
            if (!CryptUnprotectData(ref input,0,0,0,0,1,out var output)) throw new InvalidOperationException("DPAPI unavailable for this Windows account.");
            try { var result=new byte[output.Length]; Marshal.Copy(output.Data,result,0,result.Length); return result; }
            finally { Marshal.Copy(new byte[output.Length],0,output.Data,output.Length); LocalFree(output.Data); }
        } finally { Marshal.FreeHGlobal(pointer); }
    }
    private sealed class Session : IDataSession
    {
        private nint connection;
        public Session(Login login,string wizardMigration,string finalReturnMigration,string uniqueBasisMigration,string withdrawMigration,string rlsIsolationMigration,string? verifiedSubject=null,bool checkMigrations=true)
        {
            using var keys=new Utf8Array(["host","port","dbname","user","password","connect_timeout","application_name",null]);
            using var values=new Utf8Array(["127.0.0.1","5432","ai_sqg_phase1_dev",login.Role,login.Password,"5","AI-SQG-Phase1-DEV",null]);
            connection=Native.PQconnectdbParams(keys.Values,values.Values,0);
            if (connection==0 || Native.PQstatus(connection)!=0) { Dispose(); throw new InvalidOperationException("DEV database connection failed."); }
            try {
                Query("BEGIN");
                if (Query("SELECT current_database(),current_setting('cluster_name')")[0] is not ["ai_sqg_phase1_dev","AI-SQG DEV"])
                    throw new InvalidOperationException("Wrong DEV database.");
                if (checkMigrations)
                {
                    var migration=Query("SELECT shobj_description(oid,'pg_database') FROM pg_database WHERE datname=current_database()")[0][0];
                    if(migration is null || !migration.StartsWith("AI-SQG Phase1 DEV migration001 ",StringComparison.Ordinal) || !migration.Contains("|002 ",StringComparison.Ordinal))
                        throw new InvalidOperationException("Phase1 migrations have not been verified.");
                    if(Query("SELECT col_description('design.design_baseline'::regclass,attnum) FROM pg_attribute WHERE attrelid='design.design_baseline'::regclass AND attname='baseline_kind'") is not [var marker] || marker[0]!=wizardMigration)
                        throw new InvalidOperationException("DEV Wizard migration has not been verified.");
                    if(Query("SELECT col_description('reviews.review_case'::regclass,attnum) FROM pg_attribute WHERE attrelid='reviews.review_case'::regclass AND attname='wizard_step'")[0][0]!=finalReturnMigration)
                        throw new InvalidOperationException("DEV final return migration has not been verified.");
                    if(Query("SELECT obj_description(to_regclass('design.engineer_version_once'),'pg_class')")[0][0]!=uniqueBasisMigration)
                        throw new InvalidOperationException("DEV unique engineering basis migration has not been verified.");
                    if(Query("SELECT col_description('design.design_baseline'::regclass,attnum) FROM pg_attribute WHERE attrelid='design.design_baseline'::regclass AND attname='confirmed_at'")[0][0]!=withdrawMigration)
                        throw new InvalidOperationException("DEV pending design transition migration has not been verified.");
                    if(Query("SELECT obj_description(to_regclass('governance.project_membership'),'pg_class')")[0][0]!=rlsIsolationMigration)
                        throw new InvalidOperationException("DEV per-subject RLS isolation migration has not been verified.");
                }
                if (!string.IsNullOrWhiteSpace(verifiedSubject))
                    Query("SELECT set_config('ai_sqg.verified_subject', $1, true)", verifiedSubject);
                Query("SET LOCAL statement_timeout='10s'");
                Query("SET LOCAL lock_timeout='5s'");
            } catch { Dispose(); throw; }
        }
        public List<string?[]> Query(string sql, params string?[] values)
        {
            using var parameters=new Utf8Array(values);
            var result=Native.PQexecParams(connection,sql,values.Length,0,parameters.Values,0,0,0);
            try {
                if (result==0 || Native.PQresultStatus(result) is not (1 or 2)) {
                    var sqlStatePtr = result != 0 ? Native.PQresultErrorField(result, 0x43) : 0;
                    var sqlState = sqlStatePtr != 0 ? Marshal.PtrToStringUTF8(sqlStatePtr) : "UNKNOWN";
                    Console.Error.WriteLine($"[AI-SQG-DB] Query rejected SQLSTATE={sqlState}");
                    throw new InvalidOperationException("資料操作未完成，請確認權限、狀態與版本。");
                }
                var rows=new List<string?[]>();
                for(var i=0;i<Native.PQntuples(result);i++) {
                    var row=new string?[Native.PQnfields(result)];
                    for(var j=0;j<row.Length;j++) row[j]=Native.PQgetisnull(result,i,j)!=0 ? null : Marshal.PtrToStringUTF8(Native.PQgetvalue(result,i,j));
                    rows.Add(row);
                }
                return rows;
            } finally { if(result!=0) Native.PQclear(result); }
        }
        public void Commit() => Query("COMMIT");
        public void Dispose() { if(connection!=0) { Native.PQfinish(connection); connection=0; } }
    }
    private sealed class Utf8Array : IDisposable
    {
        public nint[] Values { get; }
        public Utf8Array(string?[] strings) => Values=strings.Select(s=>s is null ? 0 : Marshal.StringToCoTaskMemUTF8(s)).ToArray();
        public void Dispose() { foreach(var p in Values) if(p!=0) Marshal.ZeroFreeCoTaskMemUTF8(p); }
    }
    private static class Native
    {
        private static bool initialized;
        public static void Initialize(string path)
        {
            if(initialized) return;
            NativeLibrary.SetDllImportResolver(typeof(DevPostgres).Assembly,(name,assembly,_) => name=="ai_sqg_libpq"
                ? NativeLibrary.Load(path,assembly,DllImportSearchPath.UseDllDirectoryForDependencies) : 0);
            initialized=true;
        }
        [DllImport("ai_sqg_libpq")] public static extern nint PQconnectdbParams([In] nint[] keys,[In] nint[] values,int expand);
        [DllImport("ai_sqg_libpq")] public static extern int PQstatus(nint c);
        [DllImport("ai_sqg_libpq")] public static extern void PQfinish(nint c);
        [DllImport("ai_sqg_libpq")] public static extern nint PQexecParams(nint c,[MarshalAs(UnmanagedType.LPUTF8Str)] string sql,int count,nint types,[In] nint[] values,nint lengths,nint formats,int resultFormat);
        [DllImport("ai_sqg_libpq")] public static extern int PQresultStatus(nint r);
        [DllImport("ai_sqg_libpq")] public static extern int PQntuples(nint r);
        [DllImport("ai_sqg_libpq")] public static extern int PQnfields(nint r);
        [DllImport("ai_sqg_libpq")] public static extern int PQgetisnull(nint r,int i,int j);
        [DllImport("ai_sqg_libpq")] public static extern nint PQgetvalue(nint r,int i,int j);
        [DllImport("ai_sqg_libpq")] public static extern nint PQresultErrorField(nint r,int fieldcode);
        [DllImport("ai_sqg_libpq")] public static extern void PQclear(nint r);
    }
}

public sealed class DevArtifactStore(string root) : IArtifactStore
{
    private readonly string directory=Path.GetFullPath(Path.Combine(root,"artifacts/local-secrets/postgres-dev/phase1-artifacts"));
    private string Resolve(string key)
    {
        _=new AI.SQG.SharedKernel.ArtifactLocation("phase1-dev",key);
        var path=Path.GetFullPath(Path.Combine(directory,key));
        if(!path.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException();
        for(var parent=Path.GetDirectoryName(path);parent is not null && parent.Length>=directory.Length;parent=Path.GetDirectoryName(parent))
            if(Directory.Exists(parent) && (File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0) throw new UnauthorizedAccessException();
        return path;
    }
    public string Put(Guid project,Guid intake,Guid id,string extension,byte[] bytes)
    {
        var key=$"{project:D}/{intake:D}/{id:D}{extension}";var path=Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);stream.Write(bytes);
        return key;
    }
    public byte[] Read(string key,string expectedDigest)
    {
        var path=Resolve(key);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new UnauthorizedAccessException();
        var bytes=File.ReadAllBytes(path);
        if(Convert.ToHexStringLower(SHA256.HashData(bytes))!=expectedDigest) throw new InvalidOperationException("附件完整性檢查失敗。");
        return bytes;
    }
}
