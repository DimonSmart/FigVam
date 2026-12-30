using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class RegistrationInvitationTests
{
    private static Dictionary<string, string> Settings(string storage, bool seed = true) => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Development", ["Authentication__Mode"] = "Google",
        ["Storage__Directory"] = storage,
        ["Authentication__GoogleEnabled"] = "true", ["Authentication__PasswordEnabled"] = "true",
        ["Authentication__Google__ClientId"] = "test-client", ["Authentication__Google__ClientSecret"] = "test-secret",
        ["Authentication__Google__BootstrapAdminEmail"] = "bootstrap@example.invalid",
        ["Authentication__DevelopmentUser__Enabled"] = seed.ToString(),
        ["Authentication__DevelopmentUser__UserName"] = "test admin",
        ["Authentication__DevelopmentUser__Email"] = "admin@example.invalid",
        ["Authentication__DevelopmentUser__Password"] = "TestPassword123!"
    };

    // The test drives the server's real OAuth challenge, invitation CSRF flow,
    // protected OAuth state and external-cookie callback. Only Google's
    // external proof is simulated, by signing a test ticket with test-only keys.
    private sealed class Browser(Uri origin) : IDisposable
    {
        private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(60) };
        private readonly Dictionary<string, string> cookies = new();
        public void SetCookie(string name, string value) => cookies[name] = value;
        public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, string? csrf = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = JsonContent.Create(body);
            if (cookies.Count != 0) request.Headers.Add("Cookie", string.Join("; ", cookies.Select(p => p.Key + "=" + p.Value)));
            if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var headers))
                foreach (var header in headers)
                {
                    var pair = header.Split(';')[0]; var index = pair.IndexOf('=');
                    if (index <= 0) continue;
                    if (index == pair.Length - 1) cookies.Remove(pair[..index]);
                    else cookies[pair[..index]] = pair[(index + 1)..];
                }
            return response;
        }
        public Task<HttpResponseMessage> Get(string path) => Send(HttpMethod.Get, path);
        public async Task<JsonElement> Session()
        {
            using var response = await Get("/api/auth/session");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        public async Task<string> Csrf() => (await Session()).GetProperty("csrfToken").GetString()!;
        public async Task<HttpResponseMessage> Post(string path, object body) => await Send(HttpMethod.Post,path,body,await Csrf());
        public void Dispose() => client.Dispose();
    }

    private static ServiceProvider TicketServices(string storage)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().SetApplicationName("FigVam")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(storage,"auth-keys")));
        services.AddIdentity<FigVamIdentityUser,IdentityRole>();
        services.AddAuthentication()
            .AddGoogle(o=>{o.ClientId="test-client";o.ClientSecret="test-secret";});
        return services.BuildServiceProvider();
    }

    private static async Task<AuthenticationProperties> Challenge(Browser browser,ServiceProvider services,bool register=false)
    {
        using var response=await browser.Get("/api/auth/login"+(register?"?register=true":""));
        Assert.Equal(HttpStatusCode.Redirect,response.StatusCode);
        var uri=response.Headers.Location!;
        Assert.Equal("accounts.google.com",uri.Host);
        var state=QueryHelpers.ParseQuery(uri.Query)["state"].ToString();
        var properties=services.GetRequiredService<IOptionsMonitor<GoogleOptions>>().Get(GoogleDefaults.AuthenticationScheme).StateDataFormat.Unprotect(state);
        Assert.NotNull(properties);
        Assert.Equal(GoogleDefaults.AuthenticationScheme,properties.Items["LoginProvider"]);
        return properties;
    }

    private static async Task<string> Callback(Browser browser,ServiceProvider services,AuthenticationProperties properties,string email,string key,string? name=null)
    {
        var identity=new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,key),new Claim(ClaimTypes.Email,email)],"Google");
        if(name is not null)identity.AddClaim(new Claim(ClaimTypes.Name,name));
        var ticket=new AuthenticationTicket(new ClaimsPrincipal(identity),properties,IdentityConstants.ExternalScheme);
        properties.IssuedUtc=DateTimeOffset.UtcNow;properties.ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(5);
        var options=services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ExternalScheme);
        browser.SetCookie(options.Cookie.Name!,options.TicketDataFormat.Protect(ticket));
        using var response=await browser.Get("/api/auth/google-callback");
        Assert.Equal(HttpStatusCode.Redirect,response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    [Fact]
    public async Task InvitationsAreAdminOnlyCsrfProtectedAndRedeemedExactlyOnce()
    {
        var storage=Path.Combine(Path.GetTempPath(),"figvam-invite-"+Guid.NewGuid().ToString("N"));
        try
        {
            await using var server=new ServerProcess(Settings(storage));
            await server.WaitUntilReadyAsync();
            using var root=server.CreateClient();var origin=root.BaseAddress!;
            using var anonymous=new Browser(origin);
            using var admin=new Browser(origin);
            using var options=TicketServices(storage);
            using (var denied=await anonymous.Get("/api/users/invitations")) Assert.Equal(HttpStatusCode.Unauthorized,denied.StatusCode);
            using (var login=await admin.Post("/api/auth/password-login",new {userName="test admin",password="TestPassword123!"}))
                Assert.Equal(HttpStatusCode.OK,login.StatusCode);
            Assert.True((await admin.Session()).GetProperty("admin").GetBoolean());
            using (var denied=await admin.Send(HttpMethod.Post,"/api/users/invitations",new {email=(string?)null}))
                Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
            using (var bypass=await admin.Post("/api/users",new {email="bypass@example.invalid"}))
                Assert.Equal(HttpStatusCode.NotFound,bypass.StatusCode);

            async Task<CreatedInvitation> Create(string? email=null,int lifetimeHours=168)
            {
                using var response=await admin.Post("/api/users/invitations",new {email,lifetimeHours});
                Assert.Equal(HttpStatusCode.Created,response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<CreatedInvitation>())!;
            }
            using(var missing=await admin.Post("/api/users/invitations",new {email=(string?)null})) Assert.Equal(HttpStatusCode.BadRequest,missing.StatusCode);
            using(var indefinite=await admin.Post("/api/users/invitations",new {email=(string?)null,lifetimeHours=0})) Assert.Equal(HttpStatusCode.BadRequest,indefinite.StatusCode);
            using(var tooLong=await admin.Post("/api/users/invitations",new {email=(string?)null,lifetimeHours=721})) Assert.Equal(HttpStatusCode.BadRequest,tooLong.StatusCode);
            var created=await Create("friend@example.invalid",1);
            Assert.Equal(TimeSpan.FromHours(1),created.Invitation.ExpiresUtc-created.Invitation.CreatedUtc);
            Assert.Equal(43,created.Code.Length);
            using (var response=await admin.Get("/api/users/invitations"))
            {
                var json=await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain(created.Code,json);
                Assert.DoesNotContain(RegistrationInvitations.HashCode(created.Code)!,json);
                Assert.Contains(created.Invitation.Id,json);
            }
            using (var db=new SqliteConnection("Data Source="+Path.Combine(storage,"figvam-identity.sqlite")+";Pooling=False"))
            {
                await db.OpenAsync();
                using var query=db.CreateCommand();query.CommandText="SELECT CodeHash FROM RegistrationInvitations WHERE Id=$id";
                query.Parameters.AddWithValue("$id",created.Invitation.Id);
                Assert.Equal(RegistrationInvitations.HashCode(created.Code),await query.ExecuteScalarAsync());
            }

            var noInvite=await Challenge(anonymous,options);
            Assert.False(noInvite.Items.ContainsKey(RegistrationInvitations.OAuthProperty));
            Assert.Equal("/?auth_error=invitation_required",await Callback(anonymous,options,noInvite,"stranger@example.invalid","stranger-key"));
            using(var rejected=await anonymous.Send(HttpMethod.Post,"/api/auth/prepare-registration",new {code=created.Code}))
                Assert.Equal(HttpStatusCode.BadRequest,rejected.StatusCode);
            using(var denied=await anonymous.Get("/api/auth/login?register=true"))
                Assert.Equal("/?auth_error=invalid_invitation",denied.Headers.Location!.OriginalString);
            async Task<AuthenticationProperties> Prepare(Browser browser,string code)
            {
                using var response=await browser.Post("/api/auth/prepare-registration",new {code});
                Assert.Equal(HttpStatusCode.OK,response.StatusCode);
                Assert.Contains(response.Headers.GetValues("Set-Cookie"),h=>h.Contains("__Host-FigVam-Registration=")&&h.Contains("httponly",StringComparison.OrdinalIgnoreCase)&&h.Contains("secure",StringComparison.OrdinalIgnoreCase));
                var state=await Challenge(browser,options,true);
                Assert.Equal(RegistrationInvitations.HashCode(code),state.Items[RegistrationInvitations.OAuthProperty]);
                return state;
            }
            var wrong=await Prepare(anonymous,created.Code);
            Assert.Equal("/?auth_error=invalid_invitation",await Callback(anonymous,options,wrong,"wrong@example.invalid","wrong-key"));
            var state=await Prepare(anonymous,created.Code);
            Assert.Equal("/",await Callback(anonymous,options,state,"friend@example.invalid","friend-key"));
            var session=await anonymous.Session();
            Assert.True(session.GetProperty("authenticated").GetBoolean());
            Assert.False(session.GetProperty("admin").GetBoolean());
            using(var denied=await anonymous.Get("/api/users/invitations")) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var denied=await anonymous.Post("/api/users/invitations",new {email=(string?)null,lifetimeHours=168})) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using var replay=new Browser(origin);
            using(var response=await replay.Post("/api/auth/prepare-registration",new {code=created.Code})) Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
            Assert.Equal("/?auth_error=invalid_invitation",await Callback(replay,options,state,"other@example.invalid","other-key"));
            Assert.Equal("/",await Callback(replay,options,await Challenge(replay,options),"friend@example.invalid","friend-key"));
            using(var response=await admin.Get("/api/users/invitations"))
            {
                var list=await response.Content.ReadFromJsonAsync<FigVam.Server.Users.InvitationListResponse>();
                var item=Assert.Single(list!.Invitations);Assert.Equal("used",item.Status);Assert.Equal(session.GetProperty("actorId").GetString(),item.UsedBy);
            }
            var revoked=await Create();
            using var first=new Browser(origin);using var second=new Browser(origin);
            var priorRevokedState=await Prepare(first,revoked.Code);
            using(var response=await admin.Send(HttpMethod.Delete,"/api/users/invitations/"+revoked.Invitation.Id,csrf:await admin.Csrf()))
                Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            Assert.Equal("/?auth_error=invalid_invitation",await Callback(first,options,priorRevokedState,"revoked@example.invalid","revoked-key"));
            using(var response=await first.Post("/api/auth/prepare-registration",new {code=revoked.Code})) Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
            var expired=await Create();
            var priorExpiredState=await Prepare(first,expired.Code);
            using(var db=new SqliteConnection("Data Source="+Path.Combine(storage,"figvam-identity.sqlite")+";Pooling=False"))
            {
                await db.OpenAsync();using var query=db.CreateCommand();
                query.CommandText="UPDATE RegistrationInvitations SET ExpiresUtc='2000-01-01 00:00:00' WHERE Id=$id";
                query.Parameters.AddWithValue("$id",expired.Invitation.Id);await query.ExecuteNonQueryAsync();
            }
            Assert.Equal("/?auth_error=invalid_invitation",await Callback(first,options,priorExpiredState,"expired@example.invalid","expired-key"));
            using(var response=await first.Post("/api/auth/prepare-registration",new {code=expired.Code})) Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
            var race=await Create();
            var a=await Prepare(first,race.Code);var b=await Prepare(second,race.Code);
            var outcomes=await Task.WhenAll(Callback(first,options,a,"first@example.invalid","first-key"),Callback(second,options,b,"second@example.invalid","second-key"));
            Assert.Single(outcomes,x=>x=="/");Assert.Single(outcomes,x=>x=="/?auth_error=invalid_invitation");
        }
        finally { if(Directory.Exists(storage))Directory.Delete(storage,true); }
    }

    [Fact]
    public async Task ProfileIsSelfEditableAndAdminUsageMatchesOwnerQuota()
    {
        var storage=Path.Combine(Path.GetTempPath(),"figvam-profile-"+Guid.NewGuid().ToString("N"));
        try
        {
            await using var server=new ServerProcess(Settings(storage,seed:false));
            await server.WaitUntilReadyAsync();using var client=server.CreateClient();using var options=TicketServices(storage);
            using var admin=new Browser(client.BaseAddress!);using var member=new Browser(client.BaseAddress!);
            using(var unauthenticated=await member.Get("/api/users/me")) Assert.Equal(HttpStatusCode.Unauthorized,unauthenticated.StatusCode);
            Assert.Equal("/",await Callback(admin,options,await Challenge(admin,options),"bootstrap@example.invalid","bootstrap-key","Google Admin"));
            Assert.Equal("Google Admin",(await admin.Session()).GetProperty("name").GetString());
            using var invite=await admin.Post("/api/users/invitations",new {lifetimeHours=24});
            invite.EnsureSuccessStatusCode();
            var invitation=await invite.Content.ReadFromJsonAsync<CreatedInvitation>();
            using(var prepare=await member.Post("/api/auth/prepare-registration",new {code=invitation!.Code})) prepare.EnsureSuccessStatusCode();
            Assert.Equal("/",await Callback(member,options,await Challenge(member,options,true),"member@example.invalid","member-key","Google Member"));
            Assert.Equal("Google Member",(await member.Session()).GetProperty("name").GetString());
            using(var denied=await member.Get("/api/users")) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var denied=await member.Send(HttpMethod.Put,"/api/users/me",new {name="Local name",about="Bio"}))
                Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
            using(var invalid=await member.Send(HttpMethod.Put,"/api/users/me",new {name=" ",about="Bio"},await member.Csrf()))
                Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
            using(var changed=await member.Send(HttpMethod.Put,"/api/users/me",new {name="  Local name  ",about="  Bio  ",admin=true,email="elsewhere@example.invalid"},await member.Csrf()))
            {
                changed.EnsureSuccessStatusCode();
                var value=await changed.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("Local name",value.GetProperty("name").GetString());
                Assert.Equal("Bio",value.GetProperty("about").GetString());
                Assert.Equal("member@example.invalid",value.GetProperty("email").GetString());
            }
            Assert.Equal("/",await Callback(member,options,await Challenge(member,options),"member@example.invalid","member-key","Changed Google name"));
            var session=await member.Session();
            Assert.Equal("Local name",session.GetProperty("name").GetString());
            Assert.False(session.GetProperty("admin").GetBoolean());
            var ownedId=Guid.NewGuid();
            using(var created=await member.Post("/api/v1/documents",new {documentId=ownedId,name="Owned"})) created.EnsureSuccessStatusCode();
            var memberPath=$"/api/v1/documents/{ownedId}/members";
            async Task<FigVam.Server.Documents.DocumentMemberItem[]> ReadGrants()
            {
                using var result=await member.Get(memberPath);result.EnsureSuccessStatusCode();
                Assert.True(result.Headers.CacheControl?.NoStore);
                return (await result.Content.ReadFromJsonAsync<FigVam.Server.Documents.DocumentMembersResponse>())!.Items.ToArray();
            }
            var ownerGrant=Assert.Single(await ReadGrants());
            Assert.Equal("Local name",ownerGrant.Name);Assert.Equal("member@example.invalid",ownerGrant.Email);
            Assert.True(ownerGrant.IsStorageOwner);Assert.True(ownerGrant.IsCurrentUser);
            using(var denied=await admin.Get(memberPath)) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var denied=await admin.Post(memberPath,new {memberId="nonexistent@example.invalid",role="Viewer"})) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var granted=await member.Post(memberPath,new {memberId="BOOTSTRAP@example.invalid",role="Viewer"})) granted.EnsureSuccessStatusCode();
            using(var duplicate=await member.Post(memberPath,new {memberId="bootstrap@example.invalid",role="Owner"})) Assert.Equal(HttpStatusCode.Conflict,duplicate.StatusCode);
            var adminGrant=Assert.Single(await ReadGrants(),grant=>grant.Email=="bootstrap@example.invalid");
            Assert.Equal("Google Admin",adminGrant.Name);Assert.Equal("Viewer",adminGrant.Role);
            Assert.False(adminGrant.IsCurrentUser);Assert.False(adminGrant.IsStorageOwner);
            using(var denied=await admin.Get(memberPath)) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var updated=await member.Send(HttpMethod.Patch,memberPath,new {memberId=adminGrant.MemberId,role="Editor"},await member.Csrf())) updated.EnsureSuccessStatusCode();
            Assert.Equal("Editor",Assert.Single(await ReadGrants(),grant=>grant.MemberId==adminGrant.MemberId).Role);
            using(var denied=await admin.Get(memberPath)) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var removed=await member.Send(HttpMethod.Delete,memberPath+"/"+Uri.EscapeDataString(adminGrant.MemberId),csrf:await member.Csrf())) removed.EnsureSuccessStatusCode();
            Assert.Single(await ReadGrants());
            using var list=await admin.Get("/api/users");
            list.EnsureSuccessStatusCode();
            var rows=(await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("users").EnumerateArray().ToArray();
            var row=Assert.Single(rows,x=>x.GetProperty("email").GetString()=="member@example.invalid");
            Assert.Equal("Local name",row.GetProperty("name").GetString());
            Assert.Equal("Bio",row.GetProperty("about").GetString());
            Assert.Equal(1,row.GetProperty("documentCount").GetInt32());
            var document=Assert.Single(row.GetProperty("documents").EnumerateArray());
            Assert.Equal("Owned",document.GetProperty("name").GetString());
            Assert.False(document.GetProperty("isDeleted").GetBoolean());
            Assert.Equal(row.GetProperty("ownedStorageBytes").GetInt64(),document.GetProperty("storageBytes").GetInt64());
            Assert.Equal(3,document.EnumerateObject().Count());
            using(var denied=await member.Get("/api/users")) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var lookup=await member.Get("/api/users/lookup"))
            {
                lookup.EnsureSuccessStatusCode();
                Assert.All((await lookup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("users").EnumerateArray(),u=>Assert.False(u.TryGetProperty("documents",out _)));
            }
            Assert.True(row.GetProperty("createdUtc").GetDateTime()<=row.GetProperty("lastLoginUtc").GetDateTime());
            using var usage=await member.Get("/api/v1/documents/storage-usage");
            usage.EnsureSuccessStatusCode();
            var own=await usage.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(own.GetProperty("ownedStorageBytes").GetInt64(),row.GetProperty("ownedStorageBytes").GetInt64());
            Assert.Equal(own.GetProperty("userQuotaBytes").GetInt64(),row.GetProperty("userQuotaBytes").GetInt64());
            var adminRow=Assert.Single(rows,x=>x.GetProperty("isAdmin").GetBoolean());
            Assert.Equal(0,adminRow.GetProperty("documentCount").GetInt32());
            Assert.Equal(0L,adminRow.GetProperty("ownedStorageBytes").GetInt64());
            Assert.Empty(adminRow.GetProperty("documents").EnumerateArray());
            Assert.Equal(8,row.GetProperty("mcpDocumentLimit").GetInt32());
            Assert.Equal(JsonValueKind.Null,row.GetProperty("mcpDocumentLimitOverride").ValueKind);
            var memberId=row.GetProperty("id").GetString()!;
            const string mcp="/api/v1/account/mcp-access";
            const string defaultLimit="/api/users/mcp-document-limit";
            var personalLimit=$"/api/users/{memberId}/mcp-document-limit";
            async Task<int> Effective(Browser who)
            {
                using var result=await who.Get(mcp);result.EnsureSuccessStatusCode();
                return (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentLimit").GetInt32();
            }
            using(var denied=await member.Send(HttpMethod.Put,defaultLimit,new {limit=2},await member.Csrf())) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var denied=await member.Send(HttpMethod.Put,personalLimit,new {limit=99},await member.Csrf())) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            using(var invalid=await admin.Send(HttpMethod.Put,defaultLimit,new {limit=-1},await admin.Csrf())) Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
            using(var invalid=await admin.Send(HttpMethod.Put,defaultLimit,new {},await admin.Csrf())) Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
            using(var changed=await admin.Send(HttpMethod.Put,defaultLimit,new {limit=2},await admin.Csrf())) changed.EnsureSuccessStatusCode();
            Assert.Equal(2,await Effective(admin));Assert.Equal(2,await Effective(member));
            using(var changed=await admin.Send(HttpMethod.Put,personalLimit,new {limit=3},await admin.Csrf())) changed.EnsureSuccessStatusCode();
            Assert.Equal(3,await Effective(member));Assert.Equal(2,await Effective(admin));
            var extra=Guid.NewGuid();var third=Guid.NewGuid();var fourth=Guid.NewGuid();
            foreach(var id in new[]{extra,third,fourth})
                using(var created=await member.Post("/api/v1/documents",new {documentId=id,name="Extra"})) created.EnsureSuccessStatusCode();
            using(var selected=await member.Send(HttpMethod.Put,mcp+"/documents",new {documentIds=new[]{ownedId,extra,third}},await member.Csrf())) selected.EnsureSuccessStatusCode();
            using(var changed=await admin.Send(HttpMethod.Put,personalLimit,new {limit=(int?)null},await admin.Csrf())) changed.EnsureSuccessStatusCode();
            Assert.Equal(2,await Effective(member));
            using(var status=await member.Get(mcp))
                Assert.Equal(3,(await status.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentIds").GetArrayLength());
            using(var blocked=await member.Send(HttpMethod.Put,mcp+"/documents/"+fourth,new {enabled=true},await member.Csrf())) Assert.Equal(HttpStatusCode.Conflict,blocked.StatusCode);
            using(var reduced=await member.Send(HttpMethod.Put,mcp+"/documents/"+third,new {enabled=false},await member.Csrf())) reduced.EnsureSuccessStatusCode();
            using(var blocked=await member.Send(HttpMethod.Put,mcp+"/documents/"+fourth,new {enabled=true},await member.Csrf())) Assert.Equal(HttpStatusCode.Conflict,blocked.StatusCode);
            using(var reduced=await member.Send(HttpMethod.Put,mcp+"/documents/"+extra,new {enabled=false},await member.Csrf())) reduced.EnsureSuccessStatusCode();
            using(var selected=await member.Send(HttpMethod.Put,mcp+"/documents/"+fourth,new {enabled=true},await member.Csrf())) selected.EnsureSuccessStatusCode();

        }
        finally { if(Directory.Exists(storage))Directory.Delete(storage,true); }
    }

    [Fact]
    public async Task BootstrapAndExistingIdentityDatabaseRemainUsable()
    {
        var storage=Path.Combine(Path.GetTempPath(),"figvam-invite-bootstrap-"+Guid.NewGuid().ToString("N"));
        var legacyStorage=Path.Combine(storage,"legacy");
        try
        {
            string? actorId;
            await using(var server=new ServerProcess(Settings(storage,seed:false)))
            {
                await server.WaitUntilReadyAsync();using var client=server.CreateClient();
                using var browser=new Browser(client.BaseAddress!);using var options=TicketServices(storage);
                Assert.Equal("/",await Callback(browser,options,await Challenge(browser,options),"bootstrap@example.invalid","bootstrap-key"));
                var session=await browser.Session();
                Assert.True(session.GetProperty("admin").GetBoolean());
                actorId=session.GetProperty("actorId").GetString();
                Assert.False(string.IsNullOrEmpty(actorId));

                // Create the legacy fixture from a consistent SQLite snapshot while
                // the source server is still alive. Do not edit WAL files left by
                // ServerProcess's deliberate process kill.
                Directory.CreateDirectory(legacyStorage);
                using var source=new SqliteConnection("Data Source="+Path.Combine(storage,"figvam-identity.sqlite")+";Pooling=False");
                using var legacy=new SqliteConnection("Data Source="+Path.Combine(legacyStorage,"figvam-identity.sqlite")+";Pooling=False");
                await source.OpenAsync();
                await legacy.OpenAsync();
                source.BackupDatabase(legacy);
                using var command=legacy.CreateCommand();
                // Simulate the prior database version: its existing Identity tables
                // and user remain, but there is no invitation table yet.
                command.CommandText="DROP TABLE RegistrationInvitations; ALTER TABLE AspNetUsers DROP COLUMN About";
                await command.ExecuteNonQueryAsync();
            }
            await using(var server=new ServerProcess(Settings(legacyStorage,seed:false)))
            {
                await server.WaitUntilReadyAsync();using var client=server.CreateClient();
                using var browser=new Browser(client.BaseAddress!);using var options=TicketServices(legacyStorage);
                Assert.Equal("/",await Callback(browser,options,await Challenge(browser,options),"bootstrap@example.invalid","bootstrap-key"));
                var session=await browser.Session();
                Assert.True(session.GetProperty("admin").GetBoolean());
                Assert.Equal(actorId,session.GetProperty("actorId").GetString());
                using(var changed=await browser.Send(HttpMethod.Put,"/api/users/me",new {name="Migrated",about="Still here"},await browser.Csrf())) changed.EnsureSuccessStatusCode();
                using var response=await browser.Get("/api/users/invitations");
                Assert.Equal(HttpStatusCode.OK,response.StatusCode);
                Assert.Empty((await response.Content.ReadFromJsonAsync<FigVam.Server.Users.InvitationListResponse>())!.Invitations);
            }
        }
        finally { if(Directory.Exists(storage))Directory.Delete(storage,true); }
    }
}
