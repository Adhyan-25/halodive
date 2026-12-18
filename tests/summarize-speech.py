"""Read stage records from SpeechLatency.cs and produce a portable report."""
from pathlib import Path
import csv
import json
from statistics import median
import sys

folder = Path(sys.argv[1])
out = folder.parent
stages = [json.loads(s) for s in (folder / "stages.jsonl").read_text().splitlines()]
records = list(csv.reader((folder / "pixels.csv").read_text().splitlines()))
rows = []
for i, (stage, (route, end, pixel, before, after)) in enumerate(zip(stages, records, strict=True)):
    if stage["route"] != route or int(after) <= int(before):
        raise ValueError("Missing or mismatched scroll")
    times = [stage["recognized"], stage.get("request"), stage.get("proposal"), stage["dispatch"], int(pixel)]
    observed = [t for t in times if t is not None]
    if sorted(observed) != observed:
        raise ValueError("Clock order mismatch")
    relative = [round((t - int(end)) / 1000, 3) if t is not None else None for t in times]
    if route.startswith(("astra","rtc-")) or route == "hybrid":
        relative[0] = None  # The streaming worker is running before speech begins.
    rows.append(["startup" if i == 0 and route == "local" else route, *relative, int(before), int(after)])
with (out / "speech-times.csv").open("w", newline="") as stream:
    writer = csv.writer(stream)
    writer.writerow(["route","worker_ms","request_ms","proposal_ms","dispatch_ms","pixels_ms","from_line","to_line"])
    writer.writerows(rows)

if (folder / "warm-only").exists():
    if (folder / "unexpected-proposal").exists():
        raise ValueError("A warm shortcut attempted to call GPT")
    from math import ceil
    times = sorted(row[5] for row in rows[1:])
    print("First scroll", rows[0][5], "ms. Warm n", len(times), "median", median(times),
          "p95",times[ceil(len(times)*.95)-1],"range",times[0],times[-1])
    sys.exit(0)
if (folder / "model-only").exists():
    row, = rows
    if row[2] is None or row[3] is None:
        raise ValueError("Missing model timing")
    print("GPT-only chain · model request to proposal",round(row[3]-row[2]),"ms · end of speech to pixels",round(row[5]),"ms")
    sys.exit(0)

def samples(route, column=5):
    return [r[column] for r in rows if r[0] == route]

def fmt(ms):
    return f"{ms:.0f} ms" if ms < 1000 else f"{ms/1000:.2f} s"

if (folder / "simulation").exists() or (folder / "terra-fast").exists():
    if (folder / "simulation").exists():
        # Exclude actual elapsed mock delay, including timer jitter.
        overhead = median(r[5] - (r[3]-r[2]) for r in rows)
        print("Estimated speech to pixels = network + model tool-call latency +", fmt(overhead))
    for route in dict.fromkeys(row[0] for row in rows):
        record = [r for r in rows if r[0] == route]
        name = "First local action" if route=="startup" else "Simulated %s ms" % route[4:] if route.startswith("rtc-") else (
            "GPT-6.1 Terra Fast" if route == "terra" else "Local")
        print(name, "n", len(record), "speech end to pixels", fmt(median(samples(route))),
              "range", fmt(min(samples(route))), fmt(max(samples(route))))
        if all(row[2] is not None for row in record):
            print("  pre-request", fmt(median(samples(route, 2))),
                  "request", fmt(median(row[3]-row[2] for row in record)),
                  "proposal to pixels", fmt(median(row[5]-row[3] for row in record)))
    sys.exit(0)

routes = {"hybrid":"Astra + local shortcuts", "astra":"GPT-6.3 Astra · audio", "astra-chain":"While speaking", "local": "Local scroll", "terra": "GPT-6.1 Terra", "openai": "OpenAI API · Terra", "api-0": "Simulated API · 0 ms",
          "api-500": "Simulated API · 500 ms", "terra-cold": "Terra · fresh client", "startup": "First local scroll"}
for route, label in routes.items():
    times = samples(route)
    if times:
        print(label, "n", len(times), "median", fmt(median(times)), "range", fmt(min(times)), fmt(max(times)))
        print("  to pixels after dispatch",
              fmt(median(r[5]-r[4] for r in rows if r[0]==route)))
        if all(samples(route,3)):
            print("  proposal",fmt(median(samples(route,3))),"request duration",
                  fmt(median(r[3]-r[2] for r in rows if r[0]==route)))
