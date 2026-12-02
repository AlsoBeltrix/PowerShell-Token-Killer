# Published release 0.3.0-rc.7

The owner requested a published release for the metadata-only audit change
so an unpinned `scripts/install.ps1 -FromRelease` can deliver it.
The public prerelease and its tag point to
`17169ed0904f1ba1bba34d29dc5b85c033cb7a14`. GitHub recorded publication
on 2026-12-02 at 15:01:35 UTC. [Release](https://github.com/AlsoBeltrix/PowerShell-Token-Killer/releases/tag/v0.3.0-rc.7)

- All three CI jobs passed. The local Windows server suite passed 1,280
  tests, Pester passed 136 with one skip, the registration handshake and
  build identity proof passed, and the dependency scan reported zero
  vulnerable packages. [CI](https://github.com/AlsoBeltrix/PowerShell-Token-Killer/actions/runs/46906174304)
- All five native builds passed. The draft contained five platform
  archives, the installer bundle and `SHA256SUMS`. [Release build](https://github.com/AlsoBeltrix/PowerShell-Token-Killer/actions/runs/46906216516)
- The downloaded inventory and all five native installation and runtime
  checks passed before publication. [Downloaded release verification](https://github.com/AlsoBeltrix/PowerShell-Token-Killer/actions/runs/46908062243)
- After publication the installed rc.6 `install.ps1 -FromRelease` selected
  rc.7 without a version pin on Windows x64. An isolated profile received
  the checksum-verified package and passed the staged and installed
  handshakes. Claude connected to the installed rc.7 over stdio in 3.788 s
  with its default timeout and 2,048 pre-existing synthetic payloads.
  The fixture files were counted after the run and the disposable install
  was removed.
