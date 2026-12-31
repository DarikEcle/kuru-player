using System;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    public sealed partial class AppUI
    {
        // Tablet-shaped Help window, intentionally larger than the 1100x720
        // main interface (3:2 landscape). Its own local position lets it be
        // dragged independently from the rest of the panel.
        private const float HelpWindowWidth = 1440f;
        private const float HelpWindowHeight = 960f;
        private const float HelpWindowPad = 36f;
        private const float HelpViewportTop = 112f;
        private const float HelpViewportWidth = HelpWindowWidth - HelpWindowPad * 2f - 10f - 12f;
        private const float HelpViewportHeight = 782f;
        private const float HelpContentWidth = HelpViewportWidth - 6f;
        private const float HelpScrollSpeed = 950f;
        private const float HelpDragGain = 2.6f;

        private const int HelpLanguageRussian = 0;
        private const int HelpLanguageEnglish = 1;
        private const int HelpLanguageJapanese = 2;
        private const int HelpLanguageSpanish = 3;
        private const int HelpLanguageFrench = 4;
        private const int HelpLanguageItalian = 5;
        private const int HelpLanguagePortugueseBr = 6;

        // Tab captions and per-language content; index = HelpLanguage*.
        private static readonly string[] HelpTabLabels =
        {
            "Русский", "English", "日本語", "Español", "Français", "Italiano", "Português"
        };

        private static readonly string[] HelpSources =
        {
            HelpRussian, HelpEnglish, HelpJapanese, HelpSpanish, HelpFrench,
            HelpItalian, HelpPortugueseBr
        };

        private static readonly string[] HelpFooters =
        {
            HelpFooterRussian, HelpFooterEnglish, HelpFooterJapanese, HelpFooterSpanish,
            HelpFooterFrench, HelpFooterItalian, HelpFooterPortugueseBr
        };

        private const string HelpFooterRussian =
            "Правый стик вверх/вниз — прокрутка   ·   Grip + движение — перетащить панель, окно или клавиатуру";
        private const string HelpFooterEnglish =
            "Right stick up/down — scroll   ·   Grip + move — drag panel, window or keyboard";

        private const string HelpRussian = @"# Краткий гайд

* Интерфейс потребляет ресурсы. При просмотре видео скрывайте интерфейс.

## Управление контроллерами

* [Триггер (Курок)]: Выбор файлов, нажатие кнопок, перетаскивание ползунков и перемотка.
* [Grip (Захват)] **+ Движение рукой:**
  * Если навести на меню — **перетаскивание панели интерфейса** в пространстве.
  * Если навести на открытое окно (Help, текст, экранная клавиатура) — **перетаскивание этого окна**.
  * Если навести на видео — **вращение экрана** или орбита VR-сферы (для 180°/360° видео).
* [Правый стик]:
  * *Вверх/Вниз:* Регулировка громкости (если луч не на списках) или листание страниц в папках.
  * *Влево/Вправо:* Перемотка видео (или комфортный поворот VR-сферы на 30°).
* [Кнопка A (правый) / X (левый)]: Play / Pause.
* [Кнопка B (правый) / Y (левый)]:
  * *Короткое нажатие:* Скрыть / Показать интерфейс.
  * *Удержание (3 сек):* Вызов меню выхода из приложения.
* Луч закреплён за тем контроллером, на котором последней была нажата любая кнопка (триггер, захват, A/X, B/Y или стик).
* [Нажатие на стик (Axis Click)]: Центрирование VR-обзора или сброс положения экрана.

## Файловый менеджер

* **Навигация:** Слева отображаются папки, справа — видео и изображения. Используйте нижние стрелки или стик для листания страниц.
* **Контекстное меню:** Сделайте **долгое нажатие (Long Press)** на файл или пустое место в списке файлов, чтобы открыть меню: [Копировать], [Вырезать], [Вставить], [Переименовать], [Удалить].
* **Виртуальная клавиатура:** Появляется при необходимости ввода текста (например, для SMB/NFS/медиасерверов или переименования). Клавиатуру можно **взять за Grip и перетащить**, если она закрывает поля ввода; позиция сохраняется до конца запуска.
* **Источники:** Поддерживается локальное хранилище, **USB-накопители**, **SMB** (сетевые папки Windows; [Discover] — поиск, [Connect] — подключение), **NFS** (NFSv3-экспорты Linux/NAS), **UPnP** (домашние медиа-серверы), **WebDAV**, прямые **URL-video** (http/https) и **медиасерверы Plex / Jellyfin / Emby**.
* **Долгая загрузка:** при открытии папки, подготовке потока, проверке MVC/ISO и первом кадре показывается окно **[Processing...]**; оно закрывается, когда видео готово или произошла ошибка.

## WebDAV

* Подключение: [Directory] → [WebDAV]. Адрес: [webdav://host/path] или [webdavs://host/path] (HTTPS). Пример Яндекс Диска: [webdav://webdav.yandex.ru]. Адрес может указывать и на файл: [webdav://host/path/movie.mp4] — такой адрес сразу открывает файл.
* [User]/[Password]: логин и пароль (Basic-авторизация). Для Яндекс Диска и Nextcloud можно включить [Bearer token] и ввести OAuth-токен или пароль приложения.
* [Trust self-signed HTTPS]: разрешить непроверенный сертификат для этого подключения. Нужен только для HTTPS с самоподписанным или локальным сертификатом; для обычного http:// включать не нужно.
* [Connect]: открывает папку сервера; дальше навигация как в обычном файловом менеджере. [Up] на корне сервера возвращает в локальное хранилище.
* Видео и аудио стримятся напрямую (с поддержкой перемотки); изображения буферизуются во временную папку с индикатором прогресса.
* Последние 4 сервера запоминаются в списке [Recent]; [X] удаляет запись, [Clear] очищает поля ввода (список [Recent] не меняется). Пароли хранятся только в закрытом хранилище приложения и никогда не показываются и не пишутся в логи.
* Операции с файлами ([Копировать], [Вырезать], [Вставить], [Переименовать], [Удалить]) работают и на WebDAV, и между WebDAV и локальным хранилищем.
* Текстовые файлы (.txt, .md) с WebDAV открываются в редакторе: скачиваются во временную папку приложения (лимит 1 МБ), правятся и сохраняются обратно на сервер кнопкой [Save].

## SSH / SFTP

* Подключение: [Directory] → [SSH / SFTP]. Профиль хранит имя, хост, порт, пользователя, ОС (Windows 10/11 или Linux), способ входа (пароль или приватный ключ) и набор кнопок.
* Пароли, приватные ключи, парольные фразы и история команд шифруются ключом Android Keystore (AES-256-GCM) и не попадают в PlayerPrefs, JSON профилей и логи. При сбросе ключа Keystore секреты не восстанавливаются — введите их заново.
* Приватный ключ импортируется из файла: [Private key] → выбрать файл (OpenSSH или PEM, лимит 256 КБ; нажмите [Allow files], если папка недоступна). Парольная фраза хранится там же, в Keystore.
* [Generate key] создаёт новую пару Ed25519 (приватный ключ шифруется парольной фразой, если она задана, и попадает в Keystore после [Save]). [Public key...] показывает строку вида ssh-ed25519 AAAA… для authorized_keys: [Copy] копирует её в буфер обмена, [Save...] предлагает сохранить id_ed25519.pub на это устройство (папка в памяти шлема) или на SMB-сервер из списка (папка на ПК).
* Первое подключение показывает SHA-256 отпечаток ключа сервера: [Trust & connect] — доверять. Если отпечаток изменился, подключение блокируется до явного [Replace key & connect]. [Forget host key] в профиле сбрасывает доверие.
* [Files] открывает домашнюю папку в обычном проводнике (sftp://профиль/путь): видео и аудио стримятся с перемоткой, картинки и текст (txt, md) скачиваются во временную папку. Работают [Копировать], [Вырезать], [Вставить], [Переименовать], [Удалить] и сохранение скриншотов в папку SFTP.
* [Console] открывает SSH-консоль: PTY-shell с построчным выводом (^C — прервать, Tab — дополнение, Esc — отмена). Полноэкранные программы (vim, htop, top) не поддерживаются. Кнопка [Command...] отправляет строку в оболочку, [History] — последние 50 команд (хранятся зашифрованными), [Reconnect] переоткрывает оболочку, [Files] переходит в проводник.
* [Buttons] — кнопки команд для профиля: подпись, команда, подтверждение перед запуском. Для Windows по умолчанию создаётся [Shutdown PC] (shutdown /s /t 0); шаблоны: перезагрузка, отмена выключения, блокировка. В консоли кнопки запускают команду через exec на той же SSH-сессии; для команд выключения обрыв связи после отправки считается успехом. Для Linux команды идут в login-shell; выключение требует прав sudo.
* Таймаут подключения — 4 секунды; при выключенном ПК интерфейс не зависает. Команды оболочки на Windows выполняются через cmd или powershell (переключатель в профиле).

## NFS

* Подключение: [Directory] → [NFS network]. Адрес: [nfs://host/export/path] или [host:/export/path], например [nfs://192.168.1.10/mnt/media].
* Голый адрес [nfs://host] без пути и кнопка [Connect] показывают список экспортов сервера (MOUNT v3); выберите папку из списка. [Up] поднимается по папкам до списка экспортов, затем в локальное хранилище.
* [Discover] ищет серверы NFS в локальной сети через mDNS (_nfs._tcp), если сервер анонсирует этот сервис.
* [UID] и [GID] — идентификаторы AUTH_SYS, по умолчанию 0 (root/anonymous). Если экспорт использует root_squash или доступ ограничен, укажите uid/gid пользователя сервера. Логин и пароль для NFSv3 не используются.
* Видео и аудио воспроизводятся потоково с перемоткой через loopback-прокси; изображения и текст загружаются в кэш с прогрессом.
* [Copy], [Cut], [Paste], [Rename], [Delete] работают на NFS и между NFS и локальным хранилищем. Последние 4 адреса хранятся в [Recent]; [Clear] сбрасывает UID/GID.
* На сервере должны быть включены NFSv3 по TCP, rpcbind/portmapper (порт 111) и mountd.

## Media servers (Plex / Jellyfin / Emby)

* [Directory] → [Media servers]. Введите адрес ([http://host:8096] для Jellyfin/Emby, [http://host:32400] для Plex) или нажмите [Discover LAN].
* Plex: кнопка [Plex PIN] выдаёт 4-значный код для https://plex.tv/link. Также можно ввести логин и пароль Plex-аккаунта и нажать [Sign in]; если в аккаунте включена двухфакторная защита, используйте Plex PIN.
* Jellyfin: [Quick Connect] создаёт код, который нужно подтвердить в веб-интерфейсе сервера (Quick Connect), либо войдите по [User] + [Password] кнопкой [Sign in].
* Emby: вход по [User] + [Password] кнопкой [Sign in]. Quick Connect — функция Jellyfin, Emby его не поддерживает.
* [Trust self-signed HTTPS] нужен только для HTTPS-адресов с самоподписанным или локальным сертификатом (например, [https://192.168.1.10:8920] или reverse-proxy). Для обычного http:// его включать не нужно.
* Сохранённые серверы открываются как папки: библиотеки, «Continue watching», поиск [Search], постеры загружаются лениво. [X] удаляет сервер.
* Видео воспроизводится напрямую (Direct Play, без транскодирования). Внешние субтитры .srt/.ass/.vtt подхватываются автоматически. Позиция просмотра синхронизируется с сервером и локально по имени файла и размеру.
* 3D Blu-ray ISO и MVC MKV воспроизводятся, если сервер отдаёт файл (Emby, SMB, NFS, WebDAV, локально). Jellyfin не индексирует .iso в библиотеке — это ограничение Jellyfin, а не плеера.

## URL-video

* [Directory] → [URL-video]: прямая ссылка на медиафайл (http:// или https://), например веб-камера, NAS или интернет-радио.
* [Play]: плеер проверяет ссылку (HEAD-запрос) и сразу начинает воспроизведение. Тип файла определяется по расширению или типу ответа: видео, аудио или изображение.
* Авторизация: можно вписать [user:pass@] в URL или заполнить поля [User]/[Password] (Basic auth). В этом случае поток идёт через локальный прокси с поддержкой перемотки.
* [Trust self-signed HTTPS]: разрешить непроверенный сертификат (нужен только для HTTPS с самоподписанным сертификатом).
* Папки через http:// не перечисляются: URL — это один файл. [Up] возвращает в локальное хранилище. Последние 4 ссылки запоминаются.

## Основные настройки (Правая колонка)

* [Ambient]: Фоновая подсветка, реагирующая на цвета видео.
* [Wrap (Projection)]: Выбор проекции фоновой подсветки ([Flat], [180°], [360°], [Fisheye]).
* [3D]: Включение нейросетевого конвертера 2D в 3D для обычных видео. Четыре режима — [Neural], [Motion], [Hybrid (flow)] и экспериментальный [Neural NPU]: [Motion] меньше нагружает систему, но работает только если в кадре присутствует движение; [Hybrid (flow)] берёт ключевые карты от нейросети и достраивает глубину между ними по движению изображения на GPU, поэтому 3D не отстаёт от картинки; [Neural NPU] пробует NNAPI/Hexagon с проверкой по времени (отказ кэшируется, чтобы не тратить время на повторные пробы на том же устройстве/модели), откатывается на новую fp16-модель на GPU и пишет в лог разбивку pack/wait/native/post/apply. Во всех режимах на ZipDepth (Neural, Hybrid, Neural NPU) подготовка кадра (RGBA→RGB/квантизация) и пост-обработка глубины вынесены с главного потока. Hybrid использует новую fp16-модель v3, Neural — проверенную старую fp16. Нативное стерео (Flat SBS/OU по имени файла и MVC MKV или 3D Blu-ray ISO) распознаётся автоматически: конвертер для него не нужен, а MVC декодируется программно и требует запаса CPU.
* [Edge Fade / Curve]: Сглаживание краев и искривление экрана для комфорта. Curve применяется ко всем плоским экранам: обычному 2D, 2D→3D, Flat SBS/OU и MVC/3D Blu-ray; сферические VR 180°/360° не изгибаются.
* [Tracks]: Выбор аудиодорожек и субтитров, внешние субтитры, авто-субтитры и перевод (подробнее — в разделе «Субтитры»).
* [Encrypt (Vault)]: Окно шифрования файлов 4-значным PIN-кодом.

## Боковые панели (Крылья)

Нажмите [Preferences/VR], [Audio] или [Visuals], чтобы открыть расширенные настройки:

### Mods / Preferences (Левая панель)

* [Crop]: Автоматическое или ручное обрезание черных полос. Для среза черных полос нужен светлый кадр, чтобы полосы не сливались с черным фоном в кадре. При необходимости перенажмите кнопку [Crop] или [Auto re-scan]. Автокроп может приводить к подергиванию кадра.
* [VR Video]: Выбор формата VR-видео ([Mono]/[SBS]/[OU] для [180°] и [360°]).
* [Speed]: Ускорение/замедление видео от 0.25x до 4x.
* [Refresh Rate]: Переключение дисплея в [100 Hz] или [120 Hz] (если поддерживается). [120 Hz] может сделать воспроизведение видео более плавным, но одновременно с включенным режимом 3D Neural могут наблюдаться микрофризы и повышенная нагрузка на шлем. Также [120 Hz] могут приводить к мерцанию, особенно светлых участков.
* [Transparency]: Прозрачность фона. Режим [Alpha-packed] распаковывает упакованную SBS-fisheye маску (packed alpha) из шести сегментов по углам и центру кадра (обычно красный канал на чёрном фоне), а не делает цветовой key. Пустой фон вырезается, объекты переднего плана накладываются на реальное passthrough с камер шлема. Файлы с суффиксом [_alpha] распознаются автоматически. [Channel] выбирает канал (Red/Green/Blue/Luma), [Invert matte] меняет полярность, [Matte level] и [Edge softness] настраивают границу. Также доступны [Source alpha] и ключ по цвету с [Key strength], [Edge softness], [Area priority] и [Pick color (Пипетка)].
* [Passthrough]: Фон реального мира с камер шлема (Mixed Reality). Включается автоматически вместе с прозрачностью.

### Audio (Правая панель)

* [Spatial Audio]: Пространственный звук (привязка к экрану).
* [EQ & Reverb]: 3-полосный эквалайзер, настройка реверберации и лимитера для защиты от перегрузок.
* [Master Volume]: Вертикальный ползунок громкости.
* [Visualizer...]: Процедурная музыкальная визуализация: 8 бесконечных сцен — классические 7 (Assemblage Point, Luminous Egg, Dreaming, Wind of Intent, Silent Knowledge, The Eagle, Four Directions) и Sound Wave (светящиеся ленты звуковой волны). Для аудиофайлов включается автоматически; для видео нажмите [In video: Visualizer], чтобы скрыть видеоряд и оставить звук. Форма: Square, Circle или 180° sphere, основной оттенок ([Hue]) и [Hue: Auto/Fixed], ползунок Reaction to music. Яркость усиливает кик; контраст обратный: в тихих местах выше, при громком/барабанном воздействии ниже. При каждом запуске плеера визуализация поверх видео выключена ([In video: Video]) и запоминается только на текущую сессию.

### 2D-3D Tweaks / Depth (Правая панель)

* Тонкая настройка нейросетевого 3D: сила глубины, разделение глаз (IPD), сглаживание, демпфирование движения.
* [Presets]: Сохранение до 3-х профилей настроек.
* [Eye height]: Ручная калибровка высоты глаз.
* [IPD]: Межзрачковое расстояние 32–80 мм (64 мм — нейтраль). Влияет на все стереоформаты: 2D→3D (масштаб параллакса), VR 180°/360°, Flat SBS/OU и MVC/3D Blu-ray (сдвиг выборки каждого глаза).

### Visuals & Filters (Левая и Правая панели)

* **Базовая коррекция:** [Sharpening] (по умолчанию 100%), [Saturation], [Contrast], [Gamma].
* [Калейдоскоп]: ""Сворачивает"" видеокадр, образуя узоры калейдоскопа.
* [Цвет]: Изоляция цвета (Color Isolation), [Tritone], поворот/отражение кадра.
* [Hands]: Вид на контроллерах: [Off] / [Mittens] (непрозрачные варежки) / [Claws] (клешни-пинцер). По умолчанию [Off] — виден только луч. Кнопка переключает режим по кругу. Варежки сжимаются от триггера и хвата, клешни защёлкиваются триггером и сжимаются от хвата. Руки видны поверх любого видео (включая 2D→3D и VR 180°/360°), в том числе при скрытой панели; отслеживание рук не используется.
* [Фильтры (Night)]: Режимы [Neon], [IR], [HDR]. Кнопка [Flashlight: ON/OFF] включает сам фонарик отдельно — остальные фильтры работают и без него. Кнопка [Flash depth: ON/OFF] включает отслеживание глубины для фонарика (ближние объекты светятся сильнее дальних); по умолчанию выключено, чтобы не запускать нейросеть глубины, когда она не нужна. Кнопка [Source: Head/Controller] выбирает источник — взгляд или луч правого контроллера. Также настраиваются затемнение, яркость, диаметр луча, высота, виньетирование и глобальный оттенок ([Hue]).

## Субтитры

Откройте [Tracks] в правой колонке (или [Audio] → [Tracks]). Там находятся выбор дорожек, задержка, размер и цвет субтитров, загрузка внешних файлов и блок AUTO SUBTITLES.

### Дорожки и внешние субтитры

* В списке SUBTITLES выберите [Off] или нужную дорожку: встроенную в файл, sidecar-файл рядом с видео или внешнюю/серверную. Выбранная дорожка сразу отображается на экране.
* [Load external subtitle  (.srt .vtt .ass .ssa .idx)] открывает браузер файлов: поддерживаются .srt, .vtt, .ass, .ssa и VobSub (.idx вместе с .sub). Файл читается на месте и запоминается как ручная дорожка. Для VobSub картинки декодируются как PGS.
* Встроенные текстовые дорожки извлекаются из контейнера при выборе (для локальных файлов). На сетевых потоках (SMB, NFS, WebDAV, HTTP/TorrServe, медиасерверы) полное извлечение встроенных текстовых дорожек отключено, чтобы не тормозить видео: используйте внешний .srt или авто-субтитры. Live-PGS работает для MVC 3D ISO.
* [Subtitle delay]: сдвиг субтитров кнопками [-0.5], [-0.1], [+0.1], [+0.5] и [Reset]. Значение сохраняется.
* [Subtitle scale]: размер субтитров; цветные кнопки ниже выбирают цвет текста.

### Авто-субтитры (TinyASR)

* [Search: Auto]: язык распознавания речи для субтитров. Нажимайте, чтобы переключать: Auto (язык определяется по звуку, для встроенного пака en-ru-uk) или конкретный язык установленных паков TinyASR. Настройка субтитров отдельная и не меняет язык клавиатуры и микрофона.
* [Generate subtitles]: распознать речь в текущем видео и создать дорожку Auto (язык). Работает для локальных файлов и сетевых потоков (SMB, NFS, WebDAV, UPnP/медиасерверы, HTTP/TorrServe). Аудио выбранной дорожки декодируется через Media3 + FFmpeg (поэтому работают AC-3, E-AC-3, DTS, TrueHD), речь обрабатывает TinyASR. Субтитры появляются по ходу обработки, не дожидаясь конца фильма; во время работы кнопка становится [Cancel generating...].
* [Live subtitles (AC-3/DTS)]: субтитры в реальном времени из звука, который сейчас играет плеер (тот же Media3/FFmpeg-поток, поэтому работают AC-3/DTS/TrueHD). Нажмите ещё раз, чтобы остановить; при перемотке захват перезапускается с новой позиции; субтитры формируются по мере просмотра, а не заранее на весь фильм.
* [Translate to: ...]: язык перевода: Original only (без перевода), Русский, English, Español, Français, Italiano, Português, 日本語. По умолчанию — Русский.
* [Translate] / [Translate active track]: переводит авто-субтитры или выбранную текстовую дорожку (встроенную, sidecar или внешнюю). Язык исходника определяется автоматически. Перевод потоковый: переведённые реплики появляются по мере готовности и показываются отдельной дорожкой (например, Auto ru→en).
* Переводить можно только языки ru, en, es, fr, it, pt и ja (пары без английского идут через английский). Если язык исходника не поддерживается, сгенерируйте авто-субтитры на поддерживаемом языке или выберите подходящую текстовую дорожку.
* [Install translation model from device]: выбор папки на устройстве с файлами модели Mozilla Firefox Translations (model.xxyy.intgemm.alphas.bin, lex.50.50.xxyy.s2t.bin, vocab.xxyy.spm; для ja — srcvocab и trgvocab). Поддерживаются пары en↔ru/es/fr/it/pt/ja. Модель en→ru уже встроена и работает без скачивания.
* При первом переводе на другую пару приложение предложит скачать модель из интернета (показывается размер и запрос подтверждения). Без интернета установите модель из папки на устройстве.
* Перевод PGS/VobSub (картинок) невозможен — в них нет текста. Песни, музыка и сильный шум распознаются хуже — это ограничение модели; для песен помогает ручной выбор языка в [Search] вместо Auto.
* Потоковые авто-субтитры читают файл вторым соединением, поэтому на медленном сетевом источнике могут делить канал с воспроизведением видео.

## Vault (Шифрование)

Вы можете зашифровать свои видео 4-значным кодом.

* [Live-режим]: Позволяет смотреть зашифрованные видео ""на лету"" напрямую с диска без создания временных копий (мгновенный запуск).
* [Permanently]: Полная расшифровка файла с удалением оригинала.
* Для шифрования текущего видео нажмите кнопку Encrypt, введите 4-значный код, нажмите шифрование, после чего повторите 4-значный код (клавиша [Clear] очищает ввод). Шифрование бывает быстрым ([Fast] — только заголовки) и полным ([Full Encryption]). Полное занимает время и требует для расшифровки ""Live"" дополнительное место в памяти устройства. Для того чтобы просто спрятать файлы от взгляда случайного пользователя, рекомендуется [Fast] (выбрано по умолчанию).

## Полезные фишки

* [Resume (Продолжить)]: Если вы прервали длинный фильм (дольше 10 минут), плеер предложит продолжить с момента остановки. Позиция сохраняется по имени файла и размеру, поэтому один и тот же фильм продолжается с любого источника — локально, USB, SMB, NFS, WebDAV, URL или медиасервер; у Plex/Jellyfin/Emby приоритет у позиции сервера.
* [Auto-Play]: Автоматический переход к следующему видео в папке.
* [Follow Head]: Интерфейс всегда будет ""висеть"" перед вашим взглядом.
* [Eco Mode]: Отключает лишние эффекты рендеринга для экономии батареи и снижения тепловыделения.
* [FPS]: Показывает текущий FPS и справочный счётчик устаревших кадров STALE в формате FPS/STALE. В идеале FPS должно быть от 60 и выше; STALE на Quest 3 обычно 10–30 и может доходить до ~70 — это не влияет на Auto и не снижает render scale. Рядом выводится нагрузка шлема в процентах (до 100%).
* [Scale / Render scale]: пресеты 0.2x, 0.3x, 0.5x, 0.75x, 1.0x, 1.25x, 1.5x, 2.0x, 2.5x, 3.0x, 4.0x и режим Auto. При каждом запуске плеера включается Auto. Auto выбирает лучший пресет по разрешению исходного видео (например, 360p — до 1.0x, 720p — до 2.0x) с учётом 3D-конвертера, цветового ключа, фильтров, изгиба, Ambient и визуализатора (бюджет 88%); при неизвестном разрешении ставится 1.5x. Нагрузка измеряется по OVR Metrics (время GPU приложения к бюджету кадра), при недоступности — по оценке. Если измеренная нагрузка GPU держится от 95% (или устойчиво падает FPS, когда OVR-метрика GPU недоступна), шкала снижается на один пресет за раз с предупреждением. STALE показывается только для информации (на Quest 3 10–30 и даже до ~70 stale-кадров — норма) и сам по себе шкалу не снижает; низкий FPS при комфортной нагрузке GPU шкалу тоже не снижает. Кнопка [FFR 2x] в этом окне — экспериментальный переключатель: ON принудительно ставит render scale 2.00x и включает фиксированный foveated rendering High (чёткий центр, периферия дешевле), нагрузочный guard на это время приостановлен; OFF возвращает Auto/ручной пресет и выключает foveation. При чистой установке FFR 2x включён по умолчанию.
";
        private const string HelpEnglish = @"# Quick Guide

* The interface consumes resources. Hide the interface while watching videos.

## Controller Controls

* [Trigger]: File selection, button presses, slider dragging, and seeking.
* [Grip] **+ Hand Movement:**
  * Point at the menu — **drag the UI panel** in space.
  * Point at an open window (Help, text viewer, on-screen keyboard) — **drag that window**.
  * Point at the video — **rotate the screen** or orbit the VR sphere (for 180°/360° videos).
* [Right Stick]:
  * *Up/Down:* Volume control (when the beam is not on lists) or page scrolling in folders.
  * *Left/Right:* Video seeking (or comfortable 30° VR sphere rotation).
* [Button A (right) / X (left)]: Play / Pause.
* [Button B (right) / Y (left)]:
  * *Short press:* Hide / Show interface.
  * *Hold (3 sec):* Open exit menu.
* The beam stays on the controller whose button was pressed last (trigger, grip, A/X, B/Y or stick click).
* [Stick Click (Axis Click)]: Center VR view or reset screen position.

## File Manager

* **Navigation:** Folders are displayed on the left, videos and images on the right. Use the bottom arrows or stick to scroll pages.
* **Context Menu:** Make a **long press** on a file or empty space in the file list to open the menu: [Copy], [Cut], [Paste], [Rename], [Delete].
* **Virtual Keyboard:** Appears when text input is needed (e.g., for SMB/NFS/media server connections or renaming). The keyboard can be grabbed with **Grip and dragged** if it covers input fields; its position is kept for the rest of the run.
* **Sources:** Local storage, **USB drives**, **SMB** (Windows network shares; [Discover] — search, [Connect] — connect), **NFS** (Linux/NAS NFSv3 exports), **UPnP** (home media servers), **WebDAV**, direct **URL-video** (http/https) links and **Plex / Jellyfin / Emby media servers** are supported.
* **Long loading:** a **[Processing...]** window is shown while opening a folder, resolving a stream, probing MVC/ISO and preparing the first frame; it closes when playback is ready or an error occurs.

## WebDAV

* Connect: [Directory] → [WebDAV]. Address: [webdav://host/path] or [webdavs://host/path] (HTTPS). Yandex Disk example: [webdav://webdav.yandex.ru]. The address may also point at a file: [webdav://host/path/movie.mp4] opens the file right away.
* [User]/[Password]: login and password (Basic auth). For Yandex Disk and Nextcloud you can enable [Bearer token] and enter an OAuth token or app password.
* [Trust self-signed HTTPS]: allow an untrusted certificate for this connection. Needed only for HTTPS with a self-signed or local certificate; for plain http:// it should stay off.
* [Connect]: opens the server folder; navigation works like the regular file manager. [Up] at the server root returns to local storage.
* Video and audio stream directly (with seeking); images are buffered into a temporary folder with a progress bar.
* The last 4 servers are remembered in the [Recent] list; [X] removes an entry, [Clear] clears the input fields (the [Recent] list stays untouched). Passwords stay in the app's private storage and are never displayed or logged.
* File operations ([Copy], [Cut], [Paste], [Rename], [Delete]) work on WebDAV and between WebDAV and local storage.
* Text files (.txt, .md) from WebDAV open in the text editor: they download to the app's private temp folder (1 MB limit), can be edited and saved back to the server with [Save].

## SSH / SFTP

* Connect: [Directory] → [SSH / SFTP]. A profile stores name, host, port, user, OS (Windows 10/11 or Linux), auth (password or private key) and its command buttons.
* Passwords, private keys, passphrases and command history are encrypted by an Android Keystore key (AES-256-GCM) and never reach PlayerPrefs, profile JSON or logs. If the Keystore key is lost, secrets cannot be restored — enter them again.
* Private key: [Private key] → pick a file (OpenSSH or PEM, 256 KB limit; press [Allow files] if the folder is not readable). The passphrase is stored in Keystore too.
* [Generate key] creates a new Ed25519 pair (the private key is encrypted with the passphrase above when set and reaches Keystore after [Save]). [Public key...] shows the ssh-ed25519 AAAA... line for authorized_keys: [Copy] puts it on the clipboard, [Save...] offers to save id_ed25519.pub to this device (a folder on the headset) or to an SMB server from the list (a folder on the PC).
* The first connection shows the server key's SHA-256 fingerprint: [Trust & connect] stores it. If the fingerprint changes, the connection is blocked until you explicitly press [Replace key & connect]. [Forget host key] in the profile clears the trust.
* [Files] opens the home folder in the regular browser (sftp://profile/path): video and audio stream with seeking, images and text (txt, md) are downloaded to a temp folder. [Copy], [Cut], [Paste], [Rename], [Delete] and saving screenshots into an SFTP folder work.
* [Console] opens the SSH console: a PTY shell with line-oriented output (^C interrupts, Tab completes, Esc cancels). Full-screen apps (vim, htop, top) are not supported. [Command...] sends one line to the shell, [History] holds the last 50 commands (encrypted), [Reconnect] reopens the shell, [Files] jumps to the browser.
* [Buttons] are per-profile command buttons: label, command, ask-before-running. A new Windows profile gets [Shutdown PC] (shutdown /s /t 0); templates add restart, cancel shutdown and lock. In the console, buttons run via exec on the same SSH session; for shutdown-like commands a dropped connection after sending counts as success. On Linux commands use the login shell; power-off needs sudo rights.
* Connect timeout is 4 seconds, so the UI never hangs on a powered-off PC. Windows commands run through cmd or powershell (switch in the profile).

## NFS

* Connect: [Directory] → [NFS network]. Address: [nfs://host/export/path] or [host:/export/path], for example [nfs://192.168.1.10/mnt/media].
* A bare address [nfs://host] with [Connect] lists the server's exports (MOUNT v3); pick a folder from the list. [Up] climbs folders to the export list and then back to local storage.
* [Discover] finds NFS servers on the local network via mDNS (_nfs._tcp), if the server advertises the service.
* [UID] and [GID] are AUTH_SYS ids, default 0 (root/anonymous). If the export uses root_squash or restricts access, enter the server user's uid/gid. NFSv3 does not use a login or password.
* Video and audio stream with seeking through the loopback proxy; images and text are cached with progress.
* [Copy], [Cut], [Paste], [Rename] and [Delete] work on NFS and between NFS and local storage. The last 4 addresses are kept in [Recent]; [Clear] resets UID/GID.
* The server must enable NFSv3 over TCP, rpcbind/portmapper (port 111) and mountd.

## Media servers (Plex / Jellyfin / Emby)

* [Directory] → [Media servers]. Enter the address ([http://host:8096] for Jellyfin/Emby, [http://host:32400] for Plex) or press [Discover LAN].
* Plex: [Plex PIN] shows a 4-digit code for https://plex.tv/link. You can also enter the Plex account login/password and press [Sign in]; if the account uses two-factor authentication, use Plex PIN.
* Jellyfin: [Quick Connect] creates a code to approve in the server web UI (Quick Connect), or sign in with [User] + [Password] via [Sign in].
* Emby: sign in with [User] + [Password] via [Sign in]. Quick Connect is a Jellyfin feature; Emby does not support it.
* [Trust self-signed HTTPS] is needed only for HTTPS addresses with a self-signed or local certificate (for example [https://192.168.1.10:8920] or a reverse proxy). For plain http:// leave it off.
* Saved servers open as folders: libraries, Continue watching, [Search], with lazily loaded posters. [X] removes a server.
* Video is played directly (Direct Play, no transcoding). External .srt/.ass/.vtt subtitles are picked up automatically. Playback position is synced with the server and locally by file name + size.
* 3D Blu-ray ISO and MVC MKV play when the server serves the file (Emby, SMB, NFS, WebDAV, local). Jellyfin does not index .iso files in its library — that is a Jellyfin limitation, not the player's.

## URL-video

* [Directory] → [URL-video]: a direct media link (http:// or https://), for example a web camera, NAS or internet radio.
* [Play]: the player checks the link (HEAD request) and starts playback right away. The file kind is detected from the extension or the response type: video, audio or image.
* Authentication: put [user:pass@] into the URL or fill [User]/[Password] (Basic auth). In that case the stream goes through a local proxy with seeking support.
* [Trust self-signed HTTPS]: allow an untrusted certificate (only needed for HTTPS with a self-signed certificate).
* http:// does not list folders: a URL is a single file. [Up] returns to local storage. The last 4 links are remembered.

## Main Settings (Right Column)

* [Ambient]: Background lighting that reacts to video colors.
* [Wrap (Projection)]: Select ambient lighting projection ([Flat], [180°], [360°], [Fisheye]).
* [3D]: Enables the neural 2D to 3D converter for ordinary videos. Four modes — [Neural], [Motion], [Hybrid (flow)] and the experimental [Neural NPU]: [Motion] is less demanding on the system but only works when there is movement in the frame; [Hybrid (flow)] takes neural keyframes and fills the depth between them from image motion on the GPU, so the 3D does not lag behind the picture; [Neural NPU] tries NNAPI/Hexagon with a timed validation (rejections are cached so later launches skip the probe on the same device/model), falls back to the new fp16 model on the GPU and logs a pack/wait/native/post/apply split. In all ZipDepth modes (Neural, Hybrid, Neural NPU) frame packing (RGBA→RGB/quantization) and depth post-processing run off the main thread. Hybrid uses the new fp16 v3 model, Neural keeps the proven old fp16 model. Native stereo (Flat SBS/OU from the file name, and MVC MKV or 3D Blu-ray ISO) is detected automatically and does not need the converter; MVC is decoded in software and needs CPU headroom.
* [Edge Fade / Curve]: Edge smoothing and screen curvature for comfort. Curve applies to every flat screen: 2D, 2D→3D, Flat SBS/OU and MVC/3D Blu-ray; spherical VR 180°/360° is not bent.
* [Tracks]: Select audio tracks and subtitles, load external subtitles, generate auto subtitles and translate them (see the Subtitles section).
* [Encrypt (Vault)]: File encryption window with a 4-digit PIN code.

## Side Panels (Wings)

Press [Preferences/VR], [Audio], or [Visuals] to open advanced settings:

### Mods / Preferences (Left Panel)

* [Crop]: Automatic or manual black bar cropping. A bright frame is needed for black bar cropping so the bars don't blend with the black background in the frame. Re-press the [Crop] or [Auto re-scan] button if necessary. Auto-crop may cause frame stuttering.
* [VR Video]: Select VR video format ([Mono]/[SBS]/[OU] for [180°] and [360°]).
* [Speed]: Speed up/slow down video from 0.25x to 4x.
* [Refresh Rate]: Switch display to [100 Hz] or [120 Hz] (if supported). [120 Hz] can make video playback smoother, but with 3D Neural mode enabled, micro-stutters and increased headset load may occur. [120 Hz] can also cause flickering, especially in bright areas.
* [Transparency]: Background transparency. [Alpha-packed] unpacks the packed SBS-fisheye matte from six segments in the frame corners and centre strips (usually red on black), rather than performing a colour key. Empty background is cut out and foreground objects composite over the headset camera passthrough. Files with an [_alpha] suffix are detected automatically. [Channel] picks Red/Green/Blue/Luma, [Invert matte] flips bright/dark background, and [Matte level] with [Edge softness] tune the cutout. [Source alpha] and colour-key modes with [Key strength], [Edge softness], [Area priority] and [Pick color (Eyedropper)] remain available.
* [Passthrough]: Real-world camera background (Mixed Reality). Enabled automatically together with transparency.

### Audio (Right Panel)

* [Spatial Audio]: Spatial sound (tied to the screen).
* [EQ & Reverb]: 3-band equalizer, reverb adjustment, and limiter to protect against overloads.
* [Master Volume]: Vertical volume slider.
* [Visualizer...]: Procedural music visualization: 8 endless scenes — the seven classics (Assemblage Point, Luminous Egg, Dreaming, Wind of Intent, Silent Knowledge, The Eagle, Four Directions) plus Sound Wave (luminous ribbon waveforms). Audio files switch it on automatically; for video press [In video: Visualizer] to hide the picture while sound continues. Frame: Square, Circle or 180° sphere; base hue ([Hue]) with [Hue: Auto/Fixed]; Reaction to music. Kick drives brightness; contrast is inverse to musical impact — higher in quiet passages, lower under loud/drum-heavy passages. On every player start the in-video visualizer is off ([In video: Video]) and is remembered only for the current session.

### 2D-3D Tweaks / Depth (Right Panel)

* Fine-tune neural 3D: depth strength, eye separation (IPD), smoothing, motion damping.
* [Presets]: Save up to 3 settings profiles.
* [Eye height]: Manual eye height calibration.
* [IPD]: Interpupillary distance 32–80 mm (64 mm is neutral). Affects all stereo formats: 2D→3D (parallax scale), VR 180°/360°, Flat SBS/OU and MVC/3D Blu-ray (per-eye sampling shift).

### Visuals & Filters (Left and Right Panels)

* **Basic correction:** [Sharpening] (default 100%), [Saturation], [Contrast], [Gamma].
* [Kaleidoscope]: ""Folds"" the video frame to create kaleidoscope patterns.
* [Color]: Color Isolation, [Tritone], frame rotation/mirroring.
* [Hands]: Controller look: [Off] / [Mittens] (opaque mittens) / [Claws] (pincer claws). Default is [Off] — only the ray is shown. The button cycles the mode. Mittens squeeze with trigger and grip, claws snap shut on the trigger and brace on grip. Hands render above any video (including 2D→3D and VR 180°/360°), even with the panel hidden; no hand tracking is used.
* [Filters (Night)]: [Neon], [IR], [HDR] modes. [Flashlight: ON/OFF] toggles the flashlight itself separately, so the other filters work without it. [Flash depth: ON/OFF] enables depth tracking for the flashlight (near objects light up more than far ones); it is off by default so the depth network is not run when it is not needed. [Source: Head/Controller] switches the source between the gaze and the right controller ray. Also adjusts darkening, brightness, beam diameter/height, vignetting, and global [Hue].

## Subtitles

Open [Tracks] in the right column (or [Audio] → [Tracks]). It contains the track list, subtitle delay, size and colour, the external file browser and the AUTO SUBTITLES block.

### Tracks and external subtitles

* In the SUBTITLES list pick [Off] or a track: embedded in the file, a sidecar file next to the video, or an external/server track. The selected track is shown on screen immediately.
* [Load external subtitle  (.srt .vtt .ass .ssa .idx)] opens the file browser: .srt, .vtt, .ass, .ssa and VobSub (.idx together with .sub) are supported. The file is read in place and kept as a manual track. VobSub bitmaps are decoded like PGS.
* Embedded text tracks are extracted from the container when selected (for local files). On network streams (SMB, NFS, WebDAV, HTTP/TorrServe, media servers) full embedded text extraction is disabled so video stays smooth: use an external .srt or auto subtitles. Live PGS works for MVC 3D ISO.
* [Subtitle delay]: shift subtitles with [-0.5], [-0.1], [+0.1], [+0.5] and [Reset]. The value is saved.
* [Subtitle scale]: subtitle size; the colour buttons below choose the text colour.

### Auto subtitles (TinyASR)

* [Search: Auto]: speech recognition language for subtitles. Press to cycle: Auto (language detected from audio, for the bundled en-ru-uk pack) or a specific language of installed TinyASR packs. Subtitle settings are independent from the keyboard and microphone language.
* [Generate subtitles]: transcribe speech in the current video into an Auto (language) track. Works for local files and network streams (SMB, NFS, WebDAV, UPnP/media servers, HTTP/TorrServe). Audio of the selected track is decoded through Media3 + FFmpeg (so AC-3, E-AC-3, DTS and TrueHD work) and processed by TinyASR. Cues appear while processing, without waiting for the whole film; while running the button becomes [Cancel generating...].
* [Live subtitles (AC-3/DTS)]: real-time captions from the sound the player is playing right now (the same Media3/FFmpeg stream, so AC-3/DTS/TrueHD work). Tap again to stop; seeking restarts capture at the new position; cues are produced as you watch rather than for the whole film in advance.
* [Translate to: ...]: translation target: Original only (no translation), Русский, English, Español, Français, Italiano, Português, 日本語. Default is Русский.
* [Translate] / [Translate active track]: translates auto subtitles or the selected text track (embedded, sidecar or external). The source language is detected automatically. Translation is streaming too: translated cues appear as they are ready and are shown as a separate track (for example, Auto ru→en).
* Only ru, en, es, fr, it, pt and ja can be translated (pairs without English go through English). If the source language is not supported, generate auto subtitles in a supported language or use a suitable text track.
* [Install translation model from device]: pick a device folder containing Mozilla Firefox Translations files (model.xxyy.intgemm.alphas.bin, lex.50.50.xxyy.s2t.bin, vocab.xxyy.spm; for ja — srcvocab and trgvocab). Supported pairs: en↔ru/es/fr/it/pt/ja. The en→ru model is built in and needs no download.
* On the first translation with another pair the app offers to download the model from the Internet (size shown, confirmation required). Offline, install the model from a folder on the device.
* PGS/VobSub bitmap subtitles cannot be translated (they contain no text). Songs, music and heavy noise are recognized less accurately — that is a model limitation; for songs choose the language manually in [Search] instead of Auto.
* Streaming auto subtitles read the file over a second connection, so on a slow network source they may share bandwidth with video playback.

## Vault (Encryption)

You can encrypt your videos with a 4-digit code.

* [Live mode]: Allows watching encrypted videos ""on the fly"" directly from disk without creating temporary copies (instant launch).
* [Permanently]: Full file decryption with original deletion.
* To encrypt the current video, press the Encrypt button, enter a 4-digit code, press encrypt, then repeat the 4-digit code ([Clear] clears the input). Encryption can be fast ([Fast] — headers only) or full ([Full Encryption]). Full encryption takes time and requires additional device memory for ""Live"" decryption. To simply hide files from casual viewers, [Fast] encryption is recommended (selected by default).

## Useful Features

* [Resume]: If you interrupted a long movie (over 10 minutes), the player offers to continue from where you stopped. The position is saved by file name + size, so the same film resumes from any source — local, USB, SMB, NFS, WebDAV, URL or media server; for Plex/Jellyfin/Emby the server's position wins.
* [Auto-Play]: Automatic transition to the next video in the folder.
* [Follow Head]: The interface will always ""hang"" in front of your view.
* [Eco Mode]: Disables unnecessary rendering effects to save battery and reduce heat generation.
* [FPS]: Shows the current FPS and the informational STALE frame counter in FPS/STALE format. Ideally FPS should be 60 or higher; on Quest 3 STALE is usually 10-30 and may reach ~70 — it does not affect Auto and never lowers the render scale. The headset load in percent (up to 100%) is shown next to it.
* [Scale / Render scale]: presets 0.2x, 0.3x, 0.5x, 0.75x, 1.0x, 1.25x, 1.5x, 2.0x, 2.5x, 3.0x, 4.0x and Auto. Auto is always on when the player starts. Auto picks the best preset for the source video resolution (for example 360p — up to 1.0x, 720p — up to 2.0x) taking the 3D converter, colour key, filters, curve, Ambient and visualizer into account (88% budget); an unknown source resolution falls back to 1.5x. Load is measured from OVR Metrics (app GPU time vs frame budget), or estimated when unavailable. If measured GPU load stays at 95%+ (or FPS stays low when OVR GPU time is unavailable), the scale is lowered one preset at a time with a warning. STALE is shown for information only (10-30 and even up to ~70 stale frames are normal on Quest 3) and never lowers the scale by itself; low FPS with comfortable GPU load does not lower it either. The [FFR 2x] button in this window is an experimental toggle: ON forces render scale 2.00x with fixed foveated rendering High (sharp centre, cheaper periphery) and pauses the load guard; OFF restores Auto/manual and turns foveation off. FFR 2x is enabled by default on a clean install.";

        private GameObject _helpPanel;
        private RectTransform _helpWindowRect;
        private RectTransform _helpContentRect;
        private TextMeshProUGUI _helpTitle;
        private TextMeshProUGUI _helpText;
        private TextMeshProUGUI _helpFooter;
        private readonly TextMeshProUGUI[] _helpLanguageLabels = new TextMeshProUGUI[HelpTabLabels.Length];
        private RectTransform _helpScrollTrack;
        private RectTransform _helpScrollThumb;
        private float _helpContentHeight;
        private float _helpScroll;
        // The initial tab follows the device language; a language we do not
        // translate falls back to English. Resolved in BuildHelpPanel rather
        // than in a field initializer: Application.systemLanguage throws when
        // called from a MonoBehaviour constructor in the editor.
        private int _helpLanguage = HelpLanguageEnglish;
        private bool _helpDrag;
        private Vector3 _helpDragStartHand;
        private Vector3 _helpDragStartPos;

        private bool IsHelpOpen => _helpPanel != null && _helpPanel.activeSelf;

        private void BuildHelpPanel(RectTransform root)
        {
            // Japanese text needs glyphs the bundled LiberationSans lacks.
            EnsureCjkFontFallback();
            _helpLanguage = DetectHelpLanguage();

            const float w = HelpWindowWidth;
            const float h = HelpWindowHeight;
            const float pad = HelpWindowPad;

            var panelImage = CreatePanel(root, "HelpPanel",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 20f, true);
            // Opaque fill: the main panel must not ghost through the help text.
            panelImage.color = new Color(PanelFill.r, PanelFill.g, PanelFill.b, 1f);
            panelImage.raycastTarget = false;
            _helpPanel = panelImage.gameObject;
            _helpWindowRect = (RectTransform)panelImage.transform;

            // Orange-neon frame, same as the Directory and context windows.
            var panelRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (panelRim != null)
                panelRim.color = new Color(1f, 0.58f, 0.05f, 1f);

            _helpTitle = CreateText(_helpWindowRect, "HelpTitle", "Help", 34f,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(_helpTitle.rectTransform, pad, 22f, 500f, 48f);

            // Language tabs at the top of the window.
            const float tabW = 110f, tabGap = 4f;
            var tabX = 548f;
            for (var i = 0; i < HelpTabLabels.Length; i++)
            {
                var index = i;
                var tab = CreateButton(_helpWindowRect, "HelpLang" + i, HelpTabLabels[i],
                    tabX, 28f, tabW, 48f, () => SetHelpLanguage(index), RowFill, 18f);
                _helpLanguageLabels[i] = tab.GetComponentInChildren<TextMeshProUGUI>();
                tabX += tabW + tabGap;
            }

            // Close button at the top-right.
            var close = CreateButton(_helpWindowRect, "HelpClose", "\u0425",
                w - pad - 56f, 24f, 56f, 56f, HideHelp, RowFill, 28f);
            var closeLabel = close.GetComponentInChildren<TextMeshProUGUI>();
            if (closeLabel != null)
                closeLabel.color = AccentMagenta;

            CreateGradientBar(_helpWindowRect, "HelpHeaderLine", pad, 94f, w - pad * 2f, 2f);

            // Clipped scrolling viewport; the body never draws over the header
            // or footer while it is scrolled.
            var viewportImage = CreateImage(_helpWindowRect, "HelpViewport",
                new Color(0f, 0f, 0f, 0f), pad, HelpViewportTop, HelpViewportWidth, HelpViewportHeight);
            viewportImage.raycastTarget = false;
            viewportImage.gameObject.AddComponent<RectMask2D>();

            _helpText = CreateText(viewportImage.transform, "HelpContent", string.Empty, 22f,
                TextAlignmentOptions.TopLeft, TextMain);
            _helpText.textWrappingMode = TextWrappingModes.Normal;
            _helpText.overflowMode = TextOverflowModes.Overflow;
            _helpText.richText = true;
            _helpText.lineSpacing = 16f;
            _helpText.raycastTarget = false;
            _helpContentRect = _helpText.rectTransform;
            _helpContentRect.anchorMin = new Vector2(0f, 1f);
            _helpContentRect.anchorMax = new Vector2(0f, 1f);
            _helpContentRect.pivot = new Vector2(0f, 1f);
            _helpContentRect.anchoredPosition = Vector2.zero;
            _helpContentRect.sizeDelta = new Vector2(HelpContentWidth, HelpViewportHeight);

            // Draggable scrollbar on the right edge of the viewport: 18 px wide
            // so the beam can grab the thumb comfortably.
            var track = CreateImage(_helpWindowRect, "HelpScrollTrack",
                new Color(1f, 1f, 1f, 0.10f), pad + HelpViewportWidth + 2f, HelpViewportTop, ScrollBarWidth,
                HelpViewportHeight);
            track.sprite = RoundedSprite(Mathf.RoundToInt(ScrollBarWidth * 0.5f));
            track.type = Image.Type.Sliced;
            track.raycastTarget = true;
            _helpScrollTrack = track.rectTransform;

            var thumb = CreateImage(track.transform, "HelpScrollThumb",
                new Color(0.45f, 0.75f, 1f, 0.85f), 0f, 0f, ScrollBarWidth, 80f);
            thumb.sprite = RoundedSprite(Mathf.RoundToInt(ScrollBarWidth * 0.5f));
            thumb.type = Image.Type.Sliced;
            thumb.raycastTarget = true;
            _helpScrollThumb = thumb.rectTransform;
            _helpScrollThumb.anchorMin = new Vector2(0f, 1f);
            _helpScrollThumb.anchorMax = new Vector2(0f, 1f);
            _helpScrollThumb.pivot = new Vector2(0f, 1f);
            _helpScrollThumb.anchoredPosition = Vector2.zero;
            _helpScrollThumb.sizeDelta = new Vector2(ScrollBarWidth, 80f);

            _helpFooter = CreateText(_helpWindowRect, "HelpFooter", HelpFooterRussian, 17f,
                TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(_helpFooter.rectTransform, pad, 912f, w - pad * 2f, 26f);

            RefreshHelpLanguageButtons();
            _helpScrollTrack.gameObject.SetActive(false);

            _helpPanel.SetActive(false);
        }

        private void ShowHelp()
        {
            if (_helpPanel == null)
                return;

            CloseWings();
            _helpDrag = false;
            _helpPanel.SetActive(true);
            _helpPanel.transform.SetAsLastSibling();
            RefreshHelpContent(false);
            RaiseOverlays();
        }

        private void HideHelp()
        {
            _helpDrag = false;
            if (_helpPanel != null)
                _helpPanel.SetActive(false);
        }

        private void SetHelpLanguage(int language)
        {
            if (_helpLanguage == language)
                return;

            _helpLanguage = language;
            RefreshHelpContent(true);
        }

        private void RefreshHelpLanguageButtons()
        {
            for (var i = 0; i < _helpLanguageLabels.Length; i++)
                if (_helpLanguageLabels[i] != null)
                    SetToggleState(_helpLanguageLabels[i], _helpLanguage == i);
        }

        private static int DetectHelpLanguage()
        {
            switch (Application.systemLanguage)
            {
                case SystemLanguage.Russian: return HelpLanguageRussian;
                case SystemLanguage.Japanese: return HelpLanguageJapanese;
                case SystemLanguage.Spanish: return HelpLanguageSpanish;
                case SystemLanguage.French: return HelpLanguageFrench;
                case SystemLanguage.Italian: return HelpLanguageItalian;
                case SystemLanguage.Portuguese: return HelpLanguagePortugueseBr;
                default: return HelpLanguageEnglish;
            }
        }

        private void RefreshHelpContent(bool resetScroll)
        {
            if (_helpText == null || _helpContentRect == null)
                return;

            var language = Mathf.Clamp(_helpLanguage, 0, HelpSources.Length - 1);
            var source = HelpSources[language];
            var rich = HelpMarkdownToTmp(source, out var title);

            if (_helpTitle != null)
                _helpTitle.text = title;
            if (_helpFooter != null)
                _helpFooter.text = HelpFooters[language];

            _helpContentRect.sizeDelta = new Vector2(HelpContentWidth, HelpViewportHeight);
            _helpText.text = rich;
            _helpText.ForceMeshUpdate(true, true);

            var height = Mathf.Max(_helpText.preferredHeight + 8f, HelpViewportHeight + 4f);
            _helpContentRect.sizeDelta = new Vector2(HelpContentWidth, height);
            _helpContentHeight = height;

            RefreshHelpLanguageButtons();

            if (resetScroll)
                _helpScroll = 0f;

            ApplyHelpScroll();
        }

        private void ScrollHelp(float delta)
        {
            if (!IsHelpOpen)
                return;

            _helpScroll += delta;
            ApplyHelpScroll();
        }

        private void ApplyHelpScroll()
        {
            if (_helpContentRect == null)
                return;

            var maxScroll = Mathf.Max(0f, _helpContentHeight - HelpViewportHeight);
            _helpScroll = Mathf.Clamp(_helpScroll, 0f, maxScroll);
            _helpContentRect.anchoredPosition = new Vector2(0f, _helpScroll);

            var trackHeight = HelpViewportHeight;
            var thumbHeight = Mathf.Max(48f,
                trackHeight * trackHeight / Mathf.Max(trackHeight, _helpContentHeight));
            UpdateContinuousScrollBar(_helpScrollTrack, _helpScrollThumb, ScrollBarWidth,
                trackHeight, thumbHeight, maxScroll, _helpScroll);
        }

        /// <summary>Starts dragging the Help scrollbar while the beam is on its track.</summary>
        private bool TryBeginHelpScrollDrag()
        {
            if (!IsHelpOpen || _helpScrollTrack == null || !_helpScrollTrack.gameObject.activeInHierarchy ||
                !PointerInRectangle(_helpScrollTrack))
                return false;

            var maxScroll = Mathf.Max(0f, _helpContentHeight - HelpViewportHeight);
            if (maxScroll <= 1f)
                return false;

            var trackHeight = HelpViewportHeight;
            var thumbHeight = Mathf.Max(48f,
                trackHeight * trackHeight / Mathf.Max(trackHeight, _helpContentHeight));
            var fraction = Mathf.Clamp01(_helpScroll / maxScroll);

            return BeginScrollDragAtPointer(_helpScrollTrack, trackHeight, thumbHeight, fraction, f =>
            {
                if (!IsHelpOpen)
                    return;

                _helpScroll = Mathf.Clamp01(f) * Mathf.Max(0f, _helpContentHeight - HelpViewportHeight);
                ApplyHelpScroll();
            });
        }

        private bool IsHandOverHelp(HandState hand)
        {
            if (!IsHelpOpen || _helpWindowRect == null || _camera == null || !hand.tracked)
                return false;

            var rect = (RectTransform)transform;
            var ray = new Ray(hand.position, hand.aim);
            var plane = new Plane(rect.forward, rect.position);

            if (!plane.Raycast(ray, out var enter) || enter <= 0f)
                return false;

            var world = ray.GetPoint(enter);
            var screen = RectTransformUtility.WorldToScreenPoint(_camera, world);
            return RectTransformUtility.RectangleContainsScreenPoint(_helpWindowRect, screen, _camera);
        }

        private void DragHelp(Vector3 handPosition)
        {
            if (_helpWindowRect == null)
                return;

            var delta = handPosition - _helpDragStartHand;

            // The window lives in canvas space, so a world-space hand delta has
            // to be expressed in the canvas axes (and scale) before applying it.
            if (_helpWindowRect.parent != null)
                delta = _helpWindowRect.parent.InverseTransformVector(delta);

            _helpWindowRect.localPosition = _helpDragStartPos + delta * HelpDragGain;
        }

        // The bundled LiberationSans has no CJK glyphs, so the Japanese tab
        // would render as empty boxes. Once per run, build a dynamic TMP font
        // asset from a CJK font and register it as a global fallback; without
        // one the tab still opens, glyphs just fall back to boxes and a
        // warning is logged.
        private static bool _cjkFallbackReady;

        private static void EnsureCjkFontFallback()
        {
            if (_cjkFallbackReady) return;
            _cjkFallbackReady = true;

            // Bundled CJK font (Assets/Resources). OS-installed font names are
            // not available on the Quest, so the bundled file is the one
            // that works on device.
            try
            {
                var bundled = Resources.Load<Font>("NotoSansCJKjp-Regular");
                if (bundled != null)
                {
                    RegisterCjkFallback(bundled, "NotoSansCJKjp-Regular (bundled)");
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Bundled CJK font load failed: " + ex.Message);
            }

            try
            {
                string[] names = null;
                try { names = Font.GetOSInstalledFontNames(); } catch { /* API missing on this platform */ }

                string pick = null;
                if (names != null)
                {
                    // Explicit Japanese builds first, then any CJK variant
                    // (SC/TC still cover thousands of kanji), then Noto.
                    pick = PickFont(names, "cjk jp")
                        ?? PickFont(names, "japan")
                        ?? PickFont(names, "hiragino")
                        ?? PickFont(names, "cjk")
                        ?? PickFont(names, "noto");
                }

                if (pick == null)
                {
                    Debug.LogWarning("[KuruPlayer] No system CJK font found; Japanese help text may show boxes.");
                    return;
                }

                var osFont = Font.CreateDynamicFontFromOSFont(pick, 90);
                if (osFont == null)
                    return;

                RegisterCjkFallback(osFont, pick + " (runtime CJK fallback)");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] CJK font fallback failed: " + ex.Message);
            }
        }

        private static void RegisterCjkFallback(Font font, string name)
        {
            var asset = TMP_FontAsset.CreateFontAsset(font);
            if (asset == null)
                return;

            asset.name = name;
            TMP_Settings.fallbackFontAssets.Add(asset);
            Debug.Log("[KuruPlayer] CJK font fallback: " + name);
        }

        private static string PickFont(string[] names, string hint)
        {
            foreach (var name in names)
                if (!string.IsNullOrEmpty(name) &&
                    name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                    return name;
            return null;
        }

        /// <summary>
        /// Converts the bundled Markdown-style guide into a single TMP rich
        /// text block. H1 becomes the window title; H2/H3 become coloured
        /// headings; bullet levels become indented bullets.
        /// </summary>
        public static string HelpMarkdownToTmp(string markdown, out string title)
        {
            title = "Help";
            var sb = new StringBuilder(8192);
            var normalized = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = normalized.Split('\n');
            var hasContent = false;

            foreach (var rawLine in lines)
            {
                var line = rawLine.TrimEnd();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("# ", StringComparison.Ordinal))
                {
                    title = HelpPlainTitle(line.Substring(2));
                    continue;
                }

                if (line.StartsWith("### ", StringComparison.Ordinal))
                {
                    if (hasContent) sb.Append('\n');
                    sb.Append("<size=25><color=#C4AEFF>")
                        .Append(HelpInline(line.Substring(4).Trim()))
                        .Append("</color></size>\n");
                    hasContent = true;
                    continue;
                }

                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    if (hasContent) sb.Append('\n');
                    sb.Append("<size=30><color=#7CD2FF>")
                        .Append(HelpInline(line.Substring(3).Trim()))
                        .Append("</color></size>\n");
                    hasContent = true;
                    continue;
                }

                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("* ", StringComparison.Ordinal))
                {
                    var indent = line.Length - trimmed.Length;
                    var item = trimmed.Substring(2).Trim();

                    if (indent >= 2)
                        sb.Append("\u00A0\u00A0\u00A0\u00A0<color=#A993FF>\u2022</color>\u00A0\u00A0");
                    else
                        sb.Append("<color=#6EC8FF>\u2022</color>\u00A0\u00A0");

                    sb.Append(HelpInline(item)).Append('\n');
                    hasContent = true;
                    continue;
                }

                if (hasContent) sb.Append('\n');
                sb.Append(HelpInline(trimmed)).Append('\n');
                hasContent = true;
            }

            return sb.ToString();
        }

        private static string HelpPlainTitle(string value)
        {
            return (value ?? string.Empty).Replace("**", string.Empty).Replace("*", string.Empty).Trim();
        }

        /// <summary>Escapes TMP markup and turns **bold** / *italic* into tags.</summary>
        private static string HelpInline(string input)
        {
            var sb = new StringBuilder(input.Length + 16);
            var bold = false;
            var italic = false;

            for (var i = 0; i < input.Length; i++)
            {
                var c = input[i];
                if (c == '[')
                {
                    var close = input.IndexOf(']', i + 1);
                    if (close > i)
                    {
                        sb.Append("<color=#9E59FF><b>")
                          .Append(HelpInline(input.Substring(i + 1, close - i - 1)))
                          .Append("</b></color>");
                        i = close;
                        continue;
                    }
                }

                if (c == '*')
                {
                    if (i + 1 < input.Length && input[i + 1] == '*')
                    {
                        sb.Append(bold ? "</b>" : "<b>");
                        bold = !bold;
                        i++;
                        continue;
                    }

                    sb.Append(italic ? "</i>" : "<i>");
                    italic = !italic;
                    continue;
                }

                if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else if (c == '&') sb.Append("&amp;");
                else sb.Append(c);
            }

            if (bold) sb.Append("</b>");
            if (italic) sb.Append("</i>");
            return sb.ToString();
        }
    }
}
