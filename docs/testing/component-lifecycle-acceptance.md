# Stage 4 — Component Usage & Lifecycle: приёмка локальным агентом

Ветка: `feature/component-usage-lifecycle`, PR #113. Цель: завершить этап 4 по исходному ТЗ, не начинать Component Playground. Не считать статический анализ или зелёную сборку доказательством работы UI. Проверять актуальный HEAD; сначала прочитать AGENTS.md, применимые инженерные правила и IDD-0004, 0006, 0008, 0010, 0016, 0025, 0026, 0033.

## 1. Среда и регрессия

.NET SDK 10.0.204 или совместимый патч в той же feature band, Node.js/npm и PowerShell 7. Из корня репозитория (не перезаписывать незакоммиченные изменения пользователя):

```powershell
git fetch origin
git switch feature/component-usage-lifecycle
git pull --ff-only
git rev-parse HEAD
dotnet restore FigVam.sln --locked-mode
dotnet build FigVam.sln --no-restore
pwsh src/FigVam.Server/bin/Debug/net10.0/playwright.ps1 install chromium
npm --prefix src/FigVam.Web ci
npm --prefix src/FigVam.Web run generate:api -- --no-build --check
npm --prefix src/FigVam.Web run build
npm --prefix src/FigVam.Web test
dotnet test FigVam.sln --no-build --no-restore
pwsh -NoProfile -File ./run-ui-tests.ps1 -Setup
pwsh -NoProfile -File ./run-ui-tests.ps1 -Test 6
pwsh -NoProfile -File ./run-ui-tests.ps1 -Test all
```

Если локальной ветки нет: `git switch --track origin/feature/component-usage-lifecycle`. Проверить параметры генератора API в package.json / CI. При необходимости регенерировать schema.generated.ts штатным генератором, не подгонять тесты вручную. Сохранить exit code, результаты тестов, Playwright traces, серверные ошибки. Сначала устранить ошибки сборки, затем выполнить сценарии. Не исключать упавшие тесты и не ослаблять доменные проверки.

## 2. Живой документ

