<p align="center"><img src="../agent/PhoneBox.Agent/phonebox.ico" width="72" alt="PhoneBox"></p>

<h1 align="center">PhoneBox</h1>

<p align="center">
  <a href="../README.md">English</a> ·
  <a href="README.tr.md">Türkçe</a> ·
  <a href="README.de.md">Deutsch</a> ·
  <a href="README.fr.md">Français</a> ·
  <a href="README.es.md">Español</a> ·
  <a href="README.it.md">Italiano</a> ·
  <a href="README.pt.md">Português</a> ·
  <a href="README.pt-BR.md">Português (Brasil)</a> ·
  <a href="README.ro.md">Română</a> ·
  <a href="README.nl.md">Nederlands</a> ·
  <a href="README.pl.md">Polski</a> ·
  <a href="README.ru.md">Русский</a> ·
  <a href="README.el.md">Ελληνικά</a> ·
  <a href="README.vi.md">Tiếng Việt</a> ·
  <a href="README.zh.md">中文 (简体)</a> ·
  <a href="README.ja.md">日本語</a> ·
  <a href="README.ko.md">한국어</a> ·
  <a href="README.id.md">Bahasa Indonesia</a> ·
  <a href="README.th.md">ไทย</a> ·
  <a href="README.uk.md">Українська</a> ·
  <a href="README.hi.md">हिन्दी</a> ·
  <a href="README.cs.md">Čeština</a> ·
  <a href="README.ar.md">العربية</a> ·
  <b>فارسی</b> ·
  <a href="README.zh-Hant.md">中文（繁體）</a>
</p>

<p align="center" dir="rtl"><b>یک گوشی اندرویدی قدیمی را به پنل کنترل رومیزی برای رایانه خود تبدیل کنید.</b><br>
وضعیت رایانه و نشست‌های کدنویسی هوش مصنوعی را پایش کنید، موسیقی را کنترل کنید و با لمس از طریق USB یا Wi-Fi فرمان بدهید.</p>

<p align="center">
  <a href="https://ersinkoc.github.io/phonebox/"><b>آزمایش پیش‌نمایش زنده</b></a> ·
  <a href="https://github.com/ersinkoc/phonebox/releases/latest"><b>دانلود</b></a>
</p>

<p align="center"><img src="hero-0.6.png" width="900" alt="سه گوشی اندروید در حال نمایش صفحات خودکارسازی، خانه و برنامه‌ریز PhoneBox"></p>

## امکانات

- پردازنده (CPU)، پردازنده گرافیکی (GPU)، حافظه، دیسک‌ها، شبکه و پردازش‌های در حال اجرا را زیر نظر بگیرید.
- نشست‌های Claude و Codex، محدودیت‌های استفاده هوش مصنوعی، بازبینی‌های GitHub و وضعیت CI را دنبال کنید.
- میانبرها و ماکروها را اجرا کنید، صداها را ترکیب کنید و OBS را از طریق Control Deck کنترل کنید.
- ساعت‌ها، آب‌وهوا، تقویم‌ها، یادداشت‌ها، رسانه و کنترل‌های Home Assistant را نمایش دهید.
- صفحات و ویجت‌های خود را در ویرایشگر دیداری بچینید و تغییرات را پیش از ذخیره به‌صورت زنده ببینید.

<p align="center"><a href="tour-0.6.mp4"><img src="tour-0.6.gif" width="780" alt="معرفی PhoneBox شامل اعلان‌ها، درخواست‌های مجوز و جابه‌جایی خودکار صفحه"></a><br>
<sub>پیش‌نمایش تعاملی با داده‌های نمونه شامل اعلان‌ها، درخواست‌های مجوز و جابه‌جایی خودکار صفحه. <a href="tour-0.6.mp4">تماشای ویدئوی MP4</a></sub></p>

## شروع سریع

به یک گوشی با Android 5.0 یا بالاتر (ترجیحاً Android 6 یا بالاتر) و یک رایانه پشتیبانی‌شده نیاز دارید. زمان اجرای ‎.NET درون بسته ایجنت گنجانده شده است.

### ۱. نصب ایجنت رایانه

در Windows 10 یا 11 نسخه x64، این دستور را در PowerShell اجرا کنید.

```powershell
irm https://raw.githubusercontent.com/ersinkoc/phonebox/main/setup.ps1 | iex
```

در Linux یا macOS، این دستور را با حساب کاربری عادی خود اجرا کنید.

```sh
curl -fsSL https://raw.githubusercontent.com/ersinkoc/phonebox/main/setup.sh | bash
```

نصب‌کننده چک‌سام نسخه را بررسی کرده و صفحه تنظیمات را باز می‌کند. همچنین می‌تواند برنامه گوشی را از طریق USB نصب کند. برای به‌روزرسانی یا تعمیر با حفظ تنظیمات و دستگاه‌های جفت‌شده، دوباره اجرا کنید.

### ۲. اتصال گوشی

صفحه تنظیمات را از آیکون کنار ساعت در نوار وظیفه ویندوز باز کنید یا به نشانی زیر بروید: <http://127.0.0.1:8765>

- از طریق USB، اشکال‌زدایی USB را روی گوشی روشن کرده، کابل داده را وصل کنید و اجازه دسترسی رایانه را بدهید. برنامه را از نصب‌کننده یا دکمه «نصب برنامه گوشی» در ویرایشگر تنظیمات نصب کنید.
- از طریق Wi-Fi، فایل APK آخرین نسخه را نصب کنید. Wi-Fi را در تنظیمات ایجنت روشن کنید، سپس ذخیره و دوباره راه‌اندازی کنید. گزینه «جفت کردن گوشی با Wi-Fi» را بزنید، کد QR را اسکن کرده و تطابق کد را روی هر دو دستگاه تأیید کنید.

## حریم خصوصی و امنیت

PhoneBox گوشی و رایانه شما را به‌طور مستقیم به هم متصل می‌کند، نیازی به حساب کاربری ندارد و هیچ داده تله‌متری ارسال نمی‌کند. علاوه بر یکپارچه‌سازی‌های اختیاری که تنها با سرویس‌های تنظیم‌شده توسط خودتان ارتباط برقرار می‌کنند، برنامه به‌صورت داخلی مختصات شهر انتخابی را برای نمایش آب‌وهوا به Open-Meteo می‌فرستد و برای بررسی نسخه‌های جدید به GitHub متصل می‌شود.
## مستندات

- [نصب، امضا و عیب‌یابی](SETUP.md)
- [راهنمای کاربری و فهرست ویجت‌ها](GUIDE.md)
- [پوسته‌ها، فونت‌ها و سفارشی‌سازی ظاهر](APPEARANCE.md)
- [راهنمای Control Deck](CONTROL-DECK.md)
- [توسعه و آزمون](DEVELOPMENT.md)
- [سیاست حفظ حریم خصوصی](../PRIVACY.md)
- [تاریخچه تغییرات](../CHANGELOG.md)

## مجوز

[PhoneBox تحت مجوز MIT منتشر شده است.](../LICENSE)
