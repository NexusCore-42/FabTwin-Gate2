using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using FabTwin.Cli;
using FabTwin.Cli.Configuration;
using FabTwin.Contracts;
using FabTwin.Server;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);
var port = builder.Configuration.GetValue("port", 7319);
var root = Path.GetFullPath(builder.Configuration["root"] ?? Directory.GetCurrentDirectory());
var store = Path.Combine(root, "artifacts", "gate3c", "sessions");
Directory.CreateDirectory(store);
builder.WebHost.ConfigureKestrel(server =>
{
    server.Listen(System.Net.IPAddress.Loopback, port);
    server.Limits.MaxRequestBodySize = 65536;
});
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddResponseCompression();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
var scenarios = new[]
{
    new Scenario("single", "Single lot · automated", "Follow two wafers from stocker to etch and back."),
    new Scenario("process", "Process Control Lab", "25 wafers · Synthetic etch · R2R"),
    new Scenario("fdc", "FDC Fault Lab", "6 wafers · FDC · MES Hold"),
    new Scenario("protocol", "Protocol Lab", "HSMS-SS · ETCH-A · Recipe v2"),
    new Scenario("rms", "Recipe Lab", "Select a revision and inspect the frozen job recipe."),
    new Scenario("lab", "Scheduling Lab", "6 lots · 2 tools · CQT / Setup"),
    new Scenario("mix", "Fab Production Mix", "Re-entry · wafer batches · AMHS"),
    new Scenario("compact", "EFEM · 8 samples", "Bounded trajectory resolution"),
    new Scenario("cluster", "Vacuum cluster · EFEM / VTM", "Two robots, aligner, pressure cycle and interlocked doors."),
    new Scenario("interior", "EFEM · Load lock · Etch", "Trace each wafer through the buffer, pump-down, etch and vent."),
    new Scenario("manual", "My first wafer lot", "Create and release a lot using available FOUP inventory."),
    new Scenario("six", "Multi-lot virtual fab", "6 lots · 150 wafers · 9 tools · use accelerated mode."),
    new Scenario("carrier", "Carrier verification failure", "Inspect identity mismatch and denied access."),
    new Scenario("equipment", "Equipment breakdown", "Clear the chamber fault to resume interrupted work."),
    new Scenario("loaded", "Loaded OHT breakdown", "Inspect custody before recovering the vehicle."),
    new Scenario("mixed", "Parallel recovery", "Observe one held lot while the other tool finishes."),
    new Scenario("communication", "Lost communication response", "Authorize a readback after the job completes."),
    new Scenario("partial", "Partial wafer processing abort", "Inspect material after an interrupted job."),
    new Scenario("contention", "AMHS resource contention", "Trace requests competing for transport and storage.")
};
var sessions = new ConcurrentDictionary<string, LiveSession>();
LiveSession Get(string id) => sessions.TryGetValue(id, out var found) ? found : throw new KeyNotFoundException("Session not found.");
LiveSession Create(string scenarioId, string? restore = null, string? policy = null, int? recipeRevision = null, string? mode = null)
{
    if (!scenarios.Any(s => s.Id == scenarioId)) throw new ArgumentException("Unknown scenario.");
    var file = scenarioId switch
    {
        "process" => "gate5b_process_control_lab",
        "fdc" => "gate5b_fdc_fault_lab",
        "rms" or "protocol" => "gate4b_recipe",
        "lab" => "gate4a_scheduling_lab",
        "mix" => "gate4a_production_mix",
        "six" => "gate3b_reentrant_fab",
        "compact" => "gate3dr_compact",
        "cluster" => "gate3d2_cluster",
        "interior" => "gate3d_internal_transfer",
        "mixed" => "gate3dr1_mixed",
        "communication" => "gate3br1_hold",
        "contention" => "gate3b_transport_backpressure",
        _ => "gate3b_single_lot"
    };
    var source = Gate3bScenarioConfiguration.Load(Path.Combine(root, "scenarios", "acceptance", file + ".yaml"));
    if(source.ProcessControl is {} profile)
    {
        if(recipeRevision!=null && recipeRevision!=profile.Revision || mode!=null && mode is not ("Off" or "MonitorOnly" or "Auto"))
            throw new ArgumentException("Unqualified process configuration");
        source=source with {ProcessControl=profile with {Mode=mode??profile.Mode}};
    }
    else if(mode!=null) throw new ArgumentException("No process profile");
    if (scenarioId=="protocol") recipeRevision=2;
    if (recipeRevision is int revision && restore == null)
    {
        if (source.Rms is not { } catalog || !catalog.Releases.Any(r => r.Body.Revision == revision))
            throw new ArgumentException("Unknown recipe revision.");
        source = source with { Rms = catalog with { SelectedRevision = revision } };
    }
    if (policy != null)
    {
        if (source.Mes.Scheduling is not { } settings || !FabTwin.Cim.Rtd.ScheduleSettings.Supported(policy))
            throw new ArgumentException("Unsupported dispatch policy for scenario.");
        source = source with { Mes=source.Mes with { Scheduling=settings with { Policy=policy } } };
    }
    var config = scenarioId switch
    {
        "manual" => LiveOperations.Manual(source),
        "carrier" or "equipment" or "loaded" or "partial" => LiveOperations.Demo(source, scenarioId),
        _ => source
    };
    if (restore != null)
        config = CanonicalJson.Deserialize<Gate3bScenarioConfiguration>(
            File.ReadAllBytes(Path.Combine(Directory.GetParent(restore)!.FullName, "scenario.json")));
    var run = new LiveSession(Path.Combine(store, Guid.NewGuid().ToString("N")), scenarioId, config, restore);
    sessions[run.Id] = run;
    return run;
}
foreach (var dir in Directory.EnumerateDirectories(store))
{
    try
    {
        var file = Path.Combine(dir, "archive.json");
        var marker = Path.Combine(dir, "latest.txt");
        long? sequence = null;
        string? dormant = null;
        if (File.Exists(file)) sequence = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file)).GetProperty("sequence").GetInt64();
        else if (File.Exists(marker) && Guid.TryParseExact(File.ReadAllText(marker), "N", out var checkpoint))
            dormant = Path.Combine(dir, checkpoint.ToString("N"));
        else continue;
        var run = new LiveSession(dir, File.ReadAllText(Path.Combine(dir, "scenario.id")),
            CanonicalJson.Deserialize<Gate3bScenarioConfiguration>(File.ReadAllBytes(Path.Combine(dir, "scenario.json"))),
            archiveSequence: sequence, dormant: dormant);
        sessions[run.Id] = run;
    }
    catch (Exception e) { app.Logger.LogError(e, "Could not open session {Directory}", dir); }
}
app.Use(async (ctx, next) =>
{
    var req = ctx.Request;
    if (req.Host.Host is not ("127.0.0.1" or "localhost") ||
        req.Headers.Origin.Count > 0 && req.Headers.Origin.ToString() != $"http://{req.Host}" ||
        req.Method == "POST" && !req.HasJsonContentType())
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    if (req.Path.StartsWithSegments("/api")) ctx.Response.Headers.CacheControl = "no-store";
    try { await next(); }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
    catch (Exception ex) when (!ctx.Response.HasStarted)
    {
        var code = ex switch
        {
            KeyNotFoundException => 404,
            InvalidOperationException => 409,
            ArgumentException or JsonException or FormatException or OverflowException or BadHttpRequestException => 400,
            _ => 500
        };
        if (code == 500) app.Logger.LogError(ex, "Simulation request failed");
        ctx.Response.StatusCode = code;
        await ctx.Response.WriteAsJsonAsync(new { error = code == 500 ? "Simulation error. See service log." : ex.Message });
    }
});
app.UseWhen(ctx => !ctx.Request.Path.Value!.EndsWith("/stream"), branch => branch.UseResponseCompression());
app.MapGet("/api/health", () => new { status = "ok", service = "FabTwin.Server", pid = Environment.ProcessId,
    buildId = typeof(LiveSession).Assembly.ManifestModule.ModuleVersionId, apiRevision = "3d-r1.2" });
