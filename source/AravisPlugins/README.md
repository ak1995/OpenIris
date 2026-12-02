# Aravis camera plugin (Linux)

`Aravis Single Camera`: one USB3 Vision or GigE Vision camera, one eye, through
[Aravis](https://github.com/AravisProject/aravis) (`libaravis-0.8`), the open-source GenICam library. Tested
with a FLIR Blackfly S BFS-U3-16S2M on Ubuntu 26.04 (Aravis 0.8.34). No Spinnaker SDK needed.

## What it does

- Reads a **window of the sensor** (`WindowWidth` x `WindowHeight`, default 720 x 540). Shorter windows allow
  faster frame rates: on the BFS-U3-16S2M, 540 rows allow about 434 Hz, 1080 rows about 226 Hz.
- The web client's **arrow pad** moves the window 4 pixels per step, and **Center eyes** moves it so the pupil is
  in the middle, while the camera runs. Moves follow the camera orientation setting (the arrow moves the image as
  shown). Center is ignored when there's no pupil.
- **Each frame reports the window it was taken with**, read from the frame's own USB3 Vision header, so the
  position saved in the data file (`Roi` columns) is exact to the frame even right after a move.
- The window position (`WindowX`, `WindowY`) and the **gain** (the exposure buttons, 1 dB steps) are saved in the
  settings and restored the next time.
- Fixed exposure (`ExposureTime`; 0 = frame interval minus 0.5 ms) and gain: no auto exposure or auto gain.
- **ExposureActive** on a GPIO line (`ExposureActiveLine`, default `Line1`, the Blackfly S opto-isolated output),
  to record every frame on the acquisition clock.
- Frame numbers and timestamps come from the camera (block ID and the camera's nanosecond clock), so dropped
  frames show as gaps.

All camera access happens on the grabbing thread: moves and gain changes are requested at once (and saved), and
applied between frames.

## Build and run

```bash
sudo apt install libaravis-0.8-0        # the library (aravis-tools-cli for arv-tool-0.8)
dotnet build source/AravisPlugins/AravisPlugins.csproj -p:OpenIrisTargetFramework=net10.0 -p:Platform=x64
```

It builds into `bin/net10.0/x64/<Configuration>/Plugins/`. In the web client (OpenIrisHost), set
**EyeTrackerSystem** to `Aravis Single Camera` and **Eye** to the eye the camera sees.

The camera must be reachable without root (a udev rule for its USB vendor ID, e.g. `1e10` for FLIR) and needs
large USB buffers (`usbfs_memory_mb` at least 1000).
