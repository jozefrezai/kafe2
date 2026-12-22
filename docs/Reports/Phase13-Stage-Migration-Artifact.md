# بستهٔ آفلاین migration برای مانستر آزمایشی — ۱ دی ۱۴۰۵، حدود ۱۰:۵۵ تهران

از ذخیرهٔ خصوصی بستهٔ stage-bound با SHA256 `6120b2b283d27271ba26516da39eee8ff120cb464468c20450c394a9f7a1de31` دقیقاً ۳۲٬۶۱۹٬۰۲۰ بایت و ۲۶۱ فایل بازیابی شد. نشانگر stage، هش build `e49c86712279a2f797e5851998ea2547cc742455` و DLL Web `cb332405d2300a26807a7f23c2eee88ec65a9e20d41af79c17ffd3ac1676f5c3` تأیید شد. هیچ فایل روی مانستر منتقل نشد.

ابزار `tests/Kafe2.StageMigrationScripts/Program.cs` (پیش‌نویس تست‌فقط `dc36ffb70f263af062736929cf4b89392f102c0e`) با مراجع مستقیم به اسمبلی‌های دقیق همین بسته ساخته شد؛ Release صفر خطا/هشدار. حالت `--export-offline artifacts/stage-migrations-e49c8670` سه فایل SQL idempotent را بدون باز کردن اتصال SQL تولید کرد. SHA256 اسمبلی Infra دقیق `f1660c7a491f26f892d51ca2844efbe1fe02f2d6635b5566a4a0997c57e0dc6a`.

| فایل | تغییر | بایت | SHA256 |
|---|---:|---:|---|
| 01-V1.sql | 38 | 113515 | be043b5ba213d597b67b8553450169cbe913b138b6793b49096ada48faf8fa60 |
| 02-V2.sql | 19 | 92828 | 71b878d7da7ffae016b221779c56ee98fef55118dbef1fec626bb7f732af569a |
| 03-V3.sql | 13 | 55779 | 18f23496d2a48e1f483a6a15243e115990599c0a23fafc4babd4c3461e767803 |

هش هر فایل دقیقاً با تولید قبلی یکسان است. گاردهای رد خروجی موجود، رد مسیر بیرون از artifacts و رد تنظیم SQL ارث‌بری‌شده PASS شدند. اسکن آفلاین CREATE/ALTER/DROP DATABASE، USE هدف و :CONNECT و هدف dummy را پیدا نکرد؛ نشانگرهای heuristic DROP TABLE/DROP COLUMN/DELETE FROM/TRUNCATE TABLE نیز خالی‌اند. این اسکن جایگزین بازبینی SQL یا تأیید migration نیست.

بستهٔ خصوصی `KAFE2-STAGE-MIGRATIONS-e49c867-REVIEW-NOT-EXECUTE.zip` شامل سه SQL، manifest نسخه/هش/ترتیب و راهنما (۵ فایل، ۳۲٬۷۳۸ بایت، SHA256 `7e920d5fc31480a3ebaeac6ff1187fa1ea415bd2e5bfc8e9c0f22925a41c1e4c`). نام و محتوا به‌صراحت فقط برای بازبینی و نه اجرا هستند. آماده‌سازی این فایل‌ها هیچ مجوز اتصال یا mutation ایجاد نمی‌کند. DB آزمایشی، هویت و مجوز محدود، backup، داده مصنوعی، و اجازه شروع staging باید جداگانه تأیید شوند. ۸۲ SQL هنوز اجرا نشده؛ شمار گام‌های رسمی بدون تغییر است.