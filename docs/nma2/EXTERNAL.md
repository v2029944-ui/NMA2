# Проверка профилей других менеджеров

В мастере импорта выберите **Mod Organizer 2** или **Vortex**. Перейти с результата можно только назад. Этот экран не создаёт профиль и не переносит файлы. Для записи на диске нет ни установщика, ни подключения к базе. Не выбирайте чужой сетевой каталог. Полностью закройте второй менеджер, чтобы избежать смены файлов во время чтения.

## Mod Organizer 2

Выберите корень стандартного экземпляра. Ожидаются каталоги `profiles`, `mods`, `downloads`, `overwrite`. Номер строки соответствует файлу [modlist.txt](https://github.com/ModOrganizer2/modorganizer/blob/master/src/profile.cpp) без комментариев. Это не номер плагина в игре. Строки с минусом отключены, звёздочка обозначает неуправляемую запись, разделители показаны отдельно. Для plugins.txt и loadorder.txt показано число записей. Проверьте порядок, ручные правки, виртуальные каталоги и непустую папку overwrite отдельно.

Сведения об установке берутся из [meta.ini](https://github.com/ModOrganizer2/modorganizer/blob/master/src/modinforegular.cpp) и файла .meta рядом с архивом. Для отметки о совпадении ID нужны непустой поддерживаемый архив, совпадение игры, мода и конкретного файла. Несколько установочных файлов требуют выбора. Совпадение имени и версии недостаточно. Проверенных хешей оригинальных архивов в этом наборе данных нет. Размер и ID не доказывают побайтовое совпадение. Если архив отсутствует, найдите его в исходной библиотеке или скачайте у автора. Пути вне корня и пользовательское перенаправление каталогов не подхватываются.

## Vortex

Выберите файл [vortex.deployment.json](https://github.com/Nexus-Mods/Vortex/blob/5e89845ceb5b760f1dfa13e69a827647a2cc0884/src/renderer/src/extensions/mod_management/util/activationStore.ts) версии 1. По каждой записи source видны метод развёртывания и число файлов. Результаты слияния выделены отдельно. Каталоги игры и stagingPath из манифеста не открываются. Жёсткие ссылки не копируются. Этот формат не перечисляет отключённые моды, все профили, исходные архивы или правила разрешения конфликтов. Не пытайтесь восстановить их из текущего размещения файлов. Неизвестная схема отклоняется.

## Read-only external preview

Choose the standard MO2 instance root or a Vortex v1 deployment JSON in the import wizard. MO2 displays mod list order, enabled state, separators, archive evidence and counts for plugin lists. Matching IDs are metadata evidence only. Manually check edits, virtual paths, overwrite files and plugin order. Vortex lists deployed and merged file counts by source. It cannot recover inactive mods, profiles, conflict rules or archives from a deployment manifest. No import, cleanup, deployment or link registration occurs. Return to the source page to inspect another instance.

The parser caps UTF-8 metadata at 48 MiB, 512 MO2 profiles, 50,000 inputs or deployment entries and 20,000 result rows. It refuses redirects and checks metadata timestamps, lengths and SHA-256 a second time before returning results. This is a preview of a point in time. Changes after reading require another preview.
