
# تغییرات پایگاه در نسخهٔ دوم

## راه ارتقا و بازگشت
مدل نسخهٔ دوم در `KafeGrowthDbContext` و اسکیمای `v2` افزایشی است. سوابق مهاجرت آن در `v2.__GrowthMigrationsHistory` نگهداری می‌شود و تاریخچهٔ مهاجرت V1 دست‌نخورده می‌ماند. جداول هویت، شعبه، رزرو، خرید و دفتر ریالی V1 منبع معتبر باقی می‌مانند. کلیدهای نسخهٔ دوم مستقل و ابتدا خاموش‌اند. این فاز سرویس صدور پاداش یا پیام را فعال نمی‌کند.

| موجودیت | کلید و نکته | وضعیت |
|---|---|---|
| `v2.FeatureActivations` | کلید یکتا `Feature`، شمارهٔ بازبینی و نسخهٔ سطر برای کنترل هم‌زمانی، شوهدار کردن تغییر با هویت و زمان. ۱۴ پرچم مستقل، تولد خاموش. | مهاجرت اول؛ بررسی می‌شود |
| طرح، سیاست امتیاز، رخداد و هدیه | اعتبار هدیه در دفتر مستقل با منشأ، تاریخ و مصرف؛ اصل شارژ نقدی V1 هیچگاه از مسیر انقضای هدیه دست نمی‌خورد. | برنامه‌ریزی |

پیش از ارتقا `Get-Phase05V1Fingerprint.ps1` چهار اثرانگشت ثبت می‌کند. در کپی ساختگی، بعد از ارتقا، بازگشت و اعمال مجدد باید شمار و اثرانگشت ۴ مجموعه یکسان بمانند. اجرای ارتقا بر پایگاه واقعی جزو این فاز نیست. پس از ورود دادهٔ واقعی V2، عملیات Down به معنی حذف دادهٔ V2 خواهد بود؛ برای آن محیط باید راه بازیابی مشخص و تأیید جدا وجود داشته باشد.


| افزوده | کلید و نکته | شاهد |
|---|---|---|
| `RewardProgram/PolicyVersion`، `RewardPointMovement` و `GiftCredit/Movement` | نسخهٔ سیاست؛ یکتایی برنامه/رخداد/ذی‌نفع؛ منبع و انقضای هدیه جدا؛ کنترل مانده و نسخهٔ سطر | phase05-reward-schema-confirmed.txt |
| `ReferralCode/Attribution` و `MarketerRewardPeriod/Event` | توکن هش‌شده، اولین فروش، یکتایی برنامه/رخداد/ذی‌نفع؛ نبود خودمعرفی در سطح داده | phase05-referral-schema.txt |
| `Advertising*`، `Festival*` و `Coupon*` | تاریخ و شهر، بودجه و نرخ نسخه‌دار؛ قفل و مقایسهٔ اتمی در آزمون رزرو آخرین ظرفیت | phase05-promotion-schema.txt |
| `LocalArea`، `BranchGeoProfile`، `RegionalManagerScope`، `BranchFacility/Media`، `OptionalService*` | رابطهٔ محله و شهر، رسانه بررسی‌شده، سند رضایت همراه با نسخهٔ هزینهٔ خدمت | phase05-venue-schema.txt |


## روابط نسخهٔ افزایشی
```mermaid
erDiagram
    V1_CITY ||--o{ LOCAL_AREA : scopes
    V1_BRANCH ||--o{ BRANCH_MEDIA : owns
    GROWTH_FEATURE ||--o{ GROWTH_OPERATION : controls
    REWARD_PROGRAM ||--o{ REWARD_POLICY : versions
    REWARD_POLICY ||--o{ REWARD_POINT_MOVEMENT : freezes
    REWARD_POLICY ||--o{ GIFT_CREDIT : freezes
    GIFT_CREDIT ||--o{ GIFT_MOVEMENT : changes
    REFERRAL_CODE ||--o{ REFERRAL_ATTRIBUTION : attributes
    MARKETER_PERIOD ||--o{ MARKETER_REWARD_EVENT : limits
    AD_TARIFF ||--o{ AD_FLIGHT : prices
    AD_FLIGHT ||--o{ AD_EVENT : validates
    FESTIVAL ||--o{ FESTIVAL_MEMBERSHIP : includes
    COUPON_CAMPAIGN ||--o{ COUPON_RESERVATION : reserves
    OPTIONAL_SERVICE ||--o{ SERVICE_TERMS : versions
    SERVICE_TERMS ||--o{ SERVICE_SELECTION : snapshots
    CHANNEL_CONSENT ||--o{ DELIVERY_QUEUE : permits
    SUPPORT_THREAD ||--o{ SUPPORT_MESSAGE : holds
    SUPPORT_MESSAGE ||--o{ SUPPORT_ATTACHMENT : protects
```
ارتباط GROWTH_FEATURE با عملیات، قاعدهٔ سرویس فاز ۰۶ است، نه کلید خارجی. V1 همان مالک دادهٔ هویت و مالی می‌ماند. V2 از مرجع تولید رمز یا پرداخت تشکیل نشده و صرفاً داده و قرارداد افزایشی دارد.

| گروه داده | یکتا، تاریخچه، یا حساسیت |
|---|---|
| `ChannelConsents`, `CustomerGrowthPreferences`, `NoticeSubscriptions` | رضایت برحسب کانال، زمان لغو، بازه سکوت اختیاری؛ موقعیت زنده ذخیره نمی‌شود؛ Area مرجع محدود است. |
| `GrowthMessageTemplates`, `GrowthDeliveries` | نسخه منتشرشده یکتا، کلید مشتری/کانال/رخداد یکتا، هزینه قبل از ثبت ارسال صفر. توکن مخاطب در این جدول نگهداری نمی‌شود. |
| `GrowthSupportThreads/Messages/Attachments/Reviews` | متن محافظت‌شده و کلید فایل خصوصی؛ ارزیابی به مشتری همان گفتگو تعلق دارد. رمزنگاری و مجوز خواندن با سرویس فاز بعد است. |
| `GrowthContentRevisions`, `GrowthScheduledReports`, `GrowthRiskObservations` | نسخه یکتا برای دامنه و کلید، ثبت بازبینی و زمان. ارسال و تصمیم‌گیری خودکار تعریف نشده است. |
| `DailyBranchActivity`, `DailyDeliveryCosts` | نمای فقط‌خواندنیِ شمار رزرو و هزینهٔ تأییدشدهٔ ارسال، برحسب شعبه/کانال و روز UTC؛ بدون شناسه مشتری. اعمال اجازهٔ منطقه و نمایش شمسی با رابط و سرویس. |

## اجرای آزمایشی V2
۱. گیت ۰۴ را بررسی کن. ۲. از روی ساختگی، اثرانگشت و پشتیبان تهیه کن. ۳. تنها با `KAFE2_V2_LOCALDB` که مطابق نام آزمایشی است مهاجرت EF مستقل را اجرا کن. ۴. جداول و نماهای V2 را کنترل کن، سپس روی کپی به نسخهٔ صفر V2 برگرد و دوباره اعمال کن. ۵. چهار اثرانگشت، صفر بودن تراز و خاموش بودن تولد را مقایسه کن. `Test-Phase05FullUpgrade.ps1` کار را روی کپی و نصب تازه خودکار می‌کند. فایل `help` و اتصال اصلی نباید تغییر کنند.
