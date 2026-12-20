# Резервная копия библиотеки NMA2

Команда работает локально с обычной закрытой папкой `DataModel`. В неё должны входить `MnemonicDB.rocksdb` и `Archives` с файлами NX. Она читает схему без миграции, сохраняет базу и локальные архивы, проверяет копию и открывает её только для чтения. Отдельные настройки, сохранения, папка игры, дополнительные хранилища и внешние файлы NMA в неё не входят. Связи сохраняются в базе. Имена внешних архивов, размеры и доступные контрольные суммы можно посмотреть в `snapshot.json`.

**Храните резерв в закрытом месте.** База и её служебные файлы могут содержать личные сведения и пути. Не прикладывайте их к отчётам. Контрольные суммы позволяют обнаружить повреждение. Открывайте только собственные копии из доверенных источников.

1. Штатно закройте NMA2 и другие программы, которые могут записывать в эту библиотеку. Дождитесь завершения загрузок. Если есть сообщение о прерванном применении, сначала сохраните журнал и файлы игры.
2. Определите путь к данным. Обычно на Windows это `%LOCALAPPDATA%\NMA2\DataModel`, в переносимой версии папка `NMA2\DataModel` рядом с программой. В Linux используйте `$XDG_DATA_HOME/NMA2/DataModel` или `~/.local/share/NMA2/DataModel`. Проверьте пути в настройках, особенно если вы меняли место хранения архивов.
3. Выберите достаточно свободное место для развёрнутой копии, желательно на другом диске. Родительская папка должна существовать. Папки назначения должны быть новыми и находиться вне источника. При изменённых путях или внешних ссылках сохраните остальные архивы отдельно.
4. Выполните команды из папки программы. Замените пути на свои. Пример для PowerShell с установленным .NET 10 показан ниже. Самодостаточная сборка также принимает эти параметры через `NMA2.exe`. Дождитесь завершения каждого процесса и проверьте код выхода.

```powershell
dotnet .\NMA2.dll --library backup "$env:LOCALAPPDATA\NMA2\DataModel" "D:\Backups\NMA2-01"
if ($LASTEXITCODE) { throw 'Копирование не завершилось' }
dotnet .\NMA2.dll --library verify "D:\Backups\NMA2-01"
if ($LASTEXITCODE) { throw 'Проверка не пройдена' }
dotnet .\NMA2.dll --library restore "D:\Backups\NMA2-01" "D:\Restored\DataModel"
if ($LASTEXITCODE) { throw 'Восстановление не завершилось' }
```

При успехе код выхода равен 0. Команда сообщает версию схемы, число локальных файлов и число исключённых внешних архивов. Локальная проверка сравнивает полный список файлов двух папок, размеры и SHA-256. Отдельно проверяются манифест, идентификатор базы и поддержка схемы. Сохраните весь каталог снимка вместе с `snapshot.json.sha256`. Этот файл содержит 32 байта контрольной суммы.

Восстановление создаёт отдельную папку. Настройки приложения и активная библиотека не переключаются. Проверьте результат и наличие всех внешних архивов, прежде чем решать, какую библиотеку использовать. Оставьте исходный каталог и предыдущую проверенную копию. Папка с окончанием `.incomplete` может остаться после сбоя. Не используйте её как завершённый снимок.

## Проверка и перенос связанных архивов NMA

Обычная копия сохраняет внешние ссылки. Если исходный диск будет отключён, заранее соберите нужные файлы NX в одной локальной папке без вложенных каталогов. В ней можно оставить исходные имена или переименовать архивы. Менеджер читает только выбранную папку и сравнивает размер и SHA-256 с записями базы. Команда `match` не создаёт копию. При недостающих файлах она выводит их имена и завершается с кодом 2. Старые ссылки без SHA-256 тоже требуют ручной проверки.

**Включаются целые архивы NX.** Они могут содержать другие моды и личные данные. Используйте эту возможность только для своих резервов и файлов, которые можно копировать. Проверьте место на диске. Не публикуйте снимок.

```powershell
dotnet .\NMA2.dll --library match "D:\Backups\NMA2-01" "E:\NMA\Archives"
if ($LASTEXITCODE) { throw 'Не все архивы найдены' }
dotnet .\NMA2.dll --library pack "D:\Backups\NMA2-01" "D:\Backups\Full-01" "E:\NMA\Archives"
if ($LASTEXITCODE) { throw 'Снимок не собран' }
dotnet .\NMA2.dll --library verify "D:\Backups\Full-01"
if ($LASTEXITCODE) { throw 'Проверка не пройдена' }
dotnet .\NMA2.dll --library restore "D:\Backups\Full-01" "D:\Restored\DataModel"
if ($LASTEXITCODE) { throw 'Восстановление не завершилось' }
```

Если нужен только восстановленный каталог, после успешного `match` выполните `--library restore-with-archives <снимок> <новая папка DataModel> <папка NX>`. Оба способа оставляют базу побайтно неизменной. Менеджер включает найденные файлы в локальное хранилище восстановленной библиотеки. На неё распространяются правила очистки NMA2. Исходные ссылки сохраняются в базе, локальные копии имеют приоритет. Переносимый снимок использует формат 2. Стандартные копии формата 1 поддерживаются по-прежнему. Дополнительные корни хранилища NMA2 эта команда не собирает.

