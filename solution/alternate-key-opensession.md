# Alternate key: open session key on `imd_clockentry`

This is the definition of the key the plugin relies on. It does
**not** exist in any environment today: no such field, no alternate
key on `imd_clockentry`.

## The column

| Item | Value |
|---|---|
| Table | `imd_clockentry` |
| New column (logical name) | `imd_opensessionkey` |
| Display name | Open Session Key |
| Type | Single line of text (String) — the only key-eligible type that fits a GUID string |
| Max length | 100 (a GUID string is 36 characters) |
| Value while open | The employee's `systemuser` id, as a GUID string (`userId.ToString()`) |
| Value when closed | `null` (cleared by the same update that sets `imd_clockout`) |
| Nullable | Yes — null values do not take part in key uniqueness, which is what makes this design work: only one open entry per user can hold the key at a time, and any number of closed entries can have a null key |

Why a text field and not a key on `imd_clockout` directly: an alternate
key cannot express "one open entry", because open means `imd_clockout`
is null and nulls do not participate in key uniqueness. The session key
is the workaround: it holds the employee id while the entry is open and
is cleared on clock-out.

Why a GUID string is safe in a key: alternate-key values must not
contain `/ < > * % & : \ ? +` (those break keyed GET/PATCH). A GUID
string contains only hex digits and hyphens, so it is safe.

## The key

| Item | Value |
|---|---|
| Logical name | `imd_opensessionkey` (key logical name; same prefix as the column — see note below) |
| Display name | Open Session Key |
| Columns | `imd_opensessionkey` (one column) |
| Table | `imd_clockentry` |

Note on the name: Dataverse generates the key's logical name from its
display name with the publisher prefix. The exact logical name is
confirmed when the key is created in the environment; if it comes out
different (for example `imd_opensessionkey` vs `imd_OpenSessionKey`),
the plugin does not care — the plugin never references the key by name.
It only sets the column, and the platform enforces the key. The name
above is the intended one.

## How it is created (do not hand-write solution XML)

The canonical way to add this to the solution is in the environment,
not by hand-editing `customizations.xml`:

1. In the DEV environment, add the `imd_opensessionkey` column to
   `imd_clockentry` and create the alternate key on it (Power Apps
   portal or solution explorer).
2. Export the solution and unpack it (`pac solution export` /
   `pac solution unpack`). The generated XML is the definition that
   goes into this repo — hand-written solution XML is not used, because
   the environment validates metadata far better than hand edits and a
   single wrong attribute causes an opaque import failure.
3. The key's supporting unique index is built **asynchronously** by
   Dataverse. The key is not usable for keyed lookups until its
   `EntityKeyIndexStatus` is `Active` — check that before relying on it.

The SDK equivalent, for reference (run-once setup code, not part of the
plugin):

```csharp
var keyMetadata = new EntityKeyMetadata
{
    SchemaName = "imd_OpenSessionKey",
    DisplayName = new Label("Open Session Key", 1033),
    KeyAttributes = new[] { "imd_opensessionkey" }
};
service.Execute(new CreateEntityKeyRequest
{
    EntityName = "imd_clockentry",
    EntityKey = keyMetadata
});
```

## What the key does and does not prove

- It enforces, on the server, that two open entries for the same user
  cannot both be created: the second create fails with a duplicate-key
  fault. That is the guarantee the canvas-app button check cannot give.
- It does **not** stop the plugin from trying: the plugin still checks
  first (see `Create_Clock_entries.cs`, `HasOpenEntry`) and throws a
  clear "already clocked in" message, so the normal case never reaches
  the key fault. The key is the backstop for the race the check cannot
  see (two async jobs running at the same moment).
- Existing open duplicates are not fixed by creating the key: if two
  open entries for one user already exist, the index build will fail
  on the duplicate. Those rows must be closed (or merged) first.
  The key can only be created once the data is clean.