Для ручной проверки использовать отдельное временное хранилище и Local Development. Не менять существующие пользовательские документы.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Authentication__Mode = 'Local'
$env:Authentication__LocalDevelopment__Enabled = 'true'
$env:Authentication__LocalDevelopment__Token = 'figvam-local-development-bearer-token'
$env:Storage__Directory = Join-Path ([System.IO.Path]::GetTempPath()) ('figvam-lifecycle-' + [guid]::NewGuid())
dotnet run --project src/FigVam.Server --no-launch-profile --urls http://127.0.0.1:8080
```

В другом терминале из корня:

```powershell
node docs/examples/create-component-lifecycle-gallery.mjs http://127.0.0.1:8080 figvam-local-development-bearer-token
```

Открыть http://127.0.0.1:8080/documents/<documentId>, войти локальным токеном. Генератор создаёт отдельный документ с шестью экранами и возвращает идентификаторы компонентов, экземпляра с override/слотом, коллекции и специализированных шаблонов. Все изменения после создания документа и выдачи MCP grant выполняются через MCP execute_batch. Обязательно реально выполнить генератор; при несовпадении wire contracts исправить его, не заменять вызовы заглушками. Для разрушительных сценариев создавать новую копию галереи или восстанавливать исходное состояние Undo. Для прав использовать существующий JWT/Production test fixture с разными акторами — Local Development имеет одного фиксированного актора.

## 3. Матрица CL-01–CL-30

Для каждого сценария фиксировать наблюдаемое поведение, фактические ID/revision до и после, результат UI/API/MCP и ссылку на автоматизированный тест. Дополнять отсутствующие тесты; не считать строку пройденной лишь потому, что похожий unit test существует.

| ID | Проверка | Ожидаемый результат |
|---|---|---|
| CL-01 | Найти использования Gallery / Card на разных экранах, сверить сохранённые anchors. | Каждая обычная ссылка один раз; имя страницы, экрана, узла, вариант и устойчивый usageKey корректны. |
| CL-02 | Открыть вложенный Nested card item в определении Gallery / Nested card. | NestedInstance с владельцем; исходное определение и внешние экземпляры не перепутаны. |
| CL-03 | Item template, Group header, Empty view; изменить число строк fixture 3 → 100 или допустимый максимум → 0. | Три авторские ссылки правильных типов, количество не зависит от числа визуальных occurrences; переход открывает сохранённый шаблон. |
| CL-04 | У TabControl общий и индивидуальный HeaderTemplate, одна вкладка использует собственное оформление. | Две отдельные ссылки: TabHeaderTemplate и TabItemTemplate с устойчивым contentNodeId. Переупорядочение вкладок не меняет ключ. |
| CL-05 | Button и NumericInput с full template, Increment part; дополнительно один disclosure control. | ControlFullTemplate и ControlPartTemplate с точным controlId/role; нет подсчёта runtime-частей. |
| CL-06 | Построить A→B→C, два пути к одному владельцу, несколько экземпляров; переключить direct/impact. | Direct и impact не пересекаются; конечные ссылки без дублей, цепочка конечна, счётчики согласованы; циклическая замена отклонена. |
| CL-07 | Перейти по каждой из девяти категорий из другого экрана/страницы/режима authoring. | Нужные страница, экран, раскрытая ветка дерева, selected node, позиция холста и вкладка/роль инспектора. Не открывается чужой source. |
| CL-08 | До перехода выбрать вложенный слой, изменить zoom/pan, открыть source/вариант; выполнить возврат. | Восстановлены предыдущий экран, source/вариант, доступное выделение и viewport; удалённый за время перехода узел не вызывает сбой. |
| CL-09 | Переименовать Gallery / Card, изменить описание, затем Undo/Redo. | ID определения и все ссылки/override неизменны; обновлены имя, поиск, визуальные данные. |
| CL-10 | Переместить компонент в существующую/новую группу и обратно. | Изменяется путь имени через /, не создаётся отдельная сущность, componentId прежний. |
| CL-11 | Создать по одному связанному Text, Bool, Number, Enum, Asset, TokenReference и StyleReference; отредактировать через инспектор. | Типизированные контролы, имена ресурсов, корректные эффективные значения на холсте/Preview; несовместимые значения отклоняются. |
| CL-12 | Base → родительский вариант → дочерний вариант → локальный override. Изменить родителя, сбросить один и все override. | Источник и значение корректны; reset удаляет запись, а не копирует значение; reset-all одна ревизия. |
| CL-13 | Выбрать Featured, другой вариант, Base; изменить исходный компонент. | Сохраняется variantId, наследование, локальные override; соседние экземпляры не меняются. |
| CL-14 | Добавить/выбрать/переместить/исключить несколько дочерних узлов из Content, включая пустой слот. | Сохраняются ID и порядок; исключение не удаляет узел; назначенная область/слой визуально выделяется. Проверить отдельно пустую виртуальную область на основном холсте и в Preview инспектора; если выделяется только Preview — отметить неполное соответствие ТЗ. Недоступные внутренние узлы нельзя редактировать. |
| CL-15 | Replace только Espresso Pro instance на Card v2, сопоставить Title, Featured, Content. | Anchor ID, parentId, позиция, override, вариант, дочерний узел и источник не теряются; второй экземпляр не изменён. |
| CL-16 | Replace выбранных нескольких, затем всех direct; проверить nested и коллекции. | Меняются только выбранные ссылки; исходное определение остаётся; одна ревизия на операцию. |
| CL-17 | Replace full, part, TabHeader и TabItem шаблон совместимыми; выполнить Preview (click, increment, select tab, dropdown). | Контекст, state mappings, обязательные роли, слоты и функциональное поведение сохранены; tabs и их IDs не меняются. |
| CL-18 | Неверный тип параметра, Enum subset, отсутствующая карта variant/slot, duplicate target, несовместимая роль/контрол, циклическая ссылка. | Preflight сообщает причину; команда отклоняется сервером даже без UI; нет частичных изменений, ревизии или события. |
| CL-19 | Сохранённые относительные bindings коллекции на anchor и slot child, заменить Card на v2, проверить обычные/пустые/групповые записи и detach. | Данные Espresso/Latte/Matcha и идентификаторы привязок сохранены. Ссылки на внутренние недоступные узлы не остаются; несовместимые действия блокируются. |
| CL-20 | Detach обычного экземпляра с вариантом, override, слотом и nested component; затем изменить definition. | Самостоятельное редактируемое дерево, прежняя геометрия/контент, новые изменения source не распространяются. Не поддерживаемые сценарии/привязки/конфигурации имеют диагностированный запрет до применения, не теряют данные. |
| CL-21 | Удалить неиспользуемое Card v2. | Удалено определение, исходные визуальные узлы сохранены, Undo восстанавливает ID. |
| CL-22 | Попытаться удалить используемый Card и специализированный шаблон; открыть список зависимостей. | Запрещены dangling references, видны количество и причины. Проверить reset отдельных TabItem, TabHeader, part, full; reset полного шаблона не удаляет чужие part overrides неявно. После явного reset можно удалить освобождённое определение. |
| CL-23 | Replace all + delete source; повторить с одной заведомо несовместимой ссылкой. | Одна атомарная команда, одна ревизия; при отказе полное состояние до/после одинаково. |
| CL-24 | Detach all + delete source; повторить с экземпляром, который нельзя безопасно материализовать. | Все либо ни одного; исходный дизайн остаётся, нет потерянных детей и ссылок. |
| CL-25 | Undo/Redo replace, detach, delete, template reset, reset-all overrides. Перезапустить сервер на тестовой копии. | Восстанавливаются те же ID, ссылки, параметры, дерево, binding и состояния; каждая составная операция — один шаг истории; journal replay согласован. |
| CL-26 | Два клиента читают revision N, один меняет документ, другой применяет preflight/command для N; повтор commandId. | Устаревшая запись отклоняется, другой клиент получает актуальное состояние через SSE, повтор не создаёт вторую ревизию. Устаревшие ответы чтения/preview не перезаписывают текущую selection. |
| CL-27 | Reader, editor, stranger через JWT fixture. | Reader видит каталог/использования/инспектор, не может изменить документ через UI, HTTP или MCP; stranger не читает чужой документ. |
| CL-28 | В template есть неиспользуемый и используемый параметр; отдельно context binding, variant override, instance override. | Удаление реально свободного параметра разрешено; конкретные зависимости блокируют использованный. Enum narrowing проверяет используемые значения; обязательная функциональная зависимость не обходится. |
| CL-29 | Вариант не используется / используется экземпляром, наследующим вариантом, state mapping Tab/Control; слот с содержимым; роль. | Видны конкретные блокирующие ссылки и переходы; свободный вариант можно удалить; обязательный слот/роль защищены. Фильтр role по ID слоя роли должен указывать только применения, где роль фактически используется (не полные шаблоны с переопределённой частью). |
| CL-30 | На одной ревизии сравнить REST references, MCP usages и отображение UI; выполнить одну операцию через каждый канал. | Одинаковые usageKey, типы, счётчики, диагностика и фактическое состояние; legacy /usages и MCP без mode возвращают прежний контракт экземпляров. |

## 4. Программные контракты и негативные проверки

На одной ревизии прочитать `GET /api/v1/documents/{doc}/components/{id}/references?revision=N&mode=summary`, затем direct, impact, parameter:<uuid>, variant:<uuid>, slot:<uuid>, role:<uuid> (ID исходного слоя роли). Пройти все страницы (offset/limit), включая пустую, предел 100 и невалидные аргументы. Сравнить с `get_component_usages`. Прочитать `/components/instances/{nodeId}?revision=N` и `get_component_instance` с includeDetails true/false. Проверить `/components/{id}/visual?revision=N&instanceId={nodeId}`, светлую/тёмную тему, override/slot/variant, отсутствие изменения документа, отказ чужому instanceId.

Preflight: POST `/components/{id}/validate-lifecycle?revision=N` с тем же ComponentContractEdit, что передаётся `validate_component_lifecycle`. Применение: существующий пакетный механизм `edit-nodes` / `execute_batch` → `edit_component_contract`; действия metadata, replace-usages, replace-and-delete, detach-usages, detach-and-delete, delete-definition, reset-template-usages, reset-instance-overrides. Схемы получать через get_command_schema / OpenAPI, не угадывать enum wire format. Проверить совместимость старых standalone-команд.

Для каждого отказа сравнить сериализованное состояние до и после, revision, журнал, число событий и Undo. Для успеха проверить не только HTTP 200: фактический документ, effective values, layout и запись истории. Подтвердить повтор commandId и конфликт expectedRevision. Не допускать последовательность независимых запросов для составной операции.

## 5. Регрессия предыдущих этапов

- Каталог 10/100/500 компонентов: миниатюры, поиск, список/сетка, прокрутка, варианты, ошибка отдельной миниатюры, темы и отмена устаревших запросов. Измерить количество запросов и проверить переиспользование индекса в одной ревизии.
- Создание пустого компонента / из selection, authoring, редактирование Base и варианта; вставка из каталога, drag/drop, вложенные компоненты, сохранение/повторное открытие документа.
- Preview TabControl, NumericInput, Button, Checkbox, TextInput, Slider, Select/ComboBox/DatePicker, коллекций, включая состояния Hover/Selected/Disabled; после замены проверить именно интерактив, не только картинку.
- Undo/Redo, SSE, reader/editor access, сохранение/перезагрузка, старые документы и JSON/OpenAPI/MCP wire contracts.

## 6. Результат работы агента

Исправлять обнаруженные дефекты и добавлять регрессионные тесты в ту же ветку PR, затем повторять затронутые и полный набор тестов. Не выполнять merge без отдельного разрешения. Отчёт сохранить как `docs/testing/component-lifecycle-results.md`: точный SHA, ОС/SDK/Node, команды и exit codes, CL-01–CL-30 с PASS/FAIL/BLOCKED, ожидаемый/фактический результат, доказательство (test name, лог, screenshot, trace), исправления и SHA. Указать, какие пункты DoD не подтверждены. Особо проверить ранее отмеченные риски: virtual slot на основном холсте, адресность зависимостей роли, реальные MCP gallery fixtures, сохранение коллекционных привязок и совместимость специализированных шаблонов. Не объявлять этап завершённым при непроверенных или частично реализованных сценариях.
