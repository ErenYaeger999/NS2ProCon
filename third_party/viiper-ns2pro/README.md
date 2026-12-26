# Nintendo motion backend

NS2ProCon uses a separate VIIPER process for virtual USB. This directory
contains modifications to [hbashton/VIIPER v0.1.9-rc4.6.6](https://github.com/hbashton/VIIPER/tree/b78e31e93e84b4cb7c4b4c15b8aace10749106d2).
The patch and Go sources here are licensed under GPL-3.0-or-later, see LICENSE.txt.

Modified for NS2ProCon on 2026-12-26. The Nintendo device now encodes
accelerometer data and packed orientation in report 0x09 when the IMU is
enabled. HID IN runs at 4 ms. Report 0x05 and the feeder protocol are retained.
The connector continues to run the upstream build for PlayStation output.

Build with Windows x64, Git, PowerShell and Go 1.26.12. Run
`scripts/build-motion-backend.ps1 -OutputDirectory artifacts/motion/MotionBackend`.
For offline builds use a local checkout at .tools/viiper-src and a populated
Go module cache. The output includes the modified source with vendored
dependencies. Extract source.zip to an empty directory and run rebuild.ps1
there to reproduce viiper.exe without downloading dependencies.
