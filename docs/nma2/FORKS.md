# Откуда взялись изменения

За основу взят [архивный Nexus Mods App на ревизии 48284f3](https://github.com/Nexus-Mods/NexusMods.App/tree/48284f38c2d91e53904b41093090fbaa8b5113ed). Это независимая сборка. История разработки оригинала доступна в его репозитории. Лицензия основного проекта сохранена в [LICENSE.md](../../LICENSE.md).

Изменения в других ветках сравнивались по конкретным сбоям и возможности проверить поведение на локальных данных. Ссылки ведут на изученные ревизии. Реализация в NMA2 в ряде случаев отличается от исходной.

## Использованные решения

| Проект и первоисточники | Что изменено в NMA2 | Как проверить |
| --- | --- | --- |
| **Metal Mod Manager** · [запуск на Windows](https://github.com/grvsmalik/Metal-Mod-Manager/commit/33935887f0d5a90f1ae8131d110181ad7c458c33), [телеметрия](https://github.com/grvsmalik/Metal-Mod-Manager/commit/2a9ad98f689770c29e9da7f44927a61c30d20cea), [идентификатор клиента](https://github.com/grvsmalik/Metal-Mod-Manager/commit/8ca7cf3397f2b3a5080ffb7f93e967d7cff9b28f), [ссылки nxm](https://github.com/grvsmalik/Metal-Mod-Manager/commit/ca7864dc558231f0a8d409ba3e26b94f3801b338) | Регистрация службы реестра для поиска игр, обработка повторяющихся доменов, удаление отправки аналитики и отчётов о сбоях. Для OAuth нужен собственный клиент. При старте менеджер оставляет системный обработчик ссылок в покое. | Запуск локального режима без аккаунта. Проверка зависимостей готовой сборки. |
| **SilverModManager** · [сохранение настроек](https://github.com/CaptSilver/SilverModManager/commit/2504cf769c6c957694975d7d348bf5b390fc7eae) | JSON записывается во временный файл рядом с целевым и заменяет предыдущую версию после завершения записи. При ошибке сохраняются старые настройки. | `AtomicSettingsTests` имитирует сбой сериализации. |
| **Apocrypha** · [неполные загрузки](https://github.com/Jeagermeister/Apocrypha/commit/1bbe9e01c7d397502f528fb727d687a7ab626721), [закрытие окна](https://github.com/Jeagermeister/Apocrypha/commit/b2d0091227626ddebe6695968c16ebf1706afe6d) | Проверка длины ответа, диапазона байтов и версии файла при возобновлении. Изменено сохранение состояния окна, чтобы не задерживать закрытие приложения. | `DownloadIntegrityTests`, `--self-test` и закрытие главного окна. |
| **NMA Community Edition** · [запуск с REDmod](https://github.com/RoLuNeo080521/NMA-CommunityEdition/commit/bd67e866064ec6058e6119132571b9ba12cdd809), [аргументы развёртывания](https://github.com/RoLuNeo080521/NMA-CommunityEdition/commit/bb91886536eaa8bdbf6c5b24f686bb42a610bdd4), [удаление модов](https://github.com/RoLuNeo080521/NMA-CommunityEdition/commit/1b61a1baed8fed3b78ee225a68134ac6e2b396ae), [упаковка CET](https://github.com/RoLuNeo080521/NMA-CommunityEdition/commit/ee3070d6a5b0418fa83d896de62dcc4aefb92100) | Аргумент `-modded` зависит от наличия REDmod. Исправлена обработка пробелов в пути к игре. Удалённый из игры манифест скрывает мод в порядке загрузки. Распознаются каталоги Cyber Engine Tweaks с `init.lua` без полного пути. | `LaunchArgumentsTests`, `PathBasedInstallerTests`, `RedModDeployToolTests` на изолированной установке. |
| **NMA Community Edition** · [переименования](https://github.com/RoLuNeo080521/NMA-CommunityEdition/commit/d99aab8fc343f6bb3dc384af99d8265f3fa36683), [неизвестная версия игры](https://github.com/RoLuNeo080521/NMA-CommunityEdition/commit/957b23a44a9e0190d541d87d281e62e4c4d7dc44) | На Rust реализовано сопоставление имён и версий с различением вариантов 2K и 4K, частей и языков. Если нет списка оригинальных файлов магазина, начальное состояние игры дополняется последующими внешними изменениями вне применённых модов. | `NativeUpdateMatcherTests`, `LocalGameBaselineTests`, тесты синхронизации. |
| **Lilypad** · [поток интерфейса](https://github.com/xlc2022/lilypad-mod-manager/commit/4bfcb018baf9d357c4719b49fb64a827ca5aa674), [ошибки запуска](https://github.com/xlc2022/lilypad-mod-manager/commit/0551b277f5c82cf2574bf1f553f1df1588f463d2) | Обновление окна входа выполняется в потоке интерфейса. При ошибке запуска выводится пояснение с кодом завершения. | `ManagerUsabilityTests` проверяет русские и английские сообщения. Реальный вход не входит в локальный тест. |
| **Afterburn** · [пояснение конфликтов](https://github.com/raine423-afk/afterburn/commit/37aa77b822e303623a78c22a2568ab96de20ddf6), [выбор папки](https://github.com/raine423-afk/afterburn/commit/0ce412cce44f3f0c0595087903b1db0ccf8f0994) | Для каждого типа результата проверки есть пояснение и действие. Выбранное расположение архивов запоминается сразу. После перезапуска старые папки остаются подключёнными. | `NmaWindowTests`, `ManagerUsabilityTests`. |
| **ancientdeit/NexusMods.App** · [предварительная проверка](https://github.com/ancientdeit/NexusMods.App/commit/800edc975c9ae4402f1adbdf2ef8ed02142380ab) | Идея разделить проверку и запись файлов. На странице «Проверка модов» можно проверить архивы и создать копию профиля. Список реальных изменений в игре строится отдельно, после работы установщиков. | `ArchiveReviewTests`, `CheckpointTests`, переход к просмотру изменений в `NmaWindowTests`. |

## Собственные решения NMA2

- Менеджер и игровые интеграции остаются на C# и Avalonia. В Rust перенесено сопоставление версий и написана проверка содержимого ZIP и 7z. Формат обмена описан в [документации тестов](TESTING.md).
- Снимки хранятся как отдельный тип профиля с сохранением иерархии и приоритетов. Для восстановления всегда создаётся копия. Источник и текущая установка не перезаписываются.
- Ручная регистрация игры проверяет её основной файл. Индекс привязан к папке, чтобы новая копия игры не унаследовала список файлов старой. Отключённый диск не считается пустой игрой.
- Резервная копия оригинала получает отдельную ссылку на хранилище, даже если такое же содержимое уже есть у другого мода. Папки после отмены изменений удаляются только пустыми.
- Русский текст собран в ресурсах. Проверяются ключи, заполнители и доступ из C#. Штатная сборка работает с локальной базой контрольных сумм.

## Границы переноса

В сборку не перенесены ключи других приложений, каналы публикации, автообновление из сторонних репозиториев и автоматическое переназначение ссылок. Снимок профиля зависит от локального хранилища. Перед сменой менеджера нужна отдельная резервная копия игры и пользовательских файлов.

## Компоненты

- [SMAPI](https://github.com/Pathoschild/SMAPI/tree/fd73446090cd71f4948f34ba8c428e45aa0a3ebf) подключён через закреплённый подмодуль. Используются исходники Toolkit и CoreInterfaces.
- Для штатного извлечения архивов на Windows использованы `7z.exe`, `7z.dll` и `License.txt` из [официального 7-Zip 26.06](https://github.com/ip7z/7zip/releases/tag/26.06). SHA-256 загруженного пакета `7z2606-x64.exe` совпал с [манифестом WinGet](https://github.com/microsoft/winget-pkgs/blob/master/manifests/7/7zip/7zip/26.06/7zip.7zip.installer.yaml) и равен `9B697F65ECC2D9B0152F5EE96D72DDE522A7827690349D9307935DACF40F42EC`. Установщик не нужен при сборке.
- В предварительной проверке используются [zip](https://docs.rs/zip/) и [sevenz-rust2](https://docs.rs/sevenz-rust2/0.28.0/sevenz_rust2/struct.ArchiveReader.html). Разрешённые версии зафиксированы в [Cargo.lock](../../native/nma2-engine/Cargo.lock).
- При публикации скрипт формирует `THIRD-PARTY-NOTICES.txt` по зависимостям .NET и Rust. Лицензионные файлы, вложенные в пакеты, копируются в `licenses`.
