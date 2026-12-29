using FigVam.ServiceDefaults;
using FigVam.Server.Authentication;
using FigVam.Server.Documents;
using FigVam.Server.Connectors;
using FigVam.Server.Editor;
using FigVam.Server.Mcp;
using Microsoft.AspNetCore.Mvc;
using System.Threading.RateLimiting;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["ReverseProxy:KnownProxy"] is { Length: > 0 } knownProxy)
{
    var proxyAddress = IPAddress.Parse(knownProxy);
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Add(proxyAddress);
    });
}
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.AddServiceDefaults();
try
{
    builder.AddDocumentAuthentication();
}
catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.Security.Cryptography.CryptographicException)
{
    Console.Error.WriteLine("Authentication configuration is invalid; server startup refused.");
    Environment.ExitCode = 1;
    return;
}

builder.AddDocumentServices();
builder.AddDocumentMcp();
builder.AddRemoteJsonConnector();
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 16 * 1024);
builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
{
    options.SuppressMapClientErrors = true;
    options.InvalidModelStateResponseFactory = _ => new BadRequestObjectResult(ApiErrors.Create(400));
});
builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer(async (document, context, cancellationToken) =>
{
    // Repeated optional/required uses of the same polymorphic paint can cause
    // ASP.NET to componentize only a reference. Request complete schemas from
    // the framework's own generator, rather than maintaining a second DTO contract.
    document.Components ??= new OpenApiComponents();
    document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
    var schemas = document.Components.Schemas;
    var colorSchema = await context.GetOrCreateSchemaAsync(typeof(FigVam.Domain.Documents.NodeColorValue), cancellationToken: cancellationToken);
    var stopSchema = await context.GetOrCreateSchemaAsync(typeof(FigVam.Domain.Documents.NodeGradientStop), cancellationToken: cancellationToken);
    var paintSchema = await context.GetOrCreateSchemaAsync(typeof(FigVam.Domain.Documents.FillPaint), cancellationToken: cancellationToken);
    // GetOrCreateSchemaAsync returns inline alternatives; a discriminator mapping
    // to absent component refs would be invalid. Each alternative retains its enum.
    paintSchema.Discriminator = null;
    OpenApiSchema OptionalColor() => new() { OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null },
        new OpenApiSchemaReference(nameof(FigVam.Domain.Documents.NodeColorValue), document)] };
    stopSchema.Properties!["color"] = OptionalColor();
    foreach (var branch in paintSchema.AnyOf!.OfType<OpenApiSchema>())
    {
        if (branch.Properties?.TryGetValue("stops", out var stops) == true && stops is OpenApiSchema array)
            array.Items = new OpenApiSchemaReference(nameof(FigVam.Domain.Documents.NodeGradientStop), document);
        if (branch.Properties?.ContainsKey("color") == true) branch.Properties["color"] = OptionalColor();
    }
    schemas[nameof(FigVam.Domain.Documents.NodeColorValue)] = colorSchema;
    schemas[nameof(FigVam.Domain.Documents.NodeGradientStop)] = stopSchema;
    schemas[nameof(FigVam.Domain.Documents.FillPaint)] = paintSchema;
    document.Info.Title = "FigVam document API";
    document.Info.Description = "Document access and typed command API. Identity cookie sessions are required in the deployed application. " +
        "This is not the complete design API or a verified portable profile. Errors: " +
        string.Join("; ", ApiErrors.Codes.Select(code => code + ": " + ApiErrors.Create(400, code).Detail));
    document.Components ??= new OpenApiComponents();
    var browserAuth = (builder.Configuration["Authentication:Mode"] ?? "Google") == "Google";
    var schemeName = browserAuth ? "Session" : "Bearer";
    document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
    {
        [schemeName] = browserAuth
            ? new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Cookie, Name = "__Host-FigVam" }
            : new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer" }
    };
    foreach (var path in document.Paths.Where(path =>
        path.Key.StartsWith("/api/", StringComparison.Ordinal) &&
        !path.Key.StartsWith("/api/auth/", StringComparison.Ordinal)))
        foreach (var operation in path.Value.Operations!.Values)
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(schemeName, document)] = []
            });
        }
    foreach (var (route, mediaType, schemaType, description) in new[]
    {
        ("/api/v1/documents/import/document.json", "application/json", JsonSchemaType.Object,
            "Raw document file; complete schema: /api/v1/schemas/document-v1.json. Maximum 16777216 bytes."),
        ("/api/v1/documents/import/container.figvam", "application/zip", JsonSchemaType.String,
            "Raw binary ZIP container; manifest schema: /api/v1/schemas/manifest-v1.json. Maximum 16842752 bytes.")
    })
        if (document.Paths.TryGetValue(route, out var path))
            foreach (var operation in path.Operations!.Values)
                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true, Description = description,
                    Content = new Dictionary<string, OpenApiMediaType>
                    {
                        [mediaType] = new() { Schema = new OpenApiSchema
                            { Type = schemaType, Format = mediaType == "application/zip" ? "binary" : null, Description = description } }
                    }
                };
    foreach (var (assetRoute, font) in new[]
    {
        ("/api/v1/documents/{documentId}/assets/{assetId}", false),
        ("/api/v1/documents/{documentId}/assets/{assetId}/font", true)
    })
        if (document.Paths.TryGetValue(assetRoute, out var assetPath))
            foreach (var (method, operation) in assetPath.Operations!)
            {
                var binaryContent = FigVam.Application.Documents.DocumentAssetContentFormat.SupportedContentTypes.ToDictionary(
                    type => type, _ => new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary", MaxLength = FigVam.Domain.Documents.DocumentAssetValidator.MaxAssetBytes } });
                if (method.ToString().Equals("PUT", StringComparison.OrdinalIgnoreCase))
                    operation.RequestBody = new OpenApiRequestBody
                    {
                        Required = true,
                        Content = binaryContent.Where(pair => font
                            ? FigVam.Domain.Documents.DocumentFontValidator.IsFontContentType(pair.Key)
                            : FigVam.Domain.Documents.DocumentAssetValidator.IsImageContentType(pair.Key))
                            .ToDictionary(pair => pair.Key, pair => pair.Value)
                    };
                if (method.ToString().Equals("GET", StringComparison.OrdinalIgnoreCase) && operation.Responses?.TryGetValue("200", out var success) == true)
                    operation.Responses!["200"] = new OpenApiResponse { Description = success.Description, Content = binaryContent };
            }
}));
// Allow local development UI tests to raise the read budget without changing production defaults.
var readPermitLimit = builder.Environment.IsDevelopment()
    ? Math.Clamp(builder.Configuration.GetValue("RateLimiting:ReadPermitLimit", 300), 300, 10_000)
    : 300;
