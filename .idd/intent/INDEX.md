# IDD Intent Index

This index helps humans and Coding Agents find relevant current intent documents.
It is not the source of truth.

Current `IDD-NNNN` documents directly under `.idd/intent/` contain normative
product intent, ADRs, or active spikes.

`GLOSSARY.md`, when present, is an optional unnumbered vocabulary support file
and is not listed in this index.

Git history is the source for deleted or previous document versions.

For shared or cross-cutting product intent, use `Area`, `Notes`, or equivalent
discovery metadata to make the scope obvious to planners. Existing projects do
not need a schema migration; keep their current INDEX shape when it already
communicates this information.

Implementation-only durable constraints belong in the optional
`.idd/engineering/` layer, not in this index.

## Current documents

Current documents are listed below.

The `Document` column contains stable `IDD-NNNN` identifiers only. Do not put
filenames, file paths, or Markdown links in this column. Resolve an identifier to
the unique current `.idd/intent/IDD-NNNN.*.md` file when the document must be
opened.

| Document | Role | Area | Notes |
| --- | --- | --- | --- |
| IDD-0001 | Spec | Продукт | Назначение и границы |
| IDD-0002 | Spec | Переносимость | Профиль и соответствие |
| IDD-0003 | Spec | Документ | Модель и формат |
| IDD-0004 | Spec | Редактор | Стартовое рабочее пространство, тема приложения, холст, доступность, Component Authoring Workspace, инспектор экземпляра и навигация по использованиям, перо и векторные контуры |
| IDD-0005 | Spec | Компоновка | Общая геометрия, эффективная видимость Preview, привязки, clipping; специализированные layout-контракты IDD-0018–IDD-0024, IDD-0027–IDD-0029 |
| IDD-0006 | Spec | Дизайн-система | Компоненты, визуальная библиотека, варианты, экземпляры, слоты, жизненный цикл, токены и стили; переносимые пакеты, общие версионируемые библиотеки, стартовые дизайн-системы |
| IDD-0007 | Spec | Прототип | Сценарии, данные и типизированные Data Bindings |
| IDD-0008 | Spec | Команды | Совместная работа |
| IDD-0009 | Spec | Сохранение | Версии и восстановление |
| IDD-0010 | Spec | API | Программный доступ |
| IDD-0011 | Spec | Экспорт | Генерация и соответствие |
| IDD-0012 | Spec | Безопасность | Доступ и аудит |
| IDD-0013 | Spec | Эксплуатация | Среды и измерения |
| IDD-0014 | Spike | Переносимость | Проверка профиля |
| IDD-0015 | Spec | Релизы | Минимальный состав MVP и V1 |
| IDD-0016 | Spec | MCP | Доступ AI-агента на уровне аккаунта к выбранным документам, typed binding discovery; Progressive Discovery, эффективные свойства, Summary/Changes/Inspection/Full, runtime-адресация |
| IDD-0017 | Spec | Группировка | Group, дерево слоёв, геометрия, варианты; визуальные примеры |
| IDD-0018 | Spec | Компоновка / размеры | Fixed, Content, Fill, веса, min/max, измерение содержимого |
| IDD-0019 | Spec | Компоновка / прокрутка | Scroll Container, Overflow, видимость полос, Design и Preview |
| IDD-0020 | Spec | Компоновка / распределение | MainAlignment, SpaceBetween, SpaceAround, SpaceEvenly, gap |
| IDD-0021 | Spec | Компоновка / перенос | Wrap Layout, lineGap, формирование рядов, Fill и выравнивание |
| IDD-0022 | Spec | Компоновка / Grid | Дорожки Fixed/Content/Fill, размещение и выравнивание в ячейках |
| IDD-0023 | Spec | Компоновка / привязки | Absolute, независимые привязки по осям и сохранение геометрии |
| IDD-0024 | Spec | Компоновка / Split | Две панели, разделитель, временные пропорции Preview |
| IDD-0025 | Spec | Контролы / шаблоны | TabControl, визуальные состояния, редактируемые шаблоны заголовков |
| IDD-0026 | Spec | Контролы / шаблоны | Universal Control Templates, функциональные роли, NumericInput |
| IDD-0027 | Spec | Компоновка / адаптивность | Breakpoints, переопределения свойств и ширина viewport |
| IDD-0028 | Spec | Компоновка / пропорции | Aspect Ratio, ведущая ось, ограничения размеров |
| IDD-0029 | Spec | Компоновка / прокрутка | Sticky Elements, закрепление в viewport и ограничения родителя |
| IDD-0030 | Spec | Прототип / Overlay | Модальные и немодальные поверхности, позиционирование, стек и события Preview |
| IDD-0031 | Spec | Контролы / раскрываемые | Select, ComboBox, DatePicker, TimePicker, ColorPicker; динамические части, Control Popup, MCP и Preview |
| IDD-0032 | Spec | Прототип / Поведение | Типизированные переменные, выражения, привязки свойств, условные действия и Preview State Inspector |
| IDD-0033 | Spec | Прототип / Коллекции | Стабильная идентичность записей, Collection View, вложенные коллекции, типизированные привязки, fallback, runtime-состояние, редактирование Dataset, прокрутка и discovery; адресная инспекция и релевантные переменные |
| IDD-0034 | Spec | Component Playground | Изолированные сессии, источники и конфигурации компонентов; Interactive / Inspect State, provenance, A/B, REST/MCP и lifecycle. |
| IDD-0035 | ADR | Visual Intent / Preview | Граница визуального интента и runtime приложения |
| IDD-0036 | Spec | Папки ресурсов | Единая организация токенов и изображений |
| IDD-0037 | ADR | Папки ресурсов | Виртуальные пути и атомарные операции |
| IDD-0039 | Spec | Прототип / Демонстрации | Вкладка «Сценарии», независимый запуск и пошаговый показ в Preview |
| IDD-0040 | Spec | Preview / Visual Compare | Сравнение подтверждённого Preview и внешнего снимка в обоих направлениях, карта смещений и MCP. |
| IDD-0041 | Spec | Design Inspector | Read-only layout, ресурсные и визуальные диагностики в UI и MCP; явное покрытие. |
| IDD-0042 | Spec | Заливки и эффекты | Типизированные упорядоченные коллекции, Fill-токены, совместимость и компактный MCP. |
| IDD-0043 | Spec | Общие библиотеки | Неизменяемые публикации, локальные снимки и явное обновление версий |
| IDD-0044 | Spec | Scenario transition overview | Read-only application graph with screen previews, conditional routes, layout presets and printing. |
| IDD-0045 | Spec | Visual Intent / объяснения | Необязательные UserIntent и DesignRationale, Inspector, компактный MCP и совместимость старых документов. |
| IDD-0046 | Spec | Inline rich text | Native text runs, browser measurement and explicit resizing. |
| IDD-0047 | Spec | Копирование элементов | Copy/Paste/Duplicate, снимок ревизии и компактный MCP. |
| IDD-0048 | Spec | Поиск и замена | Постраничный поиск узлов и атомарная замена авторского текста. |
| IDD-0049 | Spec | MCP / исходные ресурсы | Короткоживущая ссылка на оригинальные изображения и шрифты без новых MCP-команд. |
