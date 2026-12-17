// The reference ERP sync worker: imports what Trackberry says is ready (or changed since its
// last export) into an ERP, tells Trackberry what was imported, and keeps the dates of what was
// exported up to date. The ERP here is a JSON file (DemoErp): replace it with your own IErp.
//
//   TRACKBERRY_API_TOKEN=tb_... dotnet run --project examples/ErpWorker -- --once
//
// Options: --once (both polls, then exit 1 if anything needs another look), --state FILE, --erp FILE.
// TRACKBERRY_BASE_URL points it at another server (a mock, say).
using System.Runtime.InteropServices;
using ErpWorkerExample;
using Trackberry;

var once = args.Contains("--once");
var statePath = ArgValue("--state") ?? "erp-worker-state.json";
var erpPath = ArgValue("--erp") ?? "demo-erp.json";

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable)))
{
    Console.Error.WriteLine($"Set {TrackberryOptions.TokenEnvironmentVariable} to the API token of a sandbox organization.");
    return 1;
}

var options = new TrackberryOptions();
if (Environment.GetEnvironmentVariable("TRACKBERRY_BASE_URL") is { Length: > 0 } baseUrl)
    options.BaseUrl = new Uri(baseUrl);
using var trackberry = new TrackberryClient(options);

// Ctrl+C and a plain `kill` both end the loop between calls.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });

ErpWorker worker;
try
{
    var demo = new DemoErp(erpPath);
    demo.Find("check");  // Fails now, naming the file, if it is not readable.
    worker = new ErpWorker(trackberry, demo, new StateStore(statePath), () => DateTimeOffset.UtcNow);
}
catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

var workEvery = TimeSpan.FromMinutes(5);
var datesEvery = TimeSpan.FromMinutes(30);
var lastDates = DateTimeOffset.MinValue;
var verified = false;

while (true)
{
    var clean = false;
    try
    {
        // The demo ERP marks shipments as imported in Trackberry. Do that to real shipments and
        // nobody will import them again. Asked again at the next interval when the answer did not come.
        if (!verified && !await trackberry.IsSandboxAsync(stop.Token))
        {
            Console.Error.WriteLine("This token belongs to a live organization. The demo ERP only runs against a sandbox: use a sandbox organization's token, or replace DemoErp with your own IErp first.");
            return 1;
        }
        verified = true;

        stop.Token.ThrowIfCancellationRequested();  // A stop asked for before the first pass, or between the polls, ends it here.
        clean = await worker.WorkPollAsync(stop.Token);
        if (DateTimeOffset.UtcNow - lastDates >= datesEvery)
        {
            stop.Token.ThrowIfCancellationRequested();
            clean &= await worker.DatesPollAsync(stop.Token);
            lastDates = DateTimeOffset.UtcNow;
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        Console.WriteLine("Stopped.");
        return 0;
    }
    catch (TrackberryException e) when (e is AuthenticationException or PermissionException)
    {
        // Retrying cannot fix a token.
        Console.Error.WriteLine($"The API refused the token ({(int)e.StatusCode} {e.Code}, request {e.RequestId}): {e.Message}");
        return 1;
    }
    catch (Exception e)
    {
        // Whatever else went wrong in this pass (a network error asking about the sandbox, a 5xx,
        // a state file that cannot be written): say so and go on at the next interval.
        Console.Error.WriteLine($"This pass failed: {e.GetType().Name}: {e.Message}");
    }

    if (once)
        return clean ? 0 : 1;  // A pass cut short, or a shipment that needs another look, is not a success.
    try { await Task.Delay(workEvery, stop.Token); }
    catch (OperationCanceledException) { Console.WriteLine("Stopped."); return 0; }
}

string? ArgValue(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
