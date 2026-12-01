#!/usr/bin/env bash
# Лаб. 10, Ч.1: маніфести Kubernetes для всієї платформи з моделі AppHost — aspirate (Aspir8).
#   deploy/aspirate/generate.sh            образи + маніфести в Platform.AppHost/aspirate-output
#   deploy/aspirate/generate.sh --skip-build
# Образи збираються в Docker кластера (minikube docker-env або Docker Desktop) → imagePullPolicy: IfNotPresent.
# Паролі параметрів Aspire генеруються один раз у deploy/aspirate/.params.env (не в git).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
HERE="$ROOT/deploy/aspirate"
OUT="$ROOT/Platform.AppHost/aspirate-output"
export PATH="$PATH:$HOME/.dotnet/tools"
export DOTNET_ROLL_FORWARD=Major            # aspirate 9.1 зібраний під .NET 9, на машині — .NET 10

if [ -z "${DOCKER_HOST:-}" ] && command -v minikube >/dev/null && minikube -p cinema status >/dev/null 2>&1; then
  eval "$(minikube -p cinema docker-env)"   # образи одразу в Docker вузла кластера
fi

PARAMS="$HERE/.params.env"
if [ ! -f "$PARAMS" ]; then
  gen() { LC_ALL=C tr -dc 'A-Za-z0-9' </dev/urandom | head -c "$1"; }
  {
    echo "sql-password=Sql$(gen 20)1a"
    for p in mongo-password redis-password messaging-password keycloak-password auth-admin-password; do echo "$p=$(gen 20)A1a"; done
    echo "jwt-secret=$(gen 64)"
    echo "aggregator-client-secret=$(gen 32)"
  } > "$PARAMS"
fi
PA=(); while IFS= read -r line; do [ -n "$line" ] && PA+=(-pa "$line"); done < "$PARAMS"

MANIFEST="$ROOT/Platform.AppHost/aspirate-manifest.json"   # шляхи до проєктів у маніфесті — відносно AppHost
(cd "$ROOT/Platform.AppHost" && dotnet run -- --publisher manifest --output-path "$MANIFEST" >/dev/null)
python3 "$HERE/manifest_fix.py" "$MANIFEST"

rm -rf "$OUT"
(cd "$ROOT/Platform.AppHost" && aspirate generate --non-interactive --disable-secrets --disable-state \
   -m "$MANIFEST" -o "$OUT" --namespace cinema --image-pull-policy IfNotPresent \
   --include-dashboard false --output-format kustomize -ct latest "${PA[@]}" "$@" </dev/null)

python3 "$HERE/output_fix.py" "$OUT"
python3 "$HERE/secrets_split.py" "$OUT"
echo "Done: kubectl apply -k $OUT   (або aspirate apply -i $OUT)"
