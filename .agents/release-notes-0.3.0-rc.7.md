# PTK 0.3.0-rc.7

This prerelease fixes a startup delay that could prevent new Claude Code
sessions from connecting within the default 30-second timeout. Users can
upgrade with the usual PowerShell installer.

```powershell
./scripts/install.ps1 -FromRelease
```

PTK now journals call metadata only. It records the tool, session, timing and
outcome without archiving the submitted script, caller response or captured
output. The server ignores the old `audit/evidence` directory at startup and
during calls. Upgrade preserves the contents of that directory. Session output
recovery through `ptk_output` still works.

The release includes native packages for Windows x64 and arm64, Linux x64
and arm64, and macOS arm64, plus the installer bundle and SHA-256 checksums.

The packages were built from commit `17169ed0`. [CI](https://github.com/AlsoBeltrix/PowerShell-Token-Killer/actions/runs/46906174304) · [Native builds](https://github.com/AlsoBeltrix/PowerShell-Token-Killer/actions/runs/46906216516) · [Downloaded-package verification](https://github.com/AlsoBeltrix/PowerShell-Token-Killer/actions/runs/46908062243)
