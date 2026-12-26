using System.Net;
using Microsoft.AspNetCore.Antiforgery;

namespace FigVam.Server.Mcp;

// A server-rendered, script-free consent document. Only the already validated
// authorization callback origin is added to form-action; the protocol still
// validates the full registered redirect URI on GET and POST.
internal static class McpOAuthConsent
{
    private sealed record Copy(string Language, string Title, string SignedIn, string Permissions,
        string Read, string Edit, string Create, string Revoke, string Cancel, string Allow,
        string Disabled, string Enable, string Back);

    private static readonly Copy English = new("en", "Connect {0} to FigVam?", "Signed in as", "{0} will be able to:",
        "Read authorized documents", "Edit authorized documents", "Create new documents",
        "You can revoke access at any time in your FigVam account settings.", "Cancel", "Allow access",
        "MCP access is disabled", "Enable MCP access in your FigVam account settings, then reconnect your client.", "Back to FigVam");
    private static readonly Copy Russian = new("ru", "Подключить {0} к FigVam?", "Вы вошли как", "{0} сможет:",
        "Читать разрешённые документы", "Редактировать разрешённые документы", "Создавать новые документы",
        "Вы можете в любой момент отозвать доступ в настройках аккаунта FigVam.", "Отмена", "Разрешить доступ",
        "Доступ MCP выключен", "Включите доступ MCP в настройках аккаунта FigVam и повторите подключение.", "Вернуться в FigVam");
    private static readonly Copy Spanish = new("es", "¿Conectar {0} a FigVam?", "Sesión iniciada como", "{0} podrá:",
        "Leer los documentos autorizados", "Editar los documentos autorizados", "Crear nuevos documentos",
        "Puedes revocar el acceso en cualquier momento en los ajustes de tu cuenta de FigVam.", "Cancelar", "Permitir acceso",
        "El acceso MCP está desactivado", "Activa el acceso MCP en los ajustes de tu cuenta de FigVam y vuelve a conectar tu cliente.", "Volver a FigVam");
    private static Copy Localize(HttpContext context)
    {
        // Match the explicit language chosen in the browser application.
        // The cookie is only a display preference, never authentication state.
        switch (context.Request.Cookies["figvam-language"])
        {
            case "ru": return Russian;
            case "es": return Spanish;
            case "en": return English;
        }
        foreach (var language in context.Request.GetTypedHeaders().AcceptLanguage
                     .Where(value => value.Quality.GetValueOrDefault(1) > 0)
                     .OrderByDescending(value => value.Quality.GetValueOrDefault(1)))
            switch (language.Value.ToString().Split('-')[0].ToLowerInvariant())
            {
                case "ru": return Russian;
                case "es": return Spanish;
                case "en": return English;
            }
        return English;
    }

    private static string H(string? text) => WebUtility.HtmlEncode(text) ?? "";

    internal static IResult Render(HttpContext context, string clientName, string? email, string callbackOrigin, AntiforgeryTokenSet token)
    {
        var copy = Localize(context);
        var title = string.Format(copy.Title, clientName);
        var fields = string.Concat(context.Request.Query.SelectMany(pair => pair.Value.Select(value =>
            $"<input type='hidden' name='{H(pair.Key)}' value='{H(value)}'>")));
        return Page(context, copy, title, $"""
            <p class="oauth-account">{H(copy.SignedIn)} <strong dir="auto">{H(email)}</strong></p>
            <section aria-labelledby="oauth-permissions">
              <h2 id="oauth-permissions">{H(string.Format(copy.Permissions, clientName))}</h2>
              <ul><li>{H(copy.Read)}</li><li>{H(copy.Edit)}</li><li>{H(copy.Create)}</li></ul>
            </section>
            <p class="oauth-note">{H(copy.Revoke)}</p>
            <form method="post" action="/connect/authorize" class="oauth-actions">{fields}
              <input type="hidden" name="{H(token.FormFieldName)}" value="{H(token.RequestToken)}">
              <button type="submit" name="decision" value="deny">{H(copy.Cancel)}</button>
              <button type="submit" class="primary-action" name="decision" value="allow">{H(copy.Allow)}</button>
            </form>
            """, callbackOrigin);
    }

    internal static IResult Disabled(HttpContext context)
    {
        var copy = Localize(context);
        return Page(context, copy, copy.Disabled, $"<p>{H(copy.Enable)}</p><a href='/'> {H(copy.Back)}</a>", null);
    }

    private static IResult Page(HttpContext context, Copy copy, string title, string body, string? callbackOrigin)
    {
        context.Response.Headers.ContentLanguage = copy.Language;
        context.Response.Headers.Vary = "Accept-Language, Cookie";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; img-src 'self'; form-action 'self'" +
            (callbackOrigin is null ? "" : " " + callbackOrigin) + "; base-uri 'none'; frame-ancestors 'none'";
        return Results.Content($"""
            <!doctype html><html lang="{copy.Language}"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{H(title)}</title><link rel="icon" href="/favicon.png" type="image/png">
            <link rel="stylesheet" href="/editor.css"><link rel="stylesheet" href="/editor-shell.css">
            <link rel="stylesheet" href="/home.css"><link rel="stylesheet" href="/oauth-consent.css">
            </head><body class="oauth-consent"><main class="oauth-card app-shell" aria-labelledby="oauth-title">
              <div class="brand"><div class="brand-mark"><span class="brand-symbol" aria-hidden="true">F</span>FigVam</div></div>
              <h1 id="oauth-title">{H(title)}</h1>
              {body}
            </main></body></html>
            """, "text/html; charset=utf-8");
    }
}
