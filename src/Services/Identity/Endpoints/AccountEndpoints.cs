using System.Net;
using Hermes.Identity.Data;
using Microsoft.AspNetCore.Identity;

namespace Hermes.Identity.Endpoints;

public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/Account/Login", (HttpContext context, IHostEnvironment env, string? returnUrl, string? error) =>
        {
            var safeReturnUrl = !string.IsNullOrWhiteSpace(returnUrl) && IsLocalPath(returnUrl) ? returnUrl : "/";
            var errorHtml = string.IsNullOrWhiteSpace(error)
                ? string.Empty
                : $"<p style=\"color:#c62828;margin:0 0 12px;\">{WebUtility.HtmlEncode(error)}</p>";
            var devHintHtml = env.IsDevelopment()
                ? "<p style=\"color:#555;font-size:12px;margin-top:16px;\">PoC Dev Accounts: <code>admin@hermes.local</code> (Owner) or <code>viewer@hermes.local</code> (Viewer) / <code>HermesDev!123</code></p>"
                : string.Empty;

            var html = $$"""
                <!DOCTYPE html>
                <html lang="en">
                <head>
                  <meta charset="utf-8" />
                  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
                  <title>Sign in — Hermes AI</title>
                  <style>
                    body { font-family: system-ui, sans-serif; background: #0f172a; color: #0f172a; display: flex; align-items: center; justify-content: center; min-height: 100vh; margin: 0; }
                    .card { background: #fff; padding: 32px; border-radius: 12px; width: 100%; max-width: 380px; box-shadow: 0 12px 32px rgba(0,0,0,.25); }
                    h1 { margin: 0 0 8px; font-size: 22px; }
                    label { display: block; font-size: 13px; font-weight: 600; margin: 12px 0 4px; }
                    input { width: 100%; box-sizing: border-box; padding: 10px 12px; border: 1px solid #cbd5e1; border-radius: 6px; font-size: 14px; }
                    button { width: 100%; margin-top: 18px; padding: 10px; border: 0; border-radius: 6px; background: #2563eb; color: #fff; font-size: 15px; font-weight: 600; cursor: pointer; }
                  </style>
                </head>
                <body>
                  <div class="card">
                    <h1>Hermes AI</h1>
                    <p style="margin:0 0 16px;color:#475569;font-size:14px;">Sign in to continue</p>
                    {{errorHtml}}
                    <form method="post" action="/Account/Login">
                      <input type="hidden" name="returnUrl" value="{{WebUtility.HtmlEncode(safeReturnUrl)}}" />
                      <label for="email">Email</label>
                      <input id="email" name="email" type="email" required autofocus />
                      <label for="password">Password</label>
                      <input id="password" name="password" type="password" required />
                      <button type="submit">Sign in</button>
                    </form>
                    {{devHintHtml}}
                  </div>
                </body>
                </html>
                """;

            return Results.Content(html, "text/html; charset=utf-8");
        }).AllowAnonymous();

        endpoints.MapPost("/Account/Login", async (
            HttpContext context,
            SignInManager<HermesUser> signInManager) =>
        {
            var form = await context.Request.ReadFormAsync();
            var email = form["email"].ToString().Trim();
            var password = form["password"].ToString();
            var returnUrl = form["returnUrl"].ToString();
            var safeReturnUrl = !string.IsNullOrWhiteSpace(returnUrl) && IsLocalPath(returnUrl) ? returnUrl : "/";

            var result = await signInManager.PasswordSignInAsync(email, password, isPersistent: false, lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                var redirect = $"/Account/Login?returnUrl={Uri.EscapeDataString(safeReturnUrl)}&error={Uri.EscapeDataString("Invalid email or password.")}";
                return Results.Redirect(redirect);
            }

            return Results.Redirect(safeReturnUrl);
        }).AllowAnonymous();

        return endpoints;
    }

    private static bool IsLocalPath(string url)
    {
        if (string.IsNullOrEmpty(url))
            return false;

        return url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
    }
}
