# Состав поставки и внешние компоненты

В CI у каждого ZIP и AppImage есть отдельная ведомость [CycloneDX 1.6](https://cyclonedx.org/docs/1.6/json/). На Windows ищите `*.cdx.json` и `nuget-audit.json` в `test-results`, на Linux в `linux-components`. Для подписанных архивов Windows ведомости пересоздаются из конечных байтов в `signed-windows-components`. Задание подписи требует полномочий владельца.

1. Сопоставьте `metadata.component.name` и SHA-256 с окончательным файлом. Сверьте `nma2:revision` с проверенной ревизией. В PR это может быть проверяемый коммит слияния GitHub.
2. Сравните файлы и их хеши, затем изменения в версиях зависимостей. На Linux весь каталог приложения внутри AppImage должен совпасть с ZIP. Для ссылки `.DirIcon` указан хеш строки назначения. Для самого исполняемого префикса сверяется закреплённый хеш.
3. Проверьте `nuget-audit.json`. Для графа приложения задан [NuGet Audit](https://learn.microsoft.com/nuget/concepts/auditing-packages) всех прямых и транзитивных зависимостей с уровня low. Успех требует корректного отчёта от nuget.org без диагностик и находок. Статус `incomplete` или отсутствие отчёта означает, что проверки недостаточно. Отдельная проверка Cargo и RustSec на Windows остаётся обязательной.
4. Откройте `THIRD-PARTY-NOTICES.txt`, `NOTICE`, `LICENSE.md` и каталог `licenses`. Имена и версии NuGet берутся из поставляемого `NMA2.deps.json`. Список Cargo основан на разрешённых для цели зависимостях и может включать инструменты сборки. Поле `restoredOutsideDistributionGraph` показывает отдельную разницу между восстановленными пакетами приложения и ведомостями поставки. Оно не доказывает отсутствие статически включённого кода.
5. При изменении зависимостей проверьте и задокументируйте причины дубликатов. Для исключения укажите пакет, конкретную версию, область, владельца, причину, дополнительную проверку и срок пересмотра. Скрипт не применяет исключения автоматически.

## Источники для ручной проверки прав

| Объект | Где проверить происхождение | Что проверить перед выпуском |
| --- | --- | --- |
| Исходный NMA и ресурсы интерфейса | [Исходная ревизия](https://github.com/Nexus-Mods/NexusMods.App/tree/48284f38c2d91e53904b41093090fbaa8b5113ed), NOTICE и ресурсы в DLL интерфейса | Сохранность атрибуции, лицензии отдельных изображений, обозначение независимого проекта |
| Знак Skyrim SE | [Источник изображения](https://commons.wikimedia.org/wiki/File:Skyrim_logo.png), THIRD-PARTY-NOTICES.txt | Указаны автор, переработка и CC BY-SA 4.0. Проверить ограничения на товарный знак отдельно |
| SMAPI Toolkit | [Ревизия исходников](https://github.com/Pathoschild/SMAPI/tree/fd73446090cd71f4948f34ba8c428e45aa0a3ebf), licenses/SMAPI.txt | Сверить версию, исходники и условия распространения |
| 7-Zip | [Версия 26.06](https://github.com/ip7z/7zip/releases/tag/26.06), runtimes/*/native/License.txt | Сопоставить фактические бинарные файлы обеих систем и уведомления |
| AppImage | [Закреплённый runtime](https://github.com/AppImage/type2-runtime/tree/20251108), licenses/AppImage-LICENSE.txt | Сверить бинарный префикс и лицензию |
| Справочник и база хешей | [Версии источников и суммы](../../data/BuildInputs.props), BUILD-DATA.txt | Уточнить основания для распространения снимков, обновлений и зеркал. Пользовательские файлы для этого не нужны |

Ведомость фиксирует байты и метаданные. Она не подтверждает личность издателя, подлинность публикации или наличие прав на каждый вложенный ресурс. Доверие к обновлению требует отдельной проверки подписи.

## English

CI writes one CycloneDX 1.6 document per final ZIP and AppImage. Use `test-results` on Windows, `linux-components` on Linux and `signed-windows-components` after Windows signing. Match the archive name, SHA-256 and source revision before comparing the per-file hashes. The AppImage payload must match the Linux ZIP. The runtime prefix and icon link are checked separately.

The application dependency audit covers direct and transitive NuGet packages from low severity upward. Missing evidence, source diagnostics and reported vulnerabilities fail the job. Cargo notices list dependencies resolved for the target and can include build tools. The NuGet restore difference lists packages outside the deployed graph. Review embedded resources, attribution, license files, source availability, trademarks and redistribution rights independently. Record the scope, owner, justification and review date of each exception. Recompute inventories after repacking.

Run from the clean checkout used by the build, using Python 3.11 or newer. Linux additionally needs the pinned runtime and unsquashfs. Use a new output directory each time. These commands read archives produced by the build and use the matching restore information for the audit.

```powershell
python -B scripts/test_distribution_inventory.py -v
python -B scripts/distribution_inventory.py artifacts/packages artifacts/components (git rev-parse HEAD) --audit
```

```sh
python3 -B scripts/distribution_inventory.py artifacts/linux/packages artifacts/linux/components "$(git rev-parse HEAD)" --runtime artifacts/linux-inputs/runtime-x86_64 --audit
```
