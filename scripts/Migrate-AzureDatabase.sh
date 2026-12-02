#!/usr/bin/env bash
set -euo pipefail

case "${BUILD_SOURCEBRANCH:-}" in
  refs/heads/develop) target_app=app-fmcg-api-dev ;;
  refs/heads/main) target_app=app-fscm-api-production ;;
  *) echo 'Only develop/test and main/production may run database migrations.' >&2; exit 1 ;;
esac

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

python3 - "$settings_dir" "$target_app" <<'PY'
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
    if not value or value.startswith("@Microsoft.KeyVault("):
        raise SystemExit(f"No resolved database setting available for {app}.")
    fields = []
    for key in (r"host|server", r"database|initial catalog"):
        matches = re.findall(rf"(?:^|;)\s*(?:{key})\s*=\s*([^;]+)", value, re.I)
        if len(matches) != 1:
            raise SystemExit(f"Cannot verify database identity for {app}.")
        fields.append(matches[0].strip().strip(chr(34) + chr(39)).casefold())
    return tuple(fields), value

test_id, test_connection = identify("app-fmcg-api-dev")
production_id, production_connection = identify("app-fscm-api-production")
if test_id == production_id:
    raise SystemExit("Test and production point to the same database. No migration applied.")
target = {"app-fmcg-api-dev": test_connection, "app-fscm-api-production": production_connection}[sys.argv[2]]
(directory / "migration.json").write_text(json.dumps(
    {"ConnectionStrings": {"DefaultConnection": target}}
), encoding="utf-8")
print(f"Verified database isolation. Migration target: {sys.argv[2]}.")
PY

dotnet tool restore
dotnet restore src/FSCM.API/FSCM.API.csproj

# List pending IDs in release logs, then apply only missing migrations.
# The design-time factory reads this private file, not a developer connection.
dotnet ef migrations list --project src/FSCM.Persistence --startup-project src/FSCM.API \
  --configuration Release --context AppDbContext -- --config "$settings_dir/migration.json"
dotnet ef database update --project src/FSCM.Persistence --startup-project src/FSCM.API \
  --configuration Release --no-build --context AppDbContext -- --config "$settings_dir/migration.json"
