using Dapper;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();

var cs = builder.Configuration.GetConnectionString("pg")
         ?? "Host=localhost;Database=tracker;Username=postgres;Password=dev";

var app = builder.Build();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/", () => "Service: status-registry is running");
app.MapGet("/healthz", () => "healthy");

// GET by any reference: tid | bankARef | switchRef | endToEndId
app.MapGet("/v1/transactions/status", async (HttpRequest req) =>
{
    var tid = req.Query["tid"].ToString();
    var bankARef = req.Query["bankARef"].ToString();
    var switchRef = req.Query["switchRef"].ToString();
    var endToEndId = req.Query["endToEndId"].ToString();

    string? where = !string.IsNullOrEmpty(tid) ? "t.tid=@tid"
                  : !string.IsNullOrEmpty(bankARef) ? "t.bankARef=@bankARef"
                  : !string.IsNullOrEmpty(switchRef) ? "t.switchRef=@switchRef"
                  : !string.IsNullOrEmpty(endToEndId) ? "t.endToEndId=@endToEndId"
                  : null;

    if (where is null)
        return Results.BadRequest("Provide one of: tid | bankARef | switchRef | endToEndId");

    await using var conn = new NpgsqlConnection(cs);

    var tx = await conn.QueryFirstOrDefaultAsync(
        $"SELECT t.* FROM transactions t WHERE {where} LIMIT 1",
        new { tid, bankARef, switchRef, endToEndId });

    if (tx is null) return Results.NotFound();

    var evts = await conn.QueryAsync(
        "SELECT state, at, source, payload FROM events WHERE tid=@tid ORDER BY at ASC",
        new { tid = (string)tx.tid });

    return Results.Ok(new
    {
        tid = tx.tid,
        rail = tx.rail,
        amount = tx.amount,
        currency = tx.currency,
        latestState = tx.laststate,
        lastUpdatedAt = tx.lastupdatedat,
        timeline = evts
    });
});

app.Run();
