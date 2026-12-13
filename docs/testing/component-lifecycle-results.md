# Component Usage & Lifecycle — результаты приёмки этапа 4

**Дата:** 2026-12-13

**Ветка:** `feature/component-usage-lifecycle` · **PR:** #113

**Проверенный кодовый commit:** `c18bcc3b8f879c504952bb25495a90be9007e94d`
**Итог CL-01–CL-30:** 30 PASS, 0 FAIL, 0 BLOCKED.

Этап 4 проверен на UI, REST API, MCP и серверном домене. Component Playground (этап 5) не начинался. Изменения не объединялись с `main`.

## Среда и проверка ветки

- Сначала выполнен `git fetch origin`; актуальная `origin/feature/component-usage-lifecycle` и локальная feature-ветка указывали на `c9fdf127826b6354d932a264844d66eca530f88f`. Все исправления сделаны поверх этого HEAD в проверенном commit выше.
- Прочитаны применимые инструкции `AGENTS.md`, `.idd/intent`, инженерные ограничения и спецификации IDD-0004, 0006, 0008, 0010, 0016, 0025, 0026 и 0033.
- ОС: Windows 11 Pro for Workstations, build 26200. SDK .NET 10.0.204; Node.js 22.22.0; npm 10.9.4; PowerShell 7.6.9.
- UI-сценарии Playwright создавали собственные тестовые галереи и работали с реально запущенным FigVam Server и Chromium. Для всех lifecycle UI-тестов генератор выдаёт свежие IDs; базовая ревизия каждой новой галереи — 5. Ни один тест не использовал production-документ.

## Сборка и автоматизированные проверки

| Команда | Результат |
|---|---|
| `dotnet restore FigVam.sln --locked-mode` | PASS, exit 0. |
| `dotnet build FigVam.sln --no-restore` | PASS, exit 0, ошибок сборки нет. |
| `npm --prefix src/FigVam.Web run generate:api -- --no-build --check` | PASS, OpenAPI-схема совпадает с `schema.generated.ts`. |
| `npm --prefix src/FigVam.Web run build` | PASS, typecheck и Vite build завершились с exit 0. |
| `npm --prefix src/FigVam.Web test` | PASS, 39 файлов, 234 теста. |
| `dotnet test tests/FigVam.Server.Tests/FigVam.Server.Tests.csproj --no-restore --filter "FullyQualifiedName~DetachAndDeleteDoesNotMaterializeSafeUsagesBeforeAnUnsafeUsageIsRejected"` | PASS, целевой тест 1/1 после добавления регрессии CL-24; тестовый проект пересобран, exit 0. |
| `dotnet test FigVam.sln --no-build --no-restore` | PASS, 1047/1047, 0 skipped, exit 0, 6:07. |
| `pwsh -NoProfile -File ./run-ui-tests.ps1 -Setup` | PASS, exit 0; серверный Chromium и npm зависимости подготовлены. |
| `pwsh -NoProfile -File ./run-ui-tests.ps1 -Test all` | PASS, 306 passed, 2 skipped, 0 failed из 308, exit 0, 27:48. `test-results/.last-run.json`: `status: passed`, `failedTests: []`. |
| Точечные Playwright-проверки пустого слота и compact NumericInput | PASS, по 1 тесту, exit 0. После точечного исправления статуса сохранения весь UI-набор запущен повторно. |
| `git diff --check`; `node --check` для генератора и трёх изменённых UI spec | PASS, exit 0. |

Два UI-пропуска — существующие необязательные benchmark-сценарии `collection-performance.spec.js` и `mcp-discovery-performance.spec.js`; их собственные env-gates `FIGVAM_W6_COLLECTION_BENCHMARK` и `FIGVAM_DISCOVERY_BENCHMARK` не включены. CL-сценарии не пропускались, тесты не отключались и проверки не ослаблялись.

