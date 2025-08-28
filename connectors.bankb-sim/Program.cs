using System.Collections.Concurrent;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "Service: connectors.bankb-sim is running");
app.MapGet("/healthz", () => "healthy");

// First time we see a switchRef we start a timer; after ~5s it returns posted=true
var starts = new ConcurrentDictionary<string, DateTime>();

app.MapGet("/sim/bankb/status", (string switchRef) =>
{
    var started = starts.GetOrAdd(switchRef, _ => DateTime.UtcNow);
    var posted = (DateTime.UtcNow - started).TotalSeconds >= 5;
    return Results.Ok(new { switchRef, posted });
});

app.Run();
