# قرارداد KAFE2 نسخهٔ ۱

پایه: `/api/v1/` | [مشخصات ریز تمام درخواست‌ها، پاسخ‌ها، DTOها و پارامترها](openapi.json).
الزام‌آور بودن این قرارداد برای کلاینت به معنی فعال شدن مسیر نیست. وضعیت و محیط در `x-kafe2-status` و `x-kafe2-environment` آمده‌اند.

## فهرست عملیات

| قابلیت | روش و مسیر نسبی | وضعیت | سطح دسترسی | بدنهٔ درخواست ← پاسخ |
|---|---|---|---|---|
| Cities | `GET /cities` | Implemented | `public` | — → CityList |
| Cafes | `GET /cafes` | Implemented | `public` | — → OfferList |
| Restaurants | `GET /restaurants` | Implemented | `public` | — → OfferList |
| Search | `GET /search` | Implemented | `public` | — → OfferList |
| Search | `POST /search/purchase-guidance` | Implemented (فقط لوکال) | `public` | PurchaseGuidanceInput → PurchaseGuidanceResult |
| Branches | `GET /branches/{branchId}` | Implemented | `public` | — → Branch |
| Menus | `GET /branches/{branchId}/menu` | Implemented | `public` | — → MenuVariantList |
| Maps | `GET /maps` | Implemented | `public` | — → Maps |
| Availability | `GET /branches/{branchId}/availability` | Implemented | `public` | — → Availability |
| Authentication | `POST /auth/otp/start` | Planned | `pre-auth` | OtpStart → OtpChallenge |
| Authentication | `POST /auth/otp/verify` | Planned | `pre-auth` | OtpVerify → Session |
| Authentication | `POST /auth/messenger/{provider}/exchange` | Planned | `pre-auth` | MessengerExchange → Session |
| Authentication | `POST /me/linked-accounts/{provider}/challenge` | Planned | `customer:link` | — → LinkChallenge |
| Authentication | `POST /me/linked-accounts/{provider}` | Planned | `customer:link` | MessengerLink → IdentityLink |
| Authentication | `DELETE /me/linked-accounts/{provider}` | Planned | `customer:link` | — → — |
| Authentication | `DELETE /auth/session` | Planned | `customer` | — → — |
| Customer Profile | `GET /me` | Planned | `customer` | — → Profile |
| Customer Profile | `PATCH /me` | Planned | `customer` | ProfilePatch → Profile |
| Discounts | `GET /branches/{branchId}/discounts/{offerId}` | Planned | `public` | — → Discount |
| Tables | `GET /branches/{branchId}/tables` | Planned | `staff:branch:tables:read` | — → TableList |
| Reservations | `POST /reservations` | Planned | `customer` | HoldRequest → Reservation |
| Reservations | `GET /reservations/{reservationId}` | Planned | `customer:owns-reservation` | — → Reservation |
| Reservations | `POST /reservations/{reservationId}/cancel` | Planned | `customer:owns-reservation` | — → Reservation |
| Orders | `GET /orders` | Planned | `customer` | — → OrderPage |
| Orders | `POST /orders` | Planned | `customer` | CreateOrder → Order |
| Orders | `GET /orders/{orderId}` | Planned | `customer:owns-order` | — → Order |
| Payments | `POST /payments` | Planned | `customer:owns-order` | CreatePayment → Payment |
| Payments | `GET /payments/{paymentId}` | Planned | `customer:owns-payment` | — → Payment |
| Wallet | `GET /me/wallet` | Planned | `customer` | — → Wallet |
| Wallet | `GET /me/wallet/entries` | Planned | `customer` | — → WalletEntryPage |
| Notifications | `GET /me/notifications` | Planned | `customer` | — → NotificationPage |
| Notifications | `PUT /me/notifications/{notificationId}/read` | Planned | `customer:owns-notification` | — → — |
| Favorites | `GET /me/favorites` | Planned | `customer` | — → FavoritePage |
| Favorites | `PUT /me/favorites/{branchId}` | Planned | `customer` | — → Favorite |
| Favorites | `DELETE /me/favorites/{branchId}` | Planned | `customer` | — → — |
| Ratings | `GET /branches/{branchId}/rating` | Implemented (فقط محلی) | `public` | — → PublicRating |
| Ratings | `POST /ratings` | Planned | `customer:owns-reservation` | RatingRequest → Rating |
| Support | `GET /me/support/tickets` | Planned | `customer` | — → TicketPage |
| Support | `POST /me/support/tickets` | Planned | `customer` | TicketStart → Ticket |
| Support | `POST /me/support/tickets/{ticketId}/messages` | Planned | `customer:owns-ticket` | TicketMessage → — |
| QR Check-in | `GET /reservations/{reservationId}/check-in-code` | Planned | `customer:owns-reservation` | — → VisitCredential |
| QR Check-in | `POST /staff/check-ins` | Planned | `staff:branch:checkin` | CheckInRequest → CheckIn |

## قواعد مشترک

