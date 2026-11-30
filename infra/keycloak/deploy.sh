#!/usr/bin/env bash
# Лаб. 09, Ч.3: provisioning realm CinemaRealm у Keycloak (запущеному через Aspire) — Pulumi, стек dev.
#   ./deploy.sh preview | up | destroy | stack output
# Стан Pulumi — локальний (.pulumi-state, не в git), без облікового запису Pulumi Cloud.
# Пароль адміністратора Keycloak береться з user-secrets AppHost (параметр Aspire keycloak-password).
set -euo pipefail
cd "$(dirname "$0")"

mkdir -p .pulumi-state
export PULUMI_BACKEND_URL="file://$(pwd)/.pulumi-state"
export PULUMI_CONFIG_PASSPHRASE="${PULUMI_CONFIG_PASSPHRASE:-cinema-lab09-dev}"   # лише для локальної розробки

pulumi stack select dev --create >/dev/null

KC_PASSWORD="$(dotnet user-secrets list --project ../../Platform.AppHost | awk -F' = ' '/^Parameters:keycloak-password/ {print $2}')"
if [ -z "$KC_PASSWORD" ]; then echo "Run the AppHost first: keycloak-password is not generated yet" >&2; exit 1; fi
pulumi config set --secret adminPassword "$KC_PASSWORD" >/dev/null
pulumi config get userPassword >/dev/null 2>&1 || pulumi config set --secret userPassword "${CINEMA_TEST_PASSWORD:-Cinema#Lab09}" >/dev/null

if [ $# -eq 0 ]; then set -- up; fi
pulumi "$@"
