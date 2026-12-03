# Clocky Dataverse Plugin — work sample

A Dataverse plugin for an internal attendance system (Clocky), its FakeXrmEasy unit tests, and one Power Automate flow definition (TD Synnex daily Azure consumption import). Shared for technical review.

## What is in here

- `ClockyPlugin.Tests/Create_Clock_entries.cs` — the plugin. On clock-in it creates an `imd_clockentry` record and works out the status (early / on time / late) and the violation rules per location. On clock-out it closes the latest open entry and works out the duration.
- `ClockyPlugin.Tests/ClockyPluginTests.cs` — three xUnit tests with FakeXrmEasy.
- `ClockyPlugin.Tests/ClockyPluginTests.csproj` — the test project (net8.0).
- `flows/TDSynnex-Daily-Azure-Consumption.json` — the daily scheduled flow that pulls Azure consumption from TD Synnex. Client ID, client secret and environment ID are redacted; they live in Dataverse environment variables, not in this repo.

## Registration

- Table: `systemuser`
- Message: `Update`, post-operation (stage 40), asynchronous
- Filtering attributes: Office Status, Clock Entry Time
- Runs in the sandbox.

## How to run the tests

You need the .NET 8 SDK.

```bash
cd ClockyPlugin.Tests
dotnet test
```

Three tests, all passing on the author's machine (20 Nov 2026):

1. Clock-in creates exactly one entry, with the right status and type.
2. Clock-out closes the latest open entry, with the right duration and status.
3. Clock-out with no open entry does nothing and throws no error.

The double clock-in case is a comment in the test file, not a test — see the known limitation below.

## Known limitation

The duplicate guard lives in the canvas app (the clock-in button is disabled once you are clocked in). The plugin itself creates an entry unconditionally, so if the same user clocks in from two devices at the same time, two open entries can be created and clock-out only closes the latest one. There is no backend guarantee yet — that is exactly what the alternate-key design in the review answers is for.

## Notes

- Synthetic data only. No client data, no client names, no secrets.
- Namespaces were renamed to remove employer identifiers; the logic is unchanged.
