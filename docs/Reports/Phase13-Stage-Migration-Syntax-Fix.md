# رفع اشکال نحوی SQL قبل از انتشار آزمایشی — ۱ دی ۱۴۰۵

## نتیجهٔ واقعی
خروجی خام idempotent قبلی صرفاً برای بازبینی تولید شده بود. پارسر رسمی SQL Server، `Microsoft.SqlServer.TransactSql.ScriptDom 170.191.0 / TSql170Parser`، روی هر سه فایل خام خطای نحوی بازتولید کرد: V1 چهار خطا، V2 شش خطا، V3 هفتاد و پنج خطا. علت مشترک ۲۷ دستور مستقیم CREATE TRIGGER/VIEW داخل IF/BEGIN/END مربوط به تاریخچه migration بود. SQL Server این تعریف‌ها را ابتدای batch مستقل می‌خواهد. مستندهای [EF Core migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/managing?tabs=dotnet-core-cli)، [CREATE VIEW](https://learn.microsoft.com/en-us/sql/t-sql/statements/create-view-transact-sql?view=sql-server-ver17) و [CREATE TRIGGER](https://learn.microsoft.com/sql/t-sql/statements/create-trigger-transact-sql) همین محدودیت و استفاده از EXEC را توضیح می‌دهند.

## اصلاح بدون تغییر مدل یا migrationهای تاریخی
ابزار مستقل `tests/Kafe2.StageScriptSyntax` با SHA تست‌فقط `72d00554ec7f484379f757dfe6f1e685a1197a94` فقط بلوک‌های دقیق EF دارای history و MigrationId معتبر را تبدیل می‌کند. ابتدا بدنهٔ هر ماژول به‌عنوان یک CREATE VIEW/TRIGGER مستقل parse می‌شود؛ سپس در literal EXEC قرار می‌گیرد و round-trip پارسر، متن بازشده را دقیقاً برابر بدنهٔ اصلی تأیید می‌کند. هیچ تغییری در منطق، داده، ترتیب batch، guardهای idempotent یا ۷۰ شناسهٔ migration اعمال نشده و اسمبلی staging `e49c867...` تغییری نکرده. اجرای migration توسط EF به‌صورت جداگانه موضوع این اصلاح نیست. اسکریپت خامی که از EF دوباره تولید شود تا اجرای این ابزار معتبر فرض نشود. هیچ SQL واقعی اجرا نشده است.

| فایل اصلاح‌شده | تغییر | wrapper | batch | dynamic literal | خطای نحوی | SHA256 |
|---|---:|---:|---:|---:|---:|---|
| 01-V1.sql | 38 | 1 | 39 | 27 | 0 | fe62ebd0aa8aa6ac1d1d1fcb6fe5da32d8c455c8704561bdc4b947aba80fa3e3 |
| 02-V2.sql | 19 | 2 | 20 | 17 | 0 | b771c90d91d1f49ea099b65f9a7ea63ee998d63daabcdcc42fe946b739fd839e |
| 03-V3.sql | 13 | 24 | 14 | 25 | 0 | 0d32a0465ebd610dd22798ed70bd08cf9895dad9a68dccd7313c7e4c69e01df3 |

۱۴/۱۴ کنترل خودآزمایی ابزار PASS: رد نحو نامعتبر، DROP/ALTER/CREATE DATABASE، TRUNCATE/DELETE، تغییر catalog، DROP COLUMN، dynamic غیرقابل‌تحلیل، تبدیل guard، و حفظ متن پس از تبدیل مجدد. اجرای چهارتایی actual: تولید بسته اصلاح، parse مستقل دوباره هر سه فایل، اثبات دقیق هش و تمام ۷۰ شناسه و ۲۷ wrapper، رد overwrite و مسیر نامجاز. هر ۷۳ batch و ۶۹ literal dynamic parse شدند، هیچ دستور مسدود یا dynamic مبهم باقی نماند.

هشت مورد drop constraint/index در اسکریپت‌های اصلی مشاهده شدند: V1 چهار مورد (scope حساب Ledger، ایندکس نگهداری کیف، محدودیت Amount کیف، palette ظاهر)، V2 چهار مورد (FK و ایندکس CorrectsId با جایگزین مرکب، محدودیت نوع پاداش و منبع هدیه). متن جایگزین در همان migration با CREATE/ADD حاضر است؛ هیچ DROP TABLE/DROP COLUMN/DATABASE/TRUNCATE/DELETE واقعی در AST پاس‌شده مشاهده نشد. بررسی واقعی اعمال constraints روی دادهٔ staging هنوز لازم است.

**بسته خام قبلی `KAFE2-STAGE-MIGRATIONS-e49c867-REVIEW-NOT-EXECUTE.zip` با هش `7e920d5f...` نامعتبر برای اجرا است.** بسته جدید فقط برای بازبینی `KAFE2-STAGE-MIGRATIONS-e49c867-SYNTAX-FIXED-NOT-EXECUTE.zip`، ۳۳٬۷۸۱ بایت، SHA256 `54ca821e61d3032ad4452082f02b2bf3dcc6aa92b9bf3e5770b194968e65eb54`، پنج فایل، وابسته به نسخه دقیق stage-bound. حتی بسته اصلاح‌شده نیازمند بررسی مجوز، DB آزمایشی مجزا، backup و اجرای واقعی کنترل‌شده است.

طبق [راهنمای Import مانستر](https://help.monsterasp.net/databases/mssql/import-sql-file)، ابزار Import با مجوز owner اجرا می‌شود و ممکن است بعد از خطای یک دستور ادامه دهد؛ توقف job تضمین rollback نیست. بنابراین پردازش یک‌جای کورکورانه ممنوع. در صورت مجوز و هویت تأییدشدهٔ staging، backup و اجرای کنترل‌شدهٔ هر batch/مرحله با توقف در اولین خطا و بازبینی تاریخچهٔ هر سه schema لازم است. هیچ‌یک از SQLهای واقعی یا مرحلهٔ انتشار انجام نشده؛ ۸۲ SQL unit remain skipped.