app.MapGet("/api/scenarios", () => scenarios.Select(s => new {
    s.Id, s.Name, s.Description,
    recipes = s.Id == "rms" ? Gate3bScenarioConfiguration.Load(
        Path.Combine(root, "scenarios", "acceptance", "gate4b_recipe.yaml")).Rms : null
}));
app.MapPost("/api/shutdown", (ShutdownRequest request, HttpContext context) =>
{
    if (request.Pid != Environment.ProcessId) return Results.BadRequest();
    context.Response.OnCompleted(() => { app.Lifetime.StopApplication(); return Task.CompletedTask; });
    return Results.Ok(new { shutdown = true });
});
app.MapGet("/api/sessions/{id}/protocol", (string id) => Get(id).Endpoint.Inspect());
app.MapPost("/api/sessions/{id}/protocol/{op}", (string id,string op,ProtocolRequest input) =>
    Get(id).Manage(op,input.Port));
app.MapGet("/api/sessions", () => sessions.Values.Select(s => s.Summary()));
app.MapPost("/api/sessions", (CreateRequest request) => Create(request.ScenarioId, policy:request.Policy, recipeRevision:request.RecipeRevision,mode:request.Mode).Frame());
app.MapGet("/api/sessions/{id}", (string id, long? since) => Get(id).Frame(since));
app.MapGet("/api/sessions/{id}/history-reference", (string id, string commits) => Get(id).Reference(commits));
app.MapGet("/api/sessions/{id}/history/{sequence:long}", (string id, long sequence) => Get(id).History(sequence));
app.MapGet("/api/sessions/{id}/events", (string id, long? after) => Get(id).Events(after ?? 0));
app.MapPost("/api/sessions/{id}/{action}", (string id, string action, Intent intent) =>
    Get(id).Apply(action, intent, (scenario, restore) => Create(scenario, restore, Get(id).DispatchPolicy, Get(id).RecipeRevision,Get(id).ControlMode)).Frame());
