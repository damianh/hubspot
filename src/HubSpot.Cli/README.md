# HubSpot CLI for scripts and agents

Install with `dotnet tool install --global DamianH.HubSpot.Cli`. Use `hubspot --help`
or append `--help` to a command to discover its accepted arguments. For live
HubSpot, provide `HUBSPOT_ACCESS_TOKEN` through your environment or secret manager
rather than putting it in the command line.

## Discover commands

`hubspot commands` prints every runnable command as JSON without needing a token
or network access. Each entry has `command` (the words to type), `description`,
`paginated`, and `arguments`/`options` with `name`, `type`, `required`,
`multiple`, and `allowedValues` for enumerations. `globalOptions` lists the
options accepted by every command. Paginated commands accept `--after` and
return the page shape described below.

## Try it locally without credentials

From the repository, start the simulator in one terminal:

```powershell
dotnet run --project src/HubSpot.Simulator -- --port 8080 --seed saas-crm
```

In another PowerShell terminal, read two pages using only a dummy token and an
explicit loopback URL:

```powershell
$target = @('--base-url', 'http://localhost:8080', '--token', 'simulator-only')
$json = hubspot @target crm companies list --limit 1
if ($LASTEXITCODE -ne 0) { throw 'First page failed; see stderr.' }
$page = $json | ConvertFrom-Json
$page.items

if ($null -ne $page.nextCursor) {
    $json = hubspot @target crm companies list --limit 1 --after $page.nextCursor
    if ($LASTEXITCODE -ne 0) { throw 'Next page failed; see stderr.' }
    ($json | ConvertFrom-Json).items
}
```

To see an input failure and its exit status:

```powershell
hubspot @target crm owners get not-a-number
$LASTEXITCODE  # 3; JSON error on stderr, no stdout
```

To try a write **only against the local simulator**:

```powershell
hubspot @target crm companies create --properties 'name=Agent demo'
```

Do not pass a live access token to the simulator.

## Output contract

JSON is the default (`--output json`). Successful commands write one JSON value
to stdout. Single-object results and non-paginated collections keep their
existing shapes. Paginated commands return `{ "items": [...], "nextCursor": ... }`
even for empty or final pages. A `null` cursor means there is no next page. Pass
any returned cursor as-is to `--after` with the same command and filters.

On failure in JSON mode, stdout is empty and stderr gets one JSON object with `code`,
`message`, and `httpStatus` when the upstream response provides one. Check the
exit status before reading stdout. `--quiet` does not suppress errors or cursors.
`--help` and `--version` still emit human-readable text.

| Exit status | Meaning |
|---|---|
| `0` | Success |
| `1` | Unexpected failure or cancellation |
| `2` | API error or missing API response |
| `3` | Invalid arguments/input or missing credentials |

### Migrating existing scripts

- For paginated commands, iterate `.items` instead of the root array and read
  `.nextCursor` instead of parsing stderr. A CRM create returns just the created
  object, not a second confirmation document.
- `config show` reports `configPath`, `tokenConfigured`, and
  `environmentTokenSet` without revealing any part of the token. `config
  set-token` and `config clear` emit a single confirmation object in JSON.
- `--output table` and `--output csv` still render collections in their original
  formats and send pagination hints to stderr unless `--quiet` is set. They are
  for people, so failures write human-readable errors to stderr (invalid
  arguments also print usage help), but now return the nonzero exit statuses above.
