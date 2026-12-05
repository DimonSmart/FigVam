# Предварительный замер переключения экранов

Исходный коммит: `90fc72ddfbb0a95e4c63272089d46dc6f3ab8898`.
Windows, Intel Xeon E-2176M, 12 логических процессоров; .NET SDK 10.0.204,
Node.js 22.22.0, сервер Release, production-сборка frontend и Chromium из
Playwright. Хранилище изолировано тестовой фикстурой.

Сценарий создаёт документ с одной страницей и двумя экранами по 20 текстовых
узлов. После четырёх прогревочных переключений выполняются 30 переключений.
Таймер начинается перед Playwright click и останавливается после подтверждения
выбора целевого экрана и видимости одного из его узлов. Полная готовность
Canvas и Layers этим измерением не подтверждается. Количество запросов в
выборках является предварительным: запросы предыдущих переключений могут ещё
выполняться. Это не нагрузочный baseline из задания и не основание для вывода
об ускорении. Холодная навигация, крупные документы и профилирование не изучены.

Данные конкретного запуска: [exploratory-baseline.json](exploratory-baseline.json).
В миллисекундах: min 141.78, mean 187.83, P50 179.93, P95 280.48, max 293.36.

Для повтора из корня репозитория в PowerShell:

```powershell
dotnet build FigVam.sln -c Release
Set-Location tests/FigVam.Ui.Tests
$env:FIGVAM_TEST_CONFIGURATION = 'Release'
$env:FIGVAM_NAVIGATION_OUTPUT = 'C:\absolute\path\navigation.json'
npx playwright test -c playwright.navigation.config.js
```

Playwright и соответствующий Chromium должны быть установлены заранее.
