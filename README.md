# کافه‌یاب بوشهر

نسخهٔ توسعه روی .NET 10. ابتدا `help/README.md` و `help/full.md` را بخوان. برای شواهد فعلی `docs/PROJECT-STATUS.md` و گزارش فاز را ببین.

```powershell
dotnet tool restore
dotnet build Kafe2.sln -c Release
dotnet test Kafe2.sln -c Release --no-build
.\scripts\Test-Phase01LocalDb.ps1 -VerifyRollback
```

فرمان آخر یک پایگاه آزمایشی تازه روی LocalDB می‌سازد و آزمون واقعی SQL را اجرا می‌کند. تست‌های SQL در اجرای عادی، بدون پایگاه آزمایشی، عمداً اجرا نمی‌شوند. راهنمای زیرساخت در `docs/DEPLOYMENT.md` است. از اجرای Migration روی نمونهٔ اصلی با اتصال نامشخص خودداری کن.
