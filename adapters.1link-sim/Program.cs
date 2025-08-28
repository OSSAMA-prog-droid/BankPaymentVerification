var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "Service: adapters.1link-sim is running");
app.MapGet("/healthz", () => "healthy");

// Pretend to send an IBFT to the switch and return an ACK + switchRef
app.MapPost("/sim/ibft/send", async () =>
{
    await Task.Delay(500); // simulate small network delay
    var switchRef = "SW-" + Guid.NewGuid().ToString("N")[..12];
    return Results.Ok(new { ack = true, switchRef });
});

// (For later) pretend reversal succeeds
app.MapGet("/sim/ibft/reversal", (string switchRef) => Results.Ok(new { reversed = true, switchRef }));

app.Run();
