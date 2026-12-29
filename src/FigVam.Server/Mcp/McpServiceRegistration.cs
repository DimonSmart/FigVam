using System.Security.Claims;
using System.Text.Encodings.Web;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Server.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

public static class McpServiceRegistration
{
    public const string Scheme = "FigVamMcp";
    internal static readonly object GrantKey = new();
    internal static readonly object TunnelKey = new();

    public static void AddDocumentMcp(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton(sp => new McpAccessRegistry(
            Path.Combine(Path.GetFullPath(builder.Configuration["Storage:Directory"]!, builder.Environment.ContentRootPath), "figvam-mcp.sqlite"),
            sp.GetRequiredService<PreviewSessionStore>()));
        builder.AddMcpOAuth();
        builder.Services.AddSingleton<PlaywrightPreviewBrowser>();
        builder.Services.AddSingleton<HeadlessPreviewCapture>();
        builder.Services.AddSingleton<McpToolCatalog>();
        builder.Services.AddSingleton<ScreenComparisonService>();
        builder.Services.AddSingleton<IScreenCaptureService>(sp => sp.GetRequiredService<HeadlessPreviewCapture>());
        builder.Services.AddSingleton(McpTunnelCredential.Create(builder.Configuration, builder.Environment));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddDataProtection();
        builder.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, McpBearerHandler>(Scheme, _ => { });
        builder.Services.AddMcpServer()
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithRequestFilters(filters => filters.AddCallToolFilter(next => async (context, ct) =>
            {
                // The gateway may discover static tool schemas without a document. No tool may run without an admitted grant.
                var http = context.Services?.GetService<IHttpContextAccessor>()?.HttpContext;
                var name = context.Params.Name;
                var arguments = context.Params.Arguments;
                var responseFormat = "structured";
                if (arguments?.TryGetValue("responseFormat", out var formatArg) == true)
                {
                    if (formatArg.ValueKind != JsonValueKind.String || formatArg.GetString() is not ("text" or "structured"))
                        return McpReadTools.Result("INVALID_RESPONSE_FORMAT", null, "Expected text or structured.");
                    responseFormat = formatArg.GetString()!;
                }
                CallToolResult Reject(string code, string? message = null) =>
                    FormatResponse(McpReadTools.Result(code, null, message), responseFormat);
                if (http?.Items[GrantKey] is not McpDocumentGrant grant)
                    return Reject("MCP_TUNNEL_ACCESS_REQUIRED", "Open account settings in FigVam and connect the local tunnel.");
                if (name == "manage_preview_session" && arguments?.ContainsKey("action") == true)
                    return Reject("INVALID_PREVIEW_REQUEST", "Use operation, not action.");
                var registry = http.RequestServices.GetRequiredService<McpAccessRegistry>();
                var global = IsAccountTool(name);
                var allowed = registry.Documents(grant.UserId);
                Guid documentId = Guid.Empty;
                if (arguments?.TryGetValue("targetDocumentId", out var target) == true)
                {
                    if (target.ValueKind != JsonValueKind.String || !target.TryGetGuid(out documentId) || documentId == Guid.Empty || global && !IsStaticDiscoveryTool(name))
                        return Reject("INVALID_DOCUMENT_TARGET");
                }
                else if (!global)
                {
                    if (allowed.Length != 1 || name is "open_document" or "duplicate_document")
                        return Reject("DOCUMENT_TARGET_REQUIRED", "Select a document from list_documents and pass targetDocumentId.");
                    documentId = allowed[0];
                }
                if (global && documentId != Guid.Empty && !allowed.Contains(documentId))
                    return Reject("DOCUMENT_SCOPE_MISMATCH");
                if (!global)
                {
                    if (!allowed.Contains(documentId))
                        return Reject("DOCUMENT_SCOPE_MISMATCH");
                    if (!await CanEditAsync(http.RequestServices, documentId, grant.UserId, ct))
                    {
                        registry.SetDocuments(grant.UserId, allowed.Where(id => id != documentId).ToArray());
                        return Reject("FORBIDDEN");
                    }
                    http.Items[GrantKey] = grant.ForDocument(documentId);
                }
                try
                {
                    if (arguments?.ContainsKey("responseFormat") == true)
                        context.Params.Arguments = arguments.Where(p => p.Key != "responseFormat").ToDictionary(p => p.Key, p => p.Value);
                    CallToolResult? ExplainArgumentError()
                    {
                        var exact = http.RequestServices.GetRequiredService<McpToolCatalog>().Get(name, full: true);
                        if (exact is null || McpBatchArgumentDiagnostics.ExplainStandalone(
                            JsonSerializer.SerializeToElement(arguments ?? new Dictionary<string, JsonElement>()),
                            System.Text.Json.Nodes.JsonNode.Parse(exact.InputSchema.GetRawText())!.AsObject()) is not { } diagnostic)
                            return null;
                        var error = McpReadTools.Result(diagnostic.Code, new { status = "REJECTED", code = diagnostic.Code,
                            propertyPath = diagnostic.Property, diagnostic.Expected, diagnostic.Actual, message = diagnostic.Message });
                        error.IsError = true;
                        return error;
                    }

                    CallToolResult result;
                    try
                    {
                        result = await next(context, ct);
                        if (result.IsError == true && result.StructuredContent is null)
                            result = ExplainArgumentError() ?? result;
                    }
                    catch (Exception ex) when (ex is ArgumentException or JsonException)
                    {
                        // SDK argument binding throws before invoking the typed method.
                        // Only replace the error when the exact published schema identifies
                        // an offending argument; unrelated application failures still propagate.
                        var diagnostic = ExplainArgumentError();
                        if (diagnostic is null) throw;
                        result = diagnostic;
                    }
                    return FormatResponse(result, responseFormat);
                }
                finally
                {
                    context.Params.Arguments = arguments;
                    http.Items[GrantKey] = grant;
                }
            }))
            .WithRequestFilters(filters => filters.AddListToolsFilter(next => async (context, ct) =>
            {
                var result = await next(context, ct);
                result.Tools = result.Tools.Select(McpToolCatalog.Clone).ToArray();
                PrepareExactSchemas(result.Tools);
                foreach (var tool in result.Tools) McpToolCatalog.ApplyCompact(tool);
                return result;
            }))
            .WithTools<McpServerInfoTools>()
            .WithTools<McpReadTools>()
            .WithTools<McpDesignInspectionTools>()
            .WithTools<McpBehaviorTools>()
            .WithTools<McpDataReadTools>()
            .WithTools<McpAssetTools>()
            .WithTools<McpResourceFolderTools>()
            .WithTools<McpPackageTools>()
            .WithTools<McpSharedLibraryTools>()
            .WithTools<McpHistoryTools>()
            .WithTools<McpDocumentTools>()
            .WithTools<McpAuthoringTools>()
            .WithTools<McpToolDiscovery>()
            .WithTools<McpRenderTools>()
            .WithTools<McpCompareTools>()
            .WithTools<McpPreviewTools>()
            .WithTools<McpGuidedScenarioTools>()
            .WithTools<McpWriteTools>()
            .WithTools<McpGroupTools>()
            .WithTools<McpPathTools>()
            .WithTools<McpBatchTools>();
    }