astra = bool(samples("astra"))
model = "astra" if astra else "terra"
local = median(samples("hybrid") or samples("astra" if astra else "local"))
terra = median(samples(model))
proposal = median(samples(model,3))
network = median(r[3]-r[2] for r in rows if r[0]==model)
count = len(samples(model))
headline = "Halodive ran with local shortcuts and ChatGPT connected." if samples("hybrid") else "GPT-6.3 Astra heard the recorded audio and saw the window." if astra else "Windows handled this shortcut locally with ChatGPT connected."
notes = "Astra received speech clips and window images. The GPT-only trials disabled shortcuts. The longer sentence allowed local shortcuts. Negative times mean the scroll happened before speech ended." if astra else "The first local warmup is excluded. Terra received the recognized words and a screenshot of the synthetic window through the signed-in Codex client. A separate trial opened a fresh client."
warm = int((folder / "ready").read_text())
table = ""
for r in rows:
    table += "<tr><td>" + routes[r[0]] + "</td>" + "".join(
        f"<td>{v:.0f}</td>" if v is not None else "<td>–</td>" for v in r[1:6]) + f"<td>{r[6]} → {r[7]}</td></tr>"
bars = ""
chain = ""
if samples("astra-chain"):
    delta = samples("astra-chain")[0]
    side = "before" if delta < 0 else "after"
    chain = f"<article><b>While speaking</b><p>The first visible scroll happened <strong>{fmt(abs(delta))} {side} the end of speech</strong> in one longer trial with local shortcuts enabled.</p></article>"
chart_routes = [r for r in ("hybrid","astra","local","terra","openai") if samples(r)]
longest = max(median(samples(r)) for r in chart_routes)
for route in chart_routes:
    v = median(samples(route))
    bars += f'<div class="row"><span>{routes[route]}</span><strong>{fmt(v)}</strong></div><div class="bar"><i style="width:{100*v/longest:.2f}%"></i></div>'
html = f"""<!doctype html><html lang="en"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Halodive · Speech latency</title>
<style>
*{{box-sizing:border-box}}body{{margin:0;background:#18191c;color:#faf9f6;font:16px/1.55 'Segoe UI',sans-serif}}
main{{max-width:1140px;margin:0 auto;padding:6vw 5vw}}header,.row,section{{display:flex;justify-content:space-between;gap:2em}}
header{{color:#f8ce83;border-bottom:1px solid #39393c;padding-bottom:16px}}h1{{font-size:clamp(2em,4vw,3.5em);letter-spacing:-.045em;margin:.8em 0 .65em}}
section>div{{flex:1;min-width:0}}.big{{font-size:clamp(4em,8vw,7.25em);font-weight:600;letter-spacing:-.07em;line-height:1.1}}
p,small{{color:#c3c4c8}}small{{font-size:.91em}}strong,output{{color:#ffd58b}}.bar{{height:10px;overflow:hidden;border-radius:12px;background:#34353a;margin:9px 0 20px}}
i{{display:block;height:100%;background:linear-gradient(90deg,#d59a40,#ffe3aa);border-radius:inherit}}
details,article{{margin-top:30px;border-top:1px solid #39393c;padding-top:22px}}summary{{cursor:pointer;font-weight:600}}
input{{width:100%;accent-color:#efba5b}}output{{font-size:1.3em;font-weight:600}}.scroll{{overflow:auto}}table{{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums;font-size:14px;white-space:nowrap}}td,th{{text-align:right;padding:8px;border-bottom:1px solid #35363a}}td:first-child,th:first-child{{text-align:left}}a{{color:#ffda98}}@media(max-width:750px){{section{{display:block}}.big{{font-size:4.5em}}header{{font-size:14px}}}}
</style><main><header><b>Halodive</b><span>Windows · “Scroll down”</span></header>
<h1>How fast is it?</h1><section><div><div class="big">{fmt(local)}</div>
<p>Median time from the end of speech to changed text in the test window. {headline}</p>
<p>The median model request took <strong>{fmt(network)}</strong>. Its first scroll proposal arrived at <strong>{fmt(proposal)}</strong> and the text changed at <strong>{fmt(terra)}</strong>.</p></div>
<div><p>End of speech to changed pixels · {count} trials per route</p>{bars}</div></section>{chain}
<details><summary>How to compare results</summary><p>Compare trials with the same audio, application and finish line. The first visible movement includes dispatch and rendering time. A model proposal ends earlier, before the command reaches the window.</p></details>
<details><summary>How the measurements work</summary><p>The installed desktop received synthetic 16 kHz speech at normal speed. The timer starts at the last sample above the silence threshold. It stops when the first visible line advances and the glyph pixels change in an offscreen Windows text control. The detector samples about every 8–16 ms. Headset and speaker delays are excluded.</p>
<p>ChatGPT took {fmt(warm)} to connect before playback. {notes} No artificial response delay was used. The benchmark permits one downward scroll per trial.</p></details>
<details open><summary>All trials in milliseconds from the end of speech</summary><div class="scroll"><table>
<thead><tr><th>Route</th><th>Worker</th><th>Request</th><th>Proposal</th><th>Dispatch</th><th>Pixels</th><th>Visible line</th></tr></thead><tbody>{table}</tbody></table></div></details>
</main></html>"""
(out / "speech-latency.html").write_text(html,encoding="utf-8")
