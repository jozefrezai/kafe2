# Permanent unarmed initial organization action tests

Run in the unarmed source-only package, not the live provider. The Evidence and Routes console projects are deterministic local test harnesses with synthetic bearer values, ephemeral protected evidence, and no DB connection permitted. Their explicit assertion that source activation pins are blank is intentional for the unarmed delivery; after an independently approved real pin-binding stage, update only this package-specific assertion to reflect that separate authorized build, never weaken denial or SQL-opening guards.

From repository root:

```text
dotnet run -c Release --project tests/Kafe2.Step03InitialActionEvidence
dotnet run -c Release --project tests/Kafe2.Step03InitialActionRoutes -- src/Kafe2.Web
dotnet run -c Release --project tests/Kafe2.Step03InitialActionRender -- initial src/Kafe2.Web 19443
```

The render-only harness listens HTTPS loopback (port argument), denies all organization API and SQL/auth services, and serves exact `/admin/login`, `/marketer/login`, `/owner/login` HTML. In isolated local tests capture these three pages respectively as `admin-login.html`, `marketer-login.html`, `owner-login.html` in a temporary directory, using the harness's synthetic self-signed certificate only. Stop the harness when finished. Set `KAFE2_INITIAL_HTML_DIR` to that directory. Optionally set `KAFE2_BROWSER_ARTIFACTS` to a test output directory, then run `python tests/Kafe2.Step03InitialActionRoutes/loopback-browser.py` using Python Playwright 1.62.0 with WebKit26.5, aiohttp 3.14.5 and OpenSSL installed. The fixture creates a separate local synthetic HTTPS server with a temporary certificate and all nonloopback requests denied. Actual wire HTTP cookies belong only to synthetic test accounts; no actual authorization or SQL. Never point any test to the hosted site. WebKit is not a real Safari device.
