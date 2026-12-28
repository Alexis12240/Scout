"""Words wrong of every hundred (capitals, accents and punctuation aside) and typical times."""
import collections, pathlib, statistics, sys, unicodedata, re
folder, results = pathlib.Path(sys.argv[1]), sys.argv[2]
def words(t):
    t = "".join(c for c in unicodedata.normalize("NFD", t.lower()) if not unicodedata.combining(c))
    return re.sub(r"[^a-z0-9 ]", " ", t).split()
def distance(a, b):
    row = list(range(len(b) + 1))
    for i, x in enumerate(a, 1):
        last, row[0] = row[0], i
        for j, y in enumerate(b, 1): last, row[j] = row[j], min(row[j] + 1, row[j - 1] + 1, last + (x != y))
    return row[-1]
truth = dict(l.split("\t") for l in (folder / "list.tsv").read_text(encoding="utf-8").splitlines())
table = collections.defaultdict(list)
for l in open(results, encoding="utf-8"):
    engine, group, variant, name, seconds, ms, text = l.rstrip("\n").split("\t"); table[engine, group, variant].append((name, float(seconds), float(ms), text))
print("motor\tgrupo\tvariante\tn\tpalabras mal %\tfrases exactas\tms típico\tms p95")
for (engine, group, variant), rows in table.items():
    times = sorted(r[2] for r in rows); wrong = total = exact = 0
    if rows[0][0] in truth and not variant.startswith(("parcial", "primera")):
        for name, _, _, text in rows: a, b = words(truth[name]), words(text); wrong += distance(a, b); total += len(a); exact += a == b
    print(engine, group, variant, len(rows), f"{100 * wrong / total:.1f}" if total else "-", exact if total else "-", f"{statistics.median(times):.0f}", f"{times[int(.95 * (len(times) - 1))]:.0f}", sep="\t")
