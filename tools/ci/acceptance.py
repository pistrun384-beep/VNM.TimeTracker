"""Collect explicit CI outcomes and counts. Do not copy command output or user data."""
import json
import os
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

env = os.environ
labels = {
    "compile": "Сборка Release без предупреждений",
    "style": "Статический анализ",
    "unit": "Модульные тесты",
    "desktop": "Сценарии WPF и роли",
    "storage": "Запись, перезапуск, отключение порта и JSON",
    "persistence": "Чтение во втором процессе",
    "restore": "Восстановление в отдельную базу",
    "integration": "PostgresTests",
    "snapshot": "Пустая пробная миграция",
}


def collect(job):
    checks = {k: env["CHECK_" + k.upper()] for k in labels if "CHECK_" + k.upper() in env}
    data = {"steps": checks}
    trx = Path("evidence/results.trx")
    if trx.is_file():
        root = ET.parse(trx).getroot()
        stats = root.find(".//{*}Counters")
        data["counts"] = [int(stats.attrib[k]) for k in ("passed", "total", "failed", "notExecuted")]
        times = root.find(".//{*}Times")
        data["seconds"] = round((datetime.fromisoformat(times.get("finish")) -
                                 datetime.fromisoformat(times.get("start"))).total_seconds(), 2)
    if job == "windows" and checks.get("storage") == "success":
        results = []
        for filename in ("vnm-reactor.json", "vnm-all.json"):
            raw = (Path(env["RUNNER_TEMP"]) / filename).read_text(encoding="utf-8-sig")
            export = json.loads(raw, parse_float=Decimal)
            rows = sum(len(o["Rows"]) for o in export["orders"])
            results.append([rows, float(export["totalHours"]), export["isDemo"]])
        data["reports"] = results
    with open(env["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print("data=" + json.dumps(data), file=output)


def report():
    jobs = json.loads(env["CHECKS"])
    url = f"{env['GITHUB_SERVER_URL']}/{env['GITHUB_REPOSITORY']}/actions/runs/{env['GITHUB_RUN_ID']}"
    lines = ["# ВНМ · Протокол автоматических испытаний", "",
             f"[Запуск {env['GITHUB_RUN_ID']}]({url}) · попытка {env['GITHUB_RUN_ATTEMPT']} · "
             + datetime.now(timezone.utc).isoformat(timespec="seconds"),
             "", "Проверенный коммит " + env["GITHUB_SHA"], ""]
    ok = True
    for name, title in (("verify", "Windows · .NET 10 · WPF"), ("postgres", "Linux · PostgreSQL 19")):
        job = jobs[name]
        data = json.loads(job.get("outputs", {}).get("evidence") or "{}")
        lines.extend(["## " + title, "", "| Проверка | Результат |", "|---|---|"])
        ok &= job["result"] == "success"
        for key in list(labels)[:5] if name == "verify" else list(labels)[5:]:
            status = data.get("steps", {}).get(key, "нет результата")
            ok &= status == "success"
            lines.append(f"| {labels[key]} | {status} |")
        lines.append("")
        if "counts" in data:
            passed, total, failed, skipped = data["counts"]
            ok &= (all(type(v) is int for v in data["counts"]) and total > 0
                   and passed == total and failed == skipped == 0)
            lines.append(f"Тесты {passed}/{total} · ошибок {failed} · пропущено {skipped} · {data['seconds']} с")
        else:
            ok = False
            lines.append("Результаты TRX отсутствуют.")
        lines.append("")
        if name == "verify":
            actual = data.get("reports", [])
            ok &= actual == [[3, 88, False], [4, 90.5, False]] and all(row[2] is False for row in actual)
            for i, expected in enumerate(("Реактор · 3 строки, 88 ч", "Общая выборка · 4 строки, 90,5 ч")):
                fact = "нет выгрузки"
                if i < len(actual):
                    rows, hours, demo = actual[i]
                    fact = f"{rows} строк, {hours:g} ч, " + ("БД" if demo is False else "демо" if demo is True else "неверный режим")
                lines.append(f"- Ожидание {expected}. Получено {fact}.")
            lines.append("")
    lines += ["**" + ("Проверки пройдены" if ok else "Есть ошибки или неполные данные") + "**", "",
              "Отдельно проверяются скачанный ZIP, чистая Windows, масштаб 150 % и открытие в Excel."]
    body = "\n".join(lines) + "\n"
    Path("acceptance.md").write_text(body, encoding="utf-8")
    with open(env["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
        summary.write(body)
    if not ok:
        raise SystemExit(1)


if __name__ == "__main__":
    if sys.argv[1] == "report":
        report()
    else:
        collect(sys.argv[1])
