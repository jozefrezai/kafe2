# اجرای کنترل‌شده migration مرحله آزمایشی — آماده، اجرا نشده

ابزار `tests/Kafe2.StageMigrationApply` با source SHA `bd0c310b7db456e7a99f92abe35b2333d65b56da` و Microsoft.Data.SqlClient 6.1.8 (همان نسخهٔ بسته Web) ساخته شد؛ Release صفر خطا/هشدار. کاربر هنوز درباره اجازه شروع staging با آزمون native Chrome باز پاسخ نداده است؛ **هیچ دستور preflight واقعی یا apply اجرا نشود مگر پس از تأیید مستقل کاربر، هویت سایت/DB آزمایشی و دسترسی امن.**

حالت‌های آزموده فقط آفلاین:
- `--self-test`: ۱۸/۱۸ گارد اتصال، TLS، جلوگیری از هدف تولید/نام غلط، کاتالوگ قدیمی نامطمئن، کاربر نادرست، failover، گواهی نامعتبر و retry/pooling.
- `--validate-plan artifacts/stage-migrations-fixed-e49c8670`: ۷۳ batch، ۷۰ شناسهٔ migration، بستهٔ Web e49c867 و هش‌های پین‌شدهٔ manifest/plan/SQL و همه fragmentها PASS.
- `--preflight` بدون اطلاعات stage با exit=4 قبل از اتصال PASS؛ plan تغییر یافته exit=3؛ حالت `--apply-reviewed` با اتصال **مصنوعی** ولی بدون اجازه و backup با exit=5 قبل از هر اتصال PASS. حالت SQL واقعی هرگز فراخوانی نشد.

در آینده فقط برای پایگاه تازه و مجزای stage (نه دیتابیس موجود یا تولید) و با اطلاعات تأییدشدهٔ داشبورد. رشته اتصال از فضای امن و نه چت/گزارش/مخزن، آدرس عمومی TLS، کاتالوگ دقیق، حساب مجاز DDL موقتی. `--preflight` هویت DB و login و DDL و صفر بودن اشیای کاربر را فقط متادیتا می‌خواند. `--apply-reviewed` نیازمند تأیید صریح جداگانهٔ عملیات و backup است؛ پس از تکرار همین preflight، یک اتصال bounded و بدون retry استفاده می‌کند؛ SET XACT_ABORT ON و lock timeout محدود، فقط batchهای پین‌شدهٔ اصلاح‌شده (بدون GO)، تطبیق هویت قبل هر عمل، XACT_STATE/@@TRANCOUNT پیش و پس، تطبیق تاریخچه دقیق بعد از هر batch. در خطا فوراً توقف؛ commitهای قبلی ممکن است باقی بمانند، retry یا بازیابی خودکار ممنوع. هیچ CREATE/DROP DATABASE یا ایجاد marker/seed/فعال‌سازی پنل صورت نمی‌گیرد. actual SQL semantics، مجوز provider و عملکرد واقعی loader هنوز تست نشده است.

[نوع XACT_STATE در Microsoft Learn](https://learn.microsoft.com/en-us/sql/t-sql/functions/xact-state-transact-sql?view=sql-server-ver17) smallint است؛ در پرس‌وجوی runner صریحاً به int تبدیل شده تا خواندن نوع اشتباه، اجرای stage را به خطا نیندازد. [Import مانستر](https://help.monsterasp.net/databases/mssql/import-sql-file) ممکن است پس از خطا ادامه دهد؛ runner کنترل‌شده جایگزین امن‌تر است، ولی بدون اتصال و تأیید واقعی آمادهٔ اجرا تلقی نشود.

بستهٔ SQL خام نامعتبر است؛ فقط نسخه اصلاح‌شده parser-verified و manifest companion با هش قطعی. حساب DDL باید پس از مرحله بسته شود؛ حساب runtime کم‌مجوز مجزا و marker فقط پس از اثبات schema و دادهٔ مصنوعی. هیچ SQL واقعی، تغییر main یا انتشار رخ نداده است؛ ۸۲ SQL هنوز اجرا نشده‌اند.