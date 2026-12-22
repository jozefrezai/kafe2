# تمرین آفلاین اجرای مرحله‌ای SQL — حدود ۱۱:۰۰ تهران

پس از اصلاح ۲۷ محل نامعتبر در SQL idempotent، ابزار ScriptDom هر ۷۳ batch را بر اساس ساختار واقعی SQL جدا کرد. ۳ batch اولیه برای history setup و ۷۰ batch migration در ترتیب V1=38، V2=19، V3=13. هر batch migration دقیقاً با BEGIN TRANSACTION شروع و با COMMIT پایان می‌یابد و دارای یک INSERT history با همان شناسه مورد انتظار است. SHA256 تک‌تک fragmentها و offset UTF-16، SHA فایل و ترتیب تمام ۷۰ شناسه به‌طور مستقل از فایل خروجی بازبینی شد. `docs/Reports/Phase13-Stage-Batch-Review-Plan.json` companion فقط-بازبینی است.

- SHA256 manifest اصلاح‌شده: `0bb560cc250182815c6692ec0af0ff3fbe41f9ecf00c8f807db81796036213b7`
- SHA256 batch-review-plan.json: `21a5d17996e5cea4e66b7b71b00e95e0dd9c29644e0aee01eaa894c2c1057c0a`
- مرجع ابزار تولید: `3a8fd861f6b7365543758e3ea935d0bb0faf5c9d`
- مرجع تمرین آفلاین `tests/Kafe2.StageBatchGate`: `592defd52c54b21eba670ffe52456e1a3c453ff9`

StageBatchGate ابزار آفلاین بدون SqlClient و بدون امکان شبکه است. Build Release صفر خطا/هشدار. ۱۳/۱۳ تمرین موفق: مسیر عادی ۷۳ batch، توقف در اولین شکست در ۷ نقطه (۱،۲،۳۹،۴۰،۵۹،۶۰،۷۳)، توقف در history اشتباه/ناقص در ۴ نقطه، و توقف پیش از batch بعدی در صورت تغییر target. همچنین رد plan تغییریافته، manifest تغییریافته و پیکربندی SQL ارث‌بری‌شده واقعاً بررسی شد. SQL در این تمرین باز نشده است.

[مانستر اعلام می‌کند](https://help.monsterasp.net/databases/mssql/import-sql-file) Import یک فایل SQL ممکن است پس از خطای دستور ادامه دهد و rollback خودکار کامل job ندارد. بنابراین هیچ import یک‌جای کورکورانه انجام نشود. پس از تأیید کاربر، احراز مرحلهٔ آزمایشی، هویت DB مجزا و backup، روش اجرای واقعی باید همین ترتیب و توقف در خطا را حفظ کند و قبل/بعد commit هر history را واقعاً بررسی کند. این مدل fake به معنی پیاده‌سازی یا اجرای actual migration runner نیست.

بستهٔ اصلاح‌شده `KAFE2-STAGE-MIGRATIONS-e49c867-SYNTAX-FIXED-NOT-EXECUTE.zip` معتبر از نظر نحو فقط؛ بسته خام قبلی با خطا بود و نباید اجرا شود. هیچ SQL واقعی، انتشار مانستر، تغییر main یا داده واقعی انجام نشد. ۸۲ تست SQL واحد هنوز باز است، شمار گام‌های رسمی بدون تغییر.