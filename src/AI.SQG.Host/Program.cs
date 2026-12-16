using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AI.SQG.Adapters.Abstractions;
using AI.SQG.Adapters.Disabled;
using AI.SQG.Catalog.Application;
using AI.SQG.Catalog.Contracts;
using AI.SQG.Design.Application;
using AI.SQG.Design.Contracts;
using AI.SQG.Governance.Application;
using AI.SQG.Governance.Contracts;
using AI.SQG.Governance.Domain;
using AI.SQG.Reviews.Application;
using AI.SQG.SharedKernel;
using AI.SQG.Host;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using System.Text.Json;
using System.Reflection;

var root=new DirectoryInfo(Directory.GetCurrentDirectory());
while(!File.Exists(Path.Combine(root.FullName,"AI-SQG.sln"))) root=root.Parent ?? throw new DirectoryNotFoundException("Run from the AI-SQG workspace.");
var repository=root.FullName;
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=args,ContentRootPath=repository,WebRootPath=Path.Combine(repository,"src/AI.SQG.Host/wwwroot")});
if(!builder.Environment.IsDevelopment() || !OperatingSystem.IsWindows())
    throw new InvalidOperationException("AI-SQG DEV may only run in Development on the authorized Windows workstation.");
static bool IsPrivateLanIpv4(IPAddress ip){
    if(ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
    if(ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork) return false;
    var b=ip.GetAddressBytes();
    return b[0]==10 || (b[0]==172 && b[1]>=16 && b[1]<=31) || (b[0]==192 && b[1]==168);
}
IPAddress? lanListenIp=null;
var lanListenPort=5080;
var httpsPort=5443;
DevHttpsCertProvider? devHttpsCerts=null;
var allowedLanHosts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var allowedClientIps=new HashSet<IPAddress>();
var trustedProxies=new HashSet<IPAddress>();
var lanConfigPath=Path.Combine(repository,"artifacts/local-secrets/lan-entry.dev.json");
if(File.Exists(lanConfigPath)){
    try{
        using var doc=JsonDocument.Parse(File.ReadAllText(lanConfigPath));
        var rootEl=doc.RootElement;
        if(rootEl.TryGetProperty("listenIp",out var lipEl) && IPAddress.TryParse(lipEl.GetString()?.Trim(),out var lip) && IsPrivateLanIpv4(lip))
            lanListenIp=lip.IsIPv4MappedToIPv6?lip.MapToIPv4():lip;
        if(rootEl.TryGetProperty("listenPort",out var lpEl) && lpEl.TryGetInt32(out var lp) && lp>=1024 && lp<=65535)
            lanListenPort=lp;
        if(rootEl.TryGetProperty("allowedHosts",out var hostsEl) && hostsEl.ValueKind==JsonValueKind.Array){
            foreach(var item in hostsEl.EnumerateArray()){
                var h=item.GetString()?.Trim();
                if(!string.IsNullOrEmpty(h)&&!h.Contains('*')&&!h.Contains(':')&&!h.Any(char.IsWhiteSpace)) allowedLanHosts.Add(h);
            }
        }
        if(rootEl.TryGetProperty("allowedClientIps",out var ipsEl) && ipsEl.ValueKind==JsonValueKind.Array){
            foreach(var item in ipsEl.EnumerateArray()){
                if(IPAddress.TryParse(item.GetString()?.Trim(),out var cip) && IsPrivateLanIpv4(cip))
                    allowedClientIps.Add(cip.IsIPv4MappedToIPv6?cip.MapToIPv4():cip);
            }
        }
        if(rootEl.TryGetProperty("trustedProxies",out var proxEl) && proxEl.ValueKind==JsonValueKind.Array){
            foreach(var item in proxEl.EnumerateArray()){
                if(IPAddress.TryParse(item.GetString()?.Trim(),out var pip) && IsPrivateLanIpv4(pip))
                    trustedProxies.Add(pip.IsIPv4MappedToIPv6?pip.MapToIPv4():pip);
            }
        }
        if(rootEl.TryGetProperty("httpsPort",out var hpEl) && hpEl.TryGetInt32(out var hp) && hp>=1024 && hp<=65535)
            httpsPort=hp;
        if(rootEl.TryGetProperty("httpsCertPath",out var cpEl) && rootEl.TryGetProperty("httpsPwdDpapiPath",out var ppEl)){
            var certFull=Path.GetFullPath(Path.Combine(repository,cpEl.GetString()??""));
            var pwdFull=Path.GetFullPath(Path.Combine(repository,ppEl.GetString()??""));
            if(File.Exists(certFull) && File.Exists(pwdFull))
                devHttpsCerts=new DevHttpsCertProvider(certFull,pwdFull,Path.Combine(Path.GetDirectoryName(certFull)!,"ai-sqg-dev-root-ca.cer"),Path.Combine(repository,"artifacts/verification/https-cert-status.json"));
        }
    }catch{}
}
builder.WebHost.ConfigureKestrel(o=>{
    o.Listen(IPAddress.Loopback,5080);
    if(lanListenIp is not null && (allowedClientIps.Count>0 || trustedProxies.Count>0))
        o.Listen(lanListenIp,lanListenPort);
    if(devHttpsCerts is not null){
        o.Listen(IPAddress.Loopback,httpsPort,lo=>lo.UseHttps(ho=>ho.ServerCertificateSelector=(_,_)=>devHttpsCerts.GetCertificate()));
        if(lanListenIp is not null && (allowedClientIps.Count>0 || trustedProxies.Count>0))
            o.Listen(lanListenIp,httpsPort,lo=>lo.UseHttps(ho=>ho.ServerCertificateSelector=(_,_)=>devHttpsCerts.GetCertificate()));
    }
    o.Limits.MaxRequestBodySize=25*1024*1024;
    o.Limits.KeepAliveTimeout=TimeSpan.FromMinutes(30);
});
builder.Services.AddRazorComponents();builder.Services.AddCascadingAuthenticationState();builder.Services.AddHttpContextAccessor();
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(repository,"artifacts/local-secrets/postgres-dev/phase1-cookie-keys"))).ProtectKeysWithDpapi();
var sharedIdentityProvider=SharedIdentityOidcProvider.CreateFromLocalConfig(repository,builder.Environment.IsDevelopment());
builder.Services.AddSingleton<ISharedIdentityProvider>(sharedIdentityProvider);
builder.Services.AddSingleton<ISharedAccountDirectory>(_=>new SharedAccountDirectoryClient(sharedIdentityProvider.LoadedConfig));
var authBuilder=builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o=>{
    o.Cookie.Name="AI-SQG.DEV";o.Cookie.HttpOnly=true;o.Cookie.SameSite=SameSiteMode.Lax;o.Cookie.SecurePolicy=CookieSecurePolicy.SameAsRequest;
    var loginEntry=sharedIdentityProvider.Status.IsConfigured?"/login":"/dev";
    o.LoginPath=loginEntry;o.ExpireTimeSpan=TimeSpan.FromHours(4);
    o.Events.OnRedirectToLogin=c=>{if(c.Request.Path.StartsWithSegments("/api"))c.Response.StatusCode=401;else c.Response.Redirect(loginEntry);return Task.CompletedTask;};
});
if(sharedIdentityProvider.LoadedConfig is { } oidcCfg){
    authBuilder.AddOpenIdConnect("SharedIdentity",o=>{
        o.SignInScheme=CookieAuthenticationDefaults.AuthenticationScheme;
        o.Authority=oidcCfg.Issuer;
        o.ClientId=oidcCfg.ClientId;
        o.ClientSecret=oidcCfg.ClientSecret;
        o.ResponseType=OpenIdConnectResponseType.Code;
        o.UsePkce=true;
        o.RequireHttpsMetadata=true;
        o.GetClaimsFromUserInfoEndpoint=false;
        o.MapInboundClaims=false;
        o.SaveTokens=false;
        o.CallbackPath="/signin-oidc";
        o.SignedOutCallbackPath="/signout-callback-oidc";
        o.BackchannelHttpHandler=new ClientSecretBasicHandler(oidcCfg.TokenEndpoint,oidcCfg.ClientId,oidcCfg.ClientSecret);
        o.Scope.Clear();
        foreach(var sc in oidcCfg.Scopes) o.Scope.Add(sc);
        o.TokenValidationParameters=new TokenValidationParameters{
            ValidateIssuer=true, ValidIssuer=oidcCfg.Issuer,
            ValidateAudience=true, ValidAudience=oidcCfg.ClientId,
            ValidateLifetime=true, ValidateIssuerSigningKey=true,
            ValidAlgorithms=[SecurityAlgorithms.RsaSha256],
            NameClaimType="name", RoleClaimType=oidcCfg.AdminClaimType
        };
        o.Events=new OpenIdConnectEvents{
            OnAuthorizationCodeReceived=ctx=>{
                // CSIT ai-sqg-dev enforces client_secret_basic (HTTP Basic header); omit client credentials from form body.
                if(ctx.TokenEndpointRequest is not null){
                    ctx.TokenEndpointRequest.ClientId=null;
                    ctx.TokenEndpointRequest.ClientSecret=null;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated=ctx=>{
                var p=ctx.Principal;
                var sub=p?.FindFirst("sub")?.Value;
                if(string.IsNullOrWhiteSpace(sub)){ctx.Fail("OIDC token missing sub.");return Task.CompletedTask;}
                var acct=p!.FindFirst("preferred_username")?.Value ?? p.FindFirst("account")?.Value ?? p.FindFirst("unique_name")?.Value ?? p.FindFirst("email")?.Value ?? sub;
                var name=p.FindFirst("name")?.Value ?? acct;
                var email=p.FindFirst("email")?.Value;
                var subjectId="csit:"+sub.Trim();
                // Formal csit_roles Admin Claim ONLY — exact match, never infer admin from account name "admin" or legacy fallbacks.
                var isSharedAdmin=SharedIdentityOidcProvider.HasVerifiedRoleClaim(p.Claims,oidcCfg.AdminClaimType,oidcCfg.AdminClaimValue);
                var store=ctx.HttpContext.RequestServices.GetRequiredService<IdentityRoleStore>();
                store.RecordVerifiedLogin(subjectId,oidcCfg.Issuer,acct,name,email);
                var claims=new List<Claim>{
                    new(ClaimTypes.NameIdentifier,subjectId),
                    new(ClaimTypes.Name,name),
                    new("account",acct),
                    new("identity_mode","SHARED-IDENTITY-OIDC",ClaimValueTypes.String,oidcCfg.Issuer)
                };
                if(!string.IsNullOrWhiteSpace(email))claims.Add(new(ClaimTypes.Email,email));
                if(isSharedAdmin)claims.Add(new(IdentityRoleStore.SharedIdentityAdminClaimType,"true"));
                ctx.Principal=new ClaimsPrincipal(new ClaimsIdentity(claims,"AI-SQG-SHARED-IDENTITY"));
                return Task.CompletedTask;
            },
            OnRemoteFailure=ctx=>{
                var errType=ctx.Failure?.GetType().Name ?? "UnknownError";
                Console.Error.WriteLine($"[AI-SQG-OIDC] Remote authentication failure type={errType}");
                ctx.HandleResponse();
                ctx.Response.Redirect("/login?notice="+Uri.EscapeDataString("公司帳號登入驗證未完成，請重新嘗試；若持續發生請聯繫系統管理員。"));
                return Task.CompletedTask;
            }
        };
    });
}
builder.Services.AddAuthorization();builder.Services.AddAntiforgery(o=>o.HeaderName="X-CSRF-TOKEN");
builder.Services.AddScoped<ICurrentActor,HttpActor>();builder.Services.AddSingleton<IDataSessions>(_=>new DevPostgres(repository,true));
builder.Services.AddScoped<IWorkspaceAuthorization>(sp=>new DevWorkspaceAuthorization(true,sp.GetRequiredService<IDataSessions>()));
builder.Services.AddScoped<IdentityRoleStore>();
builder.Services.AddSingleton<IArtifactStore>(_=>new DevArtifactStore(repository));
builder.Services.AddScoped<IAiAdvisor>(sp=>new TestDesignAdvisor(sp.GetRequiredService<IArtifactStore>(),true));
builder.Services.AddSingleton<IAiAnalysis>(sp=>DgxOllamaAiAnalysis.CreateFromLocalConfig(repository,builder.Environment.IsDevelopment(),sp.GetRequiredService<IArtifactStore>()));
builder.Services.AddSingleton<DisabledAdapters>();
builder.Services.AddSingleton<IGitRevisionReader>(sp=>sp.GetRequiredService<DisabledAdapters>());
builder.Services.AddSingleton<ITestRunner>(sp=>sp.GetRequiredService<DisabledAdapters>());
builder.Services.AddSingleton<ISecurityScanner>(sp=>sp.GetRequiredService<DisabledAdapters>());
builder.Services.AddScoped<IDesignDrafts,DesignDrafts>();
builder.Services.AddSingleton<IDocumentReader,LocalDocumentReader>();
builder.Services.AddScoped<IDesignPreparation,DesignPreparation>();
builder.Services.AddScoped<IApprovalAuthority>(sp=>new DevGateAuthority(sp.GetRequiredService<ICurrentActor>(),sp.GetRequiredService<IDataSessions>(),true));
builder.Services.AddScoped<IGateDecisions,GateDecisions>();builder.Services.AddScoped<ProjectCatalog>();builder.Services.AddScoped<Gate1Workflow>();
builder.Services.AddScoped<IProjectProvisioner,ProjectProvisioner>();builder.Services.AddScoped<IWorkflowDecisions,WorkflowDecisions>();
builder.Services.AddSingleton<IControlledSourceInspector,ControlledSourceInspector>();builder.Services.AddScoped<DevelopmentWorkbench>();builder.Services.AddScoped<WorkbenchCaseIndex>();
var app=builder.Build();
var fwdOptions=new ForwardedHeadersOptions{ForwardedHeaders=ForwardedHeaders.XForwardedFor|ForwardedHeaders.XForwardedProto|ForwardedHeaders.XForwardedHost};
foreach(var proxyIp in trustedProxies) fwdOptions.KnownProxies.Add(proxyIp);
app.UseForwardedHeaders(fwdOptions);
app.UseExceptionHandler(errApp=>errApp.Run(async c=>{
    var feat=c.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>();
    Console.Error.WriteLine($"[AI-SQG-ERR] Unhandled error path={feat?.Path ?? c.Request.Path} type={feat?.Error?.GetType().Name ?? "Unknown"}");
    c.Response.Headers.CacheControl="no-store, no-cache, must-revalidate";c.Response.Headers.Pragma="no-cache";c.Response.Headers.XContentTypeOptions="nosniff";
    if(c.Request.Path.StartsWithSegments("/api")){
        c.Response.StatusCode=500;
        await c.Response.WriteAsJsonAsync(new{error="系統暫時無法完成此操作，請稍後重試或聯繫系統管理員。"});
        return;
    }
    if(c.Request.Path.StartsWithSegments("/signin-oidc")){
        c.Response.Redirect("/login?notice="+Uri.EscapeDataString("公司帳號登入驗證未完成，請重新嘗試；若持續發生請聯繫系統管理員。"));
        return;
    }
    c.Response.StatusCode=500;
    c.Response.ContentType="text/html; charset=utf-8";
    await c.Response.WriteAsync("<!DOCTYPE html><html lang=\"zh-Hant\"><head><meta charset=\"utf-8\"><title>AI-SQG 系統提示</title><link href=\"/app.css\" rel=\"stylesheet\"></head><body><main class=\"page-shell\"><div class=\"card\"><h1>系統暫時無法完成操作</h1><p>請返回首頁重新操作；若問題持續發生，請聯繫系統管理員協助檢查伺服器紀錄。</p><a class=\"btn\" href=\"/\">返回 AI-SQG 首頁</a></div></main></body></html>");
}));
app.Use(async(c,next)=>{
    var reqHost=c.Request.Host.Host;
    var remoteIp=c.Connection.RemoteIpAddress is { } rawIp ? (rawIp.IsIPv4MappedToIPv6 ? rawIp.MapToIPv4() : rawIp) : null;
    var hostOk=reqHost is "127.0.0.1" or "localhost" || allowedLanHosts.Contains(reqHost);
    var ipOk=remoteIp is not null && (IPAddress.IsLoopback(remoteIp) || allowedClientIps.Contains(remoteIp) || trustedProxies.Contains(remoteIp));
    if(!hostOk || !ipOk){c.Response.StatusCode=403;return;}
    c.Response.Headers.CacheControl="no-store, no-cache, must-revalidate";c.Response.Headers.Pragma="no-cache";c.Response.Headers.XContentTypeOptions="nosniff";
    var oidcOrigin=sharedIdentityProvider.LoadedConfig is { } cfg && Uri.TryCreate(cfg.Issuer,UriKind.Absolute,out var iu)?$" {iu.GetLeftPart(UriPartial.Authority)}":"";
    c.Response.Headers.ContentSecurityPolicy=$"default-src 'self'; style-src 'self'; frame-ancestors 'none'; form-action 'self'{oidcOrigin}; base-uri 'self'";
    try{await next();}catch(Exception e)when(e is UnauthorizedAccessException or StaleVersionException or ArgumentException or InvalidOperationException or AntiforgeryValidationException){
        if(c.Response.HasStarted)throw;
        if(e is AntiforgeryValidationException && c.Request.Path.Equals("/dev/sign-in",StringComparison.OrdinalIgnoreCase) && c.Request.Headers.Accept.ToString().Contains("text/html",StringComparison.OrdinalIgnoreCase)){c.Response.StatusCode=303;c.Response.Headers.Location="/dev?notice="+Uri.EscapeDataString("登入頁已逾時或憑證已更新，已自動重新整理，請再點一次進入。");return;}
        if(c.Request.Path.StartsWithSegments("/work-actions") && e is not UnauthorizedAccessException){var msg=e is AntiforgeryValidationException?"表單已逾時，請重新操作。":e.Message;if(c.Items["PreserveStartDraft"] is string draftJson)c.Response.Cookies.Append("AI-SQG.DRAFT.START",Convert.ToBase64String(Encoding.UTF8.GetBytes(draftJson)),new CookieOptions{HttpOnly=true,SameSite=SameSiteMode.Lax,Secure=c.Request.IsHttps,MaxAge=TimeSpan.FromMinutes(5),Path="/work/new"});var aiFlag=c.Items["AiActionFailed"] is true?"&aiFailed=1":"";c.Response.Redirect((c.Items["WorkbenchReturn"] as string??"/")+"?notice="+Uri.EscapeDataString(msg)+aiFlag);return;}
        c.Response.StatusCode=e switch{UnauthorizedAccessException=>403,StaleVersionException=>409,AntiforgeryValidationException=>400,_=>400};
        await c.Response.WriteAsJsonAsync(new{error=e is AntiforgeryValidationException?"表單驗證失敗，請重新載入。":e.Message});
    }
});
app.UseStaticFiles();app.UseAuthentication();app.UseAuthorization();app.UseAntiforgery();
app.Use(async(c,next)=>{if(HttpMethods.IsPost(c.Request.Method) && !c.Request.Path.StartsWithSegments("/signin-oidc") && !c.Request.Path.StartsWithSegments("/signout-callback-oidc"))await c.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(c);await next();});
app.MapGet("/health",(IAiAnalysis ai,ISharedIdentityProvider sid)=>Results.Ok(new{service="AI-SQG",status="phase1-dev",architectureApproved=false,identity=sid.Status.IsConfigured?"shared-identity-oidc":"DEV test identities only",sharedIdentity=sid.Status.Mode,httpsEnabled=devHttpsCerts is not null,httpsHotReload=devHttpsCerts is not null,httpsUrl=devHttpsCerts is not null && lanListenIp is not null?$"https://{lanListenIp}:{httpsPort}":null,httpsCertThumbprint=devHttpsCerts?.Thumbprint,httpsCertExpiresAt=devHttpsCerts?.ExpiresAtUtc.ToString("yyyy-MM-dd"),httpsCertDaysRemaining=devHttpsCerts?.DaysRemaining,httpsCertRenewWarning=devHttpsCerts?.NeedsRenewalWarning,httpsCertReloadError=devHttpsCerts?.LastReloadError,httpsRootCaExpiresAt=devHttpsCerts?.GetRootCaInfo().ExpiresAt,httpsRootCaDaysRemaining=devHttpsCerts?.GetRootCaInfo().DaysRemaining,httpsRootCaWarning=devHttpsCerts?.GetRootCaInfo().Warning,httpsRenewStatus=devHttpsCerts?.GetRenewalTaskStatus(),ai="DEV-TEST-DOUBLE",realAi=ai.Availability.IsRealModel?ai.Availability.Provider:"DISABLED",companyPoliciesApproved=false,runtimeSha=Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+').Last(),workbench="engineer-workflow/1.0"}));
app.MapGet("/auth/login",(ISharedIdentityProvider sid)=>{
    if(!sid.Status.IsConfigured)return Results.Redirect("/login?notice="+Uri.EscapeDataString("Shared Identity 尚未完成設定，無法發起正式登入。"));
    return Results.Challenge(new AuthenticationProperties{RedirectUri="/"},["SharedIdentity"]);
});
app.MapPost("/auth/logout",(ISharedIdentityProvider sid)=>sid.Status.IsConfigured
    ? Results.SignOut(new AuthenticationProperties{RedirectUri="/login"},[CookieAuthenticationDefaults.AuthenticationScheme,"SharedIdentity"])
    : Results.SignOut(new AuthenticationProperties{RedirectUri="/dev"},[CookieAuthenticationDefaults.AuthenticationScheme])).RequireAuthorization();
app.MapPost("/admin-actions/{action}",async(string action,HttpContext c,ICurrentActor actor,IdentityRoleStore store)=>{
    if(!store.CanManageRoles(actor.Principal,actor.Subject))return Results.StatusCode(403);
    var f=await c.Request.ReadFormAsync();
    var target=f["subjectId"].ToString().Trim();
    var roleText=f["role"].ToString().Trim();
    var reason=f["reason"].ToString().Trim();
    if(!Enum.TryParse<IdentityRole>(roleText,out var role))return Results.Redirect("/admin/reviewers?notice="+Uri.EscapeDataString("無效的審核職責。"));
    var acct=actor.Principal.FindFirst("account")?.Value ?? actor.Subject;
    try{
        if(action=="grant-role"){store.GrantRole(target,role,reason,actor.Principal,actor.Subject,acct);return Results.Redirect("/admin/reviewers?notice="+Uri.EscapeDataString("已指派資格並寫入不可竄改稽核歷史。"));}
        if(action=="revoke-role"){store.RevokeRole(target,role,reason,actor.Principal,actor.Subject,acct);return Results.Redirect("/admin/reviewers?notice="+Uri.EscapeDataString("已取消資格並寫入不可竄改稽核歷史。"));}
        return Results.NotFound();
    }catch(UnauthorizedAccessException){return Results.StatusCode(403);}
    catch(Exception ex){return Results.Redirect("/admin/reviewers?notice="+Uri.EscapeDataString(ex.Message));}
}).RequireAuthorization();
app.MapPost("/dev/sign-in",async(HttpContext c,ISharedIdentityProvider sid)=>{
    if(sid.Status.IsConfigured)return Results.StatusCode(403);
    var f=await c.Request.ReadFormAsync();var subject=f["subject"].ToString();if(subject is not("dev-engineer" or "dev-reviewer" or "dev-observer" or "dev-acceptance" or "dev-release"))return Results.BadRequest();
    var principal=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,subject),new(ClaimTypes.Name,subject),new("identity_mode","DEV-TEST","AI-SQG-DEV")],"AI-SQG-DEV-TEST"));
    await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,principal);return Results.Redirect("/");
});
app.MapPost("/dev/sign-out",async(HttpContext c,ISharedIdentityProvider sid)=>{await c.SignOutAsync();return Results.Redirect(sid.Status.IsConfigured?"/login":"/dev");}).RequireAuthorization();
var api=app.MapGroup("/api").RequireAuthorization();
api.MapGet("/ai/status",(IAiAnalysis ai)=>ai.Availability);
api.MapGet("/context",(HttpContext c,ICurrentActor actor,IWorkspaceAuthorization auth,IAntiforgery anti)=>Results.Ok(new{subject=auth.Require(actor,WorkspaceAction.Read),isTestIdentity=actor.Principal.FindFirst("identity_mode")?.Value!="SHARED-IDENTITY-OIDC",csrf=anti.GetAndStoreTokens(c).RequestToken}));
api.MapGet("/projects",(ProjectCatalog catalog)=>catalog.List());
api.MapGet("/work",(DevelopmentWorkbench work)=>work.List());
api.MapPost("/work",(NewWorkInput x,DevelopmentWorkbench work)=>{var c=work.Start(x.Text,x.Name);return Results.Ok(new{project=c.Project,intake=c.Intake});});
api.MapGet("/work/{p:guid}/{i:guid}",(Guid p,Guid i,DevelopmentWorkbench work)=>work.Read(p,i));
api.MapGet("/work/{p:guid}/{i:guid}/preparation",(Guid p,Guid i,Gate1Workflow gate)=>gate.Preparation(p,i));
api.MapGet("/work/{p:guid}/{i:guid}/ai-design",(Guid p,Guid i,Gate1Workflow gate)=>gate.ReadAiDesignAnalysis(p,i) is { } r?Results.Ok(r):Results.NotFound());
api.MapPost("/work/{p:guid}/{i:guid}/ai-design",async(Guid p,Guid i,Gate1Workflow gate,CancellationToken ct)=>Results.Ok(await gate.RunAiDesignAnalysisAsync(p,i,ct)));
api.MapGet("/work/{p:guid}/{i:guid}/quality-gate",(Guid p,Guid i,Gate1Workflow gate)=>gate.ReadDesignQualityGate(p,i) is { } r?Results.Ok(r):Results.NotFound());
api.MapPost("/work/{p:guid}/{i:guid}/quality-gate",async(Guid p,Guid i,Gate1Workflow gate,CancellationToken ct)=>Results.Ok(await gate.RunDesignQualityGateAsync(p,i,ct)));
api.MapGet("/work/{p:guid}/{i:guid}/ai-code-review/{r:guid}",(Guid p,Guid i,Guid r,DevelopmentWorkbench work)=>work.ReadAiCodeReview(p,i,r) is { } rep?Results.Ok(rep):Results.NotFound());
api.MapPost("/work/{p:guid}/{i:guid}/ai-code-review/{r:guid}",async(Guid p,Guid i,Guid r,DevelopmentWorkbench work,CancellationToken ct)=>Results.Ok(await work.RunAiCodeReviewAsync(p,i,r,ct)));
api.MapPost("/work/{p:guid}/{i:guid}/preparation",async(Guid p,Guid i,PreparationInput x,Gate1Workflow gate,CancellationToken ct)=>await gate.PrepareStepAsync(p,i,x.Expected,x.Edit,ct));
api.MapPost("/work/{p:guid}/{i:guid}/revise",(Guid p,Guid i,ReviseInput x,DevelopmentWorkbench work)=>{work.Revise(p,i,x.Expected,x.Text);return Results.Ok();});
api.MapPost("/work/{p:guid}/{i:guid}/engineer-confirm",(Guid p,Guid i,EngineerConfirmInput x,Gate1Workflow gate)=>Results.Ok(new{baseline=gate.ConfirmEngineering(p,i,x.Expected,x.Confirmed,x.AcknowledgeReviewRisks)}));
api.MapPost("/work/{p:guid}/{i:guid}/begin-development",(Guid p,Guid i,ExpectedInput x,Gate1Workflow gate)=>{gate.BeginDevelopment(p,i,x.Expected);return Results.Ok();});
api.MapPost("/work/{p:guid}/{i:guid}/submit-design",(Guid p,Guid i,ExpectedInput x,DevelopmentWorkbench work)=>Results.Ok(new{version=work.SubmitDesign(p,i,x.Expected)}));
api.MapGet("/work/{p:guid}/{i:guid}/design-file",(Guid p,Guid i,DevelopmentWorkbench work)=>{var d=work.DesignDocument(p,i);return Results.File(d.Content,"text/markdown; charset=utf-8",d.FileName);});
api.MapGet("/work/{p:guid}/{i:guid}/reports/{r:guid}",(Guid p,Guid i,Guid r,DevelopmentWorkbench work)=>work.Report(p,i,r));
api.MapGet("/work/{p:guid}/{i:guid}/source/{r:guid}",(Guid p,Guid i,Guid r,DevelopmentWorkbench work)=>{var source=work.SourcePackage(p,i,r);return Results.File(source.Content,"application/zip",source.FileName);});
api.MapPost("/work/{p:guid}/{i:guid}/quality",(Guid p,Guid i,QualityInput x,DevelopmentWorkbench work)=>{work.Quality(p,i,x.Run,x.Expected,x.Approve,x.CheckedDesign,x.Reason,x.MajorChange);return Results.Ok();});
api.MapPost("/work/{p:guid}/{i:guid}/accept",(Guid p,Guid i,AcceptInput x,DevelopmentWorkbench work)=>{work.Accept(p,i,x.Run,x.Accepted,x.Scenario,x.Observations,x.Manual,x.Repeats,x.Switches);return Results.Ok();});
api.MapPost("/work/{p:guid}/{i:guid}/close",(Guid p,Guid i,CloseInput x,DevelopmentWorkbench work)=>Results.Ok(new{id=work.Close(p,i,x.Run,x.Reason)}));
api.MapPost("/work/{p:guid}/{i:guid}/final-return",(Guid p,Guid i,CloseInput x,DevelopmentWorkbench work)=>{work.Close(p,i,x.Run,x.Reason,true);return Results.Ok();});
api.MapPost("/work/{p:guid}/{i:guid}/withdraw-design",(Guid p,Guid i,ExpectedInput x,Gate1Workflow gate)=>{gate.WithdrawLegacy(p,i,x.Expected);return Results.Ok();});
api.MapPost("/work/{p:guid}/{i:guid}/code",async(Guid p,Guid i,HttpContext c,DevelopmentWorkbench work)=>{
    var f=await c.Request.ReadFormAsync();byte[]? bytes=null;var upload=f.Files.GetFile("code");
    if(upload is not null){if(upload.Length is 0 or >20*1024*1024 || !upload.FileName.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("請上傳20MiB以內的原始碼ZIP。");using var memory=new MemoryStream();await upload.CopyToAsync(memory,c.RequestAborted);bytes=memory.ToArray();}
    return Results.Ok(new{run=work.SubmitCode(p,i,Guid.Parse(f["baseline"].ToString()),bytes,f["repository"],f["commit"],f["instructions"].ToString(),f["tests"].ToString())});
});
api.MapPost("/projects",(ProjectInput x,ProjectCatalog catalog)=>Results.Ok(new{id=catalog.Create(x.Name)}));
api.MapPost("/projects/{p:guid}/rename",(Guid p,ProjectInput x,ProjectCatalog catalog)=>{catalog.Rename(p,x.Name);return Results.Ok();});
api.MapGet("/projects/{p:guid}/cases",(Guid p,Gate1Workflow gate)=>gate.List(p));
api.MapPost("/projects/{p:guid}/intakes",(Guid p,IntakeInput x,Gate1Workflow gate)=>Results.Ok(new{id=gate.Start(p,x.Text)}));
api.MapGet("/projects/{p:guid}/intakes/{i:guid}",(Guid p,Guid i,Gate1Workflow gate)=>gate.Read(p,i));
api.MapPost("/projects/{p:guid}/intakes/{i:guid}/analyze",async(Guid p,Guid i,ExpectedInput x,Gate1Workflow gate,CancellationToken ct)=>{await gate.Analyze(p,i,x.Expected,ct);return Results.Ok(new{isTestDouble=true});});
api.MapPost("/projects/{p:guid}/intakes/{i:guid}/proposals",(Guid p,Guid i,ProposalInput x,Gate1Workflow gate)=>{gate.Propose(p,i,x.Expected,x.Responsibility,x.Contract,x.Reason,x.Reuse,x.NoSplit,x.Classification);return Results.Ok();});
api.MapPost("/projects/{p:guid}/intakes/{i:guid}/submit",(Guid p,Guid i,SubmitInput x,Gate1Workflow gate)=>Results.Ok(new{version=gate.Submit(p,i,x.Expected,x.ProposalIds)}));
api.MapPost("/projects/{p:guid}/intakes/{i:guid}/decide",(Guid p,Guid i,DecisionInput x,Gate1Workflow gate)=>{gate.Decide(p,i,x.Expected,x.Version,Enum.Parse<HumanDecision>(x.Decision),x.Reason);return Results.Ok();});
api.MapPost("/projects/{p:guid}/capabilities",(Guid p,CapabilityInput x,ProjectCatalog catalog)=>{catalog.Register(p,x.Name,x.Version,x.Responsibility,x.Contract);return Results.Ok();});
api.MapPost("/projects/{p:guid}/search",(Guid p,SearchInput x,ProjectCatalog catalog)=>catalog.Search(p,x.Query,x.Sources));
api.MapGet("/projects/{p:guid}/intakes/{i:guid}/artifacts/{a:guid}",(Guid p,Guid i,Guid a,Gate1Workflow gate)=>{var file=gate.Download(p,i,a);return Results.File(file.Content,"application/octet-stream",file.FileName);});
app.MapPost("/actions/{operation}",async(string operation,HttpContext c,ProjectCatalog catalog,Gate1Workflow gate)=>{
    var f=await c.Request.ReadFormAsync();string V(string k)=>f[k].ToString();
    var p=Guid.TryParse(V("project"),out var project)?project:Guid.Empty;var i=Guid.TryParse(V("intake"),out var intake)?intake:Guid.Empty;
    var expected=long.TryParse(V("expected"),out var counter)?counter:0;var redirect=i==Guid.Empty?$"/projects/{p}":$"/design/{p}/{i}";
    switch(operation){
        case "project":p=catalog.Create(V("name"));redirect=$"/projects/{p}";break;
        case "rename":catalog.Rename(p,V("name"));break;
        case "intake":i=gate.Start(p,V("text"));redirect=$"/design/{p}/{i}";break;
        case "analyze":await gate.Analyze(p,i,expected,c.RequestAborted);break;
        case "proposal":gate.Propose(p,i,expected,V("responsibility"),V("contract"),V("reason"),V("reuse"),V("noSplit"),V("classification"));break;
        case "submit":gate.Submit(p,i,expected,f["proposalIds"].Select(x=>Guid.Parse(x!)).ToArray());break;
        case "decide":gate.Decide(p,i,expected,Guid.Parse(V("version")),Enum.Parse<HumanDecision>(V("decision")),V("reason"));break;
        case "capability":catalog.Register(p,V("name"),V("version"),V("responsibility"),V("contract"));break;
        case "attachment":
            if(f.Files.Count>1 && V("previous").Length>0)throw new ArgumentException("替換既有附件版本時，請一次選擇一份檔案。");
            var file=f.Files.GetFile("file")??throw new ArgumentException("請選擇附件。");if(file.Length is 0 or >5*1024*1024)throw new ArgumentException("附件最多5MiB。");
            using(var memory=new MemoryStream()){await file.CopyToAsync(memory,c.RequestAborted);gate.Attach(p,i,expected,V("kind"),Path.GetExtension(file.FileName),memory.ToArray(),Guid.TryParse(V("previous"),out var prev)?prev:null,file.FileName);}break;
        default:return Results.NotFound();
    }c.Response.StatusCode=303;c.Response.Headers.Location=redirect;return Results.Empty;
}).RequireAuthorization();
app.MapPost("/work-actions/{operation}",async(string operation,HttpContext c,DevelopmentWorkbench work,Gate1Workflow gate,WorkbenchCaseIndex caseIndex)=>{
    var f=await c.Request.ReadFormAsync();string V(string k)=>f[k].ToString();bool Yes(string k)=>V(k)=="on" || V(k)=="true";
    var p=Guid.TryParse(V("project"),out var pp)?pp:Guid.Empty;var i=Guid.TryParse(V("intake"),out var ii)?ii:Guid.Empty;
    var expected=long.TryParse(V("expected"),out var counter)?counter:0;var redirect=p==Guid.Empty?"/work/new":$"/work/{p}/{i}";
    var errorStage=operation switch{"code"=>"code","quality" or "ai-code-review"=>"report","accept"=>"acceptance","close" or "final-return"=>"closure",_=>""};
    c.Items["WorkbenchReturn"]=errorStage.Length==0?redirect:redirect+"/"+errorStage;
    switch(operation){
        case "start":c.Items["PreserveStartDraft"]=JsonSerializer.Serialize(new{name=V("name"),text=V("text")});if(string.IsNullOrWhiteSpace(V("text")))throw new ArgumentException("請填寫功能需求說明。");var started=work.Start(V("text"),V("name"));c.Response.Cookies.Delete("AI-SQG.DRAFT.START",new CookieOptions{Path="/work/new"});p=started.Project;i=started.Intake;redirect=$"/work/{p}/{i}";break;
        case "wizard":
            gate.PrepareStep(p,i,expected,new PreparationEdit("navigate",Step:int.Parse(V("target"))));break;
        case "engineering-confirm":
            gate.ConfirmEngineering(p,i,expected,Yes("confirmed"),Yes("acknowledgeRisks"));break;
        case "begin-development":gate.BeginDevelopment(p,i,expected);break;
        case "new-design-version":gate.StartNewDesignRevision(p,i,expected);break;
        case "withdraw-design":gate.WithdrawLegacy(p,i,expected);break;
        case "prepare":
            var answers=MergeFormAnswers(f,V);
            var notes=f.Keys.Where(k=>k.StartsWith("document.",StringComparison.Ordinal)).ToDictionary(k=>k[9..],V);
            var stepActVals=f["stepAction"].Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x!.Trim()).Distinct(StringComparer.Ordinal).ToArray();
            if(stepActVals.Length>1)throw new ArgumentException("表單包含多個衝突操作，請重新整理頁面後再試。");
            var stepAct=Yes("viewDraft")?"draft":(stepActVals.Length==1?stepActVals[0]:V("defaultStepAction"));
            var prepEdit=new PreparationEdit(stepAct,answers,notes,V("designText"),f["selected"].Select(x=>Guid.Parse(x!)).ToArray(),Yes("confirmed"),int.TryParse(V("wizardTarget"),out var target)?target:null,f.Keys.Where(k=>k.StartsWith("reviewed.",StringComparison.Ordinal)&&Yes(k)).Select(k=>k[9..]).ToArray()){
                AllowLocalFallback=Yes("localOnly"),
                ReplaceProposalId=Guid.TryParse(V("replaceId"),out var repId)?repId:null,
                ReplacementModule=stepAct=="replace-proposal"?new ProposedModuleInput(V("responsibility"),V("contract"),V("reason"),V("reuse"),V("noSplit"),V("classification")):null
            };
            if(stepAct=="save" && target==4)
            {
                c.Items["AiActionFailed"]=true;
                var (_,advStep,advNotice)=await gate.SaveStep3AndAdvanceAsync(p,i,expected,prepEdit,c.RequestAborted);
                c.Items.Remove("AiActionFailed");
                if(!string.IsNullOrWhiteSpace(advNotice))
                {
                    var anchor=(advStep==3 && advNotice.Contains("業務問題待確認",StringComparison.Ordinal)) ? "#step3-pending-items" : "";
                    redirect=$"/work/{p}/{i}?notice="+Uri.EscapeDataString(advNotice)+anchor;
                }
                break;
            }
            if(stepAct=="draft" && !prepEdit.AllowLocalFallback) c.Items["AiActionFailed"]=true;
            await gate.PrepareStepAsync(p,i,expected,prepEdit,c.RequestAborted);
            c.Items.Remove("AiActionFailed");
            if(stepAct=="answer-pending")
                redirect=$"/work/{p}/{i}?notice="+Uri.EscapeDataString("已儲存您的業務答案並同步更新開發規格（保留原 AI 需求與流程圖分析，無需重跑 DGX AI）；確認完成後請直接點選頁尾「下一步」。");
            break;
        case "revise":
            work.Revise(p,i,expected,V("text"),Yes("next")?2:null);
            if(Yes("next")) gate.EnsureDocumentsRead(p,i);
            break;
        case "analyze":await gate.Analyze(p,i,expected,c.RequestAborted);break;
        case "ai-design":
            c.Items["AiActionFailed"]=true;
            var inlineAnswers=MergeFormAnswers(f,V);
            var inlineNotes=f.Keys.Where(k=>k.StartsWith("document.",StringComparison.Ordinal)).ToDictionary(k=>k[9..],V);
            PreparationEdit? pendingEdit=inlineAnswers.Count>0 || inlineNotes.Count>0 ? new PreparationEdit("answers",inlineAnswers,inlineNotes) : null;
            await gate.RunAiDesignAnalysisAsync(p,i,c.RequestAborted,applyToDraft:!Yes("keepDraft"),stayOnStep2:Yes("stayStep2"),pendingAnswers:pendingEdit);
            c.Items.Remove("AiActionFailed");break;
        case "set-design-scope":
            gate.PrepareStep(p,i,expected,new PreparationEdit("set-design-scope"){DesignScope=V("designScope")});break;
        case "quality-gate":
            c.Items["AiActionFailed"]=true;
            var postedScope=string.IsNullOrWhiteSpace(V("designScope"))?null:V("designScope");
            await gate.RunDesignQualityGateAsync(p,i,c.RequestAborted,postedScope);
            c.Items.Remove("AiActionFailed");break;
        case "adopt-consolidation":
            gate.AdoptQualityGateConsolidation(p,i,expected);break;
        case "rebuild-ai-draft":
            gate.RebuildAiDraft(p,i,expected);
            redirect=$"/work/{p}/{i}?notice="+Uri.EscapeDataString("已依最新 AI 分析結果重新組裝 10 章節開發設計初稿並核對模組依賴（未重跑 AI）。");
            break;
        case "ai-code-review":await work.RunAiCodeReviewAsync(p,i,Guid.Parse(V("run")),c.RequestAborted);redirect=$"/work/{p}/{i}/report";break;
        case "module":gate.Propose(p,i,expected,V("responsibility"),V("contract"),V("reason"),V("reuse"),V("noSplit"),V("classification"));break;
        case "submit-design":work.SubmitDesign(p,i,expected);break;
        case "design-decision":gate.Decide(p,i,expected,Guid.Parse(V("version")),V("decision")=="approve"?HumanDecision.Approved:HumanDecision.ChangesRequested,V("reason"));break;
        case "attachment":
            if(f.Files.Count>1 && V("previous").Length>0)throw new ArgumentException("替換既有附件版本時，請一次選擇一份檔案。");
            foreach(var file in f.Files){if(file.Length is 0 or >5*1024*1024)throw new ArgumentException("每份需求附件最多5MiB。");using var memory=new MemoryStream();await file.CopyToAsync(memory,c.RequestAborted);gate.Attach(p,i,expected,V("kind"),Path.GetExtension(file.FileName),memory.ToArray(),Guid.TryParse(V("previous"),out var previous)?previous:null,file.FileName);expected++;}break;
        case "code":
            byte[]? package=null;var upload=f.Files.GetFile("code");
            if(upload is not null && upload.Length>0){if(upload.Length>20*1024*1024 || !upload.FileName.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("程式提交僅接受20MiB以內的原始碼ZIP。");using var memory=new MemoryStream();await upload.CopyToAsync(memory,c.RequestAborted);package=memory.ToArray();}
            work.SubmitCode(p,i,Guid.Parse(V("baseline")),package,V("repository"),V("commit"),V("instructions"),V("tests"));break;
        case "quality":work.Quality(p,i,Guid.Parse(V("run")),expected,V("decision")=="approve",Yes("conformance")&&Yes("security")&&Yes("maintenance"),V("reason"),Yes("major"));break;
        case "accept":if(!Yes("operated"))throw new ArgumentException("請確認驗收紀錄來自核准環境中的實際操作。");work.Accept(p,i,Guid.Parse(V("run")),V("outcome")=="accepted",V("scenario"),V("observations"),int.TryParse(V("manual"),out var m)?m:0,int.TryParse(V("repeats"),out var r)?r:0,int.TryParse(V("switches"),out var sw)?sw:0);break;
        case "close":if(!Yes("confirm"))throw new ArgumentException("請由獨立授權人明確確認結案證據。");work.Close(p,i,Guid.Parse(V("run")),V("reason"));break;
        case "delete-case":caseIndex.DeleteCase(p,i);redirect="/?notice="+Uri.EscapeDataString("案件已刪除。");break;
        case "final-return":work.Close(p,i,Guid.Parse(V("run")),V("reason"),true);break;
        default:return Results.NotFound();
    }c.Response.StatusCode=303;c.Response.Headers.Location=redirect;return Results.Empty;
}).RequireAuthorization();
app.MapRazorComponents<AI.SQG.Host.Components.App>();app.Run();

static Dictionary<string,string> MergeFormAnswers(IFormCollection f,Func<string,string> V)
    {
        var map=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var k in f.Keys.Where(k=>k.StartsWith("choice.",StringComparison.Ordinal)))
        {
            var key=k[7..];var ch=V(k).Trim();
            if(!string.IsNullOrEmpty(ch)) map[key]=ch;
        }
        foreach(var k in f.Keys.Where(k=>k.StartsWith("answer.",StringComparison.Ordinal)))
        {
            var key=k[7..];var txt=V(k).Trim();
            if(map.TryGetValue(key,out var ch))
                map[key]=string.IsNullOrEmpty(txt) ? ch : (txt.StartsWith(ch,StringComparison.Ordinal) ? txt : $"{ch}（補充：{txt}）");
            else
                map[key]=txt;
        }
        return map;
    }

