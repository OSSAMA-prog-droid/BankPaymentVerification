using System.Text;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

// Downstream clients
builder.Services.AddHttpClient("orch", c =>
    c.BaseAddress = new Uri(builder.Configuration["Downstream:Orchestrator"]!));
builder.Services.AddHttpClient("reg", c =>
    c.BaseAddress = new Uri(builder.Configuration["Downstream:Registry"]!));

// CORS for Angular
const string CorsPolicy = "ui";
builder.Services.AddCors(opt =>
{
    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
                  ?? new[] { "http://localhost:4200" };
    opt.AddPolicy(CorsPolicy, p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod());
});

var app = builder.Build();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.UseCors(CorsPolicy);

app.MapGet("/", () => "Service: gateway is running");
app.MapGet("/healthz", () => "healthy");

// ---- Proxy: POST /api/transactions/track -> orchestrator ----
app.MapPost("/api/transactions/track", async (HttpContext ctx, IHttpClientFactory f) =>
{
    // read request body
    string body;
    using (var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8))
        body = await sr.ReadToEndAsync();

    var hc = f.CreateClient("orch");
    var resp = await hc.PostAsync("/v1/transactions/track",
        new StringContent(body, Encoding.UTF8, "application/json"));

    ctx.Response.StatusCode = (int)resp.StatusCode;
    ctx.Response.ContentType = resp.Content.Headers.ContentType?.ToString() ?? "application/json";
    await resp.Content.CopyToAsync(ctx.Response.Body);
});

// ---- Proxy: GET /api/transactions/status -> status-registry ----
app.MapGet("/api/transactions/status", async (HttpContext ctx, IHttpClientFactory f) =>
{
    var qs = ctx.Request.QueryString.HasValue ? ctx.Request.QueryString.Value : "";
    var hc = f.CreateClient("reg");
    var resp = await hc.GetAsync($"/v1/transactions/status{qs}");

    ctx.Response.StatusCode = (int)resp.StatusCode;
    ctx.Response.ContentType = resp.Content.Headers.ContentType?.ToString() ?? "application/json";
    await resp.Content.CopyToAsync(ctx.Response.Body);
});

app.Run();
