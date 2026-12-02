import re, shutil, time
p = "Mods/StadiumColors.txt"
shutil.copy(p, p + ".bak_" + time.strftime("%Y%m%d%H%M"))
lines = open(p, encoding="utf-8").read().splitlines()
hdr  = re.compile(r'^#\s*-{3,}\s*(.+?)\s*-{3,}\s*$')
act  = re.compile(r'^([^#:|][^:|]*?):\s*(.+?)\s*\|\s*([0-9A-Fa-f]{6})\s*\|\s*(?:tint|flat)\s*$')
glob = re.compile(r'^([^#:|][^:|]*?)\s*\|\s*([0-9A-Fa-f]{6})\s*\|\s*(?:tint|flat)\s*$')
def clean(n):
    n = re.sub(r'\s*\(.*\)\s*$', '', n.strip())
    return "ALL STADIUMS" if n.upper() == "ALL STADIUMS" else n
first = next(i for i, l in enumerate(lines) if hdr.match(l))
pre, body = lines[:first], lines[first:]
known = {}
for l in body:
    m = hdr.match(l)
    if m: n = clean(m.group(1)); known[n.lower()] = n
    m = act.match(l.lstrip('#').strip())
    if m: n = m.group(1).strip(); known.setdefault(n.lower(), n)
secs = {}
def sec(n):
    return secs.setdefault(n.lower(), {"name": known.get(n.lower(), n), "act": [], "tmpl": [], "notes": []})
cur = "ALL STADIUMS"
before = []
for l in body:
    if not l.strip(): continue
    m = hdr.match(l)
    if m: cur = clean(m.group(1)); continue
    m = re.match(r'^#\s+([A-Za-z .]+?)\s*$', l)
    if m and m.group(1).lower() in known: cur = known[m.group(1).lower()]; continue
    is_c = l.lstrip().startswith('#')
    t = l.lstrip('#').strip() if is_c else l.strip()
    m = act.match(t)
    if m:
        s = sec(m.group(1).strip())
        if is_c: s["tmpl"].append("# " + t)
        else: s["act"].append(t); before.append(t)
        continue
    m = glob.match(t)
    if m:
        s = sec("ALL STADIUMS")
        if is_c: s["tmpl"].append("# " + t)
        else: s["act"].append(t); before.append(t)
        continue
    sec(cur)["notes"].append(l.strip())
def dedup(xs):
    seen, out = set(), []
    for x in xs:
        if x.lower() not in seen: seen.add(x.lower()); out.append(x)
    return out
def block(s):
    a, tm, notes = dedup(s["act"]), dedup(s["tmpl"]), dedup(s["notes"])
    if a: notes = [n for n in notes if not re.search(r'no team-specific|not scanned yet', n)]
    return a, tm, notes
out = list(pre) + [""]
after = []
for k in sorted(k for k in secs if k != "all stadiums"):
    s = secs[k]; a, tm, notes = block(s)
    if not (a or tm or notes): continue
    out.append("# ---------------- %s ----------------" % s["name"])
    out += a + tm + notes + [""]
    after += a
if "all stadiums" in secs:
    s = secs["all stadiums"]; a, tm, notes = block(s)
    out.append("# ---------------- ALL STADIUMS (keep last: first match wins) ----------------")
    out += a + tm + notes + [""]
    after += a
if sorted(set(x.lower() for x in before)) != sorted(x.lower() for x in after) or len(after) != len(set(x.lower() for x in after)):
    raise SystemExit("MISMATCH - nothing written")
open(p, "w", encoding="utf-8").write("\n".join(out).rstrip() + "\n")
print("OK: %d active rules before, %d after" % (len(before), len(after)))
for k in sorted(secs):
    print("  %-18s %d active" % (secs[k]["name"], len(set(x.lower() for x in secs[k]["act"]))))
