# PeakProxy for PC

PeakProxy is a free, open-source HTTP and SOCKS5 proxy client for Windows.
It runs a local proxy on `127.0.0.1` and forwards traffic through an upstream
proxy server that you configure. It can set the Windows system proxy
automatically and restores your previous setting when you stop.

## Features

- HTTP CONNECT and SOCKS5 upstream proxies
- Optional TLS connection to the upstream proxy
- Username/password authentication (passwords are encrypted on your PC with
  Windows DPAPI and never leave your computer except to your proxy server)
- Unlimited proxy profiles with JSON import/export
  (export excludes passwords unless you explicitly choose to include them)
- Test one profile or test all profiles at once, with latency in milliseconds
- Connection log, elapsed time, upload/download counters
- System tray icon
- Risk warning before starting a plain (non-TLS) proxy

## Download

Download the latest release from the GitHub Releases page of this repository.
No installation is required: extract the ZIP and run `PeakProxy.exe`.
Requires Windows 10 or 11 (.NET Framework 4.x is included with Windows).

Note: PeakProxy is a Windows system-proxy client, not a full VPN tunnel.
Apps that ignore the Windows system proxy will connect directly.

## Privacy

PeakProxy does not collect telemetry and does not send your data anywhere
except through the proxy server you configure. Profiles are stored locally in
`%AppData%\PeakProxy\profiles.json` with passwords encrypted by Windows DPAPI.

## Build from source

Releases are built automatically by GitHub Actions from the source in this
repository (see `.github/workflows/build.yml`). To build locally on Windows,
compile `src/*.cs` with the C# compiler from .NET Framework, referencing
System, System.Core, System.Drawing, System.Windows.Forms,
System.Web.Extensions and System.Security.

## Code signing policy

Free code signing provided by SignPath.io, certificate by SignPath Foundation.

- Only release binaries built automatically from this public repository by
  GitHub Actions are submitted for signing. No locally built binaries are
  signed.
- Team roles: the repository owner is the author, reviewer and approver for
  signing requests.
- Multi-factor authentication is enabled for repository and signing accounts.
- Privacy: PeakProxy collects no personal data; see the Privacy section above.

## License

MIT - see [LICENSE](LICENSE).
