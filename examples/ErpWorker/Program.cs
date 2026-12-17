// The reference ERP sync worker: imports what Trackberry says is ready (or changed since its
// last export) into an ERP, tells Trackberry what was imported, and keeps the dates of what was
// exported up to date. The ERP here is a JSON file (DemoErp): replace it with your own IErp.
//
//   TRACKBERRY_API_TOKEN=tb_... dotnet run --project examples/ErpWorker -- --once
//
// Options: --once (both polls, then exit), --state FILE, --erp FILE.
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

using var trackberry = new TrackberryClient();
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };  // Ctrl+C ends the loop between calls.

try
{
    // The demo ERP marks shipments as imported in Trackberry. Do that to real shipments and
    // nobody will import them again.
    if (!await trackberry.IsSandboxAsync(stop.Token))
    {
        Console.Error.WriteLine("This token belongs to a live organization. The demo ERP only runs against a sandbox: use a sandbox organization's token, or replace DemoErp with your own IErp first.");
        return 1;
    }

    var worker = new ErpWorker(trackberry, new DemoErp(erpPath), new StateStore(statePath), () => DateTimeOffset.UtcNow);
    var workEvery = TimeSpan.FromMinutes(5);
    var datesEvery = TimeSpan.FromMinutes(30);
    var lastDates = DateTimeOffset.MinValue;
    var complete = true;

    do
    {
        complete &= await worker.WorkPollAsync(stop.Token);
        if (DateTimeOffset.UtcNow - lastDates >= datesEvery)
        {
            complete &= await worker.DatesPollAsync(stop.Token);
            lastDates = DateTimeOffset.UtcNow;
        }
        if (once)
            // A pass that stopped on a rate limit or an outage is not a success.
            return complete ? 0 : 1;
        complete = true;
        await Task.Delay(workEvery, stop.Token);
    }
    while (true);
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

string? ArgValue(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
