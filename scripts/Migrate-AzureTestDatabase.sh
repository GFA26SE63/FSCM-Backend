#!/usr/bin/env bash
set -euo pipefail

if [[ "${BUILD_SOURCEBRANCH:-}" != 'refs/heads/develop' ]]; then
  echo 'Only develop may run this migration step.' >&2
  exit 1
fi

umask 077
settings_dir="$(mktemp -d)"
trap 'rm -rf -- "$settings_dir"' EXIT

for app in app-fmcg-api-dev app-fscm-api-production; do
  group="$(az resource list --name "$app" --resource-type Microsoft.Web/sites --query '[0].resourceGroup' -o tsv)"
  [[ -n "$group" ]]
  az webapp config appsettings list -g "$group" -n "$app" \
    --query "[?name=='ConnectionStrings__DefaultConnection' || name=='FSCM_ConnectionStrings__DefaultConnection'].{name:name,value:value}" \
    -o json > "$settings_dir/$app.settings.json"
  az webapp config connection-string list -g "$group" -n "$app" \
    --query "[?name=='DefaultConnection'].{name:name,value:value}" -o json > "$settings_dir/$app.connections.json"
done

python3 - "$settings_dir" <<'PY'
import json
import pathlib
import re
import sys

directory = pathlib.Path(sys.argv[1])

def identify(app):
    values = {}
    for source in ("connections", "settings"):
        for row in json.loads((directory / f"{app}.{source}.json").read_text()):
            values[row["name"]] = row["value"]
    value = next((values[name] for name in (
        "FSCM_ConnectionStrings__DefaultConnection", "ConnectionStrings__DefaultConnection",
        "DefaultConnection") if values.get(name)), None)
    if not value:
        raise SystemExit(f"No verified database setting for {app}.")
    fields = []
    for key in (r"host|server", r"database|initial catalog"):
        matches = re.findall(rf"(?:^|;)\s*(?:{key})\s*=\s*([^;]+)", value, re.I)
        if len(matches) != 1:
            raise SystemExit(f"Cannot verify database identity for {app}.")
        fields.append(matches[0].strip().strip(chr(34) + chr(39)).casefold())
    return tuple(fields), value

test_id, test_connection = identify("app-fmcg-api-dev")
production_id, _ = identify("app-fscm-api-production")
if test_id == production_id:
    raise SystemExit("Test and production point to the same database. No migration applied.")
(directory / "test.json").write_text(json.dumps(
    {"ConnectionStrings": {"DefaultConnection": test_connection}}
))
print("Verified that the backend test database differs from production.")
PY

dotnet tool restore
dotnet restore src/FSCM.API/FSCM.API.csproj
dotnet ef database update --project src/FSCM.Persistence --startup-project src/FSCM.API \
  --context AppDbContext -- --config "$settings_dir/test.json"
