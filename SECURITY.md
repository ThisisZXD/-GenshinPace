# Security Policy

## Scope

This repository is a user-mode Windows performance tool that injects into a game process. We do not provide anti-cheat bypass, memory hiding, or account-safety guarantees. See `docs/ANTI_CHEAT_AND_SAFETY.md`.

## Reporting

If you find a security issue in the tool itself (for example command injection in the shell, unsafe file handling, unintended network access, supply-chain issue in the build script), please open a private security advisory or contact the maintainer rather than posting exploit details publicly.

Please do not submit requests for:
- anti-cheat evasion or detection bypass;
- kernel driver exploitation;
- credential/account/device-ban bypass;
- hidden persistence or malware-like behavior.

## Build verification

Always verify release artifacts against `SHA256SUMS.txt` and, when possible, rebuild from source with the pinned toolchain described in `docs/BUILD_AND_REPRODUCIBILITY.md`.