    internal static void PrepareExactSchemas(IEnumerable<Tool> tools)
    {
        foreach (var tool in tools.Where(t => t.Name is "render_screen" or "get_node" or "get_screen_tree" or "get_screen_layout" or "simulate_preview" or "start_component_playground"))
        {
            var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            schema["properties"]!["theme"] = System.Text.Json.Nodes.JsonNode.Parse(tool.Name == "render_screen"
                ? """{"description":"Optional render-only theme; defaults to Light.","anyOf":[{"type":"string","enum":["Light","Dark"]},{"type":"null"}]}"""
                : """{"description":"Theme for this read-only operation.","type":"string","enum":["Light","Dark"],"default":"Light"}""");
            if (tool.Name == "simulate_preview")
            {
                schema["properties"]!["events"] = System.Text.Json.Nodes.JsonNode.Parse(
                    """{"type":"array","maxItems":128,"items":{"type":"object","properties":{"nodeId":{"type":"string","format":"uuid","description":"Owning control occurrence ID."},"event":{"type":"string","enum":[]},"value":{"description":"Demonstration value for Change or Submit; Split accepts a ratio; SetState accepts comma-separated transient flags; SetCollectionView accepts a JSON string containing the full collectionViewSchema from get_behavior_schema (section=collections), or null to restore the authored view.","type":["string","null"],"maxLength":4096},"role":{"description":"For transient events omit on Button; ClickSurface is its primary role.","anyOf":[{"type":"string","enum":[]},{"type":"null"}]},"tabId":{"type":["string","null"],"format":"uuid","description":"Required for Header."},"pointX":{"type":["number","null"],"description":"Viewport logical X coordinate for ContextMenu event-point placement."},"pointY":{"type":["number","null"],"description":"Viewport logical Y coordinate for ContextMenu event-point placement."},"targetSurfaceId":{"type":["string","null"],"format":"uuid","description":"Surface containing the event target; empty UUID identifies the base screen. Use it to disambiguate repeated screen instances."},"hasValue":{"type":"boolean","description":"True to explicitly supply a null demonstration value."},"partKey":{"type":["string","null"],"maxLength":256,"description":"Dynamic functional part identity."},"collectionAddress":{"anyOf":[{"type":"object","properties":{"repeaterId":{"type":"string","format":"uuid"},"itemKey":{"type":"string","maxLength":258},"nodeId":{"type":"string","format":"uuid"}},"required":["repeaterId","itemKey","nodeId"]},{"type":"null"}],"description":"Semantic record address; use an empty nodeId on the event when supplied."}},"required":["nodeId","event"]}}""");
                schema["properties"]!["events"]!["items"]!["properties"]!["event"]!["enum"] = JsonSerializer.SerializeToNode(ControlInteractionEngine.SupportedEvents);
                schema["properties"]!["events"]!["items"]!["properties"]!["role"]!["anyOf"]![0]!["enum"] = FunctionalRolesSchema();
            }
            if (tool.Name is "get_screen_layout" or "render_screen")
            {
                schema["properties"]!["partStates"] = System.Text.Json.Nodes.JsonNode.Parse(
                    """{"description":"Transient part states; use owning nodeId and role (optional for Button), plus tabId for Header. State is Default, Hover, Pressed, Focused or a comma-separated combination.","anyOf":[{"type":"null"},{"type":"array","maxItems":128,"items":{"type":"object","properties":{"nodeId":{"type":"string","format":"uuid"},"role":{"description":"Optional for Button; ClickSurface is its primary role.","anyOf":[{"type":"string","enum":[]},{"type":"null"}]},"tabId":{"type":["string","null"],"format":"uuid"},"state":{"type":"string"},"partKey":{"type":["string","null"],"maxLength":256},"surfaceId":{"type":["string","null"],"format":"uuid"}},"required":["nodeId","state"]}}]}""");
                schema["properties"]!["partStates"]!["anyOf"]![1]!["items"]!["properties"]!["role"]!["anyOf"]![0]!["enum"] = FunctionalRolesSchema();
            }
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
        foreach (var tool in tools.Where(t => t.Name == "execute_batch"))
        {
            var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            var operations = schema["properties"]!["operations"]!;
            operations["minItems"] = 1;
            operations["maxItems"] = 128;
            // The SDK exports JsonElement as the unconstrained boolean schema `true`.
            // Some clients infer a string from it. The batch wire contract is an open
            // JSON object; command-specific validation and $ref resolution happen later.
            operations["items"]!["properties"]!["arguments"] = System.Text.Json.Nodes.JsonNode.Parse(
                """{"type":"object","additionalProperties":true,"description":"Command arguments as a JSON object, not a JSON-encoded string. See get_command_schema (batchInputSchema); values may include nested JSON and single-property $ref objects."}""");
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
        foreach (var tool in tools.Where(t => t.Name == "manage_preview_session"))
        {
            var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            schema["properties"]!["operation"] = System.Text.Json.Nodes.JsonNode.Parse(
                """{"type":"string","enum":["Inspect","Back","Restart","SetTheme","SetPresentation","ConfigureComponent","RestoreComponent","InspectJournal","ClearJournal","InspectState","SetPlaygroundVariable","Close"],"default":"Inspect"}""");
            schema["properties"]!["theme"] = System.Text.Json.Nodes.JsonNode.Parse(
                """{"anyOf":[{"type":"string","enum":["Light","Dark"]},{"type":"null"}],"description":"Required for SetTheme and SetPresentation."}""");
            schema["additionalProperties"] = false;
            schema["allOf"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"if":{"required":["operation"],"properties":{"operation":{"enum":["Back","Restart","SetTheme","SetPresentation","ConfigureComponent","RestoreComponent","ClearJournal","InspectState","SetPlaygroundVariable"]}}},"then":{"required":["sessionVersion","operationId"],"properties":{"sessionVersion":{"type":"integer","minimum":0},"operationId":{"type":"string","format":"uuid"}}},"else":{"properties":{"operationId":{"type":"null"}}}},{"if":{"required":["operation"],"properties":{"operation":{"enum":["SetTheme","SetPresentation"]}}},"then":{"required":["theme"],"properties":{"theme":{"enum":["Light","Dark"]}}},"else":{"properties":{"theme":{"type":"null"}}}},{"if":{"required":["operation"],"properties":{"operation":{"enum":["SetPresentation"]}}},"then":{"required":["width","height"],"properties":{"width":{"not":{"type":"null"}},"height":{"not":{"type":"null"}}}},"else":{"properties":{"width":{"type":"null"},"height":{"type":"null"}}}},{"if":{"required":["operation"],"properties":{"operation":{"enum":["ConfigureComponent"]}}},"then":{"required":["component"],"properties":{"component":{"not":{"type":"null"}}}},"else":{"properties":{"component":{"type":"null"}}}},{"if":{"required":["operation"],"properties":{"operation":{"enum":["InspectState"]}}},"then":{"required":[],"properties":{}},"else":{"properties":{"inspectStates":{"type":"null"},"inspectControl":{"type":"null"},"inspectVariant":{"type":"null"}}}},{"if":{"required":["operation"],"properties":{"operation":{"enum":["SetPlaygroundVariable"]}}},"then":{"required":["variableId","variableValue"],"properties":{"variableId":{"not":{"type":"null"}},"variableValue":{"not":{"type":"null"}}}},"else":{"properties":{"variableId":{"type":"null"},"variableValue":{"type":"null"},"variableItem":{"type":"null"},"variableSurfaceId":{"type":"null"}}}}]""");
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
        foreach (var tool in tools.Where(t => t.Name is "simulate_preview" or "discover_preview_collections" or "get_screen_layout"
            or "get_document" or "list_pages" or "list_screens" or "list_children" or "get_screen_tree"
            or "list_components" or "list_tokens" or "get_token_usages" or "list_scenarios" or "list_icons"
            or "list_guided_scenarios" or "list_datasets" or "get_dataset_usages" or "evaluate_repeater" or "get_component_usages" or "list_variables"
            or "get_variable_usages" or "get_property_binding" or "list_assets"))
        {
            var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            var properties = schema["properties"]!;
            void Range(string name, int min, int? max = null)
            {
                properties[name]!["minimum"] = System.Text.Json.Nodes.JsonValue.Create(min);
                if (max is int bound) properties[name]!["maximum"] = System.Text.Json.Nodes.JsonValue.Create(bound);
            }
            if (tool.Name == "simulate_preview")
            {
                Range("functionalPartOffset", 0); Range("functionalPartLimit", 1, 128);
                Range("collectionOffset", 0); Range("collectionLimit", 1, 128);
                properties["effectiveNodeIds"]!["maxItems"] = System.Text.Json.Nodes.JsonValue.Create(32);
                properties["collectionItemKey"]!["maxLength"] = System.Text.Json.Nodes.JsonValue.Create(258);
                properties["responseMode"] = System.Text.Json.Nodes.JsonNode.Parse(
                    """{"type":"string","enum":["Summary","Changes","Inspection","Full"],"default":"Summary"}""");
            }
            else if (tool.Name == "discover_preview_collections")
            {
                Range("offset", 0); Range("limit", 1, 64);
                Range("functionalPartOffset", 0); Range("functionalPartLimit", 1, 64);
            }
            else if (tool.Name == "get_property_binding") { Range("sourceOffset", 0); Range("sourceLimit", 1, 100); }
            else { Range("offset", 0); Range("limit", 1, 100); }
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
        foreach (var tool in tools)
        {
            if (McpBatchTools.StandaloneSchema(tool.Name) is { } commandSchema)
                tool.InputSchema = JsonSerializer.SerializeToElement(commandSchema);
            if (tool.Name is "upload_asset" or "compare_screen")
            {
                tool.Meta ??= new System.Text.Json.Nodes.JsonObject();
                tool.Meta["openai/fileParams"] = new System.Text.Json.Nodes.JsonArray("file");
            }
        }
        foreach (var tool in tools.Where(t => t.Name == "compare_screen"))
        {
            var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            var properties = schema["properties"]!;
            properties["theme"] = System.Text.Json.Nodes.JsonNode.Parse("""{"anyOf":[{"type":"string","enum":["Light","Dark"]},{"type":"null"}]}""");
            properties["referenceSide"] = System.Text.Json.Nodes.JsonNode.Parse("""{"type":"string","enum":["External","Preview"],"default":"External"}""");
            properties["contentBase64"]!["maxLength"] = McpAssetTools.MaxEncodedAssetLength;
            properties["file"] = System.Text.Json.Nodes.JsonNode.Parse("""{"type":"object","description":"An attached screenshot with a temporary HTTPS download URL.","properties":{"download_url":{"type":"string","format":"uri","maxLength":8192},"file_id":{"type":"string","minLength":1,"maxLength":256},"mime_type":{"type":"string"},"file_name":{"type":"string"}},"required":["download_url","file_id"],"additionalProperties":false}""");
            schema["additionalProperties"] = false;
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
        foreach (var tool in tools.Where(t => !IsAccountTool(t.Name)))
        {
            var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            schema["properties"]!["targetDocumentId"] = TargetDocumentSchema();
            if (tool.Name is "open_document" or "duplicate_document")
            {
                var required = schema["required"] as System.Text.Json.Nodes.JsonArray;
                if (required is null) schema["required"] = required = new System.Text.Json.Nodes.JsonArray();
                required.Add("targetDocumentId");
            }
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
        foreach (var tool in tools)
        {
            var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
            schema["properties"] ??= new System.Text.Json.Nodes.JsonObject();
            schema["properties"]!["responseFormat"] = ResponseFormatSchema();
            tool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
    }

    internal static bool IsStaticDiscoveryTool(string name) => name is "list_commands" or "get_command_schema" or
        "get_tool_schema" or "get_behavior_schema" or "get_guided_scenario_schema" or "list_token_types" or "get_token_schema" or "list_icons";
    internal static bool IsAccountTool(string name) => IsStaticDiscoveryTool(name) ||
        name is "list_documents" or "create_document" or "get_server_info" or "get_storage_usage" or "list_dataset_connectors" or "list_shared_libraries";

    internal static System.Text.Json.Nodes.JsonNode ResponseFormatSchema() =>
        System.Text.Json.Nodes.JsonNode.Parse("""{"type":"string","enum":["text","structured"],"default":"structured","description":"JSON format; images remain."}""")!;

    internal static CallToolResult FormatResponse(CallToolResult result, string format)
    {
        if (format == "text" && result.StructuredContent is { } structured)
        {
            result.Content = [.. result.Content, new TextContentBlock { Text = structured.GetRawText() }];
            result.StructuredContent = null;
        }
        return result;
    }

    internal static System.Text.Json.Nodes.JsonNode TargetDocumentSchema() =>
        System.Text.Json.Nodes.JsonNode.Parse("""{"type":"string","format":"uuid","description":"list_documents ID (not node ID); omit if one."}""")!;
    private static System.Text.Json.Nodes.JsonNode FunctionalRolesSchema() => JsonSerializer.SerializeToNode(
        ControlTemplateContracts.All.SelectMany(contract => contract.Parts).Where(part => part.IsFunctional)
            .Select(part => part.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())!;

    public static void MapDocumentMcp(this WebApplication app)
    {
        app.MapMcp("/mcp").RequireAuthorization(policy =>
            policy.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
        app.MapGet(McpAssetDownloads.Route, McpAssetDownloads.ReadAsync).AllowAnonymous().ExcludeFromDescription();
    }

    public static void UseDocumentMcpAuthentication(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/mcp"))
            {
                await next(context);
                return;
            }

            // Only the explicitly configured public origin may send browser requests.
            // Native clients normally do not send Origin.
            var endpoint = PublicEndpoint(context.RequestServices);
            if (endpoint is null)
            {
                context.Response.StatusCode = 503;
                return;
            }
            if (context.Request.Headers.TryGetValue("Origin", out var origin) &&
                (origin.Count != 1 || !string.Equals(origin[0], endpoint.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = 403;
                return;
            }

            var authentication = await context.AuthenticateAsync(Scheme);
            context.User = authentication.Succeeded ? authentication.Principal! : new ClaimsPrincipal(new ClaimsIdentity());
            await next(context);
        });
    }

    public static void UseDocumentMcpAccess(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/mcp"))
            {
                await next(context);
                return;
            }
            if (context.Items[GrantKey] is not McpDocumentGrant grant)
            {
                if (context.Items.ContainsKey(TunnelKey))
                {
                    // Metadata/initialization remain available after revoke; the tool filter denies all document operations.
                    context.Response.Headers.CacheControl = "no-store";
                    await next(context);
                }
                else await context.ChallengeAsync(Scheme);
                return;
            }
            var registry = context.RequestServices.GetRequiredService<McpAccessRegistry>();
            using var lease = await registry.EnterAsync(grant, context.RequestAborted);
            if (lease is null)
            {
                await context.ChallengeAsync(Scheme);
                return;
            }
            if (!await IsEnabledUserAsync(context.RequestServices, grant.UserId))
            {
                await context.ChallengeAsync(Scheme);
                return;
            }
            // Raise the body limit only for an admitted document grant, before the MCP SDK reads it.
            if (HttpMethods.IsPost(context.Request.Method) &&
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = McpAssetTools.MaxRequestBytes;
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        });
    }

    internal static async ValueTask<bool> IsEnabledUserAsync(IServiceProvider services, string userId)
    {
        if (services.GetService<Microsoft.AspNetCore.Identity.UserManager<FigVamIdentityUser>>() is not { } users) return true;
        var user = await users.FindByIdAsync(userId);
        return user is not null && user.Enabled && !await users.IsLockedOutAsync(user);
    }
    internal static async ValueTask<bool> CanEditAsync(IServiceProvider services, Guid documentId, string userId, CancellationToken ct)
    {
        if (!await IsEnabledUserAsync(services, userId)) return false;
        return await services.GetRequiredService<IDocumentAuthorization>()
            .CanEditAsync(new DocumentActor(userId), documentId, ct);
    }

    internal static Uri? PublicEndpoint(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var environment = services.GetRequiredService<IHostEnvironment>();
        var value = configuration["Mcp:PublicEndpoint"];
        if (string.IsNullOrWhiteSpace(value) && configuration["Authentication:Mode"] is "Local" or "Test")
        {
            var server = services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
            var urls = server.Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses.ToArray();
            if (urls is { Length: 1 } && Uri.TryCreate(urls[0], UriKind.Absolute, out var listen) && listen.IsLoopback && listen.Port != 0)
                value = new Uri(listen, "/mcp").AbsoluteUri;
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ||
            endpoint.AbsolutePath != "/mcp" || endpoint.Query.Length != 0 ||
            endpoint.Fragment.Length != 0 || endpoint.UserInfo.Length != 0 ||
            (endpoint.Scheme != "https" && !(endpoint.Scheme == "http" && endpoint.IsLoopback && !environment.IsProduction())))
            return null;
        return endpoint;
    }
}

public sealed class McpBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, McpAccessRegistry registry, McpTunnelCredential tunnel) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.TryGetValue(McpTunnelCredential.Header, out var serviceKey))
        {
            if (serviceKey.Count != 1 || !tunnel.Matches(Context, serviceKey[0]) || Request.Headers.Authorization.Count != 0)
                return AuthenticateResult.NoResult();
            Context.Items[McpServiceRegistration.TunnelKey] = true;
            var selected = registry.GetTunnelGrant();
            if (selected is not null) Context.Items[McpServiceRegistration.GrantKey] = selected;
            var principal = new ClaimsPrincipal(selected is null ? new ClaimsIdentity(Scheme.Name) :
                new ClaimsIdentity([new Claim("sub", selected.UserId)], Scheme.Name));
            return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
        }
        var header = Request.Headers.Authorization;
        if (header.Count != 1 || header[0] is not { } value ||
            !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();
        var grant = registry.Resolve(value[7..]);
        if (grant is null && McpOAuth.IsConfigured(Context.RequestServices))
        {
            var result = await Context.AuthenticateAsync(OpenIddict.Validation.AspNetCore.OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
            if (result.Succeeded && result.Principal?.FindFirstValue("sub") is { } subject &&
                Guid.TryParse(result.Principal.FindFirstValue(McpOAuth.ConnectionClaim), out var connectionId))
                grant = registry.ResolveOAuth(subject, connectionId);
        }
        if (grant is null) return AuthenticateResult.NoResult();
        Context.Items[McpServiceRegistration.GrantKey] = grant;
        var identity = new ClaimsIdentity([new Claim("sub", grant.UserId)], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.Headers.WWWAuthenticate = McpOAuth.IsConfigured(Context.RequestServices) &&
            McpServiceRegistration.PublicEndpoint(Context.RequestServices) is { } endpoint
            ? $"Bearer resource_metadata=\"{new Uri(endpoint, "/.well-known/oauth-protected-resource/mcp")}\", scope=\"mcp offline_access\""
            : "Bearer";
        return Task.CompletedTask;
    }
}
