# Phase 03 checkpoint (not final)

This working matrix is not the phase gate. A supporting check is not a full acceptance decision.

| Criterion | Verified in local sandbox | Still to check |
|---|---|---|
| P03-01 | Persian local font, right-to-left layout, theme switching and keyboard navigation. | Field-level error announcement and contrast on final build. |
| P03-02 | Edge-to-edge desktop and mobile map; seven widths; synchronized cards and pins; zoom and drag; bounded pedestrian routes; area fallback. Evidence: phase03-map-first-redesign.txt, phase03-bushehr-local-routing.txt. | Physical pinch gesture not tested. No production service enabled. |
| P03-03 | Public menu/capacity, sample OTP, retained selection, profile/devices, favorites, credit and preorder receipts. Evidence: phase03-install-and-redesign-checkout.txt, phase03-profile-device-http.txt. | Confirm consolidated view covers visible pricing and terms consistently. |
| P03-04 | Transfer, move, QR/PIN, on-my-way, buyer-only on-site increase, invoice/dispute, rating privacy, cancellation/refund, tickets and wallet. | Check latest integrated visual controls against examples. |
| P03-05 | Owner menu draft/publication, price and hours, tables, occupancy, arrival and invoice, settlement visibility. | Pending wider final review. Populated queue row verified with matched synthetic proof; final invoice action hidden in browser. |
| P03-06 | Role scoping, approval, disputes/refunds, tiered commission and integration settings scoped to sandbox. | Check manager rules and connection test UI against the full written requirement; do not activate live providers. |
| P03-07 | Manifest and PNG assets, optional-install guide, public-only cache, offline shell; controlled update in simulation. | User-approved browser update verified on loopback; native app installation not run. |
| T03-01 | Seven dimensions checked after the homepage change; mobile credit receipt and desktop preorder tested. | Final dark/light contrast and validation sweep, including role forms. |
| T03-02 | Complete earlier multi-role sample registration/approval/reservation/invoice, plus newer customer checkout on map-first layout. | Repeat full sequence on one final consolidated build. |
| T03-03 | Prior browser location refusal/offline plus isolated gateway unavailable/unknown/manual exit; no API/receipt precache. | Repeat final failure checks with the latest public shell. |

Phase 03 remains open. Phase 04 must not begin before the verified final report.
## Checkout checkpoint (14 Dec 2026)
- P03-03: verified retained choice after sign-in, keyboard focus returned to checkout, server-confirmed time/minimum/cancellation terms and totals before confirmation, both credit and preorder through receipts.
- T03-01 partial: checkout terms and RTL fit all seven target widths. Final contrast and captures for the other role panels remain open.
- T03-03 partial: browser showed uncertain payment as unconfirmed, subsequently processed simulation, and signed out; repeat remaining offline, denied-location, capacity and decline checks on the final consolidated release.
- Evidence: Evidence/phase03-checkout-terms-final.txt. Phase 03 open; phase 04 not started.

## Failure-path checkpoint
- T03-03: latest v9 real-browser offline fallback, denied location/manual area, no capacity, rejected and unknown simulated payment, return/logout, and no receipt reuse verified. Offline cut isolated to a separate local fixture. No live gateway test. Evidence: Evidence/phase03-failure-acceptance-latest.txt.
- Phase 03 remains open pending final T03-01 and T03-02 evidence and gate review.

## Role layout / contrast checkpoint
- P03-01 and T03-01: shared persisted automatic/light/dark modes; fixed low-contrast focus rings. Seven widths and all three staff roles checked without horizontal overflow, including 21 checks in dark mode. Persian linked form error and keyboard were verified. Evidence: Evidence/phase03-role-theme-and-contrast.txt.
- Real-browser screenshots were reviewed during the pass but have not been exported to the mandatory screenshot directory. Final consolidated multi-role flow remains open.

## Consolidated role and screenshots checkpoint
- P03-05: confirmed and arrived bookings, closures and walk-ins now use visible labels and distinct accessible color chips in addition to the prior owner workflow.
- T03-01: screenshots captured in docs/Screenshots/V1 and documented by role/browser/size. Current contrast and width evidence remains phase03-role-theme-and-contrast.txt.
- T03-02: integrated real-browser role workflow confirmed on isolated fresh release; actual branch creation, owner acceptance, manager publication, purchase, admission, invoice and customer approval. Supplementary role access and replay tests passed. Evidence: Evidence/phase03-role-flow-final.txt.
- T03-03: latest known evidence covers decline, ambiguous response and browser transport loss. A separate verified case of loss of only the payment provider is still needed before the formal gate.

به‌روزرسانی نهایی: قطع مستقل درگاه آزمایشی و بازیابی تأیید شد. مرجع جاری PASS فایل PHASE-03.json است؛ یادداشت‌های قبلی جدول صرفاً تاریخچه‌اند.
