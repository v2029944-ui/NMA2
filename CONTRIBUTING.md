# Разработка NMA2

## Подготовка Windows x64

1. Установите Git, PowerShell 7.2+, .NET SDK 10.0.405 и rustup. Для MSVC нужны Windows SDK и средства сборки C++. Для GNU добавьте в `PATH` либо `llvm-dlltool.exe`, либо MinGW-w64 binutils с `dlltool.exe` и `as.exe`. Эти утилиты требуются для сборки импортных библиотек Windows. Отдельная установка MinGW для MSVC не требуется.
2. Склонируйте репозиторий с подмодулем и перейдите в его каталог.
3. Сверьте установленные версии и соберите пакеты в новые пустые папки.

```powershell
git clone --recurse-submodules -c core.longpaths=true https://github.com/v2029944-ui/NMA2.git
Set-Location NMA2
dotnet --version
rustup toolchain install 1.100.1 --profile minimal --component rustfmt,clippy
rustup override set 1.100.1
rustup target add x86_64-pc-windows-gnu
cargo install deslop-please --locked --version 0.2.0
./scripts/Test-Nma2Resources.ps1
./scripts/Test-Nma2Translations.ps1
./scripts/Test-Nma2Schema.ps1
./scripts/Test-Nma2Network.ps1
./build-nma2.ps1 -Test -Coverage -DeslopPath deslop-please.exe -PackageDirectory ./artifacts/packages
./scripts/Test-Nma2Quality.ps1 -Base origin/main
```

Сравнивайте ветку с базовым коммитом запроса на слияние. Для локальных изменений поверх текущего коммита используйте `-Base HEAD`. Запуск проверки качества требует завершённой сборки с покрытием и того же дерева исходников. Подробности и контрольные суммы есть в [TESTING.md](docs/nma2/TESTING.md).

## Изменения

Для первого вклада подойдут правки текстов, проверка клавиатурной навигации и описания тестовых архивов. Приведите исходное поведение, ожидаемый результат, проверку и известные ограничения. Для изменений общего кода укажите, как ведут себя остальные игры. Используйте штатные проверки проекта и настроенные Git-хуки.

Используйте для OAuth только публичный идентификатор клиента, выданный Nexus Mods для NMA2 и зарегистрированного адреса `nxm://oauth/callback`. Идентификатор другого приложения подставлять нельзя. Личные ключи, токены и реальные профили в репозиторий не добавляйте. Указания по приватному сообщению о проблемах приведены в [SECURITY.md](SECURITY.md).


Сборка и локальные проверки описаны в [README](README.md) и [TESTING.md](docs/nma2/TESTING.md). Для изменения порядка файлов, профилей или резервных копий приложите тест на временной установке. Не используйте настоящие игровые папки или персональные настройки в тестах.

Добавляйте подписи интерфейса в `src/NexusMods.Localization/Resources/UiText.resx` и во все восемь переводов. После добавления ключей обновите свойства через `./scripts/Test-Nma2Resources.ps1 -UpdateAccessors`. [Инструкция по переводу](docs/nma2/TRANSLATION.md) описывает проверку, подготовку отдельного архива и настройку Weblate.

В отчётах об ошибках укажите версию, режим запуска, что делали и что произошло. Проверьте снимки и журналы перед отправкой. Удалите личные данные и полные пути. Воспроизвести проблему с модом удобнее всего на небольшом синтетическом архиве.

Историческая документация и сценарии оригинального Nexus Mods App оставлены для справки. Текущие инструкции NMA2 находятся в [docs/nma2](docs/nma2).
