#!/usr/bin/env bash
# Runs on every container start, idempotently: installs nopCommerce into an empty database through its install form
# (the only way it installs), then runs nopCommerce, which installs or updates the plugins (Misc.Headless,
# ExternalAuth.Staff) on startup, and seeds the demo catalog when DEMO_CONTENT=true.
#
# Environment: ConnectionStrings__commercedb (SQL Server, database created by Aspire), NOP_ADMIN_EMAIL,
# NOP_ADMIN_PASSWORD, COMMERCE_API_KEY, DEMO_CONTENT, and for staff sign-in (optional) OIDC_CLIENT_ID,
# OIDC_CLIENT_SECRET, OIDC_ISSUER, OIDC_METADATA_ADDRESS. The install writes the connection string to
# App_Data/appsettings.json, which lives in the App_Data volume: after the first start nopCommerce reads it from there,
# not from ConnectionStrings__commercedb. Product images are written to the wwwroot/images volume.
set -euo pipefail
cd /app

settings=App_Data/appsettings.json
# Written only after the install succeeded. nopCommerce saves the connection string before it creates the schema, so a
# connection string alone does not mean the database is installed.
marker=App_Data/.headless-installed
local_url=http://127.0.0.1:5080
port=$(sed -n 's|.*:\([0-9]*\)/*$|\1|p' <<<"${ASPNETCORE_URLS%%;*}")
port=${port:-80}

# Whether the ConnectionStrings section (flat; other sections have their own "ConnectionString") has a value.
has_connection_string() {
  [[ -f $settings ]] && grep -Eq '"ConnectionString": *"[^"]+' <<<"$(sed -n '/"ConnectionStrings": *{/,/}/p' "$settings")"
}

# An install that did not finish leaves the connection string behind (nopCommerce clears it only when the install fails
# with an exception, not when the process dies), which would make nopCommerce run on a partial schema. Clear it so the
# next start installs again, and fail: the partial database has to be dropped first.
abandon_install() {
  if has_connection_string; then
    sed -i -E '/"ConnectionStrings": *\{/,/\}/s/"ConnectionString": *"([^"\\]|\\.)*"/"ConnectionString": ""/' "$settings"
    echo "The nopCommerce install did not finish. Drop the nopcommerce database (Aspire recreates it empty), then" \
      "start the commerce resource again to reinstall." >&2
  fi
}

# Waits until GET $1 answers with one of the status codes in $2 (a regex); fails after ~10 minutes or when $3 (a pid)
# has exited.
wait_for() {
  for _ in $(seq 1 300); do
    if ! kill -0 "$3" 2>/dev/null; then
      echo "nopCommerce exited while waiting for $1" >&2
      return 1
    fi
    if [[ $(curl -s --max-time 5 -o /dev/null -w '%{http_code}' "$1") =~ ^($2)$ ]]; then
      return 0
    fi
    sleep 2
  done
  echo "Timed out waiting for $1" >&2
  return 1
}

# .NET trusts the system CA bundle. Aspire mounts the CA of its dev certificate (TLS of the local identity provider,
# which the staff sign-in calls for its keys and tokens) under /usr/lib/ssl/aspire and points SSL_CERT_DIR there; add
# it to the bundle as well. Elsewhere there is none.
aspire_cas=(/usr/lib/ssl/aspire/certs/*.pem)
if [[ -f ${aspire_cas[0]} ]]; then
  for pem in "${aspire_cas[@]}"; do cp "$pem" "/usr/local/share/ca-certificates/aspire-$(basename "$pem" .pem).crt"; done
  update-ca-certificates >/dev/null
fi

# nopCommerce loads and installs only the plugins listed in App_Data/plugins.json: the install lists every plugin in the
# image, but one added to the image later stays unknown to an existing install. Queue the image's plugins that are
# neither installed nor queued; nopCommerce installs queued plugins on startup. (A plugin uninstalled in the admin is
# queued again on the next start.) The file is written by .NET with a byte order mark, which jq rejects.
queue_plugins() {
  local plugins=App_Data/plugins.json image missing
  [[ -f $plugins ]] || return 0
  image=$(jq -c '[.SystemName]' Plugins/*/plugin.json | jq -sc add)
  missing=$(sed '1s/^\xEF\xBB\xBF//' "$plugins" | jq -c --argjson image "$image" \
    '$image - [.InstalledPlugins[]?.SystemName, .PluginNamesToInstall[]?.Item1]')
  [[ $missing != '[]' ]] || return 0
  # PluginNamesToInstall holds (SystemName, CustomerGuid) tuples, which Newtonsoft.Json writes as Item1/Item2.
  sed '1s/^\xEF\xBB\xBF//' "$plugins" | jq --argjson missing "$missing" \
    '.PluginNamesToInstall = (.PluginNamesToInstall // []) + [$missing[] | {Item1: ., Item2: null}]' >"$plugins.tmp"
  mv "$plugins.tmp" "$plugins"
  echo "Queued plugins for install: $(jq -r 'join(", ")' <<<"$missing")"
}

