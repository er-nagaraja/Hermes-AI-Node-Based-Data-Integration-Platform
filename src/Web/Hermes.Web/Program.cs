using Hermes.Web;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddOidcAuthentication(options =>
{
    builder.Configuration.Bind("Oidc", options.ProviderOptions);
    options.ProviderOptions.DefaultScopes.Clear();
    options.ProviderOptions.DefaultScopes.Add("openid");
    options.ProviderOptions.DefaultScopes.Add("profile");
    options.ProviderOptions.DefaultScopes.Add("email");
    options.ProviderOptions.DefaultScopes.Add("roles");
    options.ProviderOptions.DefaultScopes.Add("hermes.api");
    options.ProviderOptions.DefaultScopes.Add("hermes.workspace");
    options.ProviderOptions.DefaultScopes.Add("pipeline:read");
    options.ProviderOptions.DefaultScopes.Add("pipeline:write");
    options.ProviderOptions.DefaultScopes.Add("pipeline:execute");
    options.ProviderOptions.DefaultScopes.Add("agent:chat");
    options.ProviderOptions.DefaultScopes.Add("mcp:access");
});

builder.Services.AddHttpClient("Hermes.Gateway", client =>
{
    client.BaseAddress = new Uri(builder.HostEnvironment.BaseAddress);
}).AddHttpMessageHandler<BaseAddressAuthorizationMessageHandler>();

builder.Services.AddScoped(sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient("Hermes.Gateway"));
builder.Services.AddMudServices();

await builder.Build().RunAsync();
