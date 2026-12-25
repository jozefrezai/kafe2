# Permanent complete public appearance receipt validation

This test is local and synthetic. No accounts, private settings, SQL, provider, or production endpoints are accessed. It runs the exact product `ui13-brand.js` in a minimal role document and intercepts all traffic. It verifies all four roles, every consumed appearance field before mutation, invalid/missing/array values, failed response, stale reply and role-change denial, valid reset and entire prior appearance retention. This does not establish real role save/reload or native tab acceptance.

From repository root, render forty synthetic stored settings through the **actual compiled server View** and use them in the browser fixture:

```text
dotnet run -c Release --project tests/Kafe2.Step04AppearanceBrand/Kafe2.AppearanceViewProbe.csproj > compiled-view.json
```

Set `KAFE2_APPEARANCE_VIEW_JSON` to that derived nonsecret JSON file, and optionally `KAFE2_BROWSER_ARTIFACTS` and `KAFE2_CHROMIUM_PATH` to an isolated test output folder and verified Chromium executable. Run:

```text
python tests/Kafe2.Step04AppearanceBrand/public-brand-atomic.py chromium
python tests/Kafe2.Step04AppearanceBrand/public-brand-atomic.py webkit
```

Python Playwright 1.62.0, actual engine/version reported; WebKit is not a real Safari device, Chromium is not branded Chrome/Edge. The optional JSON is required for the exact compiled View coverage, otherwise malformed synthetic receipt fixtures only run. All traffic remains locally intercepted; no external provider or real auth. The probe reflects the private View for exact server serialization, not live settings read.

WebKit request interception cannot synthesize a redirect response (fixture limitation). The separate `public-brand-redirect.py chromium|webkit` fixture uses an actual isolated synthetic loopback HTTPS server, ephemeral test-only certificate and the same compiled View JSON to verify HTTP redirect refusal. On WebKit, an expected blocked-fetch browser network error may be surfaced; the test independently asserts old appearance intact, two appearance requests and **zero** hits to redirect target, and rejects unrelated errors. No external traffic or actual authentication.
