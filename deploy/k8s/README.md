# Ручне розгортання в Kubernetes (Лаб. 10, Ч.2–3)

Власні маніфести для **catalog-api** і **gateway** (плюс SQL Server, від якого залежить каталог) у namespace `cinema-manual`.
Маніфести, згенеровані aspirate для всієї платформи, — у `Platform.AppHost/aspirate-output` (namespace `cinema`).

| Файл | Що в ньому |
|---|---|
| `namespace.yaml` | namespace `cinema-manual` |
| `catalog-api-deployment.yaml` | Deployment, `replicas: 2`, `image: catalog-api:v1`, `imagePullPolicy: IfNotPresent`, `containerPort: 8080`; startup/liveness `/health/live`, readiness `/health/ready`; `envFrom` ConfigMap `catalog-api-config` + Secret `catalog-secrets` |
| `catalog-api-service.yaml` | ClusterIP Service `catalog-api`: selector `app: catalog-api`, `port: 80 → targetPort: 8080` (+ gRPC 8081) |
| `gateway-deployment.yaml` | Deployment, `replicas: 2`, `image: gateway:v1`, проби Лаб. 07, `envFrom` ConfigMap `gateway-config` + Secret `gateway-secrets` |
| `gateway-service.yaml` | ClusterIP Service `gateway`: `port: 80 → targetPort: 8080` |
| `configmap.yaml` | `gateway-config` — адреси сервісів `services__catalog-api__http__0: http://catalog-api` (DNS-ім'я Service); `catalog-api-config` — середовище, Kestrel, міграції/сідінг |
| `sql-deployment.yaml`, `sql-service.yaml` | SQL Server (пароль sa — з Secret `sql-secrets`), PVC `sql-data` |
| `make-token.py` | тестовий JWT у форматі Auth Service (у ручному розгортанні немає auth-api) |

Паролі, рядок підключення й ключ підпису JWT **не зберігаються в YAML** — Secrets створюються командами `kubectl create secret`.

## Кластер і образи

Локальний кластер — Docker Desktop (Settings → Kubernetes → Enable) **або** minikube (на цьому Mac — окремий профіль `cinema`):

```bash
minikube start -p cinema --driver=docker --container-runtime=docker --memory=6400 --cpus=8
eval $(minikube -p cinema docker-env)        # docker build одразу в Docker вузла → imagePullPolicy: IfNotPresent
```

Образи з багатоетапних Dockerfile (контекст — корінь репозиторію):

```bash
docker build -t catalog-api:v1 -f Services/Catalog/Catalog.Api/Dockerfile .
docker build -t gateway:v1 -f Platform.ApiGateway/Dockerfile .
```

## Secrets (поза репозиторієм)

```bash
kubectl apply -f deploy/k8s/namespace.yaml
export SA_PASSWORD='<пароль sa SQL Server>'
export JWT_SECRET='<ключ підпису JWT з Лаб. 09, ≥ 32 символи>'
export CATALOG_DB="Server=sql,1433;Database=CinemaCatalog;User Id=sa;Password=$SA_PASSWORD;TrustServerCertificate=True;Connect Timeout=15"

kubectl -n cinema-manual create secret generic sql-secrets \
  --from-literal=MSSQL_SA_PASSWORD="$SA_PASSWORD"
kubectl -n cinema-manual create secret generic catalog-secrets \
  --from-literal=ConnectionStrings__CinemaCatalog="$CATALOG_DB" \
  --from-literal=Jwt__SecretKey="$JWT_SECRET"
kubectl -n cinema-manual create secret generic gateway-secrets \
  --from-literal=Jwt__SecretKey="$JWT_SECRET"
```

Дані в Secret лише закодовані Base64 (`kubectl get secret gateway-secrets -o yaml`), а не зашифровані; у production —
шифрування etcd і зовнішнє сховище (Vault, Azure Key Vault).

## Розгортання і перевірка

```bash
kubectl apply -f deploy/k8s/configmap.yaml -f deploy/k8s/sql-deployment.yaml -f deploy/k8s/sql-service.yaml
kubectl apply -f deploy/k8s/catalog-api-deployment.yaml -f deploy/k8s/catalog-api-service.yaml
kubectl apply -f deploy/k8s/gateway-deployment.yaml -f deploy/k8s/gateway-service.yaml
kubectl -n cinema-manual get pods,services
kubectl -n cinema-manual describe pod -l app=catalog-api        # події, стан liveness/readiness

kubectl -n cinema-manual port-forward service/gateway 8080:80
TOKEN=$(python3 deploy/k8s/make-token.py "$JWT_SECRET" User)
curl http://localhost:8080/api/movies -H "Authorization: Bearer $TOKEN"     # Gateway → http://catalog-api (DNS Kubernetes)
kubectl -n cinema-manual logs deploy/gateway | grep catalog
```

Контрольні точки (результати — `docs/lab10/`):

* `kubectl delete pod <catalog-api-…>` — Deployment одразу створює новий под (`05-pod-recreated`).
* `kubectl scale deploy/sql --replicas=0` — поди catalog-api лишаються **Running, але 0/1 Ready** (readiness), RESTARTS = 0 (liveness `/health/live` не залежить від БД); після повернення бази — знову Ready без перезапуску (`06-readiness-db-down`).
* Зміна ConfigMap видна контейнеру лише після `kubectl rollout restart deploy/gateway` (`07-configmap-secret`).

Прибирання: `kubectl delete namespace cinema-manual`.