- **عمومی** فقط خواندن اطلاعات منتشرشده است و حساب مشتری، شناسهٔ کارمند، مدارک و موجودی خصوصی را نشان نمی‌دهد. **پیش‌ازورود** فقط آغاز/تأیید هویت و اعتبارسنجی پیام‌رسان است؛ در انتشار باید نرخ درخواست، زمان اعتبار و رفتار خطای بدون افشای حساب کنترل شوند.
- **مشتری** فقط از هویت توکن مرکزی خودش استفاده می‌کند. مجوزهای دارای پسوند `owns-*` باید مالکیت همان منبع را در سرور احراز کنند؛ مقایسهٔ رشتهٔ ورودی با ادعای کلاینت کافی نیست. **اپراتور شعبه** نیازمند نشست کارکنان و مجوز محدود همان شعبه است؛ مشتری به صرف داشتن QR حق پذیرش ایجاد نمی‌کند. برای منابع غیرمجاز، `404` به جای افشای وجود داده مجاز است.
- **ريال/زمان:** مبالغ `Rial` عدد صحیح ریال‌اند. درصد تخفیف در واحد صدم درصد است: ۲۰۰۰ یعنی ۲۰٪. ساعت نمایش از timeZone شهر به دست می‌آید؛ زمان رزرو در API همراه با آفست یا UTC است. برای مبلغ، کارمزد، کیف، نقش، کافه، موجودی و وضعیت پرداخت، مرجع نهایی سرور است.
- **تکرار امن:** کلید `Idempotency-Key` برای درخواست‌های مشخص‌شده ضروری است. سرور آن را با عملیات، هویت و خلاصهٔ بدنهٔ معتبر ثبت می‌کند. تکرار همان درخواست همان نتیجه را برمی‌گرداند؛ استفادهٔ مجدد با دادهٔ متفاوت `409 idempotency_conflict` است. این الزام برای عملیات‌های Planned مستند شده و هنوز اجرایی نیست.
- **خطا:** `400 invalid_request`؛ `401 unauthenticated`؛ `403 forbidden`؛ `404 not_found`؛ `409 conflict/idempotency_conflict`؛ `422` برای قواعدی مثل ظرفیت یا جست‌وجوی بیش‌ازحد گسترده؛ `429 rate_limited`؛ `503 catalog_unavailable` در بخش خواندنی. فقط مقدار code برای جریان خودکار تفسیر شود.
- **عدم تغییر ناسازگار:** نام فیلد، واحد، نوع، کد موفقیت، معنی وضعیت، حد اعتبارسنجی، هویت و مجوز و نحوهٔ تکرار حذف یا عوض نمی‌شوند. در صورت نیاز نسخهٔ بعدی و راهنمای مهاجرت، دورهٔ پذیرش هم‌زمان و تاریخ حذف ثبت شود. تغییر افزایشی هم نیازمند بررسی سند و مصرف‌کننده است؛ آزمون خط پایه محافظه‌کارانه است و هر تغییر در عملیات فعال را برای بررسی متوقف می‌کند.

## افزوده‌های برنامه‌ریزی‌شده نسخه ۱
- GET و PUT `/me/location-consent`: خواندن و ثبت رضایت حساب جاری. فعال‌کردن نیاز به نسخه سیاست و وضعیت تازه دارد؛ لغو از صفحه قدیمی معتبر است. مختصات وارد قرارداد نمی‌شوند.
- GET `/me/restaurant-invitations`: فهرست حداکثر ۳۰ دعوت معتبر برای همان نشست مرکزی.
- POST `/me/restaurant-invitations/{invitationId}/accept`: آغاز خرید اعتباری روی همان رزرو نگه‌داشته‌شده. کلاینت شناسه پیشنهاد و اعتبار مدنظر را می‌فرستد؛ مبلغ پرداخت و سهم درگاه از سرور برمی‌گردد. دعوت متعلق به حساب دیگر قابل تشخیص نیست. تکرار همان درخواست همان پرداخت را برمی‌گرداند.
- وضعیت هر چهار عمل Planned است. آزمون سازگاری OpenAPI تأیید کرد که هشت مسیر فعال بدون تغییر مانده‌اند.


### راهنمای خرید فارسی (بدون نشست، فقط پیش‌نمایش لوکال)
`POST /api/v1/search/purchase-guidance` پنج فیلد دارد: `phrase` (حداکثر ۱۲۰ نویسه)، `cityId`، `localDate` (میلادی)، `startsUtc` (با افست صفر) و `preferredCreditRial` (ریال صحیح بین ۱ و یک میلیارد). بدنه JSON حداکثر ۱۵۳۶ بایت است؛ پارامتر URL، فیلد تکراری یا اضافی پذیرفته نمی‌شود. نتیجه `options`، `clarify` یا `nothing_verified` و حداکثر شش پیشنهاد عمومی دارد. قیمت از تخفیف ثبت‌شده و ظرفیت از جدول وقت و میز می‌آید؛ قیمت تخمینی فاکتور نیست و هیچ رزرو، نشست، سفارش یا پرداختی ساخته نمی‌شود. پاسخ کش نمی‌شود؛ ۴۰۰ ورودی نامعتبر، ۴۰۳ محیط نامجاز، ۴۲۹ مشغول است (دوباره‌کوشی پس از ۲ ثانیه) و ۵۰۳ خطای موقت داده است. هیچ مدل یا سرویس بیرونی صدا زده نمی‌شود. سرور عمومی و مینی‌اپ‌ها هنوز به این مسیر دسترسی ندارند.