Из предупреждений сборки: NU1903 для `Microsoft.Bcl.Cryptography` 10.0.2 (GHSA-jhxf-6qff-p2jg), Aspire ASPIRE010, существующее CS8602 в `DocumentStyleCommands.cs`, Vite игнорирует module-level `"use client"` директивы зависимостей Base UI, а также остаются xUnit2031 в старых `UniversalControlTemplateTests` и `DocumentPreviewTests`. Они не приводят к ошибкам сборки или тестов. Для lifecycle Playwright-сценариев сохранены серверные логи; событий `Error`/`Unhandled exception` нет. Успешные сценарии не создали retry traces. Визуальный артефакт: [пустая область Content на холсте и в Preview](artifacts/component-lifecycle-empty-slot.png).

## Живая галерея и MCP replay

Запущен Development/Local сервер на `http://127.0.0.1:8080` с отдельным хранилищем:

`C:\Users\Dorog\AppData\Local\Temp\figvam-lifecycle-acceptance-960ce5c3d0e6437abe8006af47410d9b`

Health вернул `Healthy`. Выполнен именно штатный `node docs/examples/create-component-lifecycle-gallery.mjs http://127.0.0.1:8080 <local-token>`; генератор создал галерею MCP-вызовами. Живой документ: `85d18f3b-3e4a-4003-937c-6e33cbd1147e`, страница `10b373b0-5246-48a7-b552-5237e7911c28`, начальная ревизия 5. Шесть экранов: library `ae78bb09-2287-473c-9db7-47dcf5d9e9a5`, ordinary `1bc548c2-25fe-424c-819d-cddfdbb91484`, nested `46b4cfda-5884-4ac4-97b1-0f973289e144`, collection `03ff0eee-27c9-417b-8548-cc318beea8e8`, controls `52ac016c-8a18-4a53-b7f3-73a273a39f45`, destructive `514d1461-a948-42d2-9dbb-f24ab2fbfc80`.

Основные реальные ID галереи: Gallery/Card `58c13253-5541-4292-8e89-3fcab1bab13e`, Card v2 `7a951aec-5b62-44d3-96bc-db82c32fffc1`, параметр Title `e85267b6-66d4-44e2-9ce7-4bd498eb5401`, вариант Featured `a25c5815-3c58-4e01-b1f7-8822aa4d2192`, слот Content `2646c5af-5067-4c5c-8a94-9298b7fd88f0`, Espresso instance `e5746ddc-4cf2-4c1d-bdab-8f9616c52e66`, inherited instance `948363c1-29f6-4a5d-bdc8-b9ebd2a9fa3b`, slot child `3dee3eb6-4ffe-4a3c-8333-ef1de2f073a9`. Коллекция: owner `b24d0c0c-35f4-4c4f-8e8d-6c917c8fb6dc`, item template `84a6363e-ecc5-4327-8ab2-d824e1a8c0f3`, empty view `a8e8b81e-8c33-4b63-b014-d73b42459562`, group header `729ea6f7-ee19-4143-ad8e-28f202e84c9b`, dataset `9b24aa0f-3180-4489-b7da-ddc8a5e15a29`.

На ревизии 5 REST summary и MCP `get_component_usages` совпали: 8 direct, 1 indirect, 5 затронутых экранов; восемь direct `usageKey` уникальны. Через MCP `execute_batch` metadata-команда была принята на ревизии 6. После остановки и повторного запуска того же сервера с тем же каталогом хранения MCP прочитал revision 6 и изменённые name/description. Второй `execute_batch` восстановил исходные metadata на revision 7. Оба batch завершились `ACCEPTED`; после проверки тестовый сервер остановлен.

## Матрица CL-01–CL-30

Дополнительные ID контролов той же живой галереи: TabControl definition `a1e428d9-8d5e-1eca-d577-d8ec12417ab8`; Button definition `aa36d5ba-11af-4860-8ea8-9bdb717cda3a`; Select definition `57a55a3d-9cb8-45a6-9cc8-fcd241d06bd5`; NumericInput definition `54981e03-f940-42fa-82a1-8e8b4107255b`; part definition `da368be2-d830-4ed0-a1e7-a79e81eb25ee`, part root/role layer `48053918-f4a0-4c60-bce6-6c9fc13916f4`. TabControl `d2bde7e2-aabc-4362-8e14-9ba9348e6f3f` сохраняет content IDs `a1f86618-43de-efd6-68c6-7e203498d49a`, `bc6a7c08-fd32-fc7d-9f1d-e4c257cc8761`, `acdcd5e8-0e87-daae-d546-460e3aa994a3` при замене.

