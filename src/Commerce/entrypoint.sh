#!/usr/bin/env bash
# Runs on every container start, idempotently: installs nopCommerce into an empty database through its install form
# (the only way it installs), then runs nopCommerce, which installs or updates the Misc.Headless plugin on startup, and
# seeds the demo catalog when DEMO_CONTENT=true.
#
# Environment: ConnectionStrings__commercedb (SQL Server, database created by Aspire), NOP_ADMIN_EMAIL,
# NOP_ADMIN_PASSWORD, COMMERCE_API_KEY, DEMO_CONTENT. The install writes the connection string to
# App_Data/appsettings.json, which lives in the App_Data volume: after the first start nopCommerce reads it from there,
# not from ConnectionStrings__commercedb. Product images are written to the wwwroot/images volume.
set -euo pipefail
cd /app

settings=App_Data/appsettings.json
local_url=http://127.0.0.1:5080

# Whether the ConnectionStrings section (flat; other sections have their own "ConnectionString") has a value.
installed() {
  [[ -f $settings ]] && grep -Eq '"ConnectionString": *"[^"]+' <<<"$(sed -n '/"ConnectionStrings": *{/,/}/p' "$settings")"
}

# Waits until GET $1 answers with one of the status codes in $2 (a regex); fails after ~10 minutes or when $3 (a pid)
# has exited.
wait_for() {
  for _ in $(seq 1 300); do
    if ! kill -0 "$3" 2>/dev/null; then
      echo "nopCommerce exited while waiting for $1" >&2
      return 1
    fi
    if [[ $(curl -s -o /dev/null -w '%{http_code}' "$1") =~ ^($2)$ ]]; then
      return 0
    fi
    sleep 2
  done
  echo "Timed out waiting for $1" >&2
  return 1
}

if ! installed; then
  echo "Installing nopCommerce"
  : "${ConnectionStrings__commercedb:?ConnectionStrings__commercedb is required for the install}"
  : "${NOP_ADMIN_PASSWORD:?NOP_ADMIN_PASSWORD is required for the install}"

  # A private instance on loopback, so nothing reaches the half-installed site; regional resources would download a
  # language pack.
  ASPNETCORE_URLS=$local_url InstallationConfig__InstallRegionalResources=false dotnet Nop.Web.dll &
  installer=$!
  trap 'kill -TERM "$installer" 2>/dev/null || true' EXIT
  wait_for "$local_url/install" 200 "$installer"

  work=$(mktemp -d)
  curl -fsS -c "$work/cookies" -o "$work/form.html" "$local_url/install"
  token=$(sed -n 's/.*name="__RequestVerificationToken" type="hidden" value="\([^"]*\)".*/\1/p' "$work/form.html" | head -n 1)
  if [[ -z $token ]]; then
    echo "No antiforgery token in the install form" >&2
    exit 1
  fi

  # Field names of nopCommerce's InstallModel (Nop.Web/Models/Install). The installer is synchronous and takes minutes.
  status=$(curl -sS -b "$work/cookies" -o "$work/result.html" -w '%{http_code}' --max-time 1800 "$local_url/install" \
    --data-urlencode "__RequestVerificationToken=$token" \
    --data-urlencode "AdminEmail=${NOP_ADMIN_EMAIL:-admin@example.com}" \
    --data-urlencode "AdminPassword=$NOP_ADMIN_PASSWORD" \
    --data-urlencode "ConfirmPassword=$NOP_ADMIN_PASSWORD" \
    --data-urlencode "DataProvider=SqlServer" \
    --data-urlencode "ConnectionStringRaw=true" \
    --data-urlencode "ConnectionString=$ConnectionStrings__commercedb" \
    --data-urlencode "CreateDatabaseIfNotExists=true" \
    --data-urlencode "UseCustomCollation=false" \
    --data-urlencode "InstallSampleData=false" \
    --data-urlencode "SubscribeNewsletters=false")

  # On success the form saved the connection string and renders the restart step; on failure it clears the connection
  # string and renders the errors.
  if [[ $status != 200 ]] || ! installed; then
    echo "nopCommerce install failed (HTTP $status):" >&2
    sed -n '/class="message-error/,/<\/div>/p' "$work/result.html" | sed 's/<[^>]*>//g; /^[[:space:]]*$/d' >&2 || true
    exit 1
  fi
  rm -rf "$work"

  kill -TERM "$installer"
  wait "$installer" || true
  trap - EXIT
  echo "nopCommerce installed"
fi

dotnet Nop.Web.dll &
nop=$!
trap 'kill -TERM "$nop" 2>/dev/null || true' TERM INT

# In the background, so signals reach nopCommerce while the seed runs.
if [[ ${DEMO_CONTENT:-false} == true ]]; then
  port=$(sed -n 's|.*:\([0-9]*\)/*$|\1|p' <<<"${ASPNETCORE_URLS%%;*}")
  (
    wait_for "http://127.0.0.1:${port:-80}/headless/health" 200 "$nop" || exit 0
    echo "Seeding the demo catalog"
    curl -sS --fail-with-body --max-time 1800 -X POST -H "X-Api-Key: ${COMMERCE_API_KEY:-}" \
      "http://127.0.0.1:${port:-80}/headless/seed" && echo || echo "Seeding the demo catalog failed" >&2
  ) &
fi

# nopCommerce stays the container's process in all but pid: signals are forwarded and its exit code is the container's.
status=0
wait "$nop" || status=$?
while kill -0 "$nop" 2>/dev/null; do
  wait "$nop" || status=$?
done
exit "$status"
