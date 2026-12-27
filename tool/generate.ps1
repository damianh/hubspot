# Usage: .\tool\generate.ps1 [--offline] [--force]
#   --offline  regenerate from the committed specs/ snapshot instead of downloading HubSpot's catalog
#   --force    regenerate every domain even if its specifications are unchanged
$ErrorActionPreference = "Stop"
dotnet run --project (Join-Path $PSScriptRoot "Generate") -- @args
if ($LASTEXITCODE -ne 0) {
    throw "HubSpot client generation failed with exit code $LASTEXITCODE."
}