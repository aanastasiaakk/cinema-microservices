"""Лаб. 10: дві невідповідності aspirate 9.1 і Aspire 13, які інакше ламають service discovery в кластері.
1) services__<x>__grpc__0=host:port без схеми → http://host:port (gRPC-клієнти Aggregator — HTTP/2 без TLS).
2) aspirate формує URL сервісів за targetPort, а в Service ставить port з AppHost (keycloak 8090, gateway 5050):
   робимо port = targetPort, щоб http://keycloak:8080 і подібні адреси справді вели в под."""
import os, re, sys

root = sys.argv[1]
for svc in sorted(os.listdir(root)):
    d = os.path.join(root, svc)
    k = os.path.join(d, "kustomization.yaml")
    if os.path.isfile(k):
        text = open(k).read()
        fixed = re.sub(r"(- services__[a-z0-9-]+__grpc__\d+=)(?!https?://)", r"\1http://", text)
        if fixed != text: open(k, "w").write(fixed); print(f"{svc}: gRPC discovery URLs → http://")
    s = os.path.join(d, "service.yaml")
    if os.path.isfile(s):
        text = open(s).read()
        fixed = re.sub(r"port: (\d+)\n(\s+)targetPort: (\d+)", lambda m: f"port: {m.group(3)}\n{m.group(2)}targetPort: {m.group(3)}", text)
        if fixed != text: open(s, "w").write(fixed); print(f"{svc}: Service port = targetPort")
