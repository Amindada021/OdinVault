# بازبینی پیش از انتشار OdinVault

دامنه شامل ۳۰ کامیت شاخه review/daily-improvements تا 589dcf7 نسبت به main است. بررسی ایستا انجام شد. ساخت، بازیابی وابستگی‌ها، آزمون، نصب و انتشار انجام نشد. تأیید نهایی انتشار به نتایج عملی زیر بستگی دارد.

## یافته‌ها و اصلاحات

- در هر دو Manager متغیر prefix خارج از دامنه بود. دریافت آپدیت اکنون نام دقیق نسخه و معماری را کنترل می‌کند و فایل موقت را بعد از تطبیق هش منتقل می‌کند. هش همراه فایل جایگزین امضای ناشر نیست.
- تنظیمات ناخوانا نباید با پیش‌فرض جایگزین شوند. ذخیره با فایل موقت انجام می‌شود و کلید خالی Agent خودکار عوض نمی‌شود. پیش از تعمیر دستی، از فایل اصلی کپی بگیرید.
- در ارتقای Windows توقف اجباری و ساخت مجدد سرویس حذف شد. مسیر سفارشی یا آرگومان متفاوت ممکن است ارتقا را متوقف کند. به‌جای حذف سرویس، مسیر و حساب اجرا را بررسی کنید. نصب جدید قانون پورت 5188 را به شبکه خصوصی و دامنه محدود می‌کند.
- با شکست اعتبارسنجی، کار بکاپ ناموفق می‌شود و نسخه نامعتبر وارد چرخه حذف نسخه‌های سالم، انتقال یا دانلود نمی‌شود. فایل نامعتبر برای بررسی می‌ماند و ممکن است فضا مصرف کند. وضعیت ساخت فایل و نتیجه اعتبارسنجی را با هم بخوانید.
- در WPF تغییر ورودی بازیابی تأیید قبلی را باطل می‌کند. پیش از بازیابی مجدد فایل بررسی می‌شود. در هر دو Manager دانلود روی فایل موجود نمی‌نویسد و توقف طولانی انتقال پیام جداگانه دارد.
- در Android کنترل پاسخ ادامه دانلود، لغو، وقفه سرویس، مجوز پوشه، بازگشت از پس‌زمینه و نتیجه دیرهنگام احراز هویت اصلاح شد. پایش تکراری کاهش یافت. میزان مصرف باتری اندازه‌گیری نشده است.
- متن‌های راه‌انداز شش‌مرحله‌ای WinForms، بخش‌هایی از جدول‌ها و زمان‌بندی و دانلود ویندوز دوزبانه شد. زبان برنامه Flutter هنوز فارسی و جهت آن ثابت است. متن‌های فارسی مستقیم در بخش‌هایی از Kotlin و رابط‌های Windows باقی مانده‌اند. ترجمه کامل تأیید نشده است.
- ارتباط HTTP قدیمی حفظ شده است. در این حالت هش دریافتی به‌تنهایی اصالت فرستنده را تضمین نمی‌کند. برای آزمون از شبکه ایزوله و داده غیرواقعی استفاده کنید.

## دروازه انتشار

Windows و Agent در نسخه 0.2.31 و Android در نسخه 1.3.3+10 قرار دارند. پس از push روی main، انتشار مشترک منتظر موفقیت ساخت دات‌نت، بسته x64 همراه Agent و APK می‌ماند. هش‌ها کنترل می‌شوند و تگ موجود جایگزین نمی‌شود. ARM64 خروجی دستی است. اجرای واقعی گردش کار تأیید نشده است.

برای انتشار، وجود Secrets زیر در GitHub Actions و متغیر ODINVAULT_ANDROID_CERT_SHA256 با اثرانگشت گواهی اصلی باید بررسی شود. مقادیر واقعی در این بازبینی بررسی نشدند.

- ODINVAULT_ANDROID_KEYSTORE_B64
- ODINVAULT_ANDROID_KEY_ALIAS
- ODINVAULT_ANDROID_KEY_PASSWORD
- ODINVAULT_ANDROID_STORE_PASSWORD

اگر نسخه قبلی با کلید دیگری نصب شده، پیش از انتشار روی کپی دستگاه آزمایشی مسیر ارتقا را بررسی کنید. برنامه اصلی را برای رفع خطای امضا حذف نکنید. نسخه preview با شناسه مستقل برای آزمایش نصب تازه است.

## آزمون‌های دستی پیش از انتشار

