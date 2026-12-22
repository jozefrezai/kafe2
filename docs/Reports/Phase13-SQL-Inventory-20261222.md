# فهرست آزمون‌های وابسته به SQL برای پذیرش واقعی Phase 13

این فهرست از TRX اجرای واقعی نسخهٔ آزمون ابری بعد از ۱۸۰ PASS استخراج شد؛ ۲۶۲ مورد کشف‌شده، ۱۸۰ اجرا و ۸۲ `UnitTestResult` با outcome=`NotExecuted` در ۴۷ کلاس. توجه: فیلد `Counters.notExecuted` در این نسخه ابزار صفر گزارش کرد، در حالی که وضعیت تک‌تک نتایج و خلاصه xUnit، ۸۲ skip را نشان می‌دهند. بنابراین فقط به counter اعتماد نکنید.

این موارد باید روی fixture مستقل یا با اجرای مجدد روی نسخهٔ سازگار SQL بررسی شوند. هیچ‌یک به دلیل موفقیت Build یا mock browser قبول نشده‌اند. برای محیط مانستر ابتدا جداسازی، هویت و مجوزها و نبود خدمات واقعی باید تأیید شود.

| کلاس آزمون | موارد کشف‌شده و اجرا‌نشده | گروه اجرای مورد نیاز |
|---|---:|---|
| `BookingExtensionLocalDbTests` | 2 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `BookingRescheduleLocalDbTests` | 15 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `BookingTransferLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `BranchAdmissionLocalDbTests` | 2 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `BranchRegistrationLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `CafeOwnerEnrollmentStoreTests` | 1 | enrollment seeded sandbox مجزا |
| `CafeRegistrationConsentLocalDbTests` | 1 | مجزا، هرکدام دیتابیس تصادفی ایجاد/مهاجرت/حذف |
| `CapacityCalendarLocalDbTests` | 3 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `CheckoutReconciliationLocalDbTests` | 4 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `CheckoutStarterLocalDbTests` | 2 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `CommissionScheduleVersionLocalDbTests` | 1 | مجزا، هرکدام دیتابیس تصادفی ایجاد/مهاجرت/حذف |
| `CustomerOtpLocalDbTests` | 3 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `CustomerSessionLocalDbTests` | 3 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `GatewayReceiptLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `GlobalOfferFloorLocalDbTests` | 1 | مجزا، هرکدام دیتابیس تصادفی ایجاد/مهاجرت/حذف |
| `HoldExpiryLocalDbTests` | 2 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `IntegrationConfigurationLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `IntegrationPriorityLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `InvoiceIssueLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `InvoiceLifecycleLocalDbTests` | 2 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `JournalLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `MenuPublicationLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `OfferWorkflowLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `OperationalModelIntegratedAcceptanceTests` | 1 | V3 seeded isolated schema |
| `OperationalModelLedgerTests` | 1 | V3 seeded isolated schema |
| `OperationalModelRecoveryTests` | 1 | V3 seeded isolated schema |
| `OperationalModelRecoveryWorkerTests` | 1 | V3 seeded isolated schema |
| `OrderFinalizationLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `OrganizationSessionsLocalDbTests` | 4 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `OwnerOtpPurposeLocalDbTests` | 1 | مجزا، هرکدام دیتابیس تصادفی ایجاد/مهاجرت/حذف |
| `PendingCafeRegistrationLocalDbTests` | 1 | مجزا، هرکدام دیتابیس تصادفی ایجاد/مهاجرت/حذف |
| `Phase01LocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `PublicOfferSearchLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `RestaurantOperationalDispatchTests` | 1 | V3 seeded isolated schema |
| `RestaurantOperationalRouteStoreTests` | 1 | V3 seeded isolated schema |
| `ReviewedCreditCheckoutLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `SandboxScheduledJobSweepTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `SponsoredCheckoutSnapshotTests` | 1 | V1/V2 sponsored theory؛ در حالت فعال ۵ داده InlineData |
| `Ui13ManagerQueueScopeTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `V1LastTableAcceptanceLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `V1MixedPaymentAcceptanceLocalDbTests` | 5 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `V1SnapshotAcceptanceLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `VersionedMenuPricesLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `VisitEntryLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `WalletReleaseLocalDbTests` | 1 | V1/V2 مشترک/LocalDB – بررسی پیش‌شرط هر کلاس |
| `ZeroDueCheckoutLocalDbTests` | 1 | مجزا، هرکدام دیتابیس تصادفی ایجاد/مهاجرت/حذف |
| `ZeroDuePreorderLocalDbTests` | 1 | مجزا، هرکدام دیتابیس تصادفی ایجاد/مهاجرت/حذف |

## تفکیک و شرط پذیرش

- ۷ مورد جدید مستقل با `scripts/Test-Phase13NewLocalDb.ps1` آمادهٔ اجرا ولی هنوز بدون SQL. این fixtureها از ساخت و حذف کاتالوگ استفاده می‌کنند و اجرای مستقیم روی دیتابیس ثابت مانستر ممنوع است.
- ۶ مورد V3 و ۱ enrollment به schema، داده اولیه و محیط مجزا نیاز دارند؛ پذیرش HTTP واقعی UI نقش‌ها افزون بر این ۸۲ مورد است.
- یک مورد Sponsored هنگام غیرفعال بودن به‌عنوان یک theory skip ثبت می‌شود، اما پس از آماده شدن محیط ۵ سناریوی داده‌ای دارد؛ احتمال افزایش تعداد کشف‌شده از ۸۲ به ۸۶ وجود دارد. مخرج نهایی باید از TRX واقعی اجرا استخراج شود.
- ۶۷ مورد دیگر از نوع LocalDbFact پس از کسر ۷ جدید، به fixture مشترک V1/V2 و شرایط خاص هر کلاس نیاز دارند. برای SQL راه دور باید حالت‌های چند اتصال، تراکنش، commit، تداخل، restart و حفظ داده دقیقاً برقرار باشند.
- برنامه‌های پذیرش `Kafe2.Step03A`, `Step04AdmissionHttp`, `Step04AdmissionLifecycle`, `Step04Appearance`, `Step04AppearanceHttp`, `Step04Regions`, `Step04Reports`, `Step04Reports.Browser`, `Step05Login`, `Step05Operations`, `Step05View`, `Step05Portal`, `Step06Owner` و `MarketerReportProbe` علاوه بر unit به SQL نیاز دارند؛ `NormalBootstrap1255` حالت‌های SQL و بدون SQL جدا دارد. هیچ‌یک از SQL modeها اجرا نشده‌اند.
- آزمون واقعی مرورگر داخلی، سناریوی ۴ نقش در یک DB و آزمون native Chrome zoom نیز از مخرج xUnit جدا هستند. هر نتیجه بر اساس SHA و مسیر واقعی ثبت شود.