namespace AI.SQG.Host{
    public sealed class HttpActor(IHttpContextAccessor accessor):ICurrentActor{public ClaimsPrincipal Principal=>accessor.HttpContext?.User??new ClaimsPrincipal();public string Subject=>Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value??"";}
    public sealed record ProjectInput(string Name);
    public sealed record IntakeInput(string Text);
    public sealed record ExpectedInput(long Expected);
    public sealed record EngineerConfirmInput(long Expected,bool Confirmed,bool AcknowledgeReviewRisks=false);
    public sealed record PreparationInput(long Expected,PreparationEdit Edit);
    public sealed record SubmitInput(long Expected,Guid[] ProposalIds);
    public sealed record ProposalInput(long Expected,string Responsibility,string Contract,string Reason,string Reuse,string NoSplit,string Classification);
    public sealed record DecisionInput(long Expected,Guid Version,string Decision,string Reason);
    public sealed record CapabilityInput(string Name,string Version,string Responsibility,string Contract);
    public sealed record SearchInput(string Query,Guid[] Sources);
    public sealed record NewWorkInput(string Text,string? Name);
    public sealed record ReviseInput(long Expected,string Text);
    public sealed record QualityInput(Guid Run,long Expected,bool Approve,bool CheckedDesign,string Reason,bool MajorChange);
    public sealed record AcceptInput(Guid Run,bool Accepted,string Scenario,string Observations,int Manual,int Repeats,int Switches);
    public sealed record CloseInput(Guid Run,string Reason);
}

sealed class ClientSecretBasicHandler : DelegatingHandler
{
    private readonly string _tokenEndpoint;
    private readonly System.Net.Http.Headers.AuthenticationHeaderValue _basicAuth;

    public ClientSecretBasicHandler(string tokenEndpoint, string clientId, string clientSecret)
        : base(new HttpClientHandler())
    {
        _tokenEndpoint = tokenEndpoint.Trim().TrimEnd('/');
        _basicAuth = SharedIdentityOidcProvider.BuildClientSecretBasicHeader(clientId, clientSecret);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && request.RequestUri is not null)
        {
            var target = request.RequestUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (string.Equals(target, _tokenEndpoint, StringComparison.OrdinalIgnoreCase))
                request.Headers.Authorization = _basicAuth;
        }
        return base.SendAsync(request, cancellationToken);
    }
}
