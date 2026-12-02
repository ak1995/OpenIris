#!/usr/bin/env python3
"""Compare equivalence results: every value, exactly.

    compare.py <results folder>

<results folder> has one subfolder per run (linux, windows-A-ipp-default, windows-B-ipp-off, ...), each with
the harness's CSV files (values at full precision: float G9, double G17, exact round trips). For each CSV that
is in "linux" and in a Windows run, it reports how many values are bit-identical, and the largest differences.
Decoded video frames (decoded-jorge-left/, PNG) are compared with frames/jorge-left pixel by pixel.
Standard library only (plus Pillow for the PNG comparison, if installed).
"""
import csv, os, sys

ROOT = sys.argv[1] if len(sys.argv) > 1 else "results"
HERE = os.path.dirname(os.path.abspath(__file__))


def rows(path):
    with open(path, newline="") as f:
        return list(csv.DictReader(f))


def compare(a_path, b_path):
    a, b = rows(a_path), rows(b_path)
    total = same = 0
    worst = {}
    notes = []
    if len(a) != len(b):
        notes.append(f"row counts differ: {len(a)} vs {len(b)}")
    for ra, rb in zip(a, b):
        for k in ra:
            va, vb = ra[k], rb.get(k)
            total += 1
            if va == vb:
                same += 1
                continue
            try:
                d = abs(float(va) - float(vb))
            except (TypeError, ValueError):
                d = float("inf")
                notes.append(f"frame {ra['frame']} {k}: {va!r} vs {vb!r}")
            if d > worst.get(k, (0, None))[0]:
                worst[k] = (d, ra["frame"])
    return total, same, worst, notes[:5]


def main():
    runs = sorted(d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d)))
    if "linux" not in runs:
        sys.exit(f"No 'linux' results in {ROOT}")
    files = sorted(f for f in os.listdir(os.path.join(ROOT, "linux")) if f.endswith(".csv"))
    for run in runs:
        if run == "linux":
            continue
        print(f"\n=== linux vs {run}")
        for f in files:
            other = os.path.join(ROOT, run, f)
            if not os.path.exists(other):
                print(f"  {f}: missing in {run}")
                continue
            total, same, worst, notes = compare(os.path.join(ROOT, "linux", f), other)
            status = "IDENTICAL" if same == total and not notes else f"{same}/{total} values identical"
            print(f"  {f}: {status}")
            for k, (d, fr) in sorted(worst.items(), key=lambda x: -x[1][0])[:6]:
                print(f"      {k:12s} max |diff| {d:.3g} (frame {fr})")
            for n in notes:
                print("      " + n)
        compare_video(run)
    # Windows runs among themselves: what IPP and OpenCV 4.1 vs 4.12 change on the original itself.
    win = [r for r in runs if r.startswith("windows-")]
    for x, y in [("windows-A-ipp-default", "windows-A-ipp-off"), ("windows-B-ipp-default", "windows-B-ipp-off"),
                 ("windows-A-ipp-default", "windows-B-ipp-default")]:
        if x in win and y in win:
            print(f"\n=== {x} vs {y} (the original against itself)")
            for f in files:
                p, q = os.path.join(ROOT, x, f), os.path.join(ROOT, y, f)
                if os.path.exists(p) and os.path.exists(q):
                    total, same, worst, notes = compare(p, q)
                    big = max((d for d, _ in worst.values()), default=0)
                    print(f"  {f}: {same}/{total} identical, largest difference {big:.3g}")


def compare_video(run):
    dec = os.path.join(ROOT, run, "decoded-jorge-left")
    if not os.path.isdir(dec):
        return
    try:
        from PIL import Image, ImageChops
    except ImportError:
        print("  (Pillow not installed: decoded video not compared)")
        return
    ours = os.path.join(HERE, "frames", "jorge-left")
    n = min(len(os.listdir(dec)), len(os.listdir(ours)), 150)
    load = lambda d, i: Image.open(os.path.join(d, f"frame_{i:04d}.png")).convert("L")
    def diff(i, j):
        h = ImageChops.difference(load(dec, i), load(ours, j)).histogram()
        mx = max(v for v in range(256) if h[v])
        mean = sum(v * c for v, c in enumerate(h)) / sum(h)
        return mx, mean
    print(f"  decoded JorgeLeft.mp4 ({run}) vs Linux-decoded frames:")
    for shift in (-1, 0, 1):
        stats = [diff(i, i + shift) for i in range(1, min(n, 40)) if 0 <= i + shift < n]
        ident = sum(1 for mx, _ in stats if mx == 0)
        print(f"      Linux frame = Windows frame {shift:+d}: identical frames {ident}/{len(stats)}, "
              f"max pixel diff {max(m for m, _ in stats)}, mean {sum(m for _, m in stats) / len(stats):.3f}")


if __name__ == "__main__":
    main()
