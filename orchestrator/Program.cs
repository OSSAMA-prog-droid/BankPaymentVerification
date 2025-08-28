using System.Net.Http.Json;
using Dapper;
using Npgsql;
using Orchestrator.Contracts; // <-- use the models from TrackerRequest.cs

var builder = WebApplication.CreateBuilder(args);

// OpenAPI (optional)
builder.Services.AddOpenApi();

// HttpClients for SIMs
builder.Services.AddHttpClient("link", c => c.BaseAddress = new Uri("http://localhost:5004"));
builder.Services.AddHttpClient("bankb", c => c.BaseAddress = new Uri("http://localhost:5005"));

// Postgres connection string
var cs = builder.Configuration.GetConnectionString("pg")
         ?? "Host=localhost;Database=tracker;Username=postgres;Password=dev";

var app = builder.Build();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/", () => "Service: orchestrator is running");
app.MapGet("/healthz", () => "healthy");

// ----- helpers -----
static string NewTid() => "T-" + Guid.NewGuid().ToString("N");

async Task WriteEventAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string tid, string state, string source, object payload)
{
    await conn.ExecuteAsync(
        "INSERT INTO events (tid,state,source,payload) VALUES (@tid,@state,@source,CAST(@payload AS jsonb))",
        new
        {
            tid,
            state,
            source,
            payload = System.Text.Json.JsonSerializer.Serialize(payload)
        }, tx);
}

async Task UpdateStateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string tid, string newState)
{
    await conn.ExecuteAsync(
        "UPDATE transactions SET lastState=@s, lastUpdatedAt=now() WHERE tid=@tid",
        new { s = newState, tid }, tx);
}

// ----- endpoints -----

// POST /v1/transactions/track
app.MapPost("/v1/transactions/track", async (TrackRequest req, IHttpClientFactory httpFactory) =>
{
    if (string.IsNullOrWhiteSpace(req.Channel) ||
        string.IsNullOrWhiteSpace(req.Currency) ||
        req.Sender is null || req.Beneficiary is null)
        return Results.BadRequest("Missing required fields.");

    var tid = NewTid();
    var now = DateTime.UtcNow;

    // 1) Write INITIATED (transaction + first event)
    await using (var conn = new NpgsqlConnection(cs))
    {
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await conn.ExecuteAsync(@"
          INSERT INTO transactions (tid, bankARef, switchRef, endToEndId, rail, amount, currency, createdAt, lastState, lastUpdatedAt)
          VALUES (@tid, @bankARef, @switchRef, @endToEndId, @rail, @amount, @currency, @createdAt, 'INITIATED', @createdAt)",
          new
          {
              tid,
              bankARef = req.BankARef,
              switchRef = req.SwitchRef,
              endToEndId = req.EndToEndId,
              rail = req.Channel,
              amount = req.Amount,
              currency = req.Currency,
              createdAt = now
          }, tx);

        await WriteEventAsync(conn, tx, tid, "INITIATED", "SYSTEM", new { });
        await tx.CommitAsync();
    }

    // 2) Background flow using SIMs
    _ = Task.Run(async () =>
    {
        try
        {
            var link = httpFactory.CreateClient("link");
            var bankb = httpFactory.CreateClient("bankb");

            // Send to switch
            var sendResp = await link.PostAsJsonAsync("/sim/ibft/send", new
            {
                req.BankARef,
                req.Amount,
                req.Currency
            });
            sendResp.EnsureSuccessStatusCode();
            var sendObj = await sendResp.Content.ReadFromJsonAsync<SendReply>();
            if (sendObj is null) return;

            await using (var c2 = new NpgsqlConnection(cs))
            {
                await c2.OpenAsync();
                await using var t2 = await c2.BeginTransactionAsync();

                await c2.ExecuteAsync("UPDATE transactions SET switchRef=@sr WHERE tid=@tid",
                                      new { sr = sendObj.switchRef, tid }, t2);
                await WriteEventAsync(c2, t2, tid, "SENT_TO_SWITCH", "1LINK", new { switchRef = sendObj.switchRef });
                await UpdateStateAsync(c2, t2, tid, "SENT_TO_SWITCH");

                await t2.CommitAsync();
            }

            // Poll Bank B until posted or timeout
            var sw = sendObj.switchRef!;
            var posted = false;
            var deadline = DateTime.UtcNow.AddSeconds(20);

            while (!posted && DateTime.UtcNow < deadline)
            {
                await Task.Delay(1000);
                var status = await bankb.GetFromJsonAsync<BankBStatus>($"/sim/bankb/status?switchRef={sw}");
                posted = status?.posted == true;
            }

            await using var c3 = new NpgsqlConnection(cs);
            await c3.OpenAsync();
            await using var t3 = await c3.BeginTransactionAsync();

            if (posted)
            {
                await WriteEventAsync(c3, t3, tid, "RECEIVED_BY_BENEFICIARY_BANK", "BANKB", new { switchRef = sw });
                await UpdateStateAsync(c3, t3, tid, "RECEIVED_BY_BENEFICIARY_BANK");

                await WriteEventAsync(c3, t3, tid, "CREDIT_POSTED", "BANKB", new { switchRef = sw });
                await UpdateStateAsync(c3, t3, tid, "CREDIT_POSTED");
            }
            else
            {
                await WriteEventAsync(c3, t3, tid, "TIMED_OUT", "SYSTEM", new { switchRef = sw });
                await UpdateStateAsync(c3, t3, tid, "TIMED_OUT");
            }

            await t3.CommitAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[orchestrator] Background flow error for tid={tid}: {ex.Message}");
        }
    });

    return Results.Created($"/v1/transactions/{tid}", new TrackResponse(tid, "INITIATED", now));
});

app.Run();