| اولویت | سناریو | معیار پذیرش |
| --- | --- | --- |
| حیاتی | نصب تمیز و ارتقا از 0.2.30 در ماشین مجازی جداگانه | کلید، تنظیمات، حساب سرویس، زمان‌بندی و بکاپ قبلی حفظ شوند. راه‌انداز قابل اجرای مجدد باشد |
| حیاتی | توقف طولانی Agent و مسیر نصب سفارشی | نصب بدون کشتن پردازش یا حذف سرویس متوقف شود |
| حیاتی | SQL محلی و راه دور، مجوز ناکافی پوشه، شکست VERIFYONLY و مقصد دوم | شکست روشن باشد، بکاپ سالم حذف نشود و نسخه نامعتبر منتقل نشود |
| حیاتی | بازیابی روی دیتابیس آزمایشی با نام جدید و سپس تغییر ورودی پس از تأیید | تأیید مجدد لازم باشد و دیتابیس موجود تغییر نکند |
| حیاتی | کلاینت جدید با Agent قبلی و برعکس، هش خراب، قطع اتصال، پاسخ 200 و 206 و لغو | فایل ناقص نهایی نشود، نبود هش به عنوان تأیید هش گزارش نشود |
| حیاتی | آپدیت با معماری نادرست، هش غلط و گواهی متفاوت Android | نصب اشتباه انجام نشود و تنظیمات قبلی در دسترس بماند |
| بالا | Windows 10 و 11، ARM64 واقعی، SQLite و SQL Client | سرویس اجرا شود و اتصال، بکاپ و دانلود عملی موفق باشند |
| بالا | HyperOS، خاموشی صفحه، قطع شبکه، رد مجوز اعلان و قفل بیومتریک | صف تکراری ایجاد نشود و پس از وقفه وضعیت و امکان ادامه روشن باشد |
| بالا | نمایشگر کوچک، مقیاس ۱۲۵ تا ۲۰۰ درصد، روشن و تاریک و هر دو زبان | دکمه‌های انتهایی راه‌انداز، پیام‌ها و جدول‌ها خوانا و قابل دسترسی باشند |

## تاریخچه محدوده بررسی
- 7f26eff Android: search databases locally and review batch targets before backup
- adb1fa0 Android: show databases earlier, conceal key on pause and limit monitor diagnostics
- fd64e36 Windows: mask keys on deactivation, exclude copies from clipboard history and wire F5
- d64d03e Protect Agent and replica credentials across redirects and public health checks
- afe553b Android: publish download ID with starting state and close connections on failures
- 6bc3463 Update Microsoft.Data.SqlClient to servicing patch 7.0.4
- 0e0b7a4 Android: guard server list writes after read failures and redact notification errors
- b3eccbc Document OdinVault review, compatibility risks and release checks
- 725bcfb Android: rank recent and starred Agents and per-Agent databases locally
- 3109a26 Agent: offer opt-in SHA-256 on the existing ranged backup response
- e232bdc Android: serialize backup transfers, verify SHA-256, add retry, pause and download history
- 098417f Android: add opt-in native biometric or device credential lock with idle and background timers
- 9b8af53 Windows: share per-user starred database IDs across WinForms and WPF
- 73c5462 Windows: export backups in both Managers with progress, cancellation and hash checks
- 920a555 Windows: add isolated opt-in ARM64 packaging with native dependency checks and matching updater assets
- 22fb7bc Android: update reachability independently, retry one Agent and validate changed connections
- bb70ad3 Android: reopen interrupted transfers from history with current secure credentials and original destination checks
- 306330d Android: stop dialog polling in background and handle unavailable download notifications
- f26d560 Windows: add read-only service identity and key ACL inventory without exposing key contents
- 0f1fb46 Document Phase 2, staged HTTPS rollout, Windows key protection and release checks in Persian
- ddf7963 Installer: explain included Windows components, prerequisites and upgrade impact
- 6a0f42e WinForms: guide first launch from Agent detection through database setup, backup and mobile connection
- 6a49171 WinForms: replace overflowing top tabs with adaptive navigation, page guidance and task shortcuts
- 5efbf6a Dashboard: surface next schedule, last successful backup, SQL reachability and actionable issues
- b76a3bf Simplify SQL actions, filter backups by visible selection and confirm batch registration
- ae20dca Guide phone setup with local address choices, service identification and clearer status
- 5bf5b98 Fit dialogs to work areas, clarify recovery and replica flows, and default confirmations to No
- f265f07 Explain blocked downloads, improve dark grids, separate advanced SQL options and add tray shortcuts
- 0a08ff5 Handle managed mobile URLs and service start errors, focus confirmations safely and support Ctrl+F
- 589dcf7 Document Windows setup, UX decisions, compatibility limits and release checklist in Persian

## کامیت‌های اصلاحی

- d6acd35 Fix both Windows updater scope errors, stage verified installers and align next patch versions
- 9a2fd91 Gate releases on both artifacts, verify signing identity and share Android host preparation
- c94ff08 Protect good copies from failed verification, align backup results and invalidate stale restore approvals
- 4e30801 Preserve Agent settings and service identity on upgrades and wait for a graceful stop
- 9b698e3 Handle interrupted Android transfers, validate ranges and avoid duplicate launch monitoring
- 9aac15e Localize all first-run steps, schedule choices, lazy page captions and WPF transfer actions
- f8172f8 Guard unreadable settings and Agent keys, handle WPF credential errors and serialize update checks
- bd68c0b Handle stalled Windows downloads and distinguish Android preview from installed builds
