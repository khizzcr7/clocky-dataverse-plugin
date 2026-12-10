# Clocky Dataverse Plugin (work sample)

A Dataverse plugin for an internal attendance system (Clocky), its FakeXrmEasy unit tests, and one Power Automate flow definition (TD Synnex daily Azure consumption import). Shared for technical review.

## What is in here

- `ClockyPlugin.Tests/Create_Clock_entries.cs`: the plugin. On clock-in it creates an `imd_clockentry` record and works out the status (early / on time / late) and the violation rules per location. On clock-out it closes the latest open entry and works out the duration. It also refuses a second clock-in while an entry is open, and sets/clears the open session key `imd_opensessionkey` (see `solution/alternate-key-opensession.md`).
- `ClockyPlugin.Tests/ClockyPluginTests.cs`: three xUnit tests with FakeXrmEasy.
- `ClockyPlugin.Tests/GuardAndReviseTests.cs`: six more tests, the duplicate guard and the Revise Custom API plugin.
- `ClockyPlugin.Tests/ReviseWorkPlanPlugin.cs`: the plugin behind the Custom API `imd_ReviseWorkPlan`. Synchronous copy under a configurable record limit, queued handoff above it.
- `ClockyPlugin.Tests/ClockyPluginTests.csproj`: the test project (net8.0).
- `portal/fetchxml/`: one-query-per-table FetchXML for user projects and time entries across the work-plan version chain, plus the paging-cookie pattern.
- `flows/TDSynnex-Daily-Azure-Consumption.json`: the daily scheduled flow that pulls Azure consumption from TD Synnex. Client ID, client secret and environment ID are redacted; they live in Dataverse environment variables, not in this repo.
- `flows/TDSynnex-Restated-Line-Change.md`: the restated-line design, credit/adjustment handling and trigger concurrency.
- `solution/alternate-key-opensession.md`: the alternate-key definition for the open session key.
- `.github/workflows/deploy-solution.yml` + `deploymentSettings.test.json` + `deploymentSettings.prod.json`: the GitHub Actions pipeline (export, unpack, solution checker, managed build, import with deployment settings).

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

Nine tests:

1. Clock-in creates exactly one entry, with the right status and type.
2. Clock-out closes the latest open entry, with the right duration and status.
3. Clock-out with no open entry does nothing and throws no error.
4. A second clock-in while an entry is open is refused, and no second entry is created.
5. Clock-in sets the open session key to the user id.
6. Clock-out clears the open session key.
7. A small revision copies synchronously and deactivates the old plan.
8. An over-limit revision returns Queued and leaves the old plan active.
9. Revising an inactive plan throws.

## Known limitation

The duplicate guard used to live only in the canvas app (the clock-in button is disabled once you are clocked in). The plugin itself now refuses a second clock-in, and the alternate key on `imd_opensessionkey` (defined in `solution/alternate-key-opensession.md`, to be created in the environment) is the server-side backstop for two async jobs that both pass the plugin check at the same moment. The key itself is not yet proven: FakeXrmEasy cannot run two real concurrent transactions and does not enforce alternate keys, so it can only be proven with two parallel requests against a real Dataverse environment.

## Notes

- Synthetic data only. No client data, no client names, no secrets.
- Namespaces were renamed to remove employer identifiers; the logic is unchanged.
