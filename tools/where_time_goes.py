"""Reads a speedscope file and tells what the window thread did in its long turns. Only for measuring."""
import collections
import json
import re
import sys

data = json.load(open(sys.argv[1], encoding="utf-8"))
frames = [f["name"] for f in data["shared"]["frames"]]


def short(name):
    name = re.sub(r"\(.*", "", name)
    return name.replace("System.Windows.", "SW.").replace("class ", "")


main = max(data["profiles"], key=lambda p: sum("PushFrameImpl" in frames[e["frame"]] for e in p["events"] if e["type"] == "O"))
unit = {"milliseconds": 1, "seconds": 1000}.get(main.get("unit"), 1)
starts = re.compile(r"DispatcherOperation\.InvokeImpl|MediaContext\.RenderMessageHandler\(|HwndSubclass\.SubclassWndProc|HwndWrapper\.WndProc")
stack, turns, depth_of_turn = [], [], None
total = collections.Counter()
for e in main["events"]:
    name, at = frames[e["frame"]], e["at"] * unit
    if e["type"] == "O":
        stack.append((e["frame"], at))
        if depth_of_turn is None and starts.search(name):
            depth_of_turn = len(stack)
            turn = {"at": at, "own": collections.Counter()}
    else:
        frame, since = stack.pop()
        took = at - since
        # Counted once, however deep it calls itself.
        first = all(f != frame for f, _ in stack)
        if first:
            total[frame] += took
            if depth_of_turn is not None:
                turn["own"][frame] += took
        if depth_of_turn is not None and len(stack) < depth_of_turn:
            depth_of_turn = None
            turn["took"] = took
            turns.append(turn)

print(f"turns {len(turns)}, busy {sum(t['took'] for t in turns):.0f} ms")
long_ones = [t for t in turns if t["took"] > 25]
print(f"longer than 25 ms: {len(long_ones)}, {sum(t['took'] for t in long_ones):.0f} ms\n")
for t in long_ones[-110:]:
    scout = [(f, v) for f, v in t["own"].most_common() if "Scout" in frames[f] and "RunSmoothness" not in frames[f]][:9]
    print(f"--- at {t['at']:.0f}, {t['took']:.0f} ms")
    for f, v in scout:
        print(f"      {v:6.0f}  {short(frames[f])}")
    others = [(f, v) for f, v in t["own"].most_common(400) if "Scout" not in frames[f] and re.search(r"Measure|Arrange|Render|Layout|Text|Generate|Style|Template|Load|Glyph|Font|Effect|Bitmap|Commit|Channel|GC|JIT|Resolve", frames[f])][:22]
    for f, v in others:
        print(f"           . {v:6.0f}  {short(frames[f])}")
print("\nwhole run, own code")
for f, v in [(f, v) for f, v in total.most_common() if "Scout" in frames[f]][:70]:
    print(f"{v:8.0f}  {short(frames[f])}")
