# ERP sync worker

A reference worker for connecting an ERP to Trackberry, to read and copy. [`ErpPolling`](../ErpPolling/Program.cs) is the minimal loop; this one handles every case of a real one:

- a **work poll** (every 5 minutes) that imports what is `ready` or `changed_since_export`, and tells Trackberry what was imported with the figures version it imported;
- a **dates poll** (every 30 minutes) that keeps the ETA, the ETD and the port codes of what was exported up to date, without touching the figures;
- a state file that keeps its place between runs, so a restart neither repeats work nor misses a shipment;
- the cases around the happy path: a crash between writing the ERP record and telling Trackberry, a shipment corrected while it is being imported, a shipment not ready yet, validation errors reported all at once, a shipment that is gone, an outage, a bad token.

The code to read is [`ErpWorker.cs`](ErpWorker.cs), top to bottom: the comments say why, not what.

## Run it against a sandbox

The demo ERP keeps its records in a JSON file and marks shipments as imported in Trackberry, so the program refuses to run unless the token belongs to a **sandbox** organization.

```sh
export TRACKBERRY_API_TOKEN=tb_...      # a sandbox token with the write scope
dotnet run --project examples/ErpWorker -- --once
```

`--once` runs both polls and exits (non-zero when a pass stopped on an outage or a rate limit). Without it the worker runs until Ctrl+C. `--state FILE` and `--erp FILE` choose the two files (`erp-worker-state.json` and `demo-erp.json` in the current directory by default). Delete both to start over.

## What to replace

Only the ERP: implement `IErp` ([`IErp.cs`](IErp.cs)) over your database or API, and pass it to `ErpWorker` in [`Program.cs`](Program.cs) in place of `DemoErp`. Each method that writes must do it in one transaction.

| Method | What it does |
| --- | --- |
| `Find` | The record of a shipment, or nothing |
| `Validate` | Every reason the import cannot be done: the worker reports them all in one call |
| `Create` | Writes the record, the figures version and the lines, with `Recorded = false` |
| `Update` | A record that exists: lines matched by `packing_line_id`, new figures version, `Recorded = false` |
| `UpdateDates` | Writes the dates when they differ, and says whether it did |
| `MarkRecorded` | Trackberry has the export |

Agree with the customer what an update does once goods are received: showing a person the changed quantities is usually safer than overwriting them.

## Try each case

In a sandbox, [`SimulateShipmentEventAsync`](../../README.md#sandbox) (or the API reference's `simulate_shipment_event`) makes things happen to a shipment. Run `--once` after each.

| To see | Do |
| --- | --- |
| A first import | Run it: `SBX-READY` is created as `DEMO-0001` and exported |
| Nothing to do | Run it again |
| A change after the import | Simulate `packing_list_correction` on the shipment you imported, then run it: the line is updated and the new figures version exported |
| New dates | Simulate `eta_change`, `etd_change` or `port_change`, then run it: the dates poll updates the record and never calls `erp_export` |
| A shipment the ERP does not have | `SBX-CHANGED` (or any `changed_since_export` shipment you did not import with this worker): a warning is logged and nothing is created, because a person decides whether the ERP has it under another name |
| Validation errors | Empty the supplier's ERP code or a line's article in your own data, or read `SBX-FAILED`'s `import_errors` to see how Trackberry shows them. The unit tests cover this case offline |
| A refused export (`erp_not_ready`), an outage, a bad token | Covered by the unit tests; a revoked token ends the program with exit code 1 and a clear message |

The sandbox cases above follow the API reference and have not all been run against a live sandbox.

## Limits

- One process at a time per state file: two workers would both import the same shipment.
- It reads the `pallet_lines` view of the consignment. For the `grouped` view, read `ErpConsignmentGroup` rows in `DemoErp` and send a `group_id` in the errors.
- The client retries 429, 502, 503, 504, timeouts and connection failures. It does not retry a 500: the worker ends the pass and tries again at the next one, with the cursor unchanged.
- Tests: [`ErpWorkerTests.cs`](../../tests/Trackberry.Tests/ErpWorkerTests.cs) runs every case offline.
