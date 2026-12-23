"""check.py <run log>: compare each cart in a self-test log with what the log's own rack list says is low."""
import re
import sys

text = open(sys.argv[1], encoding="utf-8").read()

need = {}  # restock entry -> empty slots, for items the main app sells and has unlocked
for m in re.finditer(r"need (\S+?)(/big)?: (\d+) empty, \d+ loose, main app sells it (True|False), board app \w+, entries \[(\d+)\], unlocked \[(True|False)\]", text):
    if m.group(4) == "True" and m.group(6) == "True":
        need[int(m.group(5))] = int(m.group(3))


def cart(tag):
    line = re.search(r"  " + tag + r"[^\n]*", text)
    if not line:
        return None
    return {int(i): int(n) for i, n in re.findall(r"\[(\d+) \S+ x(\d+)\]", line.group(0))}


def page(n):
    m = re.search(r"shop page %d sells: ([\d,]*)" % n, text)
    return {int(x) for x in m.group(1).split(",") if x}


p0, p1 = page(0), page(1)
expect = {
    "A cart after 1 press": need,
    "B cart": {k: v for k, v in need.items() if k in p0 | p1},
    "C cart": {k: v for k, v in need.items() if k in p0},
}
print("low in the main app, by this run's rack list:", len(need), "entries,", sum(need.values()), "boxes")
for tag, want in expect.items():
    got = cart(tag)
    print("%-22s %s  got %d lines / %d boxes, expected %d / %d" % (
        tag, "MATCH" if got == want else "DIFFERS", len(got), sum(got.values()), len(want), sum(want.values())))
for tag in ("B game app's cart", "C game app's cart"):
    print("%-22s %s" % (tag, "empty" if not cart(tag) else "NOT EMPTY"))
