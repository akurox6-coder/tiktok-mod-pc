# TikTok Mod для ПК — `v1.1.0`

Нативный Windows-клиент TikTok (`x64`) со **встроенным расширением-блокировщиком рекламы `uBlock Origin Lite` (MV3, GPL-3.0)**, **прокруткой стрелкой вниз `↓` сразу со старта**, **настраиваемым автопропуском LIVE-стримов** (`Скип` / `Скрыть` / `Показ`), **запоминанием режима** (прокси или VPN), **18 GitHub-списками прокси**, **встроенным VPN на Xray-core** и **скачиванием видео MP4 HD**.

> Проект распространяется бесплатно с открытым исходным кодом под лицензией **GPL-3.0**.

---

## Скачать последнюю версию (`v1.1.0`)

| Вариант | Ссылка | Что внутри |
| --- | --- | --- |
| **Установщик (рекомендуется)** | **[Скачать TikTokMod-Setup-1.1.0-x64.exe](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Setup-1.1.0-x64.exe)** | Анимированный установщик, `uBlock Origin Lite` + `Xray-core` + `yt-dlp` + ярлыки + деинсталлятор |
| Портативная (ZIP) | [TikTokMod-Portable-1.1.0-x64.zip](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Portable-1.1.0-x64.zip) | Распаковать и запустить (`portable.flag`), данные рядом в `data\` |
| Портативная (EXE) | [TikTokMod-Portable-1.1.0-x64.exe](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Portable-1.1.0-x64.exe) | Один лёгкий файл без встроенных Xray/yt-dlp/uBlock |
| Контрольные суммы | [SHA256SUMS.txt](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/SHA256SUMS.txt) | SHA-256 всех файлов релиза |

> Все релизы и архивы: [github.com/akurox6-coder/tiktok-mod-pc/releases](https://github.com/akurox6-coder/tiktok-mod-pc/releases)

---

## Как установить за 10 секунд

1. Нажмите **[Скачать TikTokMod-Setup-1.1.0-x64.exe](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Setup-1.1.0-x64.exe)**.
2. Запустите скачанный файл (права администратора **не нужны** — ставится в `%LocalAppData%\Programs\TikTokMod`).
3. Если появится окно **Windows SmartScreen** («Система Windows защитила ваш компьютер») — нажмите **«Подробнее» → «Выполнить в любом случае»**. При желании проверьте SHA-256 по `SHA256SUMS.txt` или соберите проект из исходников.
4. Нажмите **«Установить»** → **«Запустить TikTok Mod»**.

**Требования:** Windows 10/11 x64, Microsoft Edge WebView2 Runtime (обычно уже предустановлен в Windows 11).

---

## Что нового в `v1.1.0`

- **Настоящее расширение-блокировщик рекламы `uBlock Origin Lite` (`2027.101.1756`, MV3, GPL-3.0):** загружается прямо в профиль Microsoft Edge WebView2 (`AreBrowserExtensionsEnabled` + `AddBrowserExtensionAsync`), включает `uBlock filters`, `EasyList`, `EasyPrivacy`, `Badware` и работает в связке с сетевым фильтром `LocalGateway`. В разделе **«Мод» → «Блокировщик рекламы»** есть тумблер **Вкл / Выкл** и кнопка **«Настройки uBlock»** (открывает панель самого расширения).
- **Прокрутка стрелкой вниз `↓` и вверх `↑` работает сразу со старта:** после открытия ленты фокус автоматически передаётся плееру TikTok, а перехватчик в capture-фазе сразу листает к следующему/предыдущему ролику без предварительного клика или скролла мышью (не мешает вводу текста и комментариям).
- **Гибкая настройка LIVE-стримов (раздел «Мод» → «LIVE-стримы в ленте»):** 3 режима на выбор — **`Скип`** (по умолчанию: скрывает и мгновенно пропускает стримы с выключенным звуком + счётчик пропущенных), **`Скрыть`** (только прячет кнопки и карточки LIVE без автопрокрутки) и **`Показ`** (как в обычном TikTok).
- Всё из `v1.0.0`: запоминание последнего режима (`Top-5` прокси, `VPN`, `Умный`, `Свой`, `Прямо`), 18 источников прокси с 3-этапным конвейером и нестираемым кэшем, встроенный `Xray-core` VPN (`farvater-app/farvater`), скачивание MP4 HD (`yt-dlp`), 4 темы и 42 Lucide-иконки.

---

## Важно про безопасность

> Бесплатные публичные прокси и VPN-узлы с GitHub предназначены **для просмотра ленты**. **Не вводите через них пароли, коды 2FA и платёжные данные.** Для входа в аккаунт используйте режим **«Свой»**, личный ключ `vless://` / `vmess://` / `trojan://` / `ss://` или свой VPN (**«Прямо»**).

- Все локальные шлюзы (`LocalGateway` и `Xray`) слушают **строго `127.0.0.1`**.

---

## Сборка из исходников (Windows)

`dotnet SDK` и `Go SDK` **не требуются** — сборка идёт штатным `csc.exe` (.NET Framework 4.x, C# 5).

1. Поместите в `vendor/`:
   - `vendor/webview2/` — NuGet-пакет `Microsoft.Web.WebView2` (`1.0.2903.40`),
   - `vendor/ubol/uBOLite.edge.zip` — официальный архив `uBlockOrigin/uBOL-home` (`2027.101.1756`, SHA-256 `8fa49486b39be0b5e394b681ab443577565974d8ea29c789e50cfd90c5305f53`),
   - `vendor/xray/` — `Xray-windows-64.zip` из `XTLS/Xray-core`,
   - `vendor/yt-dlp/yt-dlp.exe` — из `yt-dlp/yt-dlp`.
2. Запустите:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```

---

## Благодарности и лицензия

- Лицензия: **[GNU GPL-3.0](LICENSE)**
- Блокировщик рекламы: [`uBlockOrigin/uBOL-home`](https://github.com/uBlockOrigin/uBOL-home) (GPL-3.0)
- VPN-модуль и подписки: [`farvater-app/farvater`](https://github.com/farvater-app/farvater) (GPL-3.0)
- Сетевое ядро: [`XTLS/Xray-core`](https://github.com/XTLS/Xray-core) (MPL-2.0)
- Скачивание видео: [`yt-dlp/yt-dlp`](https://github.com/yt-dlp/yt-dlp) (Unlicense)
- Иконки UI: [`lucide-icons/lucide`](https://github.com/lucide-icons/lucide) (ISC/MIT)

---

### English summary

**TikTok Mod `v1.1.0`** adds the real open-source **uBlock Origin Lite (MV3, GPL-3.0)** browser extension inside Edge WebView2 (with toggle & extension dashboard button), **instant `ArrowDown`/`ArrowUp` feed scrolling right on launch** (no manual click/scroll needed first), and a **3-mode LIVE stream filter** (`Skip` / `Hide` / `Show`) in the **Mod** tab.
