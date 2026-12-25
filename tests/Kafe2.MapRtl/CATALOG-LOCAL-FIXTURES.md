# Local normal catalog regression fixtures

These two permanent Playwright Python fixtures run on the exact source `wwwroot` with intercepted **synthetic public catalog** responses. They do not authenticate, access SQL, contact map providers, purchase, or deploy. The schematic map is deliberately stubbed; passing them cannot establish actual tile/RTL-provider or internal-browser acceptance.

Install the project's test runner environment with Python 3 and Playwright. Use an enabled local browser engine installed by Playwright, or a separately verified Chromium binary. Run from the repository root:

```text
python tests/Kafe2.MapRtl/catalog-local-menu-fixture.py chromium
python tests/Kafe2.MapRtl/catalog-local-scroll-fixture.py chromium
python tests/Kafe2.MapRtl/catalog-local-menu-fixture.py webkit
python tests/Kafe2.MapRtl/catalog-local-scroll-fixture.py webkit
```

Optional `KAFE2_CHROMIUM_PATH` points to a verified executable and `KAFE2_BROWSER_ARTIFACTS` to a writable test output directory; otherwise Playwright browser selection and a temporary directory are used. Standard Playwright launch only. No live browser sign-in or production URL. Record actual engine/version; WebKit is not a real Safari device and Chromium is not branded Chrome/Edge. The scroll fixture exercises all five required viewport sizes and both themes; menu fixture exercises mobile and desktop states. All requests are intercepted and external requests/errors are test failures.
