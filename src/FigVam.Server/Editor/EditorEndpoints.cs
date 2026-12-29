using FigVam.Domain.Documents;

namespace FigVam.Server.Editor;

public static class EditorEndpoints
{
    public static void MapEditor(this WebApplication app)
    {
        void MapFile(string route, string name, string contentType)
        {
            app.MapGet(route, (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.XContentTypeOptions = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                // react-colorful 5.9.0 injects one static stylesheet. Permit only that exact stylesheet.
                var fonts = route == "/documents/{documentId:guid}" ? " " + ExternalFontSource.Origin : "";
                context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self' 'sha256-I2px+fnpbN4E5+Djrj7aoTIyq9yyREkuVl19f4Sye9A='; connect-src 'self'" + fonts + "; img-src 'self' blob: data:; media-src blob:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
                return Results.File(Path.Combine(AppContext.BaseDirectory, "wwwroot", name), contentType);
            }).AllowAnonymous().DisableRateLimiting().ExcludeFromDescription();
        }

        MapFile("/", "index.html", "text/html; charset=utf-8");
        MapFile("/documents/{documentId:guid}", "index.html", "text/html; charset=utf-8");
        MapFile("/favicon.png", "favicon.png", "image/png");
        MapFile("/editor.js", "editor.js", "text/javascript; charset=utf-8");
        // Map only actual generated bundle chunks, never an arbitrary user-supplied filesystem path.
        foreach (var file in FrontendAssets.Chunks())
        {
            var name = Path.GetFileName(file);
            MapFile("/" + name, name, "text/javascript; charset=utf-8");
        }

        MapFile("/editor.css", "editor.css", "text/css; charset=utf-8");
        MapFile("/editor-shell.css", "editor-shell.css", "text/css; charset=utf-8");
        MapFile("/graph-print.css", "graph-print.css", "text/css; charset=utf-8");
        MapFile("/home.css", "home.css", "text/css; charset=utf-8");
        MapFile("/oauth-consent.css", "oauth-consent.css", "text/css; charset=utf-8");
        MapFile("/document-renderer.css", "document-renderer.css", "text/css; charset=utf-8");
        MapFile("/editor-canvas-chrome.css", "editor-canvas-chrome.css", "text/css; charset=utf-8");
    }
}
