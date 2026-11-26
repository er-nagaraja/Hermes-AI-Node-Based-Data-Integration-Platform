using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Hermes.Identity.Data;
using Hermes.Identity.Endpoints;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

var connectionString = builder.Configuration.GetConnectionString("IdentityDb")
    ?? throw new InvalidOperationException("ConnectionStrings:IdentityDb is required.");

builder.Services.AddDbContext<HermesIdentityDbContext>(options =>
{
    options.UseNpgsql(connectionString);
    options.UseOpenIddict();
});

builder.Services.AddIdentity<HermesUser, IdentityRole<Guid>>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.SignIn.RequireConfirmedAccount = false;
})
    .AddEntityFrameworkStores<HermesIdentityDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.Cookie.Name = ".Hermes.Identity";
    options.Cookie.SameSite = SameSiteMode.Lax;
});

var issuer = builder.Configuration["Oidc:Issuer"] ?? "http://localhost:8080/";

builder.Services.AddOpenIddict()
    .AddCore(options =>
    {
        options.UseEntityFrameworkCore()
            .UseDbContext<HermesIdentityDbContext>();
    })
    .AddServer(options =>
    {
        options.SetIssuer(new Uri(issuer));
        options.SetAuthorizationEndpointUris("/connect/authorize")
            .SetTokenEndpointUris("/connect/token")
            .SetUserInfoEndpointUris("/connect/userinfo")
            .SetEndSessionEndpointUris("/connect/logout");

        options.AllowAuthorizationCodeFlow()
            .RequireProofKeyForCodeExchange()
            .AllowClientCredentialsFlow()
            .AllowRefreshTokenFlow();

        options.RegisterScopes(
            Scopes.Email,
            Scopes.Profile,
            Scopes.Roles,
            Scopes.OfflineAccess,
            "hermes.api",
            "hermes.workspace",
            "pipeline:read",
            "pipeline:write",
            "pipeline:execute",
            "agent:chat",
            "mcp:access");

        var keyDir = builder.Configuration["Oidc:KeyDirectory"]
            ?? Path.Combine(Path.GetTempPath(), "hermes-identity-keys");
        Directory.CreateDirectory(keyDir);

        options.AddEncryptionCertificate(LoadOrCreateCertificate(
                Path.Combine(keyDir, "encryption.pfx"),
                "CN=Hermes Identity Encryption",
                X509KeyUsageFlags.KeyEncipherment))
            .AddSigningCertificate(LoadOrCreateCertificate(
                Path.Combine(keyDir, "signing.pfx"),
                "CN=Hermes Identity Signing",
                X509KeyUsageFlags.DigitalSignature));

        options.DisableAccessTokenEncryption();

        options.UseAspNetCore()
            .EnableAuthorizationEndpointPassthrough()
            .EnableTokenEndpointPassthrough()
            .EnableUserInfoEndpointPassthrough()
            .EnableEndSessionEndpointPassthrough()
            .DisableTransportSecurityRequirement();
    })
    .AddValidation(options =>
    {
        options.UseLocalServer();
        options.UseAspNetCore();
    });

builder.Services.AddAuthorization();

var app = builder.Build();

var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto
};
forwardedHeadersOptions.KnownIPNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeadersOptions);

await IdentitySeeder.SeedAsync(app.Services, app.Configuration);

app.UseAuthentication();
app.UseAuthorization();

app.MapDefaultEndpoints();
app.MapAccountEndpoints();
app.MapConnectEndpoints();
app.MapGet("/connect/status", () => Results.Ok(new { service = "Hermes.Identity", status = "ready" }))
    .AllowAnonymous();

app.Run();

static X509Certificate2 LoadOrCreateCertificate(string pfxPath, string subjectName, X509KeyUsageFlags keyUsage)
{
    if (File.Exists(pfxPath))
    {
        return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, ReadOnlySpan<char>.Empty, X509KeyStorageFlags.EphemeralKeySet);
    }

    using var rsa = RSA.Create(2048);
    var request = new CertificateRequest(subjectName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    request.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage, critical: true));

    var now = DateTimeOffset.UtcNow;
    using var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(2));
    File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pfx));

    return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, ReadOnlySpan<char>.Empty, X509KeyStorageFlags.EphemeralKeySet);
}
