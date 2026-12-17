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

`--once` runs both polls and exits (exit code 1 when a pass was cut short by an outage or a rate limit, or a shipment failed and needs another look; shipments that are only waiting, and validation errors reported to Trackberry, are not failures). Without it the worker runs until Ctrl+C. `--state FILE` and `--erp FILE` choose the two files (`erp-worker-state.json` and `demo-erp.json` in the current directory by default). To start over, reset the sandbox's sample data in Trackberry and delete both files.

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

The sandbox starts with sample shipments whose references begin with `SBX-`. The list is newest first. What the first `--once` should do with each, going by the sandbox's seed (check it against your own sandbox: its data comes from your organization's set-up):

| Sample | In Trackberry | What the worker does |
| --- | --- | --- |
| `SBX-READY`, `SBX-USD` | `ready`, with a supplier that has an ERP code | Created in the demo ERP (`DEMO-0001`, `DEMO-0002`, ...) and exported |
| `SBX-GROUPED`, `SBX-MIXED` | `ready`, no supplier | One `unknown_supplier` error reported for the whole shipment; nothing created. Trackberry shows it, and the shipment leaves the poll until a person fixes it |
| `SBX-CHANGED`, `SBX-CORRECTED-PL` | `changed_since_export`, never imported by this worker | A warning is logged and nothing is created: the ERP has no record, and creating one could duplicate it |
| `SBX-EXPORTED` | `exported` | Nothing in the work poll. The dates poll finds no record of it and leaves it alone |
| `SBX-FAILED`, `SBX-NOT-READY` | `erp_failed`, `needs_review` | Not listed: the poll asks for `ready` and `changed_since_export`. A line with no article may keep a shipment in `needs_review`, so do not expect the demo to report `unknown_article` for a sample. `SBX-NOT-READY` only becomes `ready`, and so is listed, under automatic sign-off; under explicit sign-off it waits for an admin |

Then run it again: nothing is imported twice. To go further, use the sandbox's simulations (`SimulateShipmentEventAsync`, or `simulate_shipment_event` in the API reference) on a shipment you imported, then run `--once`:

| Simulate | Expect |
| --- | --- |
| `eta_change`, `etd_change`, `port_change` | The dates poll updates the record's dates. It never calls `erp_export` |
| `packing_list_correction` | A corrected packing list gives every line a new `packing_line_id`, so the worker removes the old lines, adds the new ones and exports the new figures version. Under explicit sign-off the export answers `erp_not_ready` until an admin confirms the change; the shipment stays in the worker's `waiting` list and is retried on every pass |

To start over, reset the sandbox's sample data in Trackberry, then delete the state file and the demo ERP file together.

An outage, a bad token, an ERP that throws and the other error cases are covered by [`ErpWorkerTests.cs`](../../tests/Trackberry.Tests/ErpWorkerTests.cs), offline. The sandbox rows above follow the seed and the API reference; they have not all been run against a live sandbox.

## The state file and the demo ERP file

`erp-worker-state.json` (the worker's place: cursors, what it has seen, what is waiting) and `demo-erp.json` (the demo ERP's records) are plain JSON; both are in `.gitignore`. A file that cannot be read stops the program with a message naming it. Deleting the state file is safe while the ERP keeps its records: they carry the shipment id, so the worker finds them again and imports nothing twice. Date changes since the last dates poll are missed, though, until the shipment changes again. Deleting the demo ERP file is not, for shipments already exported: the worker would then see `changed_since_export` shipments with no record and leave them for a person.

## Limits

- One process at a time per state file: two workers would both import the same shipment.
- Keep the machine's clock synchronized. The polls overlap by 5 minutes, so a clock more than 5 minutes fast can miss a change.
- A shipment deleted or archived in Trackberry after it was imported is not noticed by the polls. One that is archived while it waits is read by id: the worker does not import, update or export it, logs it and flags the ERP record if there is one.
- While a shipment waits for sign-off its dates are not refreshed; they catch up once it is exported.
- Under explicit sign-off the ERP gets a correction before an admin confirms it in Trackberry, because `Update` runs when the shipment is `changed_since_export`. Agree with the customer whether `Update` should wait, and what it does once goods are received (showing a person the changed quantities is usually safer than overwriting them).
- It reads the `pallet_lines` view of the consignment. For the `grouped` view, read `ErpConsignmentGroup` rows in `DemoErp` and send a `group_id` in the errors.
- The client retries 429, 502, 503, 504, timeouts and connection failures. It does not retry a 500. A failure on one shipment is logged and the shipment is retried on the next pass; a rate limit, or three failures in a row (5xx, timeouts or network failures), ends the pass and `--once` exits 1.
- Stop it with Ctrl+C or `kill`: it ends between calls with exit code 0. A refused token exits 1.
