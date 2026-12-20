# Совместимость расширителей скриптов

В боковом меню профиля выберите **SKSE**, **F4SE** или **BG3SE**. Менеджер повторно читает версию установленной игры при каждой проверке и перед запуском из этого меню. При известном несовпадении можно отменить запуск, открыть источник в браузере или осознанно продолжить. К этому моменту уже подтверждённые изменения профиля применены. Проверка сама ничего не устанавливает и не отправляет по сети.

**Отсутствует** означает, что нет файла загрузчика. **Неизвестно** означает, что данных о версии, издании или соответствующей DLL недостаточно. Вручную добавленная папка сама по себе не доказывает магазин. **Совместим по версии** относится только к указанной паре и не подтверждает происхождение бинарных файлов, подписи и сторонние плагины. **Несовместим** означает известную неподдерживаемую платформу, устаревшую версию или несовпадение компонентов.

## Источники · 20 декабря 2026 года

| Игра и магазин | Версия игры | Расширитель |
| --- | --- | --- |
| Skyrim SE, Steam | 1.5.97 | [SKSE 2.0.20](https://skse.silverlock.org/) |
| Skyrim SE, Steam | 1.6.1170 | [SKSE 2.2.6](https://github.com/ianpatt/skse64/releases/tag/v2.2.6) |
| Skyrim SE, Steam | 1.7.104 | [SKSE 2.3.1](https://skse.silverlock.org/) |
| Skyrim SE, GOG | 1.6.1179 | [SKSE 2.2.6](https://skse.silverlock.org/) |
| Fallout 4, Steam | 1.10.163 | [F4SE 0.6.23](https://f4se.silverlock.org/f4se_0_06_23_readme.txt) |
| Fallout 4, Steam | 1.10.984 | [F4SE 0.7.2](https://f4se.silverlock.org/f4se_0_07_02_readme.txt) |
| Fallout 4, Steam | 1.11.240 | [F4SE 0.7.9](https://f4se.silverlock.org/) |

Для подтверждения сверяются версия загрузчика и версия соответствующей DLL для данной сборки. Формат ресурсов версий описан разработчиками [SKSE](https://github.com/ianpatt/skse64/blob/v2.2.6/skse64_common/skse_version.rc) и [F4SE](https://github.com/ianpatt/f4se/blob/master/f4se_common/f4se_version.rc). Поддержка других комбинаций издания и сборки требует отдельной проверки. [SKSE](https://skse.silverlock.org/) исключает Xbox Game Pass и Epic, [F4SE](https://f4se.silverlock.org/) исключает Xbox Game Pass.

Для Baldur’s Gate 3 файл [DWrite.dll](https://github.com/Norbyte/bg3se/blob/main/BG3Updater/Resources.rc) может принадлежать обновляющему компоненту. Версию работающего BG3SE из него получить нельзя. [Авторы BG3SE](https://github.com/Norbyte/bg3se/releases) требуют патч 5 или новее. Для [патча 5](https://forums.larian.com/ubbthreads.php?Number=925782&ubb=showflat) сборка 4.1.1.4061076. Показана только подтверждаемая часть оценки. Если ревизия усечена, результат остаётся неизвестным.

Перед ручной заменой закройте игру и сохраните исходные файлы расширителя отдельно. Сверьте издание и сборку у автора, после установки повторите проверку. Для возврата восстановите прежний комплект из своей копии. Если загрузчик принадлежит моду в профиле, изменяйте его через профиль.

## English

Use the SKSE, F4SE or BG3SE button in the profile sidebar. The installed game and loader are checked again after profile deployment and before launch. A known mismatch presents a warning with cancellation, a link to the publisher and the option to proceed. Cancelling does not reverse previously approved profile changes. The table above is dated 2026-12-20.

Missing means no loader was found. Unknown covers an unverified edition, build or component. Compatibility checks the listed versions of the loader and runtime DLL only. It does not authenticate the files or validate plugins. BG3's DWrite.dll may identify an updater, so the active extension version cannot be inferred from it. A full pre-Patch 5 build is unsupported.

No automatic downloads, replacements or network requests are performed by this check. Close the game and back up the existing set of files before manually replacing it with the publisher's matching build. Restore the previous set to roll back. Use the profile to manage components provided by mods.
