# ماتریس گیت محلی فاز ۰۱

| شناسه جزئی | والد | معیار | شاهد | وضعیت |
|---|---|---|---|---|
| P01-01-SOLUTION | P01-01 | ساختار Solution و پروژه آزمون | solution, proof | VERIFIED |
| P01-01-LOCAL | P01-01 | مستند راه‌اندازی و تنظیم نمونهٔ بدون راز | readme, config, run | VERIFIED |
| P01-01-MIGRATION | P01-01 | مهاجرت و اسنپ‌شات قابل ساخت روی SQL Server | migrate, proof | VERIFIED |
| P01-02-ACCESS | P01-02 | نقش تعریف‌پذیر، مجوز عملیات و محدوده | db, access, it, proof | VERIFIED |
| P01-02-ACTORS | P01-02 | تفکیک بازیگران، مالک، بازاریاب، شهر و کسب‌وکار | domain, it, proof | VERIFIED |
| P01-02-REVIEW | P01-02 | سه تأیید مستقل، حذف مدرک خصوصی از نمای عمومی و رمزگذاری شناسه | public, privacy, it, proof | VERIFIED |
| P01-03-RESOURCE | P01-03 | ظرفیت، حداقل خرید، تقویم، تعطیلی و اشغال حضوری | domain, db, columns, constraints | VERIFIED |
| P01-03-RESERVATION | P01-03 | نگه‌داشت، رزرو، تمدید، انتقال و QR یا کد | domain, db, columns | VERIFIED |
| P01-03-CONCURRENCY | P01-03 | ایندکس بازه و قفل آخرین ظرفیت | lock, indexes, it, proof | VERIFIED |
| P01-04-MENU | P01-04 | دسته، قلم، سایز، افزودنی، ترکیبات، تصویر، بسته، موجودی و زمان عرضه | catalog, columns, constraints | VERIFIED |
| P01-04-OFFER | P01-04 | پیشنهاد سراسری شعبه و تأیید مالک و مدیر | catalog, constraints | VERIFIED |
| P01-04-PRICES | P01-04 | نسخه قیمت و شرایط سفارش و پلهٔ پورسانت | catalog, commission, orders, columns, proof | VERIFIED |
| P01-05-PAYMENT | P01-05 | اقلام، افزایش، سهم کیف پول/درگاه و نتیجه بانکی | orders, columns | VERIFIED |
| P01-05-FOLLOWUP | P01-05 | حضور، فاکتور نسخه‌دار، اعتراض، لغو، برگشت و امتیاز خصوصی | orders, columns, it, proof | VERIFIED |
| P01-06-LEDGER | P01-06 | ثبت سند ترازدار، جبران مرجع‌دار و رد تغییر و حذف | journal, protect, journaltest, proof | VERIFIED |
| P01-06-IDEMPOTENCY | P01-06 | یکتایی رویداد و محدودیت حذف آبشاری | keys, indexes, journaltest, proof | VERIFIED |
| P01-06-FINANCE | P01-06 | مسدودی، تعهد، وصول، پورسانت، برگشت و تسویه به صورت ساختار داده | orders, lock, columns | VERIFIED |
| P01-07-OPS | P01-07 | علاقه‌مندی، تیکت، اعلان، تنظیمات نسخه‌دار، ممیزی و صف‌ها | ops, columns | VERIFIED |
| P01-07-DATA | P01-07 | داده مصنوعی دو مالک، دو شعبه برای یک مالک، دو مشتری، بازاریاب و مدیر محدود | it, proof | VERIFIED |
| T01-01-RESET | T01-01 | ساخت تازه، ارتقا، اجرای مجدد و بازگشت روی پایگاه مصنوعی و تراز محفوظ | run, proof | VERIFIED |
| T01-02-CONSTRAINTS | T01-02 | رد دوباره‌کاری پرداخت، حضور و امتیاز و رد ظرفیت منفی، نرخ بد و رکورد یتیم | it, proof | VERIFIED |
| T01-03-RACES | T01-03 | دو نشست واقعی برای آخرین میز و مانده کیف پول | it, proof | VERIFIED |
| T01-03-SCOPE | T01-03 | رد دسترسی مالک دوم و کنترل مدیر/بازاریاب محدود | it, proof | VERIFIED |
| BUILD-RELEASE | BUILD | بیلد Release بدون خطا یا هشدار | build | VERIFIED |
