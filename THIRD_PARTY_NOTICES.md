# Third-Party Notices

GenshinPace is licensed under the MIT License (see `LICENSE`). It includes or adapts the following third-party work. All trademarks belong to their respective owners.

## MinHook

- Location: `third_party/minhook/`
- License: BSD 2-Clause
- Copyright: Copyright (C) 2009-2017 Tsuda Kageyu
- Upstream: <https://github.com/TsudaKageyu/minhook>
- Full license text: `third_party/minhook/LICENSE.txt` and `LICENSES/minhook-BSD-2-Clause.txt`
- Authors list: `third_party/minhook/AUTHORS.txt`

MinHook is vendored as source and compiled into `GenshinPace.dll` by `build.ps1`.

## 34736384/genshin-fps-unlock

- Project: <https://github.com/34736384/genshin-fps-unlock> (`netcore` branch)
- License: MIT License, Copyright (c) 2021-Present 34736384
- License copy: `LICENSES/genshin-fps-unlock-MIT.txt`
- Adapted parts:
  - Frame-rate field discovery: scanning the `il2cpp` section for the pattern `B9 3C 00 00 00 E8`, following the E8/E9 chain and validating the writable field pointer.
  - `WH_GETMESSAGE` + `PostThreadMessage(WM_NULL)` window-hook injection approach and the launcher readiness handshake idea.
- These parts were rewritten/reimplemented for GenshinPace; the upstream MIT copyright and permission notice are retained here and in `LICENSES/`.

## Trademarks

- Genshin Impact / 原神 and related names are trademarks of miHoYo / HoYoverse. This project is not affiliated with, endorsed by, or authorized by miHoYo / HoYoverse.
- RivaTuner Statistics Server / MSI Afterburner are trademarks of their respective owners. This project is not affiliated with them.
