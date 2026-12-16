# ماتریس شواهد فاز ۰۲
وضعیت VERIFIED فقط پذیرش محلی را نشان می‌دهد؛ اتصال زنده خارج از گیت است. مسیر کد و آزمون از دو پوشهٔ Infrastructure/Persistence و Kafe2.UnitTests است. فایل‌های متنی شواهد در Reports/Evidence هستند.

| شناسه | معیار | کد / آزمون | وضعیت یا اقدام بعد |
|---|---|---|---|
| P02-01-A | ورود موبایل، محدودیت، جدایی/ابطال نشست | CustomerOtpCodes، CustomerOtpLocalDbTests و CustomerSessionLocalDbTests | VERIFIED |
| P02-01-B | عامل دوم، کنترل حوزه، ثبت مالک و بازاریاب، عدم انتشار مدارک ناقص | OrganizationSessionsLocalDbTests، BranchAdmissionLocalDbTests و BranchVerificationProtectionTests | VERIFIED؛ جریان رابط فاز ۳ |
| P02-02-A | تأیید مالک و مدیر، توقف، کف/سقف و سابقه قیمت | OfferWorkflowLocalDbTests، MenuPublicationLocalDbTests و VersionedMenuPricesLocalDbTests | VERIFIED |
| P02-02-B | جست‌وجوی عمومی و جدایی داده خصوصی | PublicOfferSearchLocalDbTests، BranchVerificationProtectionTests | VERIFIED |
| P02-03-A | دو نوع انتخاب ظرفیت، تعطیلی و اشغال حضوری، ساعات روز و نیمه‌شب، حداقل | CheckoutStarterLocalDbTests و CapacityCalendarLocalDbTests | VERIFIED |
| P02-03-B | نگه‌داشت اتمی، خرید اعتبار و پیش‌سفارش، اجزا و زمان آماده‌سازی | CheckoutStarterLocalDbTests، CapacityCalendarLocalDbTests و HoldExpiryLocalDbTests | VERIFIED |
| P02-04-A | پرداخت بانک/کیف/ترکیبی و برگشت ایمن وجه دیررس | CheckoutReconciliationLocalDbTests، WalletReleaseLocalDbTests و GatewayReceiptLocalDbTests | VERIFIED |
| P02-04-B | جدایی آداپتور واقعی/آزمایشی، مبلغ/واحد و قطعی | ZarinpalV4ConnectorTests، phase02-acceptance-finance-regression.txt | VERIFIED؛ اتصال زنده خاموش |
| P02-05-A | جابه‌جایی، حفظ قبلی، اختلاف قیمت، انتقال، کدها و تمدید | BookingRescheduleLocalDbTests، BookingTransferLocalDbTests و BookingExtensionLocalDbTests | VERIFIED؛ پیش‌سفارشِ دارای اختلاف در phase02-preorder-price-difference-focused.txt آزموده شد. |
| P02-05-B | تأخیر، حضور QR/رمز، افزایش فقط با اقدام مشتری | VisitEntryLocalDbTests، CapacityCalendarLocalDbTests و BookingRescheduleLocalDbTests | VERIFIED؛ تعامل رابط در فاز ۳ |
| P02-06-A | فاکتور، اعتراض، چند نسخه، یادآوری و خودتأییدی | InvoiceIssueLocalDbTests و InvoiceLifecycleLocalDbTests | VERIFIED |
| P02-06-B | بازگشت متناسب، پورسانت، صف تسویه و تطبیق تکرارنشدنی | OrderFinalizationLocalDbTests و BookingRescheduleLocalDbTests | VERIFIED با شبیه‌ساز؛ فعال‌سازی یا واریز حقیقی انجام نشده. |
| P02-07-A | لغو تفکیکی و عدم‌مراجعه؛ درخواست و رأی دستی | PriceAndRefundPolicyTests، BookingRescheduleLocalDbTests و phase02-four-financial-examples.txt | VERIFIED؛ جریمهٔ تخصیص‌نیافته در حساب واسط. |
| P02-07-B | اعتبار سراسری، بدون برداشت و انقضای اصل؛ نرخ ثابت خرید | WalletReleaseLocalDbTests و BookingRescheduleLocalDbTests | VERIFIED |
| P02-08-A | علاقه‌مندی، امتیاز، تیکت، اعلان، گزارش | BookingRescheduleLocalDbTests، CapacityCalendarLocalDbTests | VERIFIED؛ مدیریت فعال از رابط در فاز ۳ |
| P02-08-B | تنظیمات و قرارداد نقشه، پیامک و درگاه | IntegrationConfigurationLocalDbTests، phase02-sms-routing-contracts-focused.txt | VERIFIED با پاسخ ساختگی؛ فعال‌سازی زنده خاموش. |
| P02-08-C | صف ازسرگیری پس از توقف | SandboxScheduledJobSweepTests و phase02-jobs-and-payment-focused.txt | VERIFIED با دو اجرای مستقل ابزار محلی؛ میزبانی وب در فاز ۳ است. |
| T02-01-A | چهار مثال عددی واحد/SQL و یک‌بار ثبت | PriceAndRefundPolicyTests و phase02-four-financial-examples.txt | VERIFIED |
| T02-01-B | مبلغ/واحد بانک، تکرار و هم‌زمانی انقضا | GatewayReceiptLocalDbTests، CheckoutReconciliationLocalDbTests | VERIFIED |
| T02-02-A | تغییر شکست‌خورده، استفاده از دو کد، هویت دریافت‌کننده | BookingRescheduleLocalDbTests، CapacityCalendarLocalDbTests و BookingTransferLocalDbTests | VERIFIED |
| T02-02-B | تمدید متداخل و تأیید هم‌زمان | BookingExtensionLocalDbTests | VERIFIED |
| T02-03-A | مرزهای لغو، آزادسازی، یادآوری ۳۰ دقیقه و خودتأییدی ۱۲ ساعت | PriceAndRefundPolicyTests، CapacityCalendarLocalDbTests و InvoiceLifecycleLocalDbTests | VERIFIED |
| T02-03-B | مانع اعتراض برای خودتأییدی یا تسویه | InvoiceLifecycleLocalDbTests و OrderFinalizationLocalDbTests | VERIFIED |