## Если прервалось применение

Закройте игру и менеджер. Сохраните локальную копию каталога `NMA2/Recovery` из папки данных и затронутых каталогов игры вместе со скрытыми файлами `.nma2-*.bak` и `.nma2-*.tmp`. В журнале `Target` обозначает целевой путь, `Previous` хранит путь к прежнему файлу, `Staged` указывает на подготовленную замену. Величины `OldHash` и `NewHash` содержат отпечатки XXH3. Они отличаются от SHA-256, используемого при копировании библиотеки.

Фаза `Preparing` относится к подготовке, `Publishing` означает, что замена могла начаться, `Committed` записывается после подтверждения базы перед удалением резервов. Авария между заменой и сменой фазы возможна. Одна фаза не доказывает состояние каждого файла.

Если распаковка оборвалась в фазе `Preparing`, NMA2 сверит состояние базы, все оригиналы и отсутствие резервных копий. Короткие фрагменты перечислены в подтверждении по количеству. После подтверждения они останутся рядом с целевыми файлами под именами `.nma2-*.tmp.incomplete`. NMA2 не использует их как готовую замену. После переноса каждого фрагмента проверяется его содержимое. При несовпадении остаются и сохранённый файл, и журнал. Сохраните эти файлы для разбора. При совпадении имён, подмене содержимого после просмотра или неподтверждённом состоянии оригинала восстановление остановится.

Откройте профиль той же установки игры и нажмите «Применить». При наличии журнала менеджер блокирует индексацию и новое применение. Сначала он показывает число затронутых файлов и примеры имён. Операция касается общей папки игры для всех её профилей. Отмена оставляет файлы как есть.

* Если база ещё не подтвердила изменения, можно вернуть прежние файлы и убрать проверенные новые файлы.
* Если база уже подтвердила изменения и файлы им соответствуют, можно завершить очистку временных копий.
* После подтверждения менеджер повторяет проверку. При ручной правке, потере нужного оригинала, повреждении журнала или журнале старого формата остановитесь и сохраните обе версии. Не удаляйте каталог восстановления ради обхода защиты. При потере всего каталога обнаружить прерванную операцию по журналу уже невозможно.

После восстановления проверьте результат. Для применения выбранного профиля потребуется отдельное действие. Копия базы не восстанавливает папку игры.

## English

Close NMA2 and all other writers. Choose an existing parent directory on a drive with room for a full copy. Use new destination names outside the source. For example, in the extracted Linux distribution run each command only after the previous command exits with code 0.

```sh
./nma2-app --library backup "${XDG_DATA_HOME:-$HOME/.local/share}/NMA2/DataModel" /mnt/backup/NMA2-01
./nma2-app --library verify /mnt/backup/NMA2-01
./nma2-app --library restore /mnt/backup/NMA2-01 /mnt/restore/DataModel
```

The default store contains `MnemonicDB.rocksdb` and flat NX files under `Archives`. Check the configured paths. In portable mode, look under `NMA2/DataModel` beside the executable. Keep linked NMA archives and custom archive folders separately. The manifest lists external links by name, size and available digest. Game folders, saves, account files and separate settings are outside the snapshot.

Keep the entire snapshot private. The database may contain personal paths and metadata. Only open trusted local snapshots. SHA-256 checks detect corruption and cannot authenticate the publisher. Verification compares the file list, sizes, hashes, database identity and supported schema. Restore opens the copy read-only and leaves your current store and settings untouched. Retain the source until you have independently verified the result, including external dependencies. Ignore unfinished `.incomplete` directories.

To include linked archives, first run `--library match <snapshot> <NX folder>`. Only direct NX children of the selected folder are matched by size and SHA-256. Missing archives or links without a digest stop the operation. Use `--library pack <snapshot> <new snapshot> <NX folder>` to create a format 2 snapshot, then verify and restore as above. Alternatively use `--library restore-with-archives <snapshot> <new DataModel> <NX folder>` to restore directly. Only proceed if you can copy **entire NX archives**, including unrelated contents. Restored copies become local archives subject to NMA2 cleanup. The original links remain in the database. Local content takes priority. Additional custom archive roots remain excluded.

If extraction stopped during `Preparing`, NMA2 checks the database, all originals and the absence of backups. The confirmation reports the number of short fragments. Confirming keeps them beside their targets as `.nma2-*.tmp.incomplete`, without installing them. NMA2 rechecks the contents of the retained fragments before retiring the journal. A mismatch leaves both the preserved file and the journal in place. Keep these files for inspection. A name collision, an edit since review or an unexpected original blocks the operation.

After an interrupted deployment, preserve `NMA2/Recovery`, the affected game folders, hidden `.nma2-*.bak` originals and `.nma2-*.tmp` staging files. The journal records intended paths and XXH3 fingerprints. A pending journal blocks reindexing and applying again. Open a profile for that installation and choose Apply to inspect the interrupted operation. The game folder is shared by all its profiles. Review the count and sample filenames before confirming. Cancel leaves files untouched. NMA2 rechecks the plan, rolls back uncommitted files or finishes cleanup for a verified commit. Review the result before applying again. Preserve both versions and stop if there are conflicting edits, missing originals, a damaged journal or an older journal format. Do not discard the recovery directory. Losing it entirely prevents detection. A library backup does not restore the game folder.
