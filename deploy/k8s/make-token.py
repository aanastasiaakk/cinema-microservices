"""Лаб. 10: тестовий access token у форматі Auth Service (Лаб. 09) — HS256 тим самим ключем, що в Secret gateway-secrets.
У ручному розгортанні немає auth-api, тож токен для перевірки Gateway → catalog-api підписуємо локально:
   python3 deploy/k8s/make-token.py "$JWT_SECRET" [роль]"""
import base64, hashlib, hmac, json, sys, time

secret, role = sys.argv[1], (sys.argv[2] if len(sys.argv) > 2 else "User")
b64 = lambda d: base64.urlsafe_b64encode(json.dumps(d, separators=(",", ":")).encode()).rstrip(b"=").decode()
now = int(time.time())
header = b64({"alg": "HS256", "typ": "JWT"})
payload = b64({"sub": "k8s-demo", "unique_name": "k8s-demo", "role": role, "iss": "cinema-auth",
               "aud": "cinema-platform", "iat": now, "nbf": now, "exp": now + 900})
sig = base64.urlsafe_b64encode(hmac.new(secret.encode(), f"{header}.{payload}".encode(), hashlib.sha256).digest()).rstrip(b"=").decode()
print(f"{header}.{payload}.{sig}")