// Authenticated loopback UI fixtures can seed large galleries without waiting a minute.
// Local mode is explicitly enabled, Development-only and rejects non-loopback bindings.
var writePermitLimit = builder.Environment.IsDevelopment() &&
    builder.Configuration["Authentication:Mode"] == "Local" &&
    builder.Configuration.GetValue<bool>("Authentication:LocalDevelopment:Enabled")
    ? Math.Clamp(builder.Configuration.GetValue("RateLimiting:WritePermitLimit", 120), 120, 10_000)
    : 120;
// The long protocol acceptance test intentionally exercises more than 120 calls
// in a minute. Only the explicit test authentication environment may opt in.
var mcpPermitLimit = builder.Environment.IsEnvironment("Testing") && builder.Configuration["Authentication:Mode"] == "Test"
    ? Math.Clamp(builder.Configuration.GetValue("RateLimiting:McpPermitLimit", 120), 120, 10_000)
    : 120;
builder.Services.AddRateLimiter(options =>
{
    // Preview interactions update ephemeral session state, not the document journal.
    // Keep an independent bounded budget for pointer, focus and keyboard activity.
    const int previewPermitLimit = 600;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, (string Identity, bool Authenticated, bool Read, bool Mcp, bool Preview, bool Presence)>(context =>
    {
        var actor = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var read = actor is not null && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method));
        var identity = actor ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var action = context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>();
        var preview = actor is not null && !read &&
            action?.ControllerTypeInfo.AsType() == typeof(FigVam.Server.Documents.PreviewSessionsController);
        // Pointer moves are ephemeral and coalesced by the client: reserve a separate
        // bounded budget (15 per second averaged over a minute), not the command budget.
        var presence = actor is not null && HttpMethods.IsPut(context.Request.Method) &&
            action?.ControllerTypeInfo.AsType() == typeof(FigVam.Server.Documents.DocumentPresenceController);
        return RateLimitPartition.GetFixedWindowLimiter((Identity: identity, Authenticated: actor is not null, Read: read,
                Mcp: context.Request.Path.StartsWithSegments("/mcp"), Preview: preview, Presence: presence),
            key => new FixedWindowRateLimiterOptions
            {
                PermitLimit = key.Read ? readPermitLimit : key.Mcp && key.Authenticated ? mcpPermitLimit : key.Preview ? previewPermitLimit : key.Presence ? 900 : key.Authenticated ? writePermitLimit : 120,
                Window = TimeSpan.FromMinutes(1), QueueLimit = 0
            });
    });
    options.RejectionStatusCode = 429;
});
var app = builder.Build();
if (builder.Configuration["ReverseProxy:KnownProxy"] is { Length: > 0 })
    app.UseForwardedHeaders();
var googleMode = (builder.Configuration["Authentication:Mode"] ?? "Google") == "Google";
app.UseExceptionHandler(handler => handler.Run(async context =>
{
    var exception = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var status = exception is FigVam.Domain.Documents.PortableUiProfileException or FigVam.Infrastructure.Documents.DocumentPersistenceVersionException ? 400 :
        exception is BadHttpRequestException badRequest ? badRequest.StatusCode : 500;
    context.Response.StatusCode = status;
    await context.Response.WriteAsJsonAsync(ApiErrors.Create(status,
        (exception as FigVam.Domain.Documents.PortableUiProfileException)?.Code ??
        (exception as FigVam.Infrastructure.Documents.DocumentPersistenceVersionException)?.Code));
}));
app.UseStatusCodePages(async status =>
    await status.HttpContext.Response.WriteAsJsonAsync(ApiErrors.Create(status.HttpContext.Response.StatusCode)));
app.UseAuthentication();
app.UseDocumentMcpAuthentication();
if (googleMode) app.UseIdentityCsrf();
app.UseRateLimiter();
app.UseDocumentMcpAccess();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapGet("/api/identity", (System.Security.Claims.ClaimsPrincipal user) => user.GetDocumentActor());
if (googleMode) app.MapIdentityAuth();
else app.MapGet("/api/auth/config", () => Results.Ok(new { mode = "bearer" })).AllowAnonymous();
app.MapControllers();
app.MapDocumentMcp();
app.MapMcpOAuth();
app.MapOpenApi();
app.MapDocumentSchemas();
app.MapEditor();
if (googleMode) await app.InitializeIdentityAsync();
await app.InitializeMcpOAuthAsync();
app.Run();

public partial class Program;

