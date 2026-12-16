# KAFE2 - isolated Google Maps prototype

This is a private loopback-only prototype, not the live application. The original KAFE2 map layout is included, but there is no database, sign-in, customer data, payment, or merchant listing.

1. On a computer in an eligible region, obtain your own free **Maps Demo Key** with your own personal Google account: https://developers.google.com/maps/demo-key. Eligibility is decided by Google based on the actual connection and account region. Do not send your key or login details to anyone. No billing setup is needed for the Demo Key. Do not use this prototype as a production site.
2. On Windows, extract the ZIP, open PowerShell in this folder and run: `.Start-MapDemo.ps1`
   - Node.js must be installed: https://nodejs.org/
   - If you are not eligible or do not have a key, press Enter to launch the fallback-only demonstration. If eligible, type YES and enter the key in the local masked prompt; it is not saved to files.
3. Open http://127.0.0.1:5517/ on the same computer. A ready Google map replaces the background; the local Bushehr map remains the fallback if Google is unavailable. The search panel in this prototype contains no businesses. Close the terminal to stop it.
4. Other systems with Node.js can run `node server.cjs`. For an eligible prototype, give the Node process the environment variables KAFE2_GOOGLE_DEMO_KEY and KAFE2_GOOGLE_DEMO_ELIGIBLE=yes without putting the key in a shared file, terminal history or chat. No address outside loopback is bound.

Map data and font attribution: see BUSHEHR-LOCAL-MAP.md and web/fonts/OFL-Vazirmatn.txt. The data extract is supplied in web/maps.