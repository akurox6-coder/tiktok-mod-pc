# TikTok Mod для ПК — `v1.0.0`

**Первая публичная версия** нативного Windows-клиента TikTok (`x64`) со встроенной защитой от старой RU-ленты, **отключёнными по умолчанию LIVE-стримами и рекламой**, **запоминанием выбранного режима** (прокси или VPN), **18 открытыми GitHub-списками прокси**, **встроенным VPN на Xray-core** и **скачиванием видео в максимальном MP4 HD качестве**.

> **Важно:** это **первый публичный релиз (`v1.0.0`)**. Проект распространяется бесплатно с открытым исходным кодом под лицензией **GPL-3.0**.

---

## Скачать последнюю версию (один клик)

| Вариант | Ссылка | Что внутри |
| --- | --- | --- |
| **Установщик (рекомендуется)** | **[Скачать TikTokMod-Setup-1.0.0-x64.exe](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Setup-1.0.0-x64.exe)** | Анимированный установщик, без прав администратора, Xray-core + yt-dlp + ярлыки + деинсталлятор |
| Портативная (ZIP) | [TikTokMod-Portable-1.0.0-x64.zip](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Portable-1.0.0-x64.zip) | Распаковать и запустить (`portable.flag`), данные рядом в `data\` |
| Портативная (EXE) | [TikTokMod-Portable-1.0.0-x64.exe](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Portable-1.0.0-x64.exe) | Один файл без Xray/yt-dlp (поддерживает системный/свой прокси) |
| Контрольные суммы | [SHA256SUMS.txt](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/SHA256SUMS.txt) | SHA-256 всех файлов релиза |

> Все релизы и архивы: [github.com/akurox6-coder/tiktok-mod-pc/releases](https://github.com/akurox6-coder/tiktok-mod-pc/releases)

---

## Как установить за 10 секунд

1. Нажмите **[Скачать TikTokMod-Setup-1.0.0-x64.exe](https://github.com/akurox6-coder/tiktok-mod-pc/releases/latest/download/TikTokMod-Setup-1.0.0-x64.exe)**.
2. Запустите скачанный файл (права администратора **не нужны** — ставится в `%LocalAppData%\Programs\TikTokMod`).
3. Если появится окно **Windows SmartScreen** («Система Windows защитила ваш компьютер») — это нормально для нового open-source EXE без платного сертификата: нажмите **«Подробнее» → «Выполнить в любом случае»**. При желании проверьте SHA-256 по `SHA256SUMS.txt` или соберите проект из исходников.
4. Нажмите **«Установить»** → **«Запустить TikTok Mod»**.

**Требования:** Windows 10/11 x64, Microsoft Edge WebView2 Runtime (обычно уже предустановлен в Windows 11).

---

## Что умеет `v1.0.0`

- **LIVE-стримы и реклама отключены по умолчанию:**
  - блокировка рекламных и трекинг-доменов (`LocalGateway`),
  - скрытие LIVE-карточек, промо-баннеров и спонсорских меток через CSS,
  - мгновенный автопропуск (с mute/pause, проверкой React-данных и счётчиком `Пропущено: N`).
  - Всё можно в любой момент вернуть обратно в разделе **«Мод» → «Убирать и скипать LIVE и рекламу»**.
- **Запоминание режима подключения:** последний выбор (`Top-5` прокси, `VPN`, `Умный`, `Свой` или `Прямо`) сохраняется между запусками. На чистой установке по умолчанию стартует **Top-5 прокси** (первый запрос к TikTok не утекает с RU IP).
- **Ускоренная система прокси (18 источников GitHub/jsDelivr):**
  - 3-этапный конвейер: быстрый **TCP pre-filter** (отсеивает мёртвые IP за ~1.3 с) → TLS Cloudflare trace → живая проверка TikTok,
  - жёсткий приоритет СНГ/Прибалтики и Европы над далёкими медленными узлами,
  - кэш проверенных прокси больше **не стирается** при отмене поиска или переключении на VPN,
  - фоновый автофейловер без срыва ленты на фоновой телеметрии.
- **Встроенный VPN (на базе open-source `farvater-app/farvater` + `XTLS/Xray-core`):** 7 подписок (`VLESS` / `VMess` / `Trojan` / `Shadowsocks`), импорт своих ссылок и автоподхват локального Farvater PC (`127.0.0.1:10909`).
- **Скачивание видео MP4 HD (`Ctrl+Shift+D`):** встроенный `yt-dlp` без ограничения веса, выбор лучшего видео без водяного знака, защита от сохранения субтитров (`WEBVTT`) и проверка сигнатуры файла.
- **Спокойный UI:** 4 палитры (`Аврора`, `Океан`, `Полночь`, `Роза`), 42 MIT-иконки Lucide, пауза анимации фона, автопрокрутка, режим «Кинотеатр», трей и горячие клавиши (`Пробел`, `J/K`, `M/L`, `Ctrl+Shift+M/P/D`, `F5`, `F11`).

---

## Важно про безопасность

> Бесплатные публичные прокси и VPN-узлы с GitHub предназначены **для просмотра ленты**. **Не вводите через них пароли, коды 2FA и платёжные данные.** Для входа в аккаунт используйте режим **«Свой»** (личный прокси с авторизацией), собственный проверенный ключ `vless://` / `vmess://` / `trojan://` / `ss://` или личный VPN (**«Прямо»**).

