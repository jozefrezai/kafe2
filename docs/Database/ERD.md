# نمای رابطه‌ها
این نمودار خلاصه است؛ Snapshot مهاجرت InitialV1 مرجع کل روابط است.
```mermaid
erDiagram
  City ||--o{ Branch : contains
  Business ||--o{ Branch : operates
  Branch ||--o| BranchVerification : verifies
  Branch ||--o{ SeatResource : owns
  SeatResource ||--o{ Booking : allocates
  Branch ||--o{ MenuCategory : groups
  MenuCategory ||--o{ MenuItem : includes
  MenuItem ||--o{ MenuVariant : offers
  MenuVariant ||--o{ MenuVariantPrice : versions
  Branch ||--o{ BranchOffer : publishes
  Branch ||--o{ CommissionSchedule : versions
  CommissionSchedule ||--o{ CommissionTier : defines
  Booking ||--o| Purchase : purchases
  Booking ||--o| Visit : records
  Visit ||--o| VisitRating : rates
  Purchase ||--o{ PurchasePayment : funds
  PurchasePayment ||--o{ GatewayAttempt : tracks
  PurchasePayment ||--o| WalletHold : reserves
  Purchase ||--o{ PurchaseInvoice : versions
  Purchase ||--o{ LedgerDocument : posts
  LedgerDocument ||--o{ LedgerEntry : balances
  LedgerAccount ||--o{ LedgerEntry : carries
```
