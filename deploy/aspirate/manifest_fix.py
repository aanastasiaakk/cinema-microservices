"""Лаб. 10: адаптація маніфесту Aspire 13 для aspirate 9.1.
aspirate ще не знає типу annotated.string (URI-кодовані паролі {x-uri-encoded.value}), тому посилання
замінюються на звичайні {x.value} — паролі генерує deploy/aspirate/generate.sh лише з літер і цифр,
тож URI-кодування не змінює їх значення."""
import json, re, sys

path = sys.argv[1]
manifest = json.load(open(path))
resources = manifest["resources"]
encoded = [name for name, r in resources.items() if r.get("type") == "annotated.string"]
for name in encoded:
    del resources[name]
# Aspire додає проєктам binding "https" з тим самим targetPort, що й http/grpc (TLS у кластері не використовується):
# у Service це дало б дублікати портів — прибираємо такий binding і змінні оточення, що на нього посилаються.
removed = []
for name, r in resources.items():
    b = r.get("bindings", {})
    https = b.get("https")
    if r.get("type", "").startswith("project") and https and any(
            k != "https" and v.get("targetPort") == https.get("targetPort") for k, v in b.items()):
        del b["https"]; removed.append(name)
        for rr in resources.values():
            env = rr.get("env", {})
            for key in [k for k, v in env.items() if f"{{{name}.bindings.https." in str(v)]:
                del env[key]
print(f"manifest: removed duplicate https bindings of {removed}")
text = json.dumps(manifest, ensure_ascii=False, indent=2)
text = re.sub(r"\{([a-z0-9-]+)-uri-encoded\.value\}", r"{\1.value}", text)
open(path, "w").write(text)
print(f"manifest: removed {len(encoded)} annotated.string resources, uri-encoded refs replaced")
