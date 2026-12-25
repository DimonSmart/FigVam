using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

[Collection(ProcessTestCollection.Name)]
public sealed class McpOAuthProtocolTests
{
    [Fact]
    public Task DiscoveryPkceConsentRefreshAndRevocationUseRealIdentityAndOAuthServer() =>
        VerifyProtocolAsync(chatGpt: false);

    [LiveChatGptCimdFact]
    public Task ChatGptCimdUsesRealPublishedMetadataAndOAuthServer() =>
        VerifyProtocolAsync(chatGpt: true);

    [Fact]
    public async Task HostedDiscoveryUsesPublicHttpsOriginBehindTrustedHttpProxy()
    {
        const string origin = "https://figvam.example.test";
        var config = new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["Authentication__Mode"] = "Google",
            ["Authentication__GoogleEnabled"] = "false",
            ["Authentication__PasswordEnabled"] = "true",
            ["ReverseProxy__KnownProxy"] = "127.0.0.1",
            ["Mcp__PublicEndpoint"] = origin + "/mcp",
            ["Mcp__OAuth__Enabled"] = "true",
            ["Mcp__OAuth__UseStorageCertificates"] = "true",
            ["Mcp__OAuth__ChatGptCimdEnabled"] = "true"
        };
        await using var server = new ServerProcess(config);
        await server.WaitUntilReadyAsync();
        using var api = server.CreateClient();
        api.DefaultRequestHeaders.Host = "figvam.example.test";
        api.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        var metadata = await api.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/mcp");
        Assert.Equal(origin + "/mcp", metadata.GetProperty("resource").GetString());
        Assert.Equal(origin + "/", metadata.GetProperty("authorization_servers")[0].GetString());
        var discovery = await api.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server");
        Assert.Equal(origin + "/", discovery.GetProperty("issuer").GetString());
        Assert.Equal(origin + "/connect/authorize", discovery.GetProperty("authorization_endpoint").GetString());
        Assert.Equal(origin + "/connect/token", discovery.GetProperty("token_endpoint").GetString());
        Assert.True(discovery.GetProperty("client_id_metadata_document_supported").GetBoolean());
        using var unauthorized = await api.GetAsync("/mcp");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Contains(origin + "/.well-known/oauth-protected-resource/mcp", unauthorized.Headers.WwwAuthenticate.ToString());
        Assert.Contains("mcp offline_access", unauthorized.Headers.WwwAuthenticate.ToString());
    }

    private static async Task VerifyProtocolAsync(bool chatGpt)
    {
        var directory=Path.Combine(Path.GetTempPath(),"figvam-oauth-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        const string password="test-certificate-password";
        string Certificate(string name,bool encryption)
        {
            using var rsa=RSA.Create(2048);
            var request=new CertificateRequest("CN="+name,rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(encryption?X509KeyUsageFlags.KeyEncipherment:X509KeyUsageFlags.DigitalSignature,true));
            using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
            var path=Path.Combine(directory,name+".pfx");
            File.WriteAllBytes(path,cert.Export(X509ContentType.Pfx,password));return path;
        }
        var signing=Certificate("https",false);
        var clientId=chatGpt?McpChatGptClient.ClientId:"test-client";
        var redirectUri=chatGpt?McpChatGptClient.RedirectUri:"https://client.example.test/callback";
        var config=new Dictionary<string,string>
        {
            ["ASPNETCORE_ENVIRONMENT"]="Development",["Authentication__Mode"]="Google",
            ["Authentication__GoogleEnabled"]="false",["Authentication__PasswordEnabled"]="true",
            ["Authentication__DevelopmentUser__Enabled"]="true",["Authentication__DevelopmentUser__UserName"]="test user",
            ["Authentication__DevelopmentUser__Email"]="test@example.invalid",["Authentication__DevelopmentUser__Password"]="TestPassword123!",
            ["Storage__Directory"]=directory,
            ["Kestrel__Certificates__Default__Path"]=signing,["Kestrel__Certificates__Default__Password"]=password,
            ["Mcp__OAuth__Enabled"]="true",["Mcp__OAuth__UseStorageCertificates"]="true",
            ["Mcp__OAuth__ChatGptCimdEnabled"]="true",
            ["Mcp__OAuth__Clients__0__ClientId"]="test-client",["Mcp__OAuth__Clients__0__Name"]="Test OAuth client",
            ["Mcp__OAuth__Clients__0__RedirectUris__0"]="https://client.example.test/callback"
        };
        if (chatGpt)
            foreach (var key in config.Keys.Where(key=>key.StartsWith("Mcp__OAuth__Clients__",StringComparison.Ordinal)).ToArray())
                config.Remove(key);
        await using var server=new ServerProcess(config,https:true);
        await server.WaitUntilReadyAsync();
        using var probe=server.CreateClient();
        using var browser=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=HttpClientHandler.DangerousAcceptAnyServerCertificateValidator})
        {BaseAddress=probe.BaseAddress};
        using var api=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,ServerCertificateCustomValidationCallback=HttpClientHandler.DangerousAcceptAnyServerCertificateValidator})
        {BaseAddress=probe.BaseAddress};
        var metadata=await api.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/mcp");
        var resource=metadata.GetProperty("resource").GetString()!;
        Assert.Equal(new Uri(probe.BaseAddress!,"/mcp").AbsoluteUri,resource);
        var discovery=await api.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server");
        Assert.Equal(new[]{"S256"},discovery.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e=>e.GetString()));
        var issuer=discovery.GetProperty("issuer").GetString();
        Assert.Equal(probe.BaseAddress!.AbsoluteUri,issuer);
        Assert.Equal(issuer,metadata.GetProperty("authorization_servers")[0].GetString());
        Assert.True(discovery.GetProperty("client_id_metadata_document_supported").GetBoolean());
        Assert.True(discovery.GetProperty("authorization_response_iss_parameter_supported").GetBoolean());
        var methods=discovery.GetProperty("token_endpoint_auth_methods_supported").EnumerateArray().Select(e=>e.GetString()).ToArray();
        Assert.Contains("none",methods);
        Assert.DoesNotContain("private_key_jwt",methods);
        Assert.DoesNotContain("openid",discovery.GetProperty("scopes_supported").EnumerateArray().Select(e=>e.GetString()));
        Assert.True(File.Exists(Path.Combine(directory,".mcp-oauth-keys","signing.pfx")));
        Assert.True(File.Exists(Path.Combine(directory,".mcp-oauth-keys","encryption.pfx")));
        using(var unauth=await api.GetAsync("/mcp"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized,unauth.StatusCode);
            Assert.Contains("resource_metadata",unauth.Headers.WwwAuthenticate.ToString());
            Assert.Contains("mcp offline_access",unauth.Headers.WwwAuthenticate.ToString());
        }
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN",(await browser.GetFromJsonAsync<JsonElement>("/api/auth/session")).GetProperty("csrfToken").GetString());
        (await browser.PostAsJsonAsync("/api/auth/password-login",new{userName="test user",password="TestPassword123!"})).EnsureSuccessStatusCode();
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var session=await browser.GetFromJsonAsync<JsonElement>("/api/auth/session");
        Assert.True(session.GetProperty("authenticated").GetBoolean());
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN",session.GetProperty("csrfToken").GetString());
        (await browser.PutAsJsonAsync(McpTestAccess.Path,new{enabled=true})).EnsureSuccessStatusCode();
        var verifier=WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge=WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var parameters=new Dictionary<string,string?>
        {
            ["client_id"]=clientId,["response_type"]="code",["redirect_uri"]=redirectUri,
            ["scope"]="mcp offline_access",["state"]="test-state",["code_challenge"]=challenge,["code_challenge_method"]="S256",["resource"]=resource
        };
        var authorize=QueryHelpers.AddQueryString("/connect/authorize",parameters);
        // OpenIddict must refuse arbitrary client IDs and callback destinations before consent.
        var badRedirect=new Dictionary<string,string?>(parameters){["redirect_uri"]="https://attacker.example/callback"};
        using (var response=await browser.GetAsync(QueryHelpers.AddQueryString("/connect/authorize",badRedirect)))
            Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        var badClient=new Dictionary<string,string?>(parameters){["client_id"]="https://attacker.example/client.json"};
        using (var response=await browser.GetAsync(QueryHelpers.AddQueryString("/connect/authorize",badClient)))
            Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        // A foreign resource must be rejected before consent.
        var badResource=new Dictionary<string,string?>(parameters){["resource"]="https://attacker.example/mcp"};
        using (var response=await browser.GetAsync(QueryHelpers.AddQueryString("/connect/authorize",badResource)))
            Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        var html=await browser.GetStringAsync(authorize);
        Assert.Contains(chatGpt?"Connect ChatGPT to FigVam?":"Connect Test OAuth client to FigVam?",html);
        var form=parameters.Select(p=>new KeyValuePair<string,string>(p.Key,p.Value!)).ToList();
        var csrf=Regex.Match(html, @"name=""(?<name>[^""]+)"" value=""(?<value>[^""]+)""");
        // The anti-forgery field is the only double-quoted hidden field in the consent form.
        Assert.True(csrf.Success);
        form.Add(new(csrf.Groups["name"].Value,WebUtility.HtmlDecode(csrf.Groups["value"].Value)));
        using (var deniedConsent=await browser.PostAsync("/connect/authorize",
            new FormUrlEncodedContent(form.Append(new KeyValuePair<string,string>("decision","deny")))))
        {
            Assert.Equal(HttpStatusCode.Redirect,deniedConsent.StatusCode);
            var error=QueryHelpers.ParseQuery(deniedConsent.Headers.Location!.Query);
            Assert.Equal("access_denied",error["error"].ToString());
            Assert.Equal(issuer,error["iss"].ToString());
        }
        form.Add(new("decision","allow"));
        using var consent=await browser.PostAsync("/connect/authorize",new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect,consent.StatusCode);
        var callback=QueryHelpers.ParseQuery(consent.Headers.Location!.Query);
        Assert.Equal("test-state",callback["state"].ToString());
        Assert.Equal(issuer,callback["iss"].ToString());
        var code=callback["code"].ToString();Assert.NotEmpty(code);
        async Task<JsonElement> Token(params (string,string)[] values)
        {
            using var response=await api.PostAsync("/connect/token",new FormUrlEncodedContent(values.Select(v=>new KeyValuePair<string,string>(v.Item1,v.Item2))));
            var json=await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(response.IsSuccessStatusCode,json.ToString());return json;
        }
        using (var wrongPkce=await api.PostAsync("/connect/token",new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["grant_type"]="authorization_code",["client_id"]=clientId,["redirect_uri"]=redirectUri,
            ["code"]=code,["code_verifier"]=WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)),["resource"]=resource
        })))
            Assert.Equal(HttpStatusCode.BadRequest,wrongPkce.StatusCode);
        var issued=await Token(("grant_type","authorization_code"),("client_id",clientId),("redirect_uri",parameters["redirect_uri"]!),("code",code),("code_verifier",verifier),("resource",resource));
        var access=issued.GetProperty("access_token").GetString()!;var refresh=issued.GetProperty("refresh_token").GetString()!;
        async Task<HttpResponseMessage> Rpc(string token,object body)
        {
            var call=new HttpRequestMessage(HttpMethod.Post,"/mcp"){Content=JsonContent.Create(body)};
            call.Headers.Authorization=new("Bearer",token);call.Headers.Accept.ParseAdd("application/json, text/event-stream");
            return await api.SendAsync(call);
        }
        using(var init=await Rpc(access,new{jsonrpc="2.0",id=1,method="initialize",@params=new{protocolVersion="2025-11-25",capabilities=new{},clientInfo=new{name="Test",version="1"}}}))
            Assert.True(init.IsSuccessStatusCode,await init.Content.ReadAsStringAsync());
        var rotated=await Token(("grant_type","refresh_token"),("client_id",clientId),("refresh_token",refresh),("resource",resource));
        var connections=(await browser.GetFromJsonAsync<JsonElement>(McpTestAccess.Path)).GetProperty("connections");
        Assert.Single(connections.EnumerateArray());
        var id=connections[0].GetProperty("id").GetGuid();
        (await browser.DeleteAsync(McpTestAccess.Path+"/connections/"+id)).EnsureSuccessStatusCode();
        using(var denied=await Rpc(rotated.GetProperty("access_token").GetString()!,new{jsonrpc="2.0",id=2,method="tools/list"}))
            Assert.Equal(HttpStatusCode.Unauthorized,denied.StatusCode);
        using var refreshDenied=await api.PostAsync("/connect/token",new FormUrlEncodedContent(new Dictionary<string,string>{
            ["grant_type"]="refresh_token",["client_id"]=clientId,["refresh_token"]=rotated.GetProperty("refresh_token").GetString()!,["resource"]=resource}));
        Assert.Equal(HttpStatusCode.BadRequest,refreshDenied.StatusCode);
    }
}

internal sealed class LiveChatGptCimdFactAttribute : FactAttribute
{
    public LiveChatGptCimdFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("FIGVAM_TEST_LIVE_CHATGPT_CIMD") != "1")
            Skip = "Opt-in live test against the public ChatGPT client metadata; no user account is used.";
    }
}