- Все локальные шлюзы (`LocalGateway` и `Xray`) слушают **строго `127.0.0.1`**.
- В репозитории нет ключей, куки, логов, кэшей и закрытых APK.

---

## Сборка из исходников (Windows)

`dotnet SDK` и `Go SDK` **не требуются** — проект компилируется штатным `csc.exe` (.NET Framework 4.x, синтаксис C# 5).

1. Поместите в `vendor/`:
   - `vendor/webview2/` — NuGet-пакет `Microsoft.Web.WebView2` (`lib/net462/*.dll` и `runtimes/win-x64/native/WebView2Loader.dll`),
   - `vendor/xray/` — `Xray-windows-64.zip` из `XTLS/Xray-core`,
   - `vendor/yt-dlp/yt-dlp.exe` — из `yt-dlp/yt-dlp`.
2. Запустите:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```
3. Готовые файлы появятся в `dist/`. Также доступна автоматическая сборка через GitHub Actions (`.github/workflows/build.yml`).

---

## Благодарности и лицензия

- Лицензия: **[GNU GPL-3.0](LICENSE)**
- VPN-модуль и подписки портированы с открытого проекта [`farvater-app/farvater`](https://github.com/farvater-app/farvater) (GPL-3.0)
- Сетевое ядро: [`XTLS/Xray-core`](https://github.com/XTLS/Xray-core) (MPL-2.0)
- Скачивание видео: [`yt-dlp/yt-dlp`](https://github.com/yt-dlp/yt-dlp) (Unlicense)
- Иконки UI: [`lucide-icons/lucide`](https://github.com/lucide-icons/lucide) (ISC/MIT)

---

### English summary

**TikTok Mod `v1.0.0`** is the first public open-source Windows (`x64`) desktop client for TikTok Web built on `.NET Framework 4.8` (`csc.exe`) + `Edge WebView2`:

- LIVE streams & ads are **blocked/hidden/auto-skipped by default** (toggleable back on in the **Mod** tab).
- Remembers your last connection mode (**Top-5 proxy**, **VPN / Xray**, **Smart**, **Custom**, or **Direct**).
- 18 open-source GitHub/jsDelivr proxy lists with a 3-stage pipeline (**TCP pre-filter → TLS trace → TikTok probe**), non-destructive cache, and automatic failover.
- Built-in `Xray-core` VPN (`farvater-app/farvater` open-source subscriptions) and watermark-free `yt-dlp` MP4 HD downloader.
- Licensed under **GPL-3.0**. Do not enter passwords, 2FA, or payments through free public GitHub proxies or VPN nodes.