if [[ ! -f $marker ]] && has_connection_string; then
  abandon_install
  exit 1
fi

if [[ ! -f $marker ]]; then
  echo "Installing nopCommerce"
  : "${ConnectionStrings__commercedb:?ConnectionStrings__commercedb is required for the install}"
  : "${NOP_ADMIN_PASSWORD:?NOP_ADMIN_PASSWORD is required for the install}"

  # A private instance on loopback, so nothing reaches the half-installed site; regional resources would download a
  # language pack.
  ASPNETCORE_URLS=$local_url InstallationConfig__InstallRegionalResources=false dotnet Nop.Web.dll &
  installer=$!
  # bash is pid 1 and would ignore SIGTERM without a handler. On a stop or a failure the install is abandoned, so the
  # installer is killed rather than left to drain its install request.
  stop_installer() { kill "-$1" "$installer" 2>/dev/null || true; wait "$installer" 2>/dev/null || true; }
  trap 'stop_installer KILL; abandon_install' EXIT
  trap 'exit 143' TERM INT
  wait_for "$local_url/install" 200 "$installer"

  # nopCommerce takes the store URL from the Host header of the install request. It must reach the real listener, as
  # scheduled tasks (guest clean-up, log clean-up, queued mail) post to it. curl keys cookies by that header too, so
  # both requests send it.
  store_host=localhost
  [[ $port == 80 ]] || store_host="localhost:$port"
  work=$(mktemp -d)
  curl -fsS -H "Host: $store_host" -c "$work/cookies" -o "$work/form.html" "$local_url/install"
  token=$(sed -n 's/.*name="__RequestVerificationToken" type="hidden" value="\([^"]*\)".*/\1/p' "$work/form.html" | head -n 1)
  if [[ -z $token ]]; then
    echo "No antiforgery token in the install form" >&2
    exit 1
  fi

  # Field names of nopCommerce's InstallModel (Nop.Web/Models/Install). The installer is synchronous and takes minutes;
  # curl runs in the background so a stop interrupts the wait.
  curl -sS -b "$work/cookies" -o "$work/result.html" -w '%{http_code}' --max-time 1800 "$local_url/install" \
    -H "Host: $store_host" \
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
    --data-urlencode "SubscribeNewsletters=false" >"$work/status" &
  wait $! || true
  status=$(<"$work/status")

  # On success the form saved the connection string and renders the restart step; on failure it clears the connection
  # string and renders the errors.
  if [[ $status != 200 ]] || ! has_connection_string; then
    echo "nopCommerce install failed (HTTP $status):" >&2
    sed -n '/class="message-error/,/<\/div>/p' "$work/result.html" | sed 's/<[^>]*>//g; /^[[:space:]]*$/d' >&2 || true
    exit 1
  fi
  rm -rf "$work"

  touch "$marker"
  trap - EXIT TERM INT
  stop_installer TERM
  echo "nopCommerce installed"
fi

queue_plugins

dotnet Nop.Web.dll &
nop=$!
trap 'kill -TERM "$nop" 2>/dev/null || true' TERM INT

# In the background, so signals reach nopCommerce while the seed runs.
if [[ ${DEMO_CONTENT:-false} == true ]]; then
  (
    wait_for "http://127.0.0.1:$port/headless/health" 200 "$nop" || exit 0
    echo "Seeding the demo catalog"
    curl -sS --fail-with-body --max-time 1800 -X POST -H "X-Api-Key: ${COMMERCE_API_KEY:-}" \
      "http://127.0.0.1:$port/headless/seed" && echo || echo "Seeding the demo catalog failed" >&2
  ) &
fi

# nopCommerce stays the container's process in all but pid: signals are forwarded and its exit code is the container's.
status=0
wait "$nop" || status=$?
while kill -0 "$nop" 2>/dev/null; do
  wait "$nop" || status=$?
done
exit "$status"
