# Проверка профилей других менеджеров

В мастере импорта выберите **Mod Organizer 2** или **Vortex**. Перейти с результата можно только назад. Этот экран не создаёт профиль и не переносит файлы. Для записи на диске нет ни установщика, ни подключения к базе. Не выбирайте чужой сетевой каталог. Полностью закройте второй менеджер, чтобы избежать смены файлов во время чтения.

## Mod Organizer 2

Выберите корень стандартного экземпляра. Ожидаются каталоги `profiles`, `mods`, `downloads`, `overwrite`. Номер строки соответствует файлу [modlist.txt](https://github.com/ModOrganizer2/modorganizer/blob/4ba22f0d8b6f9e08e44008b8395cd774551b4ebe/src/profile.cpp) без комментариев. Это не номер плагина в игре. Строки с минусом отключены, звёздочка обозначает неуправляемую запись, разделители показаны отдельно. Для plugins.txt и loadorder.txt показано число записей. Проверьте порядок, ручные правки, виртуальные каталоги и непустую папку overwrite отдельно.

Сведения об установке берутся из [meta.ini](https://github.com/ModOrganizer2/modorganizer/blob/4ba22f0d8b6f9e08e44008b8395cd774551b4ebe/src/modinforegular.cpp) и [файла .meta](https://github.com/ModOrganizer2/modorganizer/blob/4ba22f0d8b6f9e08e44008b8395cd774551b4ebe/src/downloadmanager.cpp) рядом с архивом. Для отметки о совпадении ID нужны непустой поддерживаемый архив, совпадение игры, мода и конкретного файла. Несколько установочных файлов требуют выбора. Совпадение имени и версии недостаточно. Проверенных хешей оригинальных архивов в этом наборе данных нет. Размер и ID не доказывают побайтовое совпадение. Если архив отсутствует, найдите его в исходной библиотеке или скачайте у автора. Пути вне корня и пользовательское перенаправление каталогов не подхватываются.

При совпадении ID Nexus и игры мастер может найти переименованный архив в downloads. Если подходящих архивов несколько, он показывает до трёх имён и оставляет выбор пользователю. Другие источники, скрытые или прерванные загрузки и противоречивые сведения требуют отдельной проверки в MO2.

Чтобы сравнить две копии, выберите строку с совпавшими ID, нажмите «Сравнить архив» и укажите другой локальный ZIP или 7z. Проверка сравнивает размер, затем SHA-256 файлов, повторно сверяет сведения о выбранной записи и допускает отмену. Архивы не распаковываются. Совпадение не доказывает происхождение. Вторая жёсткая ссылка на тот же файл тоже даст совпадение. Эта проверка ничего не говорит об изменённых файлах в папке установленного мода.

## Vortex

Выберите файл [vortex.deployment.json](https://github.com/Nexus-Mods/Vortex/blob/5e89845ceb5b760f1dfa13e69a827647a2cc0884/src/renderer/src/extensions/mod_management/util/activationStore.ts) версии 1. По каждой записи source видны метод развёртывания и число файлов. Результаты слияния выделены отдельно. Каталоги игры и stagingPath из манифеста не открываются. Жёсткие ссылки не копируются. Этот формат не перечисляет отключённые моды, все профили, исходные архивы или правила разрешения конфликтов. Не пытайтесь восстановить их из текущего размещения файлов. Неизвестная схема, некорректные списки слияния и повторяющиеся пути назначения отклоняются.

## Read-only external preview

Choose the standard MO2 instance root or a Vortex v1 deployment JSON in the import wizard. MO2 displays mod list order, enabled state, separators, archive evidence and counts for plugin lists. Matching IDs are metadata evidence only. Manually check edits, virtual paths, overwrite files and plugin order. Vortex lists deployed and merged file counts by source. It cannot recover inactive mods, profiles, conflict rules or archives from a deployment manifest. No import, cleanup, deployment or link registration occurs. Return to the source page to inspect another instance.

A renamed Nexus download may be found by game and both IDs. Ambiguous matches, hidden or incomplete downloads and conflicting metadata need manual review. To verify one match, select its row and choose **Compare archive**. Pick a separate local ZIP or 7z. NMA2 compares lengths and SHA-256, checks the row again, and never extracts the files. Equal bytes do not prove provenance, independent copies or the contents of a modified installation.

The parser caps UTF-8 metadata at 48 MiB, 512 MO2 profiles, 50,000 inputs or deployment entries and 20,000 result rows. It refuses redirects and checks metadata timestamps, lengths and SHA-256 a second time before returning results. This is a preview of a point in time. Changes after reading require another preview.
