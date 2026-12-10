# Restated usage line: credit / adjustment handling

Change design for the TD Synnex daily flow
(`flows/TDSynnex-Daily-Azure-Consumption.json`). This is a design
document, not an edited flow export: the flow is changed in Power
Automate (or via `pac flow` / solution export), and the JSON in this
repo is re-exported after the change. No flow JSON was edited here.

## What the flow does today (verified from the file)

- Trigger: Recurrence, daily, 1:00 AM Pacific Standard Time.
- `Check_For_Existing_Consumption` lists `imd_azuresubscriptionusages`
  with a `$filter` on the five key columns (`imd_subscriptionid`,
  `imd_meterid`, `imd_resourcename`, `imd_usagedate`,
  `imd_customerid`), `$top 1`. It does **not** compare the amount.
- `Condition_-_Is_Duplicate_Consumption`: if the check returns 0 rows,
  `Add_a_new_row` creates the usage row with `imd_extmsrp` from the
  TD Synnex `extMsrp`. If a row exists, the **else branch is empty** -
  the record is skipped and nothing happens.
- So if TD Synnex restates a line (same five key fields, different
  amount), the new amount is never picked up. And the flow only fetches
  yesterday's consumption (`Filter_array`: `usageDate` equals
  yesterday), so a restatement of an older line is never even fetched.
- There is **no concurrency setting anywhere** in the definition (no
  `concurrency` string in the file) and no `invoiced` mention at all
  in the flow file - the invoiced flag lives in the downstream
  invoice flow, which is not in this repo. That flag is
  `imd_invoiced` (Yes/No) on `imd_azuresubscriptionusage`, and
  **no credit/adjustment mechanism exists in the invoice flow**. What the invoice flow does: it finds
  the last invoiced usage date for a subscription, sums later rows
  where `imd_invoiced` is false, then sets `imd_invoiced` to true on
  them - so usage arriving or corrected after its date was invoiced
  is not picked up, and a total of zero or less is skipped.

## The change, step by step

### 1. Widen the fetch window so restatements are seen at all

Change `Filter_array` from "usageDate equals yesterday" to
"usageDate within the last 7 days". Yesterday's lines are still
processed as new; older lines are re-checked against what is already
stored, which is where restatements surface. 7 days is a starting
point - TD Synnex's own restatement lag decides the real window; the
window is a setting, not a guess, and it should be set from the
longest restatement lag seen in practice. That lag is **unverified
in both DEV and PROD** (all 37 DEV usage rows came from one load on
2026-09-29 and the import never updates changed rows, so
restatements are not recorded; PROD rows could not be read).

### 2. Fill the empty else branch: compare the amount

Inside `Condition_-_Is_Duplicate_Consumption`, in the else branch
(a row already exists), add:

- **Compare amount**: the existing row's `imd_extmsrp` against the
  incoming `extMsrp`.
  - Same amount: do nothing. It is a true duplicate, and skipping it
    is correct.
  - Different amount: go to step 3. The line was restated.

### 3. Restated line: update, or credit/adjust - decided by the invoiced flag

Read the invoiced flag on the existing usage row: `imd_invoiced`
(Yes/No). (The flag is set by the downstream invoice flow when a
row is put on an invoice.)

- **Not invoiced yet, amount differs**: update the existing row
  (`UpdateRecord` on `imd_azuresubscriptionusages`), setting
  `imd_extmsrp` to the new amount. Nothing has been billed, so
  correcting the amount in place is safe. The row's `modifiedon`
  records when the correction happened.
- **Already invoiced, amount differs**: do **not** update the row.
  Silently changing an invoiced figure would rewrite history. Instead
  create an **adjustment record** (proposed new table/fields - these
  do not exist today, they are part of this change):
  - `imd_usageadjustment` (proposed table), with:
    - lookup to the original usage row (`imd_azuresubscriptionusages`),
    - `imd_adjustmentamount` (Money): `new amount - old amount`,
    - `imd_adjustmenttype` (Option Set): **Credit** if the delta is
      negative (customer was overcharged), **Additional charge** if
      the delta is positive,
    - `imd_reason` (Text): "TD Synnex restatement" plus the old and
      new amounts,
    - status: draft/pending, for the invoice flow to pick up.
  - The invoice flow then puts the adjustment on the next invoice (a
    credit note if the delta is negative), or raises a credit note
    immediately - that handoff is the invoice flow's step, and that
    flow is not in this repo, so it is named here as the next step,
    not designed in detail. It is a real gap, not just a handoff:
    **no credit/adjustment mechanism exists in the invoice flow
    today, and the flow only sums rows after the last invoiced date,
    so it would not pick up an adjustment record for an
    already-invoiced date unless it is changed to read adjustments
    too.**

### 4. Make the write idempotent: upsert on the alternate key

Replace the `Check_For_Existing_Consumption` + `Add_a_new_row`
pair with an **upsert on the alternate key**
`imd_CompositeUsageKey` (the five key columns, solution version
1.43.1.0). One call instead of two, and the
platform enforces uniqueness, so a race between two runs - or a
retry after a failure - cannot create a duplicate row. The
amount-compare in step 2 still happens first (the upsert alone
would silently overwrite an invoiced row's amount, which is
exactly what step 3 forbids); the upsert only replaces the
create-or-skip write, not the decision.

## Stopping two flow runs from overlapping

Two changes, in this order:

1. **Trigger concurrency, degree 1.** On the Recurrence trigger,
   turn on Concurrency Control and set Degree of Parallelism to 1.
   Only one run executes at a time; a second trigger (the next
   day's schedule, or a manual re-run) waits until the first
   finishes. This is the setting the question asks about, and it is
   the primary fix: the overlap risk is between *runs* (a run that
   overruns into the next day's run, or a manual re-run after a
   failure), not inside one run - the two `Apply to each` loops run
   sequentially by default.
2. **The alternate-key upsert (step 4 above) is the backstop.**
   Concurrency degree 1 stops overlapping runs from being scheduled,
   but it does not protect against a retry of a failed run, or a
   second flow writing the same table. The key enforces uniqueness
   at the platform, so even if two writes happen, the second one
   cannot create a duplicate row.

## What is NOT claimed

- The adjustment table/fields are proposed, not existing - no
  credit/adjustment mechanism exists in the invoice flow. The
  invoiced flag itself (`imd_invoiced`) is confirmed; the
  restatement lag is not. The flow was not run against a live
  environment, and no restatement was reproduced: there is no
  synthetic TD Synnex restatement in the repo to run against, and
  the flow calls the live TD Synnex API with a real client secret.
- A synthetic proof that CAN be run without the live API: point the
  flow at a test table, or run the same compare logic in a Power
  Automate test run with a hand-built JSON payload containing the
  same five key fields and a different `extMsrp`, and check that an
  uninvoiced row is updated and an invoiced row produces an
  adjustment record instead. That test has not been run.
