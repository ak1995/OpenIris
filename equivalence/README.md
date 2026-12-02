# OpenIris Linux port vs the original (Windows): equivalence

The same frames go through the same tracking pipelines on Linux (ak1995/OpenIris `ubuntu-26.04`, .NET 10) and on
Windows (the original ocular-motor-lab/OpenIris, built with its own project files, .NET Framework 4.8). The harness
writes every output value at full precision (float G9, double G17, which round-trip exactly), and `compare.py`
compares them as strings.

Frames (lossless PNG, in `frames/`): `dpi-synthetic` (100 synthetic eyes with P1 and P4) and `jorge-left` (the first
150 frames of the original's `JorgeLeft.mp4` sample video).

Windows builds (`.github/workflows/equivalence.yml`, run 46837488350, 2026-12-02):
- **B**: the original's current main (d4955f2, Emgu 4.12). DDPI: the authors' unchanged sources (OpenIrisDPI 71785d4),
  compiled against it with `DpiCurrent/` (Emgu 4.12 names only).
- **A**: the original at 65bff91 (the last commit with Emgu 4.1.1, the version DDPI was published for), with DDPI
  built from its authors' own project file. The only change is one extra reference, to OpenIrisWinForms.dll.
Each build ran with OpenCV's IPP on (the default) and off.

## Results

**Linux vs the current original (B): every value is bit-identical.** compare.py reports 6 differing strings out of
16,000 values. In each one, both strings parse to the same float32: the value is an exact tie such as
102.2890625, and .NET Framework and .NET 10 round that last printed digit differently.

| | linux vs B | linux vs A | A vs B (the original against itself) |
|---|---|---|---|
| DPI, synthetic | identical | identical | identical |
| DPI, video | identical | P1 differs in 52/150 frames, up to 1.16 px; pupil and P4 identical | same as linux vs A |
| JOM, video | identical | very different (the original changed JOM after 65bff91) | same |
| SimpleCentroid, video | identical | identical | identical |
| Video decoding (`VideoEye`) | 150/150 frames pixel-identical, no frame offset | 150/150 identical | — |

- IPP: on Windows it changed nothing in B, and only JOM in A (up to 0.75 px). On Linux it must stay off
  (`OPENCV_IPP=disabled`, which `openiris.sh` sets); with IPP off, Linux matches Windows.
- The old one-frame offset idea was wrong: Windows decodes the sample video into exactly the same frames as Linux.
  The original's stored video baselines (last updated 2026-11-01) predate later changes to the original's own
  pipelines, so they no longer match what the original itself computes. The baselines regenerated in the port
  (65a6800) match it.
- So "the original" depends on its version. Our build matches the current original exactly. Compared with the
  2026-10 OpenIris that DDPI was published with, it differs only in where P1 is found on some frames, and that
  difference comes from OpenIris/OpenCV itself, not from the port.

Credits:
- OpenIris: the Ocular-Motor lab at UC Berkeley (Sadeghi, Ressmeyer, Yates & Otero-Millan, ETRA 2024).
- OpenIrisDPI: Ryan Ressmeyer et al. (J Neurosci Methods 2026).
- Initial Linux port: Declan Rowley (decrow3).
- Ubuntu 26.04 work and these tests: Aravind Krishna (Huk lab, UCLA), with Claude Code (Anthropic).

Reproduce: `python3 compare.py results` (the Windows results are the run's `equivalence-results` artifact).