app.MapGet("/api/sessions/{id}/stream", async (string id, HttpContext ctx, CancellationToken token) =>
{
    var run = Get(id);
    ctx.Response.ContentType = "text/event-stream";
    long previous = -1;
    var last = DateTime.UtcNow;
    while (!token.IsCancellationRequested)
    {
        var meta = (Dictionary<string,object?>)run.Summary();
        var revision = (long)meta["revision"]!;
        if (previous != revision || (DateTime.UtcNow - last).TotalSeconds >= 10)
        {
            meta["previousVersion"] = previous;
            await ctx.Response.WriteAsync($"id: {revision}\ndata: {JsonSerializer.Serialize(meta)}\n\n", token);
            await ctx.Response.Body.FlushAsync(token);
            previous = revision;
            last = DateTime.UtcNow;
        }
        await Task.Delay(80, token);
    }
});
var ui = Path.Combine(root, "frontend", "dist");
if (Directory.Exists(ui))
{
    app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapGet("/", () => Results.File(Path.Combine(ui, "index.html"), "text/html"));
    app.MapGet("/live", () => Results.File(Path.Combine(ui, "index.html"), "text/html"));
}
using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
var shutdown = lifetime.Token;
var driver = Task.Run(async () =>
{
    while (!shutdown.IsCancellationRequested)
    {
        var busy = false;
        foreach (var run in sessions.Values) busy |= run.Tick();
        if (!busy) await Task.Delay(10);
    }
});
try { await app.RunAsync(); }
finally
{
    lifetime.Cancel();
    await driver;
    foreach (var session in sessions.Values) session.Dispose();
}
record Scenario(string Id, string Name, string Description);
record CreateRequest(string ScenarioId, string? Policy = null, int? RecipeRevision = null, string? Mode = null);
record ProtocolRequest(int Port);
record ShutdownRequest(int Pid);
