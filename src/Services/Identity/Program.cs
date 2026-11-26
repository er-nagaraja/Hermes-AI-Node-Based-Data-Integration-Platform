var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/connect/status", () => Results.Ok(new { service = "Hermes.Identity", status = "ready" }));

app.Run();
