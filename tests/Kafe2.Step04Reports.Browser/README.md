# Step 04-C Windows Chrome regression

Runs the actual web application's manager routes through an in-process ASP.NET
TestServer and installed Google Chrome. The browser sends no request to a
network server: Playwright routes its fixture origin to TestServer and aborts
other origins. This is **not** acceptance in the Codex in-app browser and does
not install a certificate or suppress a browser security warning.

Prerequisites: Windows, the repository's .NET SDK, SQL Server LocalDB
`MSSQLLocalDB`, Node.js 20+, and installed Chrome. Start from the repository root
in a fresh shell with no `KAFE2_*` environment overrides. Install the pinned
JavaScript dependency (no browser download) and run:

```powershell
$test = 'tests/Kafe2.Step04Reports.Browser'
npm ci --prefix $test --ignore-scripts --no-audit --no-fund
$out = 'artifacts/ui13-step04c-browser-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
dotnet run --project $test -c Release -- --output $out
```

The runner creates a uniquely named, initially nonexistent synthetic LocalDB.
It drops that database in its cleanup block, and verifies removal. The fresh
output directory contains source SHA-256 values and screenshots for both
permission scopes at 390 and 1366 CSS pixels, plus both chart themes.
No real accounts, external provider calls, or local certificate changes are used.
