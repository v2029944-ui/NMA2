# Skyrim SE, Fallout 4 · Порядок плагинов

При применении профиля и запуске игры из левого меню NMA2 предлагает проверить изменившийся `plugins.txt`. До подтверждения окно можно закрыть или нажать «Отмена». Игра при этом не запускается. Внешняя программа тоже может менять список. Перед записью NMA2 повторно сверяет содержимое, рассчитанный порядок и объяснения с показанным вариантом. После изменения списка нужно повторить просмотр.

- Числа показывают места среди активных строк в `plugins.txt`. Прочерк означает отсутствие строки. Отключённые записи не занимают активных мест. Встроенные модули и записи CCC могут загружаться игрой автоматически вне списка.
- Внешние записи остаются в своём порядке перед управляемыми. Если прочитанный заголовок активного внешнего плагина требует загружать управляемый файл раньше, NMA2 остановится до записи. Добавьте оба плагина в один профиль или отключите зависимый плагин во внешнем менеджере и повторите просмотр. Если внешнего файла нет или заголовок прочитать не удалось, NMA2 укажет это в строке без предположений о зависимостях.
- Если NMA2 не может прочитать заголовок найденного на диске активного внешнего плагина, его можно осмотреть в списке. Применение заблокировано, пока нельзя исключить зависимость от управляемого файла. Исключение допускается, когда все управляемые плагины явно требуют этот внешний мастер и ни один не удаляется. Его позиция перед всем блоком уже определена. Предупреждение остаётся.
- Для управляемых плагинов учитываются обязательные мастер-файлы из заголовков. Из готовых к загрузке плагинов сначала идут мастера, далее учитывается приоритет группы в профиле и при равенстве имя. Неактивная обязательная зависимость, цикл или нечитаемый заголовок останавливают применение.
- Приоритет перезаписи файлов определяет, какая версия конкретного файла попадает в папку игры. Порядок плагинов задаёт последовательность загрузки активных модулей. Анализа конфликтов отдельных записей внутри ESP здесь нет.

## Проверка через LOOT

Чтобы оставить текущий список, отмените диалог. Откройте [LOOT](https://loot.github.io/) отдельно для того же издания игры. Проверьте сообщения для уже развёрнутых плагинов. Ещё не записанные файлы из плана в LOOT могут быть недоступны. После любых правок закройте утилиту, заново откройте предпросмотр и сравните порядок. NMA2 не запускает LOOT, не считывает его базу правил и может переставить управляемые плагины при следующем применении.

## English

The left menu's Apply and Launch actions review changes to `plugins.txt` before deployment. Cancel closes the review without starting the game or applying profile files. The manager checks the source bytes and rendered result again before applying. If an external tool edited the file, open a new preview.

Positions count active list entries only. A dash means the entry is absent. Disabled entries have no active position. The game can load implicit and CCC modules outside this list. External entries keep their order before managed plugins. If an active external plugin needs a managed master first, manage both in the same profile or disable the external dependent before trying again. An unreadable or absent external header is identified as unverified in the preview. If a present, active external file has an unreadable header, the preview blocks applying an uncertain order. When every managed plugin requires that external master and none is being removed, it must already load before the entire block. The warning remains visible in this case. Managed plugins follow required dependencies. Among available plugins, masters, then profile priority and name determine order. Missing masters, cycles and invalid headers block application.

Use [LOOT](https://loot.github.io/) separately with the same edition to check messages about deployed plugins. After editing, close LOOT and inspect a fresh NMA2 preview. No LOOT rules are imported. File replacement priorities and record-level ESP conflicts are distinct from plugin load order. NMA2 does not modify records or generate patches here.
