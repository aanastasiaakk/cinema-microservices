"""Лаб. 10: aspirate-output без відкритих секретів.
aspirate кладе змінні оточення в configMapGenerator (literals). Цей крок переносить чутливі ключі (паролі,
рядки підключення, ключ JWT, секрети клієнтів) у файл .<ресурс>.secrets поруч із kustomization.yaml (він у
.gitignore і створюється лише локально), додає secretGenerator і envFrom.secretRef у Deployment/StatefulSet.
Пароль у args контейнера (redis --requirepass) замінюється на $(REDIS_PASSWORD) з того самого Secret."""
import os, re, sys

root = sys.argv[1]
SENSITIVE = re.compile(r"(PASSWORD|_PASS$|SECRET|_URI$|ConnectionStrings__)", re.I)
LITERAL = re.compile(r"^(\s*)- ([A-Za-z0-9_.\-]+)=(.*)$")

for svc in sorted(os.listdir(root)):
    kpath = os.path.join(root, svc, "kustomization.yaml")
    if not os.path.isfile(kpath): continue
    lines, secrets, out = open(kpath).read().splitlines(), {}, []
    for line in lines:
        m = LITERAL.match(line)
        if m and SENSITIVE.search(m.group(2)):
            secrets[m.group(2)] = m.group(3)
            continue
        out.append(line)
    if not secrets: continue
    name, env_file = f"{svc}-secrets", f".{svc}.secrets"
    if not any(l.startswith("secretGenerator:") for l in out):
        out += ["", "secretGenerator:", f"- name: {name}", "  envs:", f"  - {env_file}"]
    open(kpath, "w").write("\n".join(out) + "\n")
    with open(os.path.join(root, svc, env_file), "w") as f:
        f.writelines(f"{k}={v}\n" for k, v in secrets.items())

    for wl in ("deployment.yaml", "statefulset.yaml"):
        wpath = os.path.join(root, svc, wl)
        if not os.path.isfile(wpath): continue
        text = open(wpath).read()
        if f"name: {name}" not in text:
            text = re.sub(r"(\n(\s*)- configMapRef:\n\s*name: [^\n]+)",
                          lambda m: f"{m.group(1)}\n{m.group(2)}- secretRef:\n{m.group(2)}    name: {name}", text, count=1)
        for key, value in secrets.items():          # пароль у args → посилання на змінну з Secret
            if value: text = text.replace(f"- {value}\n", f"- $({key})\n").replace(f"'{value}'", f"'$({key})'")
        open(wpath, "w").write(text)
    print(f"{svc}: {len(secrets)} sensitive keys -> Secret {name} ({env_file}, git-ignored)")