Lifecycle UI-покрытие добавлено в [component-lifecycle.spec.js](../../tests/FigVam.Ui.Tests/component-lifecycle.spec.js). Серверные регрессии сосредоточены в [ComponentLifecycleTests.cs](../../tests/FigVam.Server.Tests/ComponentLifecycleTests.cs), [ComponentUsageIndexTests.cs](../../tests/FigVam.Server.Tests/ComponentUsageIndexTests.cs), [ComponentEnumReplacementTests.cs](../../tests/FigVam.Server.Tests/ComponentEnumReplacementTests.cs), а существующие проверки — в `ComponentDeletionTests`, `ComponentDetachmentTests`, `ComponentCommandTests` и `ComponentQueryTests`.

| ID | Статус | Фактическое поведение, способ проверки и доказательство |
|---|---|---|
| CL-01 | PASS | REST/MCP direct и UI показывают восемь authored-ссылок с устойчивыми ключами, страницами и экранами; summary считает 8 direct и 1 indirect. `REST, MCP and UI return the same component references…`; `all nine authored usage kinds…`. |
| CL-02 | PASS | NestedInstance показывает owner definition, выбирается nested node и открывает authoring именно его источника; внешний экземпляр остаётся отдельной ссылкой. Сценарий навигации по NestedInstance и `components.spec.js` authoring. |
| CL-03 | PASS | Item template, group header и empty view остаются тремя authored-ссылками при fixture 3 → 100 → 0; число runtime-строк не размножает ссылки. `collection usage references stay authored once…`; `RepeaterComponentTests.ComponentTemplatesAndEmptyViewsResolveSlotsVariantsAndOverrides`. |
| CL-04 | PASS | TabHeaderTemplate и TabItemTemplate различаются; item key следует за `contentNodeId` после reorder. `tab item usage key remains tied to its content node after tab reorder`; `tab-control.spec.js`. |
| CL-05 | PASS | Full template, роль Increment у NumericInput part и Disclosure Select адресуются к конкретным control/role; runtime parts не дублируют authored-ссылки. `all nine authored usage kinds…`; `RoleReferencesDistinguishFullAndPartAssignments`. |
| CL-06 | PASS | Direct не содержит impact-ссылки; A→B→C, сходящиеся пути и дублирующиеся владельцы обходятся конечным множеством без повторов; циклическая замена отклонена. `AuthoredReferencesHaveStableIdentityAndImpactDoesNotDuplicatePaths`; `ImpactTraversesThreeDefinitionsAndDeduplicatesConvergingPaths`; `ReplacementCannotChangeParameterTypeOrCreateComponentCycle`. |
| CL-07 | PASS | Все девять видов использования переводят на правильные страницу/экран и selected node; раскрытая ветка и роль part проверены. `all nine authored usage kinds navigate to their anchors and restore the prior screen`. |
| CL-08 | PASS | Возврат восстанавливает прежний экран, zoom/pan, выбор слоя, исходный компонент и вариант Featured. Удалённый во время перехода selected layer не ломает возврат. `all nine…`; `usage navigation restores component source authoring, variant and selection`. |
| CL-09 | PASS | Переименование и description сохраняют componentId, ключи ссылок и override; Undo/Redo возвращают metadata без смены ID. `component rename, regroup and description preserve IDs and authored references through history`; `DefinitionChangesPropagateWhileExplicitOverridesAndStableReferencesSurviveRenames`. |
| CL-10 | PASS | Перегруппировка меняет отображаемый путь на канонический `Group / Component`; сущность и componentId прежние. Тот же UI-сценарий rename/regroup/description, проверка после Undo/Redo. |
| CL-11 | PASS | Inspector сохраняет Text, Bool, Number, Enum, Asset, TokenReference и StyleReference; ресурсные ID и эффективное значение проверяются на instance/Preview. `instance inspector edits all seven typed component parameter values`; `ValidatesAllParameterTypesAndTypedAssetAndTokenReferences`. |
| CL-12 | PASS | Base → родительский и дочерний варианты → локальный override дают верный источник; reset одного удаляет только его запись, reset-all — одна ревизия; Undo/Redo восстанавливают оба состояния. Тот же typed-parameter UI-тест и `VariantsContainDeltasAndResolveFromBaseBeforeInstanceOverrides`. |
| CL-13 | PASS | Featured и Base сохраняются на нужном экземпляре, изменение наследуемого значения не меняет соседа и не стирает override. Typed-parameter UI-тест; `DefinitionChangesPropagateWhileExplicitOverridesAndStableReferencesSurviveRenames`. |
| CL-14 | PASS | Назначенный child выделяется вместе со слотом; пустая виртуальная область Content имеет видимые непустые bounds и пунктир на основном canvas и выделенный узел в Preview inspector. `empty virtual component slots…`; [снимок](artifacts/component-lifecycle-empty-slot.png). |
| CL-15 | PASS | Replace только Espresso instance сохраняет node/anchor, parent, имя, override, соответствующий вариант, slot child и второго instance; одна ревизия, Undo/Redo обратимы. `selected instance replacement retains its anchor, override, variant, slot and neighboring instances`. |
| CL-16 | PASS | Заменяются только выбранные authored usage keys; коллекционные строки, шаблонные узлы и сохранённые bindings остаются на месте при replacement/detach. `collection template replacement and detach preserve rows and saved bindings`; `PartialReplacementPreservesAnchorAndOverridesAndMassDeleteIsAtomic`. |
| CL-17 | PASS | После совместимой замены Preview действительно выполняет Button click, NumericInput increment, Select option и переключение TabControl на исходный tab content ID. `compatible lifecycle template replacements preserve Button, NumericInput, Select and TabControl behavior`; серверные тесты обязательных ролей. |
| CL-18 | PASS | Неполные parameter/variant/slot maps и небезопасные роли/части отклоняются до записи; revision, instance и usage keys прежние. Покрыты REST и MCP preflight, execute_batch refusal, enum subset, duplicate target и cycles. `invalid lifecycle mappings fail preflight and leave server state unchanged`; `ReplacementCannotMergeDistinctParameters`; `ResettingOneTabItem…`; `ResettingFullControlTemplate…`; `FullTemplateReplacementCannotDropAFunctionalRole`. |
| CL-19 | PASS | Espresso/Latte/Matcha и относительные bindings обычных, групповых и пустых записей сохраняются при замене и detach; недоступные внутренние узлы не остаются ссылками. `collection template replacement and detach…`; `RelativeBindingsOverlayResolvedRootsAndSlotContent`. |
| CL-20 | PASS | Detach материализует редактируемое дерево с effective variant, bindings и slot children; неподдерживаемая/небезопасная конфигурация отклоняется атомарно. `CommandMaterializesVariantsBindingsAndSlotsAndRejectsUnsupportedProfilesAtomically`; `CommandRejectsMaterializationThatCannotPreserveChildrenUnderTheResolvedLeafRoot`. |
| CL-21 | PASS | Удаление освобождённого определения и Undo возвращают те же IDs; после reset TabHeader definition становится доступным для удаления. При появлении новой внешней зависимости небезопасный Undo запрещён. `ResettingStandardTabHeaderPreservesTabsAndFreesOldDefinition`; `DetachedDefinitionCanBeDeletedAndUndoRejectsNewForeignUsage`; `ComponentDeletionRequiresExplicitCompatibleMappingsAndRecoversSafeHistory`. |
| CL-22 | PASS | Используемые определения/шаблоны защищены диагностикой; TabItem сбрасывается только после общего header, а reset full template не удаляет чужой part override. `ResettingStandardTabHeaderPreservesTabsAndFreesOldDefinition`; `ResettingOneTabItemRequiresTheSharedHeaderToBeResetFirst`; `ResettingFullControlTemplateCannotImplicitlyDiscardAnAssignedPart`. |
| CL-23 | PASS | Replace-and-delete выполняется атомарно; несовместимая ссылка отклоняет весь пакет без ревизии или частичного состояния. `PartialReplacementPreservesAnchorAndOverridesAndMassDeleteIsAtomic`; `LifecycleKeepsRelativeBindingsAndAuthoredCollectionReferences`; `invalid lifecycle mappings fail preflight…`. |
| CL-24 | PASS | Detach-and-delete материализует полный набор и сохраняет строки repeater; если после безопасного первого экземпляра следующий нельзя материализовать под leaf root, операция возвращает отказ и исходное сериализованное дерево не меняется. `LifecycleKeepsRelativeBindingsAndAuthoredCollectionReferences`; `DetachAndDeleteDoesNotMaterializeSafeUsagesBeforeAnUnsafeUsageIsRejected`; `DetachmentRejectionsAndUnsafeHistoryDoNotChangeRevisionOrForeignWork`. |
| CL-25 | PASS | Replace, detach, delete, template reset и reset-all имеют проверяемую историю/сохранение snapshots; `visual-editor-workflow.spec.js` реально перезапускает сервер. Дополнительно MCP lifecycle mutation пережила restart отдельного сервера/store на revision 6, затем исходное состояние восстановлено revision 7. |
| CL-26 | PASS | Stale expectedRevision/preflight отклоняется, повторы используют тот же commandId без второй записи; два клиента сходятся через SSE, запоздалый экран/selection не перезаписывается. `collaboration.spec.js`; `InstancesSurviveReplaySnapshotsVersionsReconnectAndSafeHistory`; `datasets.spec.js` lost-response retry. |
| CL-27 | PASS | JWT fixture подтверждает Reader read-only через HTTP/UI/MCP, Editor write и отказ stranger в чужом документе. `SearchAndUsagesAreOrderedPagedRevisionSpecificAndAuthorized`; `HttpPublishesContractsAndEnforcesIsolation`; document access tests. |
| CL-28 | PASS | Используемые bindings, variant override и instance override блокируют удаление; enum narrowing отклоняется, когда override использует исчезающее значение; свободные изменения допускаются. `ReplacementCannotNarrowAnEnumUsedByAnInstanceOverride`; `InUseDeletionRequiresExplicitCompatibleReplacementAndDoesNotSilentlyDropOverrides`; parameter dependency tests. |
| CL-29 | PASS | Фильтры parameter/variant/slot/role возвращают адресные зависимости; role ID указывает на part-применения и исключает full template, где часть переопределена. `RoleReferencesDistinguishFullAndPartAssignments`; REST/MCP filter parity в lifecycle UI-тесте. |
| CL-30 | PASS | На revision 5 REST references, MCP usages и UI совпали по usageKey, типам, counts и страницам; legacy `/usages` и MCP без mode сохранили instance-only форму. Instance details/visual проверены для overrides, slots и тем; live REST/MCP summary совпал на 8 direct + 1 indirect. `REST, MCP and UI return the same component references…`. |

## Исправления и вывод

- Исправлены возврат к предыдущему контексту после перехода к использованию, пересчёт навигационного состояния и каноническое имя группы `Group / Component`.
- Добавлено одновременное выделение пустой области слота на основном холсте и в Preview инспектора.
- Галерея теперь экспортирует реальные стабильные IDs экранов, узлов, tab contents и коллекций; добавлен Select для проверки специализированного поведения.
- Добавлены 12 Playwright regression-сценариев и серверные проверки impact-графа, правил reset шаблонов/ролей, narrowing Enum и атомарного отказа bulk-detach.
- Исправлен строгий локатор статуса сохранения в существующем UI-тесте NumericInput; тест оставлен активным и проходит.

**DoD этапа 4 подтверждён полностью:** CL-01–CL-30 PASS, обязательные build/OpenAPI/frontend/server/UI проверки зелёные, отдельная галерея создана через MCP и пережила restart/replay. Единственные пропуски — два явно выключенных опциональных performance benchmark; ни один критерий CL из-за этого не заблокирован